# Deployment

How to configure, run, build, deploy and roll back the Wheel Strategy Dashboard. Section numbers (`§3`, `§10`) are
cited from the code. Metrics and health are in [`OBSERVABILITY.md`](OBSERVABILITY.md).

## 1. What runs

| Service | Built from | Port | Purpose |
|---|---|---|---|
| API | [`Dockerfile`](Dockerfile) | 8080 | The Web API (`MarqSpec.WheelStrategyDashboard.Api`) |
| dashboard | [`src/dashboard/Dockerfile`](src/dashboard/Dockerfile) | 8080 | nginx serving the built React dashboard |
| Postgres | `postgres:17-alpine`, pulled | 5432 | The database ([`ARCHITECTURE.md`](ARCHITECTURE.md) D-9); the `postgres` service in [`compose.yaml`](compose.yaml) locally |
| `unit-tests` (compose profile `test`) | the `test` stage of [`Dockerfile`](Dockerfile) | — | Runs the unit tests while the stage builds; local only |
| Alpaca market-data API | external | — | Market data, only with an Alpaca key; outbound HTTPS only ([`INTERFACES.md`](INTERFACES.md) Interface A) |

Locally, compose publishes the API on `127.0.0.1:5080`, the dashboard on `127.0.0.1:5173` and Postgres on
`127.0.0.1:5432`.

## 2. Invariants

Each must hold in every environment; the failure beside it is what you see when it breaks.

| Invariant | When it breaks |
|---|---|
| **Nothing places an order** (D-8): no component calls an order, position or account endpoint of a broker, paper included | No symptom at run time: a call that places an order succeeds. `ProviderSurfaceTests` and `ApiSurfaceTests` (every route and permission name) are the catch |
| **Every published port is bound to `127.0.0.1`** (NFR-6) | The API, the dashboard or Postgres answers from another machine on the network. Every `ports` entry in `compose.yaml` starts with `127.0.0.1:` |
| **One image, every environment**: the host runs the `:X.Y.Z` that was built, never a rebuild (§5, §11) | The Railway adapter fails a deployment that runs another digest |
| **Secrets come from the environment**, never from source or the image (`.env` locally) | `docker compose up` refuses to start (`set POSTGRES_PASSWORD in .env`); a committed value is caught only by review ([`ARCHITECTURE.md`](ARCHITECTURE.md) T-3) |
| **With no API key configured the API serves without one** (D-18) | Startup logs a warning naming the environment. A blank, short, padded or repeated key still exits non-zero before serving, and the message names the entry, never the key |
| **The container listens on 8080**, plain HTTP, as a non-root user; stdout carries diagnostics only | The published port answers nothing, or the host's health check fails |
| **The API reaches Postgres** through `Database__ConnectionString` | In Development the API applies the migrations at start-up (D-9) and stops if it cannot reach the database. Elsewhere the API starts without it, and the Scanner, Positions, History and Backtest routes fail when called |

## 3. Configuration

**The API** reads, through the Options pattern:

