# Conventions

The stack and the rules the code follows. Section numbers (`§3`, `§5`, `§8.1`, `§11`) are cited from the code, so
they are kept stable.

The primary interface is an HTTP/JSON API built with ASP.NET Core minimal APIs and hosted by
`MarqSpec.WheelStrategyDashboard.Api`; the React dashboard (`src/dashboard`) is its one caller. §3 and §5 govern the
services behind it: the Wheel domain in Core and the market-data providers.

## 1. Runtime and language

**.NET**

- .NET 10 (LTS), C# `latest`, nullable reference types on, warnings as errors, `AnalysisLevel`
  `latest-recommended`, implicit usings, and file-scoped namespaces enforced as a build error (the root
  `.editorconfig` sets the severity and `EnforceCodeStyleInBuild` applies it in every build).
- These are declared once, in [`Directory.Build.props`](Directory.Build.props), never per project. The SDK is
  pinned by [`global.json`](global.json) at the repository root.

**TypeScript and React**

- Node.js 24 (LTS) builds every frontend, locally and in the image (`node:24-alpine`).
- TypeScript `strict` plus `noUncheckedIndexedAccess`, `noImplicitOverride` and `noFallthroughCasesInSwitch`;
  `tsc -b` is part of `build`, so a type error fails the build.
- React 19, function components and hooks only, built by Vite.
- oxlint (`.oxlintrc.json`) with the `react`, `typescript` and `jsx-a11y` plugins, the rules of hooks as errors,
  and `--max-warnings 0`. A disabled rule says why on the same line.

## 2. Dependencies

Every dependency has a stated purpose and a known licence, and every version is pinned once for the whole
repository, by a central manifest or a committed lock.

- **.NET:** Central Package Management. Versions live in [`Directory.Packages.props`](Directory.Packages.props);
  a project file names a package without a version. Framework packages (`Microsoft.Extensions.*`, EF Core) stay on
  the .NET 10 line. **FluentAssertions stays below 8.0** (v8 is commercially licensed; v7 is Apache-2.0).
- **NuGet audit gates every build:** `Directory.Build.props` sets `NuGetAudit`, `NuGetAuditMode=all` (vulnerable
  packages often arrive transitively) and `NuGetAuditLevel=low`, and warnings as errors turns `NU1901`–`NU1904`
  into errors, so a package under advisory fails `dotnet restore`. The fix is a security pin in
  `Directory.Packages.props` naming the advisory, **never** a suppression: no `NU190x` in `NoWarn`,
  `WarningsNotAsErrors` or `.editorconfig`, no `<NuGetAuditSuppress>`, and the four properties declared only in the
  root `Directory.Build.props` (a nested one replaces it).
- **Frontends:** each is its own package in the root pnpm workspace ([`package.json`](package.json),
  `pnpm-workspace.yaml`), and the committed `pnpm-lock.yaml` pins every package, direct and transitive. Install
  with `pnpm install --frozen-lockfile`; add or bump with `pnpm add <pkg>@<range> --filter dashboard`, never by
  editing the lock. Runtime packages are `dependencies`, everything else `devDependencies`.
  `pnpm audit --prod --audit-level low` is the audit; an advisory is fixed by a bump or an `overrides` entry naming
  the advisory it resolves, never an ignore list.
- **Licence checks:** `dotnet-project-licenses` for .NET, `pnpm licenses list --prod` for the frontend.

Main .NET packages: ASP.NET Core minimal APIs and `Microsoft.AspNetCore.OpenApi`; `Microsoft.Extensions.Hosting`
with the Options and logging abstractions; EF Core with the Npgsql provider; Refit with
`Microsoft.Extensions.Http.Resilience` (Polly) for outbound calls (§5); OpenTelemetry for metrics. Tests use xUnit,
FluentAssertions, FakeItEasy, `coverlet.collector` and `Microsoft.AspNetCore.Mvc.Testing`.

