# Design decisions

## Day 2: Flag evaluation

- **Rules live on `FlagState`, not `Flag`.** Targeting is per environment (prod can target `plan=pro` while dev is open to all). Stored as a `jsonb` column via EF owned JSON types: rules are always read and written together with the state, never queried individually, so a child table would only add joins.
- **Semantics:** disabled -> off. Enabled with no rules -> on for everyone. Enabled with rules -> on if ANY rule matches; a rule matches if ALL its conditions match (OR of ANDs). This covers "US and pro, or any admin" without a nested expression language.
- **Missing attributes never match**, including `NotIn`. If we don't know the user's country we can't claim they're outside a set; failing closed avoids exposing a feature to users we know nothing about.
- **Empty rules never match.** An empty rule is almost certainly a mistake; "everyone" is expressed by having no rules.
- **Matching is case-insensitive** for attribute names and values (`us` == `US`); attribute names are normalised to lowercase on write.
- **Supported attributes are a fixed set** (`country`, `plan`, `role`) validated on write, so typos fail loudly instead of silently never matching.
- **Rules on `PUT .../environments/{env}`:** `rules` omitted keeps existing rules, `[]` clears them, so toggling a flag can't wipe targeting by accident.
- **Evaluation is a pure function in `Core`** (`FlagEvaluator`) with no I/O, so it is unit-tested without a database and reusable for caching on Day 3.
- **`GET /v1/flags/evaluate` takes `org`, `project`, `environment`, `flag` as query params for now.** It is unauthenticated until Day 4 introduces API keys, which will resolve the org/environment instead of the caller naming them. The query is scoped by org id so one tenant can't read another's flags.

## Day 3: Percentage rollouts

- **Bucketing is `SHA-256("flagKey:userId")`, first 4 bytes big-endian, mod 100.** A user is included when their bucket is below the percentage. `string.GetHashCode` is randomised per process, so it would give different answers after a restart or on another instance. Reference values are pinned in tests because changing the formula reshuffles every live rollout.
- **Raising a percentage only adds users**, since buckets never move. Including the flag key means different flags pick different users, so the same people aren't always first.
- **The same flag key and user id get the same bucket in every environment and tenant.** This follows from hashing only those two. A per-flag salt would be needed to reshuffle.
- **Percentage is per environment and applies after targeting rules:** "50% of pro users". There are no per-rule percentages.
- **No user id means excluded below 100%.** We can't bucket someone we can't identify, and a random answer would flicker between requests. At 100% no id is needed.
- **User ids are case-sensitive** (unlike attribute values): they are opaque identifiers.
- **Whole percentages only**, so the smallest step is 1% of users.
- **Existing rows migrate to 100%** so adding the column doesn't switch off live flags.

## Day 3: Caching

- **What is cached:** one flag's config in one environment (`enabled`, rules, percentage), not the per-user result. One entry serves every user, and evaluation stays a pure function in `Core`.
- **Invalidation by version token.** Every cache key includes its organization's current token; a write replaces the token, orphaning all that organization's entries. A single operation covers cascading deletes (organization, project, environment) without `SCAN` or tracking which keys exist. The cost is two Redis reads per hit, and one flag change also evicts the organization's other flags. Changes are rare next to evaluations.
- **The token is read before the database.** A reader that races a write stores its stale result under the old token, where nothing will read it. Deleting individual keys would not close this race.
- **Random token, not a counter,** so an evicted token can't restart at a number whose old entries still exist.
- **Invalidate after the commit,** never before, or a reader could re-cache the old row.
- **Redis is optional at runtime.** If it's down, evaluation reads the database and writes still succeed; commands fail fast with a 500 ms timeout.
- **Known staleness window:** if the database commits but invalidating fails (or the process dies in between), old config can be served until the 60 s TTL expires. This matters for a kill switch; closing it would need an outbox or retry.
- **Not-found is not cached,** so newly created flags need no invalidation. Requests for unknown keys always reach the database (rate limiting arrives on Day 4).
- **Renaming a flag doesn't invalidate:** names and descriptions aren't part of evaluation.

## Day 4: Authentication and roles