| Variable | Required | Default | Purpose |
|---|---|---|---|
| `ApiKeys__Keys__<n>__Key` | no | none: the API serves without a key (D-18); outside Development that also requires `AllowedHosts` | **Secret.** An API key, at least 32 characters, presented in the `X-Api-Key` header (D-15, D-18, NFR-1). Validated at startup: with no key the API serves without one and logs a warning naming the environment. Outside Development that keyless start refuses unless `AllowedHosts` is set (the next row). A blank, short, padded or repeated key exits non-zero before serving, and the message names the entry, never the key. Held in memory only as its SHA-256 hash; never logged, returned or put in a metric. `<n>` is 0, 1, … |
| `AllowedHosts` | required when the API is keyless outside Development | ignored in Development only when keyless | Semicolon-separated host names, no `*`, not even as one entry of a list (`a;*`). Outside Development a keyless API refuses to start when this is unset, contains `*`, or names no host (only separators, such as `;`). Development ignores it only when the API is keyless, and then allows loopback plus the Prometheus hosts. A keyed Development API honors an explicit list. If Prometheus scrapes the service, the scrape host must be in the list (D-18, T-12). The list is a defence against DNS rebinding, not access control: a client that reaches the port can send an allowed name as `Host`, and a request with no or an empty `Host` passes (`AllowEmptyHosts` is left at its default, D-18). Only an API key, the bind address or the network in front of the API limits who calls a keyless one (T-14). |
| `ApiKeys__Keys__<n>__Name` | with each key | — | A unique label for the key (`owner`); never logged or sent to a caller |
| `ApiKeys__Keys__<n>__Group` · `ApiKeys__Keys__<n>__Permissions__<m>` | at least one, with each key | — | What the key may do: the group `Owner` (every permission) or `ReadOnly` ([`REQUIREMENTS.md`](REQUIREMENTS.md) §2), and/or permissions by name (`scanner:read`, …), united. An unknown name stops startup |
| `Database__ConnectionString` | yes | — | The Postgres connection string, bound to `DatabaseOptions`. Locally `compose.yaml` builds it from `POSTGRES_PASSWORD`. In Development the API applies the migrations to it at start-up (D-9); in other environments nothing applies them yet. Never committed |
| `ScanRetention__CandidateDays` | no | `730` | Days a scan candidate is kept before a purge may delete it (D-6), 1 to 36500; out of range, the API refuses to start. A candidate a Wheel cycle is linked to is always kept, and so is a put path that candidate shows |
| `ScanRetention__PurgeEnabled` | no | `true` | Whether the purge job runs. Off, stored scans are kept however old they are. The job is its own hosted service, not a step of the 15-minute scan |
| `ScanRetention__PurgeIntervalHours` | no | `24` | Hours between successful purge passes, 1 to 168; out of range, the API refuses to start. The first pass runs at start-up, then on this interval. A failed pass, including that first one, is tried again after 1 minute, then 2, 4 and 8, and then every 15 minutes until a pass succeeds, which goes back to this interval. 24 is an operational default (once a day), not a confirmed product interval |
| `ScanRetention__PurgeBatch` | no | `100` | Most rows of one kind a single delete removes, 1 to 1000. The pass repeats until a batch deletes nothing. 100 is an operational bound, not a retention rule |
| `Scanner__ScheduleEnabled` | no | `true` | Whether the scan job runs at all: on, it repeats the pinned filter on its schedule in the market's sessions, unless paused (D-5, D-29). Off, the pause and resume routes still store their state but nothing is scheduled. A scan on demand runs either way |
| `Scanner__IntervalMinutes` | no | `15` | Minutes between scheduled scans, counted from each market session's open in the provider's calendar (D-29), 5 to 60; out of range, the API refuses to start |
| `Scanner__RateLimitRetries` | no | `2` | How many times one ticker is tried again after the provider's rate limit, 0 to 5, before the run ends `partial` (FR-4) |
| `Scanner__RateLimitBackoffSeconds` / `Scanner__MaxBackoffSeconds` | no | `5` / `60` | The first wait after a rate limit that gives no `Retry-After` (0 to 60), doubled each time, and the longest single wait (0 to 300) |
| `History__ReadEnabled` | no | `true` | Whether the job that reads each scanned put's daily path from the provider, once it expired 16 days ago, runs (FR-12, FR-24). Off, the History measures count those puts as not yet followed |
| `History__ReadIntervalMinutes` | no | `60` | Minutes between the job's passes, 5 to 1440; out of range, the API refuses to start |
| `History__ReadBatch` | no | `100` | The most puts one pass reads, 1 to 1000, so a backlog is spread over passes and the provider's rate limit (NFR-3) |
| `History__FollowingDays` | no | `10` | The trading days after a cutoff fired over which the History tab measures the underlying's change, 1 to 10 |
| `Backtest__RiskFreeRate` | no | `0.04` | The annual risk-free rate the backtest data solves each option bar's IV and delta with, as a fraction, 0 to 0.2 (FR-13.4); out of range, the API refuses to start. Each bar keeps the rate it was solved at, and a run reads only bars at its own: changed, the next run loads its range again |
| `Backtest__SpreadPercent` | no | `5` | The spread, as a percent of mid, applied to each option bar's close, which is taken as mid because Alpaca serves no historical option quotes, 0 to 50 (FR-13.6) |
| `Backtest__StrikeBandPercent` | no | `30` | How far from the underlying's close a strike may be, at some session in the contract's days, for the contract to be loaded and used from that session on, in percent, 5 to 100; a wider band loads more contracts and reads the provider more (NFR-3) |
| `Backtest__RetentionYears` | no | `3` | How many years of cached backtest data are kept, 1 to 10 (FR-13.2, D-21); out of range, the API refuses to start. Underlying bars, option bars and dividends dated before today's New York date minus this many years are deleted, and the coverage is trimmed with them, so a later read fetches those dates from the provider again. 3 is the longest range one backtest may cover, so a run's early sessions are not purged under it |
| `Backtest__PurgeEnabled` | no | `true` | Whether `BacktestCachePurgeJob` runs. Off, cached backtest data is kept however old it is. The job is its own hosted service |
| `Backtest__PurgeIntervalHours` | no | `24` | Hours between successful purge passes, 1 to 168; out of range, the API refuses to start. The first pass runs at start-up, then on this interval. A failed pass, including that first one, is logged by its exception type and tried again after 1 minute. 24 is an operational default (once a day), not a confirmed product interval |
| `Alpaca__KeyId` / `Alpaca__SecretKey` | no; both or neither | unset: the synthetic market (UC-5) | **Secret.** The Alpaca key and secret; one without the other stops the API at start. Use a paper-account key ([`CONVENTIONS.md`](CONVENTIONS.md) §11, [`ARCHITECTURE.md`](ARCHITECTURE.md) T-2). Never committed, never logged |
| `Alpaca__TradingBaseUrl` | no | `https://paper-api.alpaca.markets` | Host of the two read-only reference endpoints; `https://api.alpaca.markets` only for a live key ([`INTERFACES.md`](INTERFACES.md) A.1) |
| `Alpaca__DataBaseUrl` | no | `https://data.alpaca.markets` | The Market Data API host; https only |
| `Alpaca__StockFeed` / `Alpaca__OptionFeed` | no | `iex` / `indicative` | The feeds, which set the freshness label: `indicative` options data is `DELAYED` ([`INTERFACES.md`](INTERFACES.md) A.5) |
| `Alpaca__AttemptTimeout` / `Alpaca__RetryDelay` | no | `00:00:10` / `00:00:02` | One attempt's timeout (at most 120 s) and the retry backoff's base delay (at most 30 s) |
| `SyntheticMarket__Seed` | no | `20261129` | Seeds the synthetic market; the same seed gives the same market (NFR-5) |
| `Cors__AllowedOrigins__<n>` | no | none | Each an exact browser origin (scheme, host and port) allowed to call the API (D-16); a wildcard, a path or anything else stops startup. Compose allows the dashboard at `http://localhost:5173` and `http://127.0.0.1:5173` |
| `VITE_API_BASE_URL` | no; a build argument of the dashboard image | empty: the page's own origin | **Public**, inlined into the bundle: where the browser calls the API (D-16). Compose builds the dashboard with `http://localhost:5080`. Never a key |

