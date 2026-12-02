# Architecture

The system, its projects and how they depend on one another, the major components, the decisions behind them
(`D-n`), the known security findings (`T-n`) and the performance baselines. Requirements (`UC-n`, `FR-n`, `NFR-n`)
are in [`REQUIREMENTS.md`](REQUIREMENTS.md).

## What it is

A read-only Wheel strategy dashboard: scan optionable stocks within a cash budget, track Wheel cycles and their exit
levels, measure accuracy and backtest the rules ([`REQUIREMENTS.md`](REQUIREMENTS.md) §1).

It is a single-user web application the investor runs on their own machine. A **browser** loads the React
**dashboard** (`src/dashboard`, served by nginx) and calls the **HTTP API** (`MarqSpec.WheelStrategyDashboard.Api`,
ASP.NET Core). The API reads market data through one provider interface, the **Alpaca** market-data API over HTTPS
or an in-process **synthetic** market, and keeps its records in **Postgres** (D-9). **Nothing is public**: every
service is published on 127.0.0.1 by [`compose.yaml`](compose.yaml) ([`CONVENTIONS.md`](CONVENTIONS.md) §12), and
the only outbound call is to the market-data vendor. **No part of the system places an order** (D-8).

### Today

Every tab and route below is built, behind API-key auth (D-15). The API serves Prometheus metrics at `GET /metrics`, the one
route that answers without a key. The Scanner routes start a scan with a `ScanFilter` document (D-7) behind
`scanner:run` and read the stored runs behind `scanner:read`; the scan job repeats the newest run's filter every 15
minutes in market hours (D-5), one scan at a time, and every run and candidate is stored with its 90 closes and
liquidity series (D-6). A separate job deletes a run older than `ScanRetention__CandidateDays` at start-up and every
`ScanRetention__PurgeIntervalHours` hours (24 by default), in batches, and leaves a candidate a Wheel cycle links and
any put path that candidate shows. A failed pass retries after a minute, doubling up to 15 minutes. The Positions
routes record Wheel cycles and their legs by hand under `/api/positions` and list the saved rule sets at
`GET /api/rules`. The dashboard serves the Scanner tab, which builds the `ScanFilter` document, starts a scan and
shows the newest run's tickers with each score's inputs on hover and the sparklines, and the Positions tab, which
records, corrects, voids and restores legs and cycles (nothing is deleted). The dashboard calls those routes
straight from the page, with the key typed into it held in that tab's memory only, and the API answers CORS for
the dashboard's origin (D-16). Postgres runs beside them. Core holds the Wheel math, the cycle summary and the
shared `RuleSet`. The API registers the data model and the market-data provider: Alpaca when an Alpaca key is
configured, otherwise the synthetic market, so without one nothing leaves the machine. The Positions routes and the
Scanner use them. The History route serves the accuracy measures at `GET /api/history/` behind `history:read`: each
scanned put is followed once, as its first scan of all showed it (a date range keeps the puts first scanned in it),
over its daily path, which an hourly job reads through the provider 16 days after the put expires and stores, so the
route itself reads no market data; each measure carries its sample size and a thin flag under 20, and each cutoff's
hit rate is over the puts that cutoff could be measured on (FR-12, FR-20). The dashboard's History tab shows the
four measures for the ticker and dates chosen, each with its sample size and a `THIN` mark under 20, and the inputs
behind each projected and realized return on hover. The Backtest routes start, follow, cancel and list runs at
`/api/backtest/runs` behind `backtest:run` and `backtest:read`: one run at a time, in the background, stored with
its rule set as it stood, its fill model (D-12), its data settings and every assumption. It loads each ticker's
daily underlying and option bars through the provider once, solves every option bar's IV and delta, caches them in
Postgres, and replays the Wheel under the `RuleSet` deterministically, returning the cycles, the equity curve and
the statistics with their sample sizes. The dashboard's Backtest tab sets a run up (tickers, dates, cash, rule set
and the fill model's percent of the spread and commission; the spread used when a bar has no quotes is the API's
`Backtest__SpreadPercent`), shows its progress while it runs and cancels it, and shows a completed run's statistics
with their sample sizes and `THIN` marks, its equity curve, every cycle with its trades and its return's inputs on
hover, and every assumption it applied; the run shown is in the page's address (`/backtest?run=`), and the past runs
list below it, each reopening.