- **Registering creates an organization and its first admin.** The anonymous `POST /v1/organizations` and the list of all organizations are gone. Organizations created before this have no users and are unreachable.
- **Three ordered roles.** Viewer reads; Editor also creates and changes projects, environments and flags; Admin also deletes, renames the organization and manages users and keys. A user belongs to one organization.
- **Admins add users with an initial password.** There are no email invitations, password changes or resets yet.
- **JWTs last one hour and carry only user and organization ids.** The role is read from the database on each request, so demotion and removal apply immediately. That costs one query per management request, which is low volume.
- **Secure by default:** a fallback policy requires a signed-in user on any endpoint that doesn't say otherwise.
- **Another organization's id returns 404,** not 403, so ids can't be probed.
- **Passwords use ASP.NET Core's `PasswordHasher`** (salted PBKDF2). Login returns the same 401 for unknown email and wrong password. Registration does reveal whether an email is taken.
- **The signing key must be configured** (32+ bytes) or the app won't start. The one in `appsettings.Development.json` is for local use only.

## Day 4: API keys

- **A key belongs to one environment** and decides the organization, project and environment of an evaluation, replacing Day 2's query parameters. User tokens can't evaluate and keys can't manage.
- **Only a SHA-256 hash is stored,** and the key is shown once. A slow password hash isn't needed for a 256-bit random value.
- **The key carries its organization id** (`ffk_{org}_{secret}`) so the lookup can be cached under that organization's version token. The id grants nothing: the hash covers the whole key.
- **Key lookups are cached,** otherwise every evaluation would still hit the database. Revoking invalidates the organization; if that invalidation is lost, a revoked key works for up to 60 s.
- **Version tokens expire after an hour,** because the organization id in a made-up key would otherwise leave a permanent Redis entry.
- **Revoked keys are kept** as a record.

## Day 4: Audit log and history

- **Entries are written in the same `SaveChanges` as the change,** so there are no changes without a record and no records of changes that failed.
- **One table serves both** the organization audit log (Admin) and per-flag history (any role).
- **No foreign keys.** Entries keep the actor's email and the entity's name at the time, and survive deletion of either. After an organization is deleted its entries remain in the database but no one can read them through the API.
- **Cascaded deletes get one entry** for the thing deleted, not one per child. Deleting an environment doesn't appear in each flag's history.
- **Optimistic concurrency on flag state** (`xmin`): racing writes get a 409 instead of silently overwriting each other and logging a stale "before". Other entities are still last-writer-wins.
- **No password or key hashes** go into snapshots. There is no retention limit yet.

## Day 4: Pagination and rate limiting

- **Offset pagination** (`page`, `pageSize` up to 100) with a total count, on every list. Simple, and these lists are small. The audit log is the one that could outgrow it: new entries shift later pages, so a cursor would be the next step.
- **Three limits,** configurable under `RateLimits`: login and registration 10/min per IP; management 300/min per user; evaluation 100/s with a burst of 200 per API key.
- **Callers with bad credentials are limited by IP,** because the limiter runs after authentication but before authorization. A well-formed but unknown API key still costs a database lookup before it's counted.
- **Limits are in memory, per instance.** With N instances a caller gets up to N times the limit; a Redis-backed limiter would be needed to share them.
- **Behind a proxy every caller shares the proxy's IP** until forwarded headers are configured (a deployment concern).

## Day 5: Observability

- **JSON logs outside development,** with trace and span ids. One line per request logs the route template, not the URL: evaluation query strings carry user ids and attributes.
- **OpenTelemetry traces, metrics and logs** are exported over OTLP only when `OTEL_EXPORTER_OTLP_ENDPOINT` is set.
- **Custom metrics** `ff.evaluations` (value, reason) and `ff.cache.lookups` (kind, result) avoid flag, user and organization tags, which would explode cardinality. Per-flag analytics would need an event pipeline.
- **No Redis spans yet;** PostgreSQL and HTTP are traced.
- **Readiness checks PostgreSQL only.** Redis is optional, so its outage shouldn't take instances out of rotation.

## Day 5: Packaging and CI

- **`docker compose up` runs everything.** The API applies migrations at startup (`Database:MigrateOnStartup`), which suits one instance. A multi-instance deployment should migrate as a separate release step.
- **Compose ports are bound to localhost,** because the credentials in the file are public.
- **No TLS in the container.** Terminate HTTPS at a proxy or load balancer in any real deployment.
- **CI treats warnings as errors,** including NuGet advisories, so a newly published vulnerability can turn the build red without a code change.
- **CI also starts the Compose stack** and runs `scripts/smoke-test.sh` against it.

## Interactive API page

- **Swagger UI, served from the app's own assets,** over the built-in OpenAPI document. Tokens typed into it are sent only to this API.
- **Off unless in Development or `ApiDocs:Enabled`.** Compose turns it on because its ports are bound to localhost.
