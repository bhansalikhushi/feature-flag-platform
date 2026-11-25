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