On the frontend today: react, react-dom, react-router (data mode; never `react-router-dom`), zod (response
validation), vite with `@vitejs/plugin-react`, typescript and oxlint, and for tests vitest, jsdom, Testing Library
and msw. The manifest also names TanStack Query where a screen needs caching beyond route loaders, and Playwright for
browser tests; these are not installed yet.

## 3. Coding standards

- **The interface is thin.** An endpoint validates and maps its arguments, calls one service and maps the result
  (§4). Business rules and persistence live in library projects, which never reference the web framework.
- **Parse, don't validate:** raw arguments become domain primitives (typed values) at the boundary.
- **Errors:** catch the narrowest exception you can act on, never swallow one, and let it propagate when the caller
  cannot recover. At the boundary a failure becomes a categorized result (§4.3); a caller never sees a raw
  exception, a stack trace, a secret or sensitive data.
- **No secrets in source or config files** (§6), and no sensitive data in logs, errors or telemetry (§7).
- **Concurrency-safe:** endpoints and shared services are stateless where possible, with no shared mutable state
  without synchronization.
- **Additive extension:** a new capability is a new service method plus a new endpoint, not a rewrite.
- **Fluent interfaces are preferred** where a library offers them, and our own builders return the object they
  configure. This is a preference for how code is written, never for which package to pick.
- **Wrap a third-party package behind our own extension class** where it is used in more than one place. The wrapper
  has its own unit tests against the real package, pinning the behaviour the code relies on (a default, a format,
  an exception type), so an upgrade that changes it fails the unit tier (§8.1).

**C#**

- Immutability by default (`record`, `readonly record struct`, `required`, `init`); classes `sealed` unless designed
  for inheritance.
- Constructor injection only; no service locators or ambient state. Each library registers itself through an
  `Add<Project>()` extension used by the host and the tests alike.
- `System.Text.Json` with source-generated contexts; `async` all the way, with a `CancellationToken` on every I/O
  method and endpoint; no `.Result` or `.Wait()`. Exhaustive `switch` expressions on enums.
- One `static class <Concept>Extensions` per concept, pure and unit-tested; this is also how a package is wrapped.
- EF Core: LINQ method syntax, never query syntax; the model is configured with the Fluent API in
  `OnModelCreating`, not data annotations. A `DbContext` is never shared across calls.

**TypeScript and React**

- No `any`: `unknown` and narrowing at a boundary; no `!` assertion or `as` cast a type guard could replace. Every
  response is parsed with zod before the app uses it.
- Immutability by default; state is replaced, never mutated. Discriminated unions for state, with an exhaustive
  `switch`. `useEffect` only synchronizes with something outside React, with its cleanup and an `AbortController`.
- Routing is React Router in data mode: one `createBrowserRouter` in `router.tsx`, every route inside `RootLayout`
  and under `RootErrorBoundary` (§7). Route data comes from loaders; mutations go through route actions.
- Package wrappers are modules of plain functions in `src/lib/<package>.ts`.
- Semantic elements before ARIA; every control has an accessible name. No `dangerouslySetInnerHTML` unless
  sanitized by a named library on the line above; user text is rendered as text.
- One component per file, `PascalCase.tsx`, its test beside it as `PascalCase.test.tsx`; hooks are `useThing.ts`.

## 4. The HTTP interface

### 4.1 Transport and host

- HTTP/JSON on Kestrel in the API image (port 8080 in the container; compose publishes it on `127.0.0.1:5080`).
  Standard output carries diagnostics only (§7).
- Startup fails fast: `AlpacaOptions`, `SyntheticMarketOptions` and `ApiKeyOptions` are validated on start, so a
  key without its secret, a non-https Alpaca URL, an unknown feed or no usable API key stops the API before it
  serves, with the reason on its output and a non-zero exit. `DatabaseOptions` is not validated on start yet. There
  is no health endpoint yet.
- Two artifacts ship, the API image (from the root [`Dockerfile`](Dockerfile), non-root) and the dashboard image
  (nginx). Both carry the one repository version (§14) and are released together.