```mermaid
flowchart LR
    browser["Browser<br/>(the investor)"]
    subgraph host["The investor's machine (compose, 127.0.0.1)"]
        dashboard["dashboard<br/>nginx :5173"]
        api["MarqSpec.WheelStrategyDashboard.Api<br/>:5080<br/>X-Api-Key on every route but /metrics"]
        pg[("Postgres 17<br/>:5432")]
    end
    browser -- "HTTP: the page" --> dashboard
    browser -- "HTTP + X-Api-Key (CORS, D-16)" --> api
    api -- "EF Core" --> pg
```

### The Wheel dashboard

**Built.** It serves UC-1–UC-5 ([`REQUIREMENTS.md`](REQUIREMENTS.md) §3). The browser calls the API with an API
key (NFR-1), straight from the page to the API's port; the API answers CORS for the dashboard's origin only
(D-16).

```mermaid
flowchart LR
    browser["Browser"]
    subgraph host["The investor's machine (compose, 127.0.0.1)"]
        dashboard["dashboard<br/>Scanner · Positions · History · Backtest tabs"]
        subgraph apiproc["MarqSpec.WheelStrategyDashboard.Api"]
            routes["routes<br/>(API-key auth, permissions)"]
            job["scan job<br/>every 15 min"]
        end
        core["Core<br/>Wheel math, RuleSet,<br/>cycles, measures, backtest engine"]
        providers["Providers<br/>IMarketDataProvider:<br/>Alpaca · synthetic"]
        pg[("Postgres 17")]
    end
    alpaca["Alpaca market-data API<br/>(read only)"]
    browser -- "HTTP: the page" --> dashboard
    browser -- "HTTP + API key (CORS, D-16)" --> routes
    routes --> core
    job --> core
    core --> providers
    providers -- "HTTPS" --> alpaca
    core -- "EF Core" --> pg
```

## Projects

| Project | Path | Type | Responsibility |
|---|---|---|---|
| **MarqSpec.WheelStrategyDashboard.Api** | `src/MarqSpec.WheelStrategyDashboard.Api/` | ASP.NET Core Web API | The HTTP surface: every route, API-key authentication and permissions (NFR-1), the scan job's schedule as a hosted service, configuration through the Options pattern, the composition root and `/metrics`. Holds no business rules. Today: API-key auth (`Auth/`, D-15), the EF Core context and scan-retention options, with migrations applied at start-up in Development (D-9), the market-data provider (`AddMarketData`), the Positions routes in `Positions/` with one error handler for RFC 9457 problems, the dashboard's CORS policy in `Cors/` (D-16), and the Scanner routes, the one-at-a-time scan coordinator and the scheduled scan job in `Scanner/`, and the History route and the hourly put-path job in `History/`, and the scan-retention job in `Scanner/`, on its own schedule |
| **MarqSpec.WheelStrategyDashboard.Providers** | `src/MarqSpec.WheelStrategyDashboard.Providers/` | Class library | `IMarketDataProvider` and its adapters, Alpaca (Refit, resilience) and the deterministic synthetic market, with every value labelled `LIVE`, `DELAYED` or `SIMULATED` (FR-16, FR-17). No order method (D-8). Registered by `services.AddMarketData(configuration)` |
| **MarqSpec.WheelStrategyDashboard.Core** | `src/MarqSpec.WheelStrategyDashboard.Core/` | Class library | The domain: the Wheel math and the `RuleSet`, the cycle model, scan selection, the accuracy measures, the backtest engine, and the EF Core entities, `DbContext` and migrations. Never calls a vendor directly. Today: `WheelMath`, `CycleSummary`, the `RuleSet`, the data model in `Data/`, the cycle model in `Positions/`: legs checked against the cycle, cutoffs against the latest prices, the accuracy measures in `History/`: each put followed to expiry under its rule set's cutoffs, counted with its sample size, and the scan in `Scanning/`: `ScanService` reads the market through `IMarketDataProvider`, `PutSelection` picks each ticker's best put, and `ScanFilterDocument` reads the `ScanFilter` document, refusing what its schema refuses, and the backtest data in `Backtest/`: `BacktestDataLoader` loads and caches each ticker's daily underlying and option bars and dividends, serving a range from one cached load that covers it at the same rate and at least its band and expiry window, extending that load when the range runs on just past its end and otherwise loading the range whole, and `BarGreeks` solves each option bar's IV and delta with Black-Scholes |
| **MarqSpec.WheelStrategyDashboard.UnitTests** | `src/tests/MarqSpec.WheelStrategyDashboard.UnitTests/` | xUnit test project | The unit tier ([`CONVENTIONS.md`](CONVENTIONS.md) §8.1): Core, Providers and Api with every dependency faked by FakeItEasy, the Api also hosted in-process by `WebApplicationFactory` |
| **MarqSpec.WheelStrategyDashboard.IntegrationTests** | `src/tests/MarqSpec.WheelStrategyDashboard.IntegrationTests/` | xUnit test project | The integration tier (§8.2): the built API against real Postgres, and the provider contract suite against the synthetic provider and, when `Alpaca__KeyId` and `Alpaca__SecretKey` are set, Alpaca (skipped with its reason otherwise). It starts the API itself from `APP_SERVER_COMMAND` (`AppServer`) |
| **dashboard** | `src/dashboard/` | React + TypeScript (Vite) | The browser UI: the Scanner, Positions, History and Backtest tabs, the `DELAYED`/`SIMULATED` badges and the sample-size flags (FR-7, FR-9, FR-12, FR-15, FR-17, FR-20). Today: the Scanner, Positions, History and Backtest tabs, calling the API directly with the key typed into the page |