**Compose** reads these from `.env` (copy [`.env.example`](.env.example), which lists the names only):

| Variable | Required | Purpose |
|---|---|---|
| `POSTGRES_PASSWORD` | yes | The local Postgres password; compose refuses to start without it |
| `WHEEL_API_KEY` | no | **Secret.** The Owner key compose passes in as `ApiKeys__Keys__0__Key`. Empty, the API serves without a key (D-18). Set, every request must present it. Generate one with `openssl rand -hex 32` |
| `WHEEL_METRICS_KEY` | no | **Secret.** The key a Prometheus scrapes `/metrics` with (D-24), passed in as `ApiKeys__Keys__1__Key` holding `metrics:read` only; Prometheus reads the same value from a file ([`OBSERVABILITY.md`](OBSERVABILITY.md) §1). Set it beside `WHEEL_API_KEY`: alone it is the API's only key |
| `ALPACA_KEY_ID` / `ALPACA_SECRET_KEY` | no; both or neither | Passed in as `Alpaca__KeyId` / `Alpaca__SecretKey`; empty means the synthetic market |

**The deploy scripts** (`scripts/deploy.sh`, `scripts/smoke-check.sh`) read:

| Variable | Required | Default | Purpose |
|---|---|---|---|
| `DEPLOY_PROVIDER` | no | unset (`placeholder`) | `railway` (current), `azure` or `kubectl`. Unset: `deploy.sh` warns that nothing was deployed and exits 0 |
| `IMAGES` | when a provider is set | — | Space-separated image names, deployed in this order |
| `RAILWAY_TOKEN` | when the provider is `railway` | — | **Secret.** The Railway project token of the environment being deployed. `deploy.sh` sends it in a request header curl reads from its standard input, never on a command line, and never prints it |
| `RAILWAY_ENVIRONMENT_ID` | no | unset | The Railway environment the token must be scoped to. Unset, that environment must be named `staging` or `production`, after the environment being deployed |
| `DEPLOY_POLL_SECONDS` / `DEPLOY_POLL_ATTEMPTS` | no | `10` / `60` | How the Railway adapter waits for each deployment: that many polls, that far apart (ten minutes), then it fails |
| `AZURE_CONTAINER_APP` | when the provider is `azure` | — | Container App base name; the adapter appends `-<environment>` |
| `KUBE_DEPLOYMENT` | when the provider is `kubectl` | — | Deployment to restart; the namespace is the environment |
| `STAGING_URL` / `PRODUCTION_URL` | when a provider is set | unset | Base URL of the smoke check (§4). Missing once a provider is set: the smoke check fails |
| `HEALTH_PATH` | no | `/` | Path appended to the smoke URL. The smoke check sends no key, and with a key configured every route needs one, `/metrics` included (D-24), so a keyed environment has no path that answers it 2xx yet |