### 4.2 Interface design

- Routes are grouped per use case with `MapGroup` (`/api/scanner`, `/api/positions` and `/api/rules`,
  `/api/history`, `/api/backtest`), each requiring the permission its use case needs
  ([`REQUIREMENTS.md`](REQUIREMENTS.md) §2). Every group is built; `/api/rules` reads under `positions:read` and writes under `rules:write`. Path
  segments are lower-case kebab-case nouns; JSON properties are camelCase.
- Every endpoint declares `WithName`, `WithSummary`, `WithDescription`, and `Produces<T>`/`ProducesProblem` for
  every status it returns.
- **The HTTP method states the side effect truthfully.** `GET` never writes; `POST`, `PUT` and `DELETE` change only
  the user's own records (legs, cycles, rule sets, runs). **No endpoint places, changes or cancels an order** (D-8,
  FR-18).
- Arguments are untrusted (§11). Anything that must be trusted comes from the host or DI, never from an argument.
- Results are typed records; every list is bounded by a `limit` with a documented default and hard maximum, and a
  cursor for the next page.

### 4.3 Errors

- A categorized failure is an RFC 9457 problem response: `Validation` → 400, `NotFound` → 404, `NotAllowed` → 403,
  `Unavailable` → 503 (an illegal Wheel transition is a `Validation` failure, FR-8.2). Domain exceptions map to it in
  one place. The message states the category and what to do, and carries no secret, sensitive data or stack trace.
- A missing or unknown API key is 401 and a key without the permission 403; neither says which keys exist (NFR-1).
- Any other exception escaping an endpoint is a bug: it is logged with its type, and the fix is to categorize it.

### 4.4 Cancellation and time

Every endpoint accepts a `CancellationToken` and passes it to every awaited call. Outbound calls carry timeouts
(§5); an operation that cannot finish in its budget returns `Unavailable` rather than holding the call open.

### 4.5 Registration

The surface is registered explicitly in `Program.cs`, never by assembly scanning.

### 4.6 Sample and template code

Template code the solution started from is not part of the product. It is removed once the first real capability
replaces it; until then it carries the same metadata, permission and tests as anything else. The template route
is gone: the Scanner's reads replaced it.

## 5. Outbound calls and resilience

- **HTTPS only**; a non-https base address is rejected. Server certificate validation stays on (§11).
- Every outbound call goes through one named resilience policy per external system: a timeout per attempt; retry
  only on transient faults (5xx, 408, timeouts, network) with exponential backoff and jitter, never on
  authentication failures; 429 retried with backoff, honouring `Retry-After`; and a circuit breaker.
- On exhaustion, degrade deterministically: return what is known, marked partial, or an `Unavailable` error. Never
  fabricate, never fail silently.
- **.NET:** one Refit interface per external system, registered through `HttpClientFactory` with the
  `Microsoft.Extensions.Http.Resilience` pipeline. Cross-cutting concerns live in `DelegatingHandler`s: the auth
  handler attaches the credential and refuses to send when there is none (`Providers/Alpaca/AlpacaAuthHandler.cs`).
- **Frontend:** it calls only its own backend. One API module wraps `fetch` (base URL, `AbortSignal.timeout(…)`,
  the zod parse, the §4.3 categories); components never call `fetch`. A mutation is never retried automatically.

## 6. Configuration

- **Environment variables are the primary channel** for settings and secrets. Locally, a git-ignored `.env` beside
  [`compose.yaml`](compose.yaml), copied from [`.env.example`](.env.example), supplies `POSTGRES_PASSWORD`,
  the API key `WHEEL_API_KEY` and, optionally, `ALPACA_KEY_ID` and `ALPACA_SECRET_KEY`; `dotnet run` reads the same
  names from the shell. Every setting is listed in [`DEPLOYMENT.md`](DEPLOYMENT.md) §3.
- Credentials and endpoints never live in source or shipped configuration. A secret is never logged, echoed in an
  error or returned in a result (§11).