## Dependencies between projects

**Dependencies point inward:** the host projects reference the libraries; a library never references a host or the
interface framework, so business logic stays independent of the transport ([`CONVENTIONS.md`](CONVENTIONS.md) §9).
Solid arrows are project references that exist; dashed arrows are intended references that do not exist yet.

```mermaid
flowchart TD
    api["MarqSpec.WheelStrategyDashboard.Api"]
    providers["MarqSpec.WheelStrategyDashboard.Providers"]
    core["MarqSpec.WheelStrategyDashboard.Core"]
    unit["MarqSpec.WheelStrategyDashboard.UnitTests"]
    integ["MarqSpec.WheelStrategyDashboard.IntegrationTests"]
    dashboard["dashboard"]
    api --> core
    api --> providers
    core --> providers
    unit --> api
    unit --> core
    unit --> providers
    integ --> api
    integ --> providers
    integ --> core
    dashboard -. "HTTP, not a reference" .-> api
```

Core consumes the provider interface that Providers defines, and Providers references nothing of ours. The
dashboard reaches the API over HTTP only, never through shared code.

## Delivery

Every project carries the repository's one **SemVer** version (`<Version>` in `Directory.Build.props`, checked by
`scripts/check-versions.sh`), and **images are tracked only by SemVer tags**: `:X.Y.Z`, the moving `:staging` /
`:production` and their `:<environment>-previous`, never a commit hash. The commit survives only as the OCI
`revision` label. A release builds every image once as `:X.Y.Z`, deploys that digest to staging, smoke-checks it,
then promotes the same digest to production, which never rebuilds, and tags the commit `vX.Y.Z`. Rolling back is
deploying an earlier `:X.Y.Z`. The steps are [`DEPLOYMENT.md`](DEPLOYMENT.md) §5–§13.

| Image | Built from | Runtime base | Port |
|---|---|---|---|
| API | [`Dockerfile`](Dockerfile) (MarqSpec.WheelStrategyDashboard.Api) | `mcr.microsoft.com/dotnet/aspnet:10.0` | 8080 |
| dashboard | [`src/dashboard/Dockerfile`](src/dashboard/Dockerfile) | `nginxinc/nginx-unprivileged:1.29-alpine` | 8080 |

**Postgres 17** (D-9) runs beside the API: the `postgres` service in [`compose.yaml`](compose.yaml). The API reads
its connection string from `Database__ConnectionString` through the Options pattern (`DatabaseOptions`,
[`DEPLOYMENT.md`](DEPLOYMENT.md) §3); nothing is committed.

**No staging or production environment runs yet.** The product runs on the investor's machine under
`compose.yaml` (NFR-6), and `scripts/deploy.sh` has no hosting adapter selected. Where staging and production run,
and what runs beside the image there (Postgres, the vendor key), is decided with the first deployed environment.

## Major components

**Built**: every component below exists and is tested. What is still missing is named in its row (rule-set writes).

