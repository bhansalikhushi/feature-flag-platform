# Feature Flag Platform

[![CI](https://github.com/bhansalikhushi/feature-flag-platform/actions/workflows/ci.yml/badge.svg)](https://github.com/bhansalikhushi/feature-flag-platform/actions/workflows/ci.yml)

A multi-tenant feature flag service, a small take on LaunchDarkly, built with ASP.NET Core (.NET 10), PostgreSQL and Redis. Turn features on per environment, target them by user attributes, and roll them out to a percentage of users.

- **Targeting rules** on `country`, `plan` and `role`
- **Deterministic percentage rollouts:** a user keeps the same answer, and raising the percentage only adds users
- **Redis caching** with invalidation on change; the service keeps working if Redis is down
- **JWT auth with three roles** for people, **per-environment API keys** for applications
- **Audit log** and per-flag change history
- Pagination, rate limiting, health checks, structured logs and OpenTelemetry

## Architecture

```mermaid
flowchart LR
    people["People<br/>(JWT)"] --> api
    apps["Applications<br/>(API key)"] --> api

    subgraph service["FeatureFlags.Api"]
        api["Auth, rate limits,<br/>HTTP endpoints"]
        core["FeatureFlags.Core<br/>rule matching and rollouts"]
        api --> core
    end

    api -- "source of truth,<br/>audit log" --> pg[("PostgreSQL")]
    api -. "cache, optional" .-> redis[("Redis")]
    api -. "OTLP, optional" .-> otel["OpenTelemetry<br/>collector"]
```

| Project | Contents |
|---|---|
| `FeatureFlags.Core` | Entities and evaluation logic. No infrastructure dependencies. |
| `FeatureFlags.Api` | HTTP endpoints, auth, persistence, caching, telemetry. |
| `FeatureFlags.Tests` | Unit tests, and integration tests against real PostgreSQL and Redis. |

### Data model

An **organization** is the tenant. It has users and **projects**. A project has **environments** (such as `dev` and `prod`) and **flags**. A flag is defined once per project; whether it is on, its rules and its rollout percentage are set per environment. An API key belongs to one environment.

### How an evaluation works

```mermaid
sequenceDiagram
    participant App
    participant API
    participant Redis
    participant DB as PostgreSQL
    App->>API: GET /v1/flags/evaluate (X-Api-Key)
    API->>Redis: look up key scope and flag config
    alt not cached
        API->>DB: load
        API->>Redis: store for 60 s
    end
    API->>API: apply rules, then rollout percentage
    API-->>App: value and reason
```

1. A disabled flag is off.
2. If the flag has rules, at least one must match. A rule matches when **all** its conditions do. A user missing an attribute never matches a condition on it.
3. The rollout percentage then applies to whoever is left. Below 100%, a request needs a `userId`.

The response's `reason` says which step decided: `Disabled`, `Enabled`, `RuleMatch`, `NoRuleMatch` or `RolloutExcluded`.

## Run it

You need Docker with Compose.

```bash
docker compose up --build
```

The API listens on `http://localhost:8080` and applies database migrations at startup. To check the main flow end to end (needs `curl` and `jq`):

```bash
scripts/smoke-test.sh
```

### In the browser

Open `http://localhost:8080` for an interactive page (Swagger UI) listing every endpoint.

1. Expand `POST /v1/auth/register`, press **Try it out**, fill in the body (the password needs 12 characters or more) and press **Execute**.
2. Copy `token` from the response, press **Authorize** at the top and paste it under **Bearer**. Keep the `organizationId` too; other calls ask for it.
3. To evaluate a flag, create an API key and paste it under **ApiKey**.

### Walkthrough

```bash
base=http://localhost:8080/v1

# 1. Register an organization. You become its first admin.
auth=$(curl -s $base/auth/register -H 'Content-Type: application/json' \
  -d '{"organizationName":"Acme","email":"you@example.com","password":"a-long-password"}')
token=$(echo "$auth" | jq -r .token)
org=$(echo "$auth" | jq -r .organizationId)
api() { curl -s -H "Authorization: Bearer $token" -H 'Content-Type: application/json' "$@"; }

# 2. Create a project, an environment and a flag.
project=$(api $base/organizations/$org/projects -d '{"key":"web","name":"Web"}' | jq -r .id)
p=$base/organizations/$org/projects/$project
env=$(api $p/environments -d '{"key":"prod","name":"Production"}' | jq -r .id)
api $p/flags -d '{"key":"new-checkout","name":"New checkout"}'

# 3. Turn it on for half of the pro users in the US.
api -X PUT $p/flags/new-checkout/environments/prod -d '{
  "enabled": true,
  "rolloutPercentage": 50,
  "rules": [{"conditions": [
    {"attribute": "country", "operator": "In", "values": ["US"]},
    {"attribute": "plan",    "operator": "In", "values": ["pro"]}
  ]}]
}'

# 4. Create an API key (shown only once) and evaluate.
key=$(api $p/environments/$env/api-keys -d '{"name":"web app"}' | jq -r .key)
curl -s -H "X-Api-Key: $key" "$base/flags/evaluate?flag=new-checkout&userId=user-42&country=US&plan=pro"

# 5. See who changed what.
api $p/flags/new-checkout/history
```

Registering the same email twice returns 409, so change it if you run this again.

## API

All paths start with `/v1`. `{org}` below means `/organizations/{orgId}`, and `{project}` means `{org}/projects/{projectId}`. The role shown is the minimum needed.

| Method and path | Role |
|---|---|
| `POST /auth/register`, `POST /auth/login` | anonymous |
| `GET /flags/evaluate?flag=&userId=&country=&plan=&role=` | API key |
| `GET {org}` | Viewer |
| `PUT`, `DELETE {org}` | Admin |
| `GET`, `POST {org}/users`; `PUT`, `DELETE {org}/users/{userId}` | Admin |
| `GET {org}/audit` | Admin |
| `GET {org}/projects`; `GET {project}` | Viewer |
| `POST {org}/projects`; `PUT {project}` | Editor |
| `DELETE {project}` | Admin |
| `GET {project}/environments` | Viewer |
| `POST {project}/environments` | Editor |
| `DELETE {project}/environments/{envId}` | Admin |
| `GET`, `POST {project}/environments/{envId}/api-keys`; `DELETE .../api-keys/{keyId}` | Admin |
| `GET {project}/flags`; `GET {project}/flags/{key}`; `GET {project}/flags/{key}/history` | Viewer |
| `POST {project}/flags`; `PUT {project}/flags/{key}` | Editor |
| `PUT {project}/flags/{key}/environments/{envKey}` | Editor |
| `DELETE {project}/flags/{key}` | Admin |

- Lists take `page` and `pageSize` (default 50, maximum 100) and return `{ items, page, pageSize, total }`.
- When setting flag state, omitting `rules` or `rolloutPercentage` keeps the current value. `"rules": []` clears the rules.
- Another organization's id returns 404.
- `409` means a duplicate key or a concurrent change. `429` means a rate limit; see `Retry-After`.
- Health: `/health/live` and `/health/ready`.

## Configuration

Standard ASP.NET Core configuration; as environment variables, replace `:` with `__`.

| Setting | Purpose | Default |
|---|---|---|
| `ConnectionStrings:Default` | PostgreSQL | required |
| `ConnectionStrings:Redis` | Redis | required (the server may be down) |
| `Jwt:SigningKey` | Token signing, at least 32 bytes | required |
| `Database:MigrateOnStartup` | Apply migrations when starting | `false` |
| `ApiDocs:Enabled` | Serve the interactive API page and OpenAPI document | on in Development only |
| `RateLimits:AuthPerMinute` | Login and registration, per IP | 10 |
| `RateLimits:ManagementPerMinute` | Management calls, per user | 300 |
| `RateLimits:EvaluationPerSecond`, `RateLimits:EvaluationBurst` | Evaluation, per API key | 100, 200 |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | Where to send traces, metrics and logs | not exported |

The credentials and signing key in `docker-compose.yml` and `appsettings.Development.json` are public, for local use only.

## Develop

You need the .NET 10 SDK and Docker.

```bash
docker compose up -d postgres redis
dotnet tool install --global dotnet-ef          # once
dotnet ef database update --project FeatureFlags.Api
dotnet run --project FeatureFlags.Api           # http://localhost:5217
```

```bash
dotnet test    # starts its own PostgreSQL and Redis containers
```

## Tradeoffs

The reasoning behind each choice is in [DECISIONS.md](DECISIONS.md). The ones that matter most:

| Choice | Gain | Cost |
|---|---|---|
| Cache flag config, not per-user results | One entry serves every user | Rules are evaluated on each request |
| Invalidate by replacing a per-organization version token | One operation covers cascading deletes and closes the read/write race | One change evicts the organization's whole cache |
| Redis is optional | An outage slows the service instead of stopping it | If an invalidation is lost, stale data can be served for up to 60 s, including a revoked key or a switched-off flag |
| Role read from the database on each management request | Demotion and removal apply immediately | One query per request |
| Bucket users by hashing flag key and user id | No assignment storage; stable across instances | Same bucket in every environment |
| Rate limits held in memory | No extra round trip | Limits are per instance |

## Not done yet

- Password change and reset, and email invitations
- TLS (terminate it at a proxy), and forwarded headers so rate limits see real client IPs behind one
- Shared rate limiting across instances
- Audit log retention, and cursor pagination for it
- Client SDKs, streaming updates and experiment analytics
- Cloud deployment