- **.NET, the Options pattern:** strongly typed options bound from configuration and validated on start
  (`AddOptions<T>().Bind(...).ValidateOnStart()`), so misconfiguration fails at startup, not on the first call.
  `appsettings.json` and `appsettings.{Environment}.json` hold defaults only. Options are read with `IOptions<T>`,
  or `IOptionsMonitor<T>` for a setting that is genuinely reloadable.
- **Frontend:** everything a frontend is built with is public. Vite inlines `VITE_*` into the bundle, so those hold
  only public values (the API base URL), **never a secret, a key or a token**. They are parsed once in `config.ts`.

## 7. Logging and observability

- One logging abstraction: libraries log through `ILogger<T>`; the host chooses the providers (today ASP.NET Core's
  defaults: console to standard output, debug, EventSource).
- **Structured logging only**, message templates with named properties, never string interpolation. Log
  `ex.GetType()`, never `ex.Message`, because a message can echo the data it failed on.
- **Never log a credential, an API key, a bearer token or an `Authorization` header**, at any level. Argument values
  and result content are user data and are not logged.
- Metric labels and span tags are bounded, enum-like values (an operation name, an outcome category), never a user,
  a record id or free text ([`OBSERVABILITY.md`](OBSERVABILITY.md)).
- If a use case requires recording which record was accessed, that goes to a dedicated audit logger
  (`ILogger<AccessAudit>`), the one place an identifier is expected.
- **Frontend:** no `console.*` in shipped code. Each route's error boundary shows a categorized message (§4.3),
  never a stack trace (`src/dashboard/src/routes/RootErrorBoundary.tsx`).

## 8. Testing

Two tiers: unit (§8.1) and integration (§8.2). In every tier: Arrange-Act-Assert, one behaviour per test,
**synthetic data only**, and each test guards a named failure mode (a boundary, an invariant or a regression).