| Component | Project | Owns | Exposed by | Depends on |
|---|---|---|---|---|
| **API-key auth** (`Api/Auth/`), **built** | Api | The `X-Api-Key` scheme (`ApiKeyAuthenticationHandler`); the keys from `ApiKeys__Keys__<n>__*`, validated at startup (`ApiKeyOptions`, `ApiKeyOptionsValidator`), held as SHA-256 hashes and compared in constant time (`ApiKeyStore`); the eight permissions and two groups of [`REQUIREMENTS.md`](REQUIREMENTS.md) §2 (`ApiPermission`, `PermissionNames`); one policy per permission and a fallback policy requiring a key everywhere (`ApiKeyAuthExtensions`). D-15, NFR-1, NFR-2 | Every route, through `RequirePermission(ApiPermission.…)`; `/metrics` alone is anonymous | Configuration (the environment) |
| **Provider interface** (`IMarketDataProvider`), **built** | Providers | Optionable assets, latest stock quote, daily bars, option chains (bid, ask, last, volume, open interest, IV and delta where the vendor gives them), historical option bars and corporate actions, each value with its freshness and as-of time and a missing one null (FR-16, FR-17). Adapters: Alpaca (key and secret from the environment, typed rate-limit and auth errors, NFR-3) and synthetic (deterministic from a seed, the default without a key, UC-5). No order method (D-8) | Nothing directly: Core and the scan job call it | The Alpaca market-data API (HTTPS) |
| **Rule model** (`RuleSet`) and the Wheel math, **built** | Core | The entry rules and four cutoffs, one model for Positions, History and Backtest (FR-11, D-11); collateral, annualized return, cost basis and breakeven as pure functions ([`REQUIREMENTS.md`](REQUIREMENTS.md) *Glossary*): `WheelMath` and `CycleSummary` in `Core.Wheel`, `RuleSet` with `EntryRules` and `Cutoffs` in `Core.Rules`, stored as `SavedRuleSet` | `GET /api/rules` (`positions:read`) lists the saved rule sets; rule-set writes (`rules:write`) are not built yet | Nothing: pure |
| **Data model**, **built** | Core | The EF Core entities `ScanRun`, `ScanCandidate`, `SavedRuleSet` (a name over the domain `RuleSet`), `WheelCycle`, `Leg`, `LegRevision` (a leg's terms before each edit, void or restore, its own or another leg's), `CycleRevision` (each void and restore of a cycle), `BacktestRun`, `BacktestCycle`, `PutPath` (a scanned put's daily path after it expired), and the backtest data's cache, `BacktestUnderlyingBar`, `BacktestOptionBar` (with its solved IV and delta), `BacktestDividend` and `BacktestDataLoad` (each ticker's loaded range and the settings it was solved with), and their migrations (FR-5, NFR-4) | — | Postgres 17 (D-9) |
| **Scan job**, **built** | Api (the schedule) and Core (the selection) | Every 15 minutes in market hours: the universe, the budget fit, the best put per ticker under the `RuleSet` and the sparkline series; every run and candidate stored, a partial run marked partial (FR-1–FR-7). **Built:** `ScanService`, `PutSelection` and the `ScanFilter` document with its schema in `Core.Scanning`; the Scanner routes, the one-at-a-time `ScanCoordinator` and the hosted `ScanJob` in `Api/Scanner`. A run a rate limit cuts short is stored `partial`, and the next run with the same filter begins where it stopped and wraps round to the top; the latest scan's list merges the runs it resumed from, each ticker from the newest run that read it | Scanner routes (`scanner:read`, `scanner:run`), queried with a `ScanFilter` (D-7) | Provider interface, rule model, data model |
| **Cycle model**, **built** | Core | Legs grouped into Wheel cycles, the legal transitions between legs, each cycle's cost basis, breakeven and hit cutoffs, and its link to a scan candidate (FR-8–FR-10). A mistaken leg or cycle is voided, never deleted. The numbers come from `CycleSummary` and `Cutoffs` | Positions routes (`positions:read`, `positions:write`) | Rule model, data model, provider interface (the current price) |
| **Accuracy measures**, **built** | Core | Projected against realized return, assignment calibration, picks tracked forward and cutoff hit rate, each with its sample size (FR-12, FR-20) | History route (`history:read`): `GET /api/history/`, shown by the History tab | Cycle model, stored scans, each put's stored path (read through the provider interface by the put-path job) |
| **Backtest engine**, **built** | Core | Historical bars with computed IV and delta, cached (FR-13, D-10); the deterministic simulation of the whole Wheel with its fill model (FR-14, D-12), within the run's cash, never spending what its open puts secure; stored runs and results. **Built:** the data (FR-13), `BacktestDataLoader` and `BarGreeks`, and the engine with its stored runs (FR-14, D-12), `BacktestEngine`, `FillModel` and `BacktestService`, in `Core.Backtest`; served by the Backtest routes and shown by the Backtest tab | Backtest routes (`backtest:read`, `backtest:run`) | Rule model and cycle model (D-11), provider interface, data model |

```mermaid
flowchart TD
    routes["Api routes<br/>(API key, permissions)"]
    job["Scan job"]
    rules["Rule model + Wheel math"]
    cycles["Cycle model"]
    measures["Accuracy measures"]
    engine["Backtest engine"]
    provider["Provider interface<br/>Alpaca · synthetic"]
    data[("Data model<br/>Postgres")]
    routes --> job
    routes --> cycles
    routes --> measures
    routes --> engine
    job --> rules
    job --> provider
    cycles --> rules
    measures --> cycles
    engine --> rules
    engine --> cycles
    engine --> provider
    job --> data
    cycles --> data
    measures --> data
    engine --> data
```

### What history Alpaca serves for options

Checked on 2026-11-29 against Alpaca's published Market Data API reference and its *Historical Option Data* guide
(docs.alpaca.markets), with no key and no live call. It decides the data FR-13 is built on.

| Question | Finding |
|---|---|
| Historical option **quotes** (bid/ask over time)? | **No.** The options endpoints are `GET /v1beta1/options/bars` and `GET /v1beta1/options/trades` (history), and `GET /v1beta1/options/quotes/latest`, `/trades/latest`, `/snapshots` and `/snapshots/{underlying}` (the chain), which are latest-only. Stocks have a historical quotes endpoint (`/v2/stocks/quotes`); options do not |
| How far back? | **February 2024.** The guide: "Currently we only offer historical option data since February 2024" |
| What the free feed is | `indicative`: quotes are "not actual OPRA quotes, they're just indicative derivatives", and trades are delayed 15 minutes. `opra` needs a subscription. So free options data is labelled `DELAYED` (FR-17) |
| Greeks and IV | Only on the chain snapshot (latest), never on historical bars, so the backtest computes them (D-10, FR-13) |
| Open interest | Not on the market-data snapshot. It comes from the Trading API's read-only reference endpoint `GET /v2/options/contracts` (`open_interest`, `open_interest_date`), and the optionable universe from `GET /v2/assets?attributes=has_options` on the same host |

**Result:** with no historical quote, the backtest takes a daily option bar's close as mid and applies a configured
spread (default 5%), and labels the run with that assumption (FR-13); its data starts no earlier than February 2024.
**Not yet confirmed against the live API**: the Alpaca contract suite runs only where a key is present, and the first
run with one confirms the depth.

## Decision log

Every design decision has a `D-n`, defined here once and cited everywhere else, so `grep -rn "D-9\b" .` finds every
place it bears on. A reversal is a new row that names the one it supersedes.

| ID | Decision | Alternatives rejected, and why | Status |
|---|---|---|---|
| D-2 | **Provider.** Alpaca is the first market-data vendor, and the product reaches it only behind `IMarketDataProvider` in Providers: Core, the scan job and the backtest call the interface, never a vendor. Every value carries its source, freshness (`LIVE`, `DELAYED`, `SIMULATED`) and as-of time, a missing one is null, and a deterministic synthetic market implements the same interface and is the default with no Alpaca key (FR-16, FR-17, UC-5) | Calling Alpaca from Core directly: it locks out other brokers. Tradier, Polygon or Schwab/IBKR first: no existing connection, and more authentication work | Accepted |
| D-3 | **Manual first.** Positions are entered by hand: the user records each leg of a trade already made at the broker, and the API checks it against the cycle (FR-8). Broker import comes later, behind the provider interface | Broker sync only: it blocks any use of Positions until sync is built. Both at once: it doubles the first Positions milestone |
| D-4 | **Budget fit.** The user gives the cash available to secure one put (`cash` in the `ScanFilter` document, D-7). A ticker is listed only when at least one of its puts has 100 × strike ≤ cash, so a put whose collateral equals the cash exactly is listed; an optional minimum and maximum share price, both inclusive, narrow the list further. Each listed ticker shows its single best put: the highest projected annualized return (premium at the bid-ask mid ÷ collateral × 365 ÷ days to expiry, before fees) among the puts that meet every entry rule and fit the cash, and a tie goes to the larger open interest, then the nearer expiry, then the lower strike, then the symbol, so the same chain always gives the same pick (FR-2, FR-3) | Not recorded | Accepted |
| D-5 | **A 15-minute poll in market hours.** The scan job repeats the newest run's filter every `Scanner__IntervalMinutes` (15 by default, 5 to 60), counted from the 09:30 open on weekdays until the 16:00 close, New York time; before any scan has run, or with `Scanner__ScheduleEnabled=false`, it does nothing, and a scan on demand (`POST /api/scanner/runs`) works either way. One scan runs at a time, and a second start is 409. Exchange holidays are not known, so a holiday is scanned like any weekday. A rate limit is retried `Scanner__RateLimitRetries` (2) times with waits that start at `Scanner__RateLimitBackoffSeconds` (5), double, and stop growing at `Scanner__MaxBackoffSeconds` (60); then the run is stored `partial`, and the next run with the same filter reads from the ticker where it stopped, wrapping round to the top, so no part of the alphabet is starved. The scan reads tickers A to Z | Real-time streaming quotes (OPRA): out of scope; the dashboard polls ([`REQUIREMENTS.md`](REQUIREMENTS.md) §5) | Accepted |
| D-6 | **Persist every scan.** Every candidate the scanner shows is stored with the inputs it was shown with (price, strike, DTE, delta, premium, spread, open interest, projected annualized return), traded or not (FR-5). Candidates are kept for `ScanRetention__CandidateDays` days, **730 by default**; a candidate a Wheel cycle is linked to is never purged (FR-10), and neither is a put path that candidate shows. The purge runs once at start-up and again every `ScanRetention__PurgeIntervalHours` hours (**24** by default; the interval is an operational default), each delete limited to `ScanRetention__PurgeBatch` rows (**100**). A failed pass retries after a minute, doubling up to 15 minutes | Storing traded positions only: biased toward what was picked, and it makes assignment calibration and picks tracked forward impossible | Accepted |
| D-7 | **One filter document.** Everything a scan is asked with is one versioned `ScanFilter` JSON document (version 1): `cash` (required), `minSharePrice`, `maxSharePrice`, `ruleSetId` (the default rule set when omitted) and `entry` overrides of the rule set's entry rules, each optional. Its JSON Schema (draft 2020-12) is served at `GET /api/scanner/filter-schema`. The API refuses what the schema refuses, with a 400 naming each field: an unknown or repeated field, a missing required one, a value of the wrong type or out of range, and any other version; a body over 16 KiB is refused too. The dashboard builds the same document from its form, validates it against the same bounds, and keeps the last one used in the browser so a reload restores it; it holds no key. Every stored run keeps the document it was given as it was given. A future natural-language filter (UC-6, not built) would produce this document and nothing else | Not recorded | Accepted |
| D-8 | **No order path.** The product reads market data and the user's own records only: no route, permission, provider method or job places, changes or cancels an order, even though Alpaca's API supports orders. The user buys the underlying and sells premium themselves, at their broker ([`REQUIREMENTS.md`](REQUIREMENTS.md) §1, FR-18) | Order entry through Alpaca: an order path would turn a read-only dashboard into a trading system, with the order-handling, credential and error-recovery obligations that brings, for no use case that needs it | Accepted |
| D-9 | **Storage.** Postgres 17 with EF Core; migrations in source, applied at start-up in Development only. The connection string comes from the environment through the Options pattern (`DatabaseOptions`); Postgres runs in `compose.yaml` locally | SQLite: one file, and the 15-minute scan job and the API write at the same time. File stores: History and Backtest need queries | Accepted |
| D-10 | **Backtest data.** The backtest reads Alpaca's historical daily bars, from about February 2024, through `IMarketDataProvider`: the underlying's bars and cash dividends, and the bars of each contract listed over the range, expired ones included (`GetOptionContractsAsync`, each one whose strike came within a configured band of the underlying's close at some session in its days, from that session on, so a held contract keeps its bars when the price moves away). It solves each option bar's IV and delta itself, with European Black-Scholes from the bar's close, a configured risk-free rate and the dividends escrowed from the spot; a bar with no trades, or whose IV does not converge, is stored with none, never zero or the last value. With no historical option quotes, the close is mid and a configured spread (default 5%) applies, and the data states that assumption. The bars are cached in Postgres per ticker and date range with the settings they were solved with, each bar with its rate: a request inside one range loaded with the same or wider settings reads the cache, one that runs on past such a range loads only the sessions after it, and any other is loaded whole, so what a run reads is fixed by its request alone. Today's session is never cached, since its bar is not final, and a dividend is kept once it has gone ex; one announced for later still counts in the IVs. The European model reads an American option's early-exercise premium as volatility; prices are not adjusted for splits | A paid options-history vendor now: cost before the product is proven. The scanner's own snapshots only: empty for months | Accepted |
| D-11 | **One rule model.** One `RuleSet` (the entry rules and the four cutoffs, FR-11) is what Positions measures its cutoffs against, what History measures, and what the Backtest engine simulates. The Wheel math it rests on is pure functions in Core (`WheelMath`, `CycleSummary`, `Cutoffs.Evaluate`) | A separate backtest rule model: its results would not describe the rules the user actually trades. CSP-only rules: the covered-call leg is half the strategy, so the cutoffs measure a call as they measure a put | Accepted |
| D-12 | **Fill model.** A backtest sells at mid − 25% of the spread and buys back at mid + 25%, with no commission by default; both are run settings (`spreadFraction`, from 0 to 0.5, and `commissionPerContract`), stored with the run, and the spread is the configured percentage of mid, since the history has no quotes (D-10). A run sets its own commission per contract; the default is $0. No option is sold unless its premium is more than its commission, so a fee never takes cash below 0 | Fills at mid: they overstate returns where spreads are wide. The worst side, bid and ask: it understates them | Accepted |
| D-15 | **API keys with per-key permissions.** A caller presents a key in the `X-Api-Key` header (sent twice is refused). Keys come from the environment through the Options pattern (`ApiKeys__Keys__<n>__Name`, `__Key`, `__Group`, `__Permissions__<m>`; locally from `.env` through compose), each at least 32 characters, and are validated at startup: with no usable key the API exits before serving, in every environment, and never prints a key. Each key holds the [`REQUIREMENTS.md`](REQUIREMENTS.md) §2 permissions it lists and those of its group (`Owner`, `ReadOnly`), never another key's. Keys are held in memory only as SHA-256 hashes and compared in constant time against every entry; nothing persists them. A fallback policy requires a key on every endpoint; each route names its permission, and a unit test fails on an endpoint that names none. A missing or unknown key is 401, a key without the permission 403, every 401 has the same body, and no key, name or hash reaches a response, log, trace or metric (NFR-1, NFR-2). **`/metrics` answers without a key**: Prometheus holds none, the metrics carry bounded labels only, and NFR-6 keeps the port on 127.0.0.1 (T-7). The OpenAPI document (Development only) needs a key but no permission. ~~The template `GET /weatherforecast` stands in for the scanner's reads with `scanner:read`~~ (2026-12-01: the Scanner routes replaced it) | No auth, bound to localhost: one misconfigured compose port exposes the user's positions. OAuth or SSO: a single-user application has no identity provider to justify it. A key in the query string or `Authorization: Bearer`: no caller needs one yet, and a query string lands in access logs. A key on `/metrics`: no permission in [`REQUIREMENTS.md`](REQUIREMENTS.md) §2 covers it, and Prometheus would need the key in a file | Accepted |
| D-16 | **The dashboard calls the API directly, with CORS.** The browser sends every request straight to the API's own origin (`VITE_API_BASE_URL`, a public build argument), with the key the user types into the page in `X-Api-Key`; the key lives in that tab's memory only, never in the bundle, storage, a URL or a log. The API answers CORS for the origins in `Cors__AllowedOrigins__<n>` alone (none by default; each an exact scheme, host and port, validated at start-up; **never a wildcard origin**), for `GET`, `POST` and `PUT` with the `X-Api-Key`, `Content-Type` and `X-Correlation-Id` headers and without credentials; CORS runs before authentication, so a preflight, which carries no key, is answered rather than refused. Locally compose allows `http://localhost:5173` and `http://127.0.0.1:5173` ([`DEPLOYMENT.md`](DEPLOYMENT.md) §3) | An nginx proxy on the dashboard's origin that forwards `/api`: one more hop and config to keep in step with every route. A proxy that adds the key from the environment: anyone who reaches the dashboard's port would hold the Owner key. A wildcard origin: any page the user opens could call the API with a key it learns | Accepted |

D-1, D-13 and D-14 concern how the project is developed and published, not the product, and are not listed. A
decision whose alternatives were not written down when it was made says so in that column.

## Threat model

The findings published with this copy, with their status. IDs are never reused and a fixed finding keeps its row,
so the numbers are not consecutive.

| ID | Finding | Component | Severity | Status |
|---|---|---|---|---|
| T-1 | The API serves every route without authentication | Api | Medium | ✅ Fixed by API keys with per-key permissions (D-15, NFR-1): every route except `GET /metrics` (T-7) needs a key in `X-Api-Key` holding the route's permission. What remains is in T-5 |
| T-2 | An Alpaca key is not scoped to market data: whoever holds the key the adapter reads can place orders through Alpaca's Trading API | Providers; the Alpaca key in the API's environment | High | 🟡 Mitigated: the adapter declares only seven `GET`s and no order client exists (D-8, `ProviderSurfaceTests`); use a paper-account key; the key is never logged ([`INTERFACES.md`](INTERFACES.md) A.4, [`CONVENTIONS.md`](CONVENTIONS.md) §11) |
| T-3 | No secret detection or SAST scan runs automatically, so a committed credential or an injection pattern is caught only by review | Build | Medium | ⬜ Open |
| T-4 | Postgres is published on `127.0.0.1:5432` with a password login, so any process on the machine can try the `wheel` login | `postgres` service ([`compose.yaml`](compose.yaml)) | Low | 🟡 Mitigated: published on 127.0.0.1 only (NFR-6); the password comes from the git-ignored `.env`, never from source |
| T-5 | A key does more than its permissions allow, or whoever holds a key reaches what it grants | Api | High | 🟡 Mitigated: deny by default, each route names its permission, grants are never inherited, keys validated at startup, held as SHA-256 hashes and compared in constant time; NFR-6 keeps the port on 127.0.0.1 (D-15). Residual: keys have no expiry or rotation tooling, and on loopback the key travels in plain HTTP until TLS comes with the first deployed environment ([`CONVENTIONS.md`](CONVENTIONS.md) §12) |
| T-6 | An API key leaks through the API's own output: a log line, a startup error, a response, a claim or a metric | Api | High | 🟡 Mitigated: no code logs a key; startup validation names the entry, never a value; refusals carry a fixed body; the principal holds only the key's name and permissions; metric labels are bounded (D-15, NFR-2). The integration tier boots the real process at Trace and finds no key material in the output or in `/metrics`. Residual: a key sent somewhere other than `X-Api-Key` (a query string) lands in the request log, and `.env` holds the local key in plain text (git-ignored) |
| T-7 | `GET /metrics` answers without a key, so anyone who reaches the port reads request counts and latencies per route | Api | Low | 🔀 Accepted (D-15): no permission covers metrics, the labels are bounded (route templates, status codes, no ids or keys, NFR-7), and NFR-6 keeps the port on 127.0.0.1. To be revisited against NFR-1 at the latest with the first environment served beyond localhost |
| T-9 | A scan reads the market for every optionable ticker, so whoever can start scans can spend the market-data vendor's rate limit or quota, and the scheduled scan repeats whatever filter was started last | Api (`Scanner/`); Core (`Scanning/`) | Low | 🟡 Mitigated: starting a scan needs `scanner:run`, which the `ReadOnly` group does not hold; one scan runs at a time and a second start is 409; a rate limit is backed off with bounded waits and then ends the run `partial`; the body is a schema-checked `ScanFilter` of at most 16 KiB. A scan only reads (D-8). Not yet: a pause of the scheduled job |
| T-10 | The put-path job reads the market for every scanned put once it has expired, so a long backlog of stored candidates could spend the vendor's rate limit or quota on its own | Api (`History/PutPathJob`); Core (`History/PutPathReader`) | Low | 🟡 Mitigated: no route starts it and `history:read` only reads what is stored, so the History route reads no market data; each put is read once (its path is stored and not read again; one the provider returns no bars for is read at most twice more, a day apart), one pass every `History__ReadIntervalMinutes` (60) reads at most `History__ReadBatch` (100) puts, and a provider error skips that put until the next pass, logged by its kind only, never with a key (NFR-2). `History__ReadEnabled=false` turns it off. A path is synthetic market data or the vendor's, never a personal record, and the scan-retention purge drops it with the last candidate that shows it, at start-up and every `ScanRetention__PurgeIntervalHours` (24), at most `ScanRetention__PurgeBatch` (100) rows a statement, so an old backlog does not grow without a bound ([`DEPLOYMENT.md`](DEPLOYMENT.md) §3) |

Status: ⬜ Open · 🟡 Mitigated (named control, not fixed) · ✅ Fixed (the test or change that proves it) ·
🔀 Accepted (the decision that accepts the risk).

## Performance baselines

**No baseline has been run.** The one performance requirement, NFR-8, measures the scan job, which is built but
not yet measured.

| Requirement | Scenario | p50 | p95 | p99 | Date |
|---|---|---|---|---|---|
| NFR-8 | One scheduled scan, synthetic provider | — | — | — | not run |
| NFR-8 | One scheduled scan, Alpaca provider | — | — | — | not run |

**NFR-8, a scan fits its interval.** A scan must finish before the next is due (15 minutes, FR-4) and must not be
overlapped by the next; the time budget is set by the first measured scan on each provider. The first baseline also
records the API container's peak memory and CPU and the number of provider calls one run makes, since the Alpaca
plan's rate limit may be the ceiling rather than the API.

**Method, so later runs compare:** the duration is the stored run's finish minus its start, not request latency;
one scheduled scan at a time with no concurrent API load; `compose.yaml` with the release image; the synthetic
market with a fixed, recorded seed (NFR-5), then the Alpaca provider; the first run after start recorded apart from
the steady state.