## 4. First run

**Locally, with no credentials (synthetic market).** Only Docker is needed; the .NET SDK and Node are needed only to
build outside a container.

1. `cp .env.example .env`, then set `POSTGRES_PASSWORD` and `WHEEL_API_KEY` (`openssl rand -hex 32`).
2. `docker compose up --build` builds the API and the dashboard from source and starts them with Postgres. The API
   waits for Postgres's health check.
3. Check it: `curl -H "X-Api-Key: <your key>" http://127.0.0.1:5080/metrics` answers 200 (the Owner key holds
   `metrics:read`, D-24), `curl -H "X-Api-Key: <your key>" http://127.0.0.1:5080/api/scanner/filter-schema` answers 200, and the dashboard is at `http://127.0.0.1:5173`.
4. The schema: nothing to run. `compose.yaml` starts the API in Development, which applies the EF Core migrations at
   start-up (D-9).

**Against Alpaca.** Set `ALPACA_KEY_ID` and `ALPACA_SECRET_KEY` in `.env` to a paper-account key and restart. The
provider contract suite against Alpaca runs only with `Alpaca__KeyId` and `Alpaca__SecretKey` set:
`dotnet test src/tests/MarqSpec.WheelStrategyDashboard.IntegrationTests --filter Deployment=Alpaca`.

**A hosted environment.** None is set up yet. When you create one: one service per image (§10); on the API service
only, `ApiKeys__Keys__*`, `Database__ConnectionString` and, optionally, the Alpaca key, all as secrets, and
`Cors__AllowedOrigins__<n>` set to the dashboard's exact origin; the dashboard image built with `VITE_API_BASE_URL`
set to the API's public URL (D-16); a Postgres 17
beside it with the migrations applied (outside Development the API does not apply them); TLS in front of anything
served beyond localhost ([`CONVENTIONS.md`](CONVENTIONS.md) §12). Then set the smoke check's variables wherever you
run it: `STAGING_URL` or `PRODUCTION_URL`, the environment's base URL, and `HEALTH_PATH`. The smoke check sends no
key, so against an environment with a key configured it cannot pass yet: every route needs a key there, `/metrics`
included (D-24).

## 5. Images

Each release builds every image **once**, tagged with the version `X.Y.Z` (§12), and deploys that exact image. The
host never builds from source: it pulls the tag `scripts/deploy.sh` names and runs it.

```bash
VERSION=$(bash scripts/check-versions.sh --print)
REVISION=$(git rev-parse HEAD)
REGISTRY=ghcr.io/<owner>      # your own registry
docker build -f Dockerfile --target runtime \
  --build-arg VERSION=$VERSION --build-arg REVISION=$REVISION \
  -t $REGISTRY/wheel-strategy-dashboard:$VERSION .
docker build -f src/dashboard/Dockerfile --target runtime \
  --build-arg VERSION=$VERSION --build-arg REVISION=$REVISION \
  -t $REGISTRY/wheel-strategy-dashboard-dashboard:$VERSION .
docker push $REGISTRY/wheel-strategy-dashboard:$VERSION
docker push $REGISTRY/wheel-strategy-dashboard-dashboard:$VERSION
```

`docker build --target test -f Dockerfile .` runs the unit tests inside the build ([`CONVENTIONS.md`](CONVENTIONS.md)
§8.1). Both images run as a non-root user on port 8080 and carry the version and revision as OCI labels.