**.NET.** xUnit; FluentAssertions for every assertion (never xUnit's `Assert.*`); FakeItEasy for test doubles in the
unit tier only. The test class is `{ClassUnderTest}Tests` and each test
`{FunctionBeingTested}_Should{ExpectedResult}_When{Condition}`, for example
`GetOrder_ShouldReturnNotFound_WhenOrderDoesNotExist`; `.editorconfig` turns CA1707 off under `src/tests/` only.

**Frontend.** vitest with Testing Library and `user-event`, MSW at the network boundary; `describe("<Component>")`
with `it("should <result> when <condition>")`; queries by role, label or text, never a CSS class.

### 8.0 Test-first

Unit tests are written before the implementation (red, green, refactor), and a bug fix starts with a failing test
that reproduces it. The critical paths carry high-rigour suites, with every branch and failure mode tested:
API-key authentication and the permission check on every route (NFR-1); the absence of any order path (D-8, FR-18);
the Wheel money math, meaning collateral and the budget fit, premium net of fees, cost basis, breakeven and
annualized return (FR-2, FR-11); the cutoff evaluation that says a rule has fired (FR-9); the backtest fill model
and its determinism (FR-14.4, FR-14.5, NFR-5); and the freshness label on every market value, since `DELAYED` shown as `LIVE`
misleads the user (FR-17).

### 8.1 Unit tests

`src/tests/MarqSpec.WheelStrategyDashboard.UnitTests`: every external dependency faked, **no network, database or
file I/O**, deterministic and fast. Endpoints are tested as methods and through the real application hosted in
process with `WebApplicationFactory<Program>`; a test that starts it in Development replaces EF Core's `IMigrator`
with a no-op, because the API migrates at Development start-up. Booting the real host is allowed **only** when the
property it guards exists only in the composition: where logs go, the registration list, or startup validation.
Every public method and endpoint is covered, including invalid arguments, not-found, timeouts, empty results,
cancellation and degraded paths. Line coverage is collected here and is informational only. The `test` stage of
the `Dockerfile` runs this tier: `docker build --target test .`.

### 8.2 Integration tests

`src/tests/MarqSpec.WheelStrategyDashboard.IntegrationTests`: the real application against real dependencies, with
nothing under test faked. The tests start the API themselves from `APP_SERVER_COMMAND`, which defaults to
`dotnet run --project src/MarqSpec.WheelStrategyDashboard.Api --no-launch-profile` (`AppServer.cs`); set it to
`bash scripts/run-app-image.sh <image>` to test the exact image that would ship (host network, with
`ASPNETCORE_URLS` and the run's bound configuration prefixes — `Alpaca__*`, `ApiKeys__*`, `Backtest__*`,
`Cors__*`, `Database__*`, `History__*`, `Logging__*`, `ScanRetention__*`, `Scanner__*`,
`SyntheticMarket__*` — forwarded by name). Postgres is reached through
`Database__ConnectionString` (`docker compose up postgres` locally). Tests are idempotent.

Every test class carries a `Deployment` trait: `None` when nothing leaves the machine but a child process or a
loopback peer, or the name of the one real service it reaches. An untagged class fails a test.

- `dotnet test src/tests/MarqSpec.WheelStrategyDashboard.IntegrationTests --filter "Deployment=None"`
- `dotnet test src/tests/MarqSpec.WheelStrategyDashboard.IntegrationTests --filter "Deployment=Alpaca"`: the
  provider suite, `MarketDataProviderContract`, runs unchanged against each `IMarketDataProvider` through the
  production `AddMarketData`. The Alpaca run reads `Alpaca__*` from the environment and, with no key, reports every
  test as Skipped with its reason. Run it with a paper-account key.

## 9. Repository layout

Base namespace and assembly prefix: `MarqSpec.WheelStrategyDashboard`. The solution is
`src/MarqSpec.WheelStrategyDashboard.slnx`, with the production projects beside it and the test projects under
`src/tests/`. Build-wide settings (`Directory.Build.props`, `Directory.Packages.props`, `.editorconfig`,
`global.json`) live at the root. Each frontend is `src/<name>/`, lowercase (its package name), with `src/api/` (the
one module that calls the backend), `src/components/`, `router.tsx`, `routes/` and `config.ts`.

**Dependencies point inward:** hosts reference libraries; a library never references a host or the web framework.
The projects and how they depend on one another are in [`ARCHITECTURE.md`](ARCHITECTURE.md).

## 10. Quality checks

These are the checks a build server should gate on:

- **.NET:** `dotnet format --verify-no-changes`; `dotnet build` (analyzers, warnings as errors, NuGet audit);
  `dotnet test` on the unit tier and on the integration tier's `Deployment=None` classes (§8.2).
- **Frontend:** `pnpm install --frozen-lockfile`, `pnpm lint` (oxlint, `--max-warnings 0`), `pnpm build` (`tsc -b`
  and `vite build`), `pnpm test` where a frontend has a `test` script, and `pnpm audit --prod --audit-level low`.
- **Licences:** the checks in §2.
- **Security:** secret detection over the whole tree and SAST over `src/`, blocking on any finding.
- **One version:** [`scripts/check-versions.sh`](scripts/check-versions.sh) (§14).

## 11. Security

- **Least reach.** No endpoint exposes a general file, shell, SQL or HTTP capability, and every call is authorized
  against the caller's permissions on the server. The API runs as the image's non-root user with only what compose
  gives it: its Postgres login (`wheel`, owning one database) and, when configured, the Alpaca key and secret.
- **An Alpaca key is not scoped to market data**: the same key can place orders through Alpaca's trading API, so the
  only thing keeping the product read-only is D-8 in code. The adapter calls only the `GET` endpoints listed in
  [`INTERFACES.md`](INTERFACES.md) A.2; no order, position or account client exists, and `ProviderSurfaceTests`
  fails if a client declares any other verb or path. **Use a paper-account key**: market data is the same for paper
  and live keys, and a leaked paper key cannot move money. `Alpaca__TradingBaseUrl` defaults to the paper host.
- **Arguments are untrusted:** validate, parse into domain primitives, never build a query, path or command by
  concatenation.
- **Stored content is data, never instructions**; the application never acts on the content it stores or returns.
- **Making an endpoint less safe** (a read-only one that starts writing) is a breaking change (§14).
- **Secrets never appear** in logs, errors, results, telemetry or exception messages; redact at the boundary.
- **Outbound traffic is HTTPS** with certificate validation on (§5).
- **Synthetic or demo data only** in development and test; never real personal or account data anywhere.

## 12. Transport, authentication and environments

- **Nothing is public:** `compose.yaml` publishes every port on `127.0.0.1` only (NFR-6). Traffic stays on loopback
  as plain HTTP; TLS is required the moment anything is served beyond localhost. The dashboard reaches the API
  cross-origin, with a CORS policy naming the dashboard's origins only (`Cors__AllowedOrigins__<n>`, validated at
  start-up).