**Testing the image that ships.** The integration tier starts the API itself from `APP_SERVER_COMMAND`
([`CONVENTIONS.md`](CONVENTIONS.md) §8.2). Point it at a built image with `scripts/run-app-image.sh`, which runs
`docker run --rm --network host --name <run-app-image-...> --label dev.wheel-strategy-dashboard.run-app-image=1` and forwards
`ASPNETCORE_URLS`, the environment name and the bound configuration
prefixes by name only (`-e NAME`), so no value reaches the command line or the script's output. It refuses an
`ASPNETCORE_URLS` that binds anything but loopback, because host networking would expose every interface:

```bash
docker build -t wheel-strategy-dashboard:dev .
DOTNET_ENVIRONMENT=Staging \
APP_SERVER_COMMAND="bash scripts/run-app-image.sh wheel-strategy-dashboard:dev" \
  dotnet test src/tests/MarqSpec.WheelStrategyDashboard.IntegrationTests --filter "Deployment=None"
```

`Database__ConnectionString` must name a Postgres 17 the host network reaches. Each run names the container
`run-app-image-<pid>-<random>` (or `RUN_APP_IMAGE_NAME` when set) and labels it `dev.wheel-strategy-dashboard.run-app-image=1`.
A trap on `EXIT`/`INT`/`TERM` runs `docker stop` and `docker rm -f` on that name; the next run also removes a
leftover with the same name or that label. The tests stop the process with SIGKILL, which cannot be trapped, and
the docker CLI does not proxy that to the container, so `--rm` never runs for that case. After the image-tier
command, sweep any leftover with `docker ps -aq --filter label=dev.wheel-strategy-dashboard.run-app-image | xargs -r docker rm -f`
(GNU `xargs -r` skips the call when the list is empty; the next helper run does the same sweep).

## 6. Rolling forward and back

```bash
# point the environment's tag at a known-good X.Y.Z and redeploy (§9, §10)
for img in $IMAGES; do docker buildx imagetools create --prefer-index=false --tag "$img:staging" "$img:1.3.0"; done
bash scripts/deploy.sh staging 1.3.0     # production: the same with "production"
```

Locally there is nothing to roll: check out the commit and run `docker compose up --build` again. The
`postgres-data` volume survives it; `docker compose down -v` removes it with every record.

## 7. Known quirks

| Symptom | Cause | Fix |
|---|---|---|
| `docker compose up` stops at `set POSTGRES_PASSWORD in .env` (or `WHEEL_API_KEY`) | No `.env`, or the variable is empty: compose refuses rather than start with a default | §4 step 1 |
| The API exits at startup naming an `ApiKeys` entry | No key, or a key shorter than 32 characters, padded, repeated, or with an unknown group or permission | Fix the entry (§3) |
| Every route answers 401, `/metrics` included | No `X-Api-Key` header, or an unknown key | Send a configured key; Prometheus sends one holding `metrics:read` ([`OBSERVABILITY.md`](OBSERVABILITY.md) §1) |
| The API logs `Failed to determine the https port for redirect` | `Program.cs` calls `UseHttpsRedirection`, and the container listens on HTTP only; the request is served over HTTP | None needed locally. TLS comes with the first deployed environment |
| Outside Development the API starts though `Database__ConnectionString` is unset | `DatabaseOptions` is bound without validation, so the API starts and the routes that read the database fail when called, while the scan job logs each failed step by its exception type. In Development the start-up migration fails instead and the API stops | Set `Database__ConnectionString` (§3) |
| The smoke check fails with the API up | The API has a key configured, and every route needs one, `/metrics` included (D-24); the smoke check sends none | None yet: check the environment by hand with a key (§4) |

## 8. Production

There is no production environment yet. What is fixed:

- **Pinned:** production runs `:production`, which points at the very digest `:staging` ran (§11); a rollback goes to
  `:production-previous`. The SDK (`global.json`), every NuGet version (`Directory.Packages.props`), the pnpm
  lockfile and the base images by tag are pinned too.
- **What differs from local:** `ASPNETCORE_ENVIRONMENT` is not `Development`, so `/openapi/v1.json` is not served and
  the API does not apply migrations at start-up. The host, its secrets, TLS and the smoke URL are chosen with the
  first deployed environment.
- **Market data:** a paper-account Alpaca key, or none for the synthetic market (T-2).

## 9. Deploying and rolling back

A release to an environment is, in order:

1. Copy what runs now to `:<environment>-previous`, when `:<environment>` already exists. The first deploy of an
   environment has none.
2. Point `:<environment>` at the digest you built (§11).
3. Run `bash scripts/deploy.sh <environment> <version>` and then `bash scripts/smoke-check.sh <environment>`, which
   needs `STAGING_URL` or `PRODUCTION_URL` to answer 2xx on `HEALTH_PATH`.
4. If either fails, point `:<environment>` back at `:<environment>-previous`, deploy that version, and stop. On the
   first deploy there is no previous image: `:<environment>` stays on the new digest, and the rollback is yours.

In the original release pipeline these steps run in a `promote.sh` step that is not part of this repository; the
references to it in `scripts/deploy.sh` mean this sequence. Nothing else in this repository moves a tag. Until
`DEPLOY_PROVIDER` names an adapter, `deploy.sh` deploys nothing and says so; once it does, a missing input or smoke
URL fails the release.

## 10. Host adapter

`scripts/deploy.sh` is the only file that runs a host command. `DEPLOY_PROVIDER` selects the function: `railway`
(current), `azure` or `kubectl`. Swapping hosts is a change to that function and the names it reads.

**Railway.** Each image in `IMAGES` runs on one Railway service whose source is the moving tag: `<image>:staging` in
the staging environment, `<image>:production` in production. The adapter starts a new deployment of each service,
which pulls the tag again; it never builds from a repository. A keyless API on that service must set `AllowedHosts` to an explicit list with no `*`, not even `a;*`. Development ignores the setting only when the API is keyless; a keyed Development API honors an explicit list. If Prometheus scrapes the service, the scrape host has to be in the list (D-18, T-12). That list stops DNS rebinding only. It does not limit who calls the service: a keyless API reachable on a public domain is open to anyone who reaches it (D-18, T-14). Before deploying anything it refuses a token scoped to
another environment, a service in that environment that builds from a repository or runs no image, an image no
service (or more than one) runs, and a tag the registry holds no digest for. It then deploys each service in
`IMAGES` order and polls it until `SUCCESS` (or `SLEEPING`), failing on `FAILED`, `CRASHED`, `REMOVED`, `REMOVING`,
`SKIPPED`, an approval it cannot give, or no success within the polls. A deployment that runs a different digest from
the one the registry holds for the tag also fails. The service must be able to pull from your registry (a credential
stored on the Railway service, if the registry is private).

**Another host.** Set `DEPLOY_PROVIDER` to `azure` or `kubectl`, or add a function beside `deploy_railway` and a
matching `case` arm. Keep the tag promotion, the smoke URLs and `HEALTH_PATH` as they are.

To roll back by hand, deploy an earlier `:X.Y.Z`: the tags are the history, every image together (§6).
`--prefer-index=false` copies the image's own manifest; without it, `imagetools create` wraps a single-platform image
in a new index with a new digest, so the tag would name something no release built (§11).

## 11. The digest chain

A tag can move between the build and the deploy (a second build of the same version replaces `:X.Y.Z`), so a deploy
should promote the **digest** the build pushed, not whatever the tag names later:

1. When you push each image, record `<image>@sha256:…` from the push output.
2. Point `:<environment>` at `<image>@<digest>`, and check that the tag names that digest before deploying.
3. Promote to production the digest `:staging` names, never a rebuild, then freeze `:X.Y.Z` on it.
4. Copy every tag with `--prefer-index=false`: the promotion, `:<environment>-previous`, the rollback and the freeze.

A rollback re-points `:<environment>` at `:<environment>-previous`; it is not checked against a record.

## 12. Versioning

Every project carries one **SemVer** version, `<Version>` in `Directory.Build.props`. Each frontend's `package.json`
`"version"` equals it, and `bash scripts/check-versions.sh` fails when any project disagrees or the version is not a
plain `X.Y.Z`. Images are tagged only by version (`:X.Y.Z`, and the moving `:staging`, `:production` and their
`-previous`), never by a commit hash; the commit survives as the OCI `revision` label. A released version is frozen:
bump the version before building the next release. The rules for bumping are in [`CONVENTIONS.md`](CONVENTIONS.md)
§14.

## 13. Promotion flow

Build every image once as `:X.Y.Z` (§5), deploy that digest to staging (§9), smoke-check it, then promote the same
digest to production: production never rebuilds. Tag the released commit `vX.Y.Z` once production is up. Rolling
back is deploying an earlier `:X.Y.Z` (§6).