- **API keys**, each holding a set of permissions ([`REQUIREMENTS.md`](REQUIREMENTS.md) §2, NFR-1). Every request
  presents its key in the `X-Api-Key` header; the header sent twice is refused. Keys come from the environment
  (`ApiKeys__Keys__<n>__*`, [`DEPLOYMENT.md`](DEPLOYMENT.md) §3), are held in memory only as SHA-256 hashes and
  compared in constant time. With no key configured the API serves without one, in every environment (D-18). **When a key is configured, deny by default:** a fallback policy requires that key on every endpoint, each route
  declares its permission with `RequirePermission(ApiPermission.…)` (`Api/Auth/ApiKeyAuthExtensions.cs`), no
  endpoint is anonymous (`/metrics` needs `metrics:read`, D-24), and a unit test fails on any endpoint that names no
  permission and is not on its reviewed list. There is no
  sign-in, OAuth, SSO or MFA, and no identity provider.
- **Environments:** locally, compose runs the same images that ship. With no Alpaca key the API runs the synthetic
  provider (UC-5, FR-16). With no API key configured it serves without one, in every environment, and logs a warning naming the environment (D-18). Staging and
  production are not running yet; when they are, they run the same image by version, and only staging is seeded,
  with synthetic data.

## 13. Interface documentation

- The OpenAPI document is generated from the running application, never written by hand.
- Description text is for the caller: what the endpoint does, its limits and its side effects. Anything true only
  of the code goes in a `//` comment. [`INTERFACES.md`](INTERFACES.md) describes the interfaces the code implements.

## 14. Versioning (SemVer)

- **One version for the repository**, `<Version>` in [`Directory.Build.props`](Directory.Build.props), starting
  at `0.1.0`. Every .NET project inherits it and none sets its own; each frontend's `package.json` `"version"`
  equals it. [`scripts/check-versions.sh`](scripts/check-versions.sh) enforces that, and that the committed
  version is a plain `X.Y.Z` with no pre-release suffix.
- **Commits follow Conventional Commits**, and the type is the bump signal: `fix:` → patch, `feat:` → minor, `!` or
  `BREAKING CHANGE:` → major.
- **The interface decides the bump.** Removing or renaming an endpoint or parameter, adding a required parameter,
  narrowing an accepted value, changing a result's shape, or making an endpoint less safe is breaking, and a major
  bump. Adding an endpoint, an optional parameter or a result field is minor. While the version is `0.x`, a breaking
  change may ride a minor bump.
- **Images are tagged by version**, `:X.Y.Z`, with the same value in their `org.opencontainers.image.version`
  label; a commit hash is only the `org.opencontainers.image.revision` label. A released version (git tag `vX.Y.Z`)
  is never rebuilt: bump first. Rolling back is deploying an earlier `:X.Y.Z` with
  [`scripts/deploy.sh`](scripts/deploy.sh) ([`DEPLOYMENT.md`](DEPLOYMENT.md) §9).
