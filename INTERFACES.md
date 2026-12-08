# Interfaces

Every interface the system consumes or exposes, and what each side may rely on. Section IDs (`A.2`, `A.5`) are cited
from the code. Requirement IDs (`UC-n`, `FR-n`, `NFR-n`) are in [`REQUIREMENTS.md`](REQUIREMENTS.md); decisions
(`D-n`) and threats (`T-n`) in [`ARCHITECTURE.md`](ARCHITECTURE.md); coding rules (`§n`) in
[`CONVENTIONS.md`](CONVENTIONS.md).

Today Interface A, the Alpaca adapter, is built and is called only when a key is configured; Interface B holds the
data model; Interface D serves the metrics, the OpenAPI document and the Scanner, Positions, History, Backtest and
rule-set routes.

## 0. Summary

| ID | Interface | Direction | Protocol | Auth |
|---|---|---|---|---|
| A | Alpaca market data (the Market Data API, and two read-only reference endpoints of the Trading API host) | consumed | HTTPS, JSON (Refit) | API key and secret headers |
| B | Postgres 17 (D-9) | consumed | Postgres wire protocol (Npgsql, EF Core) | The `wheel` login's password, in `Database__ConnectionString` |
| D | The system's own HTTP API, which the dashboard calls | exposed | HTTP, JSON | API key in `X-Api-Key`, per-key permissions (D-15) |

## Interface A — Alpaca market data

Consumed by
[`AlpacaMarketDataProvider`](src/MarqSpec.WheelStrategyDashboard.Providers/Alpaca/AlpacaMarketDataProvider.cs), the Alpaca
implementation of `IMarketDataProvider` (D-2). Nothing else in the system calls Alpaca. It is used only when both
`Alpaca__KeyId` and `Alpaca__SecretKey` are set; otherwise the synthetic market stands in and no call leaves the
machine (UC-5). The shapes below follow Alpaca's published API reference; what is not yet confirmed against the
live API is listed under *Open questions*.

### A.1 Base URLs

| Setting | Default | Serves |
|---|---|---|
| `Alpaca__DataBaseUrl` | `https://data.alpaca.markets` | The Market Data API: stocks, options, corporate actions |
| `Alpaca__TradingBaseUrl` | `https://paper-api.alpaca.markets` | Only `GET /v2/assets`, `GET /v2/options/contracts` and `GET /v2/calendar`. Must be the host of the key's account: `https://api.alpaca.markets` for a live key |

Both must be absolute `https` URLs, or the API refuses to start (`AlpacaOptionsValidator`).

### A.2 Endpoints

The whole of what the adapter may call. Every one is a `GET`; `ProviderSurfaceTests` fails if a Refit client
declares any other verb or path (D-8).

| Method | Path | Purpose | Requirement |
|---|---|---|---|
| GET | `/v2/stocks/{symbol}/snapshot?feed=` | Latest quote and trade (`GetLatestStockQuoteAsync`) | FR-3, FR-9 |
| GET | `/v2/stocks/{symbol}/bars?timeframe=1Day&adjustment=raw&feed=` | Daily bars, unadjusted (`GetDailyBarsAsync`) | FR-7, FR-13.1 |
| GET | `/v1beta1/options/snapshots/{underlying}?feed=&expiration_date=` | The chain for one expiry: quote, trade, daily bar, greeks, IV (`GetOptionChainAsync`) | FR-3 |
| GET | `/v1beta1/options/bars?symbols=&timeframe=1Day` | Historical option bars (`GetOptionBarsAsync`) | FR-13.1 |
| GET | `/v1/corporate-actions?symbols=&types=cash_dividend,forward_split,reverse_split` | Dividends and splits (`GetCorporateActionsAsync`) | FR-13.4, FR-14.3 |
| GET | `/v2/assets?status=active&asset_class=us_equity&attributes=has_options` | The optionable universe (`GetOptionableAssetsAsync`); Trading API host | FR-1 |
| GET | `/v2/options/contracts?underlying_symbols=&expiration_date=` | Open interest per contract, merged into the chain; Trading API host | FR-3 |
| GET | `/v2/options/contracts?underlying_symbols=&status=&expiration_date_gte=&expiration_date_lte=` | The same path: the contracts listed over a range of expiries, read once with `status=active` and once with `status=inactive` so expired ones are included (`GetOptionContractsAsync`); Trading API host | FR-13.1 |
| GET | `/v2/calendar?start=&end=` | The market's sessions, each day's regular `open` and `close` New York time: a holiday is absent and an early close closes before 16:00 (`GetMarketCalendarAsync`, D-29); Trading API host | FR-4 |

Alpaca has no historical options quote endpoint.

### A.3 Flow

```mermaid
sequenceDiagram
    participant C as Core / scan job
    participant P as AlpacaMarketDataProvider
    participant H as AlpacaAuthHandler + resilience
    participant D as data.alpaca.markets
    participant T as paper-api.alpaca.markets
    C->>P: GetOptionChainAsync(ACME, 2027-01-08)
    P->>H: GET /v1beta1/options/snapshots/ACME (each page)
    H->>D: + APCA-API-KEY-ID, APCA-API-SECRET-KEY
    D-->>P: snapshots, next_page_token
    P->>H: GET /v2/options/contracts (each page)
    H->>T: + the same headers
    T-->>P: option_contracts (open interest)
    P-->>C: OptionChainEntry[], each with its Provenance
```

### A.4 Permissions requested (least privilege)

Alpaca keys carry no scopes: **the same key can place orders** through the Trading API. The product stays read-only
because of D-8 in code (the adapter declares only the seven `GET`s above, and no order client exists), not
because of the key ([`CONVENTIONS.md`](CONVENTIONS.md) §11; T-2). Use a **paper-account key**: market data is the
same for paper and live keys, and a leaked paper key cannot move money. The key is never logged, echoed in an
error or returned in a result: `AlpacaOptions.ToString()` redacts it, and the HTTP client's logging redacts both
headers.

### A.5 Data and error semantics

- **Freshness** (FR-17). Stock data from `iex` or `sip` is `LIVE`, from `delayed_sip` `DELAYED`. Options data from
  the free `indicative` feed is `DELAYED`, from `opra` `LIVE`. Corporate actions are always `DELAYED` (Alpaca does
  not guarantee when they appear); the asset list is `LIVE`. The feeds are set by `Alpaca__StockFeed` (default
  `iex`) and `Alpaca__OptionFeed` (default `indicative`).
- **As-of time.** A quote's time, else its trade's; for a chain entry, the quote's time, else its latest trade or
  daily bar; for a daily bar, its session's close, taken as 21:00 UTC, or now while the session is open; for assets
  and corporate actions, the time they were read. Always UTC.
- **Missing is null.** A bid or ask of `0`, which Alpaca uses for "no active quote", becomes null, as does a trade
  price of `0`. A contract with no snapshot keeps a null quote, trade, volume, IV and delta; one with no open
  interest in `/v2/options/contracts` keeps a null open interest. An unknown ticker's latest quote (404) is all
  nulls.
- **Dates.** A daily bar's `t` is midnight New York time (`T04:00:00Z` or `T05:00:00Z`), so its UTC date is the
  session date. Requests send `YYYY-MM-DD`. Alpaca filters corporate actions on their process date, so the adapter
  asks for 61 days past the range and keeps those whose ex-date is inside it.
- **Pagination.** Every list follows `next_page_token` until it is null, at most 50 pages; more is an
  `InvalidResponse`. Page sizes: bars 10,000, chain snapshots 1,000, contracts 10,000, corporate actions 1,000.
- **Errors** (NFR-3), mapped in one place (`AlpacaErrors`) to `MarketDataException`: 401 is `Authentication`, 403
  `NotEntitled`, 429 `RateLimited` (waiting for `Retry-After`, else `X-RateLimit-Reset`; a time already past waits
  zero), 400, 404 and 422 `InvalidRequest`; 408 and 5xx, network failures, timeouts and an open circuit are
  `Unavailable`, and an unreadable payload `InvalidResponse`. A message names its category and never carries a
  header, the key or the vendor's body. The caller's cancellation passes through as `OperationCanceledException`.

## Interface B — Postgres 17

The store of every record the product keeps (D-9). Locally it is the `postgres` service in
[`compose.yaml`](compose.yaml) (database `wheel`, login `wheel`, `127.0.0.1:5432`). The API reaches it through
`Database__ConnectionString`, bound to `DatabaseOptions` (configuration in [`DEPLOYMENT.md`](DEPLOYMENT.md)). The
connection string carries the password and is never logged (NFR-2).

What uses it today: the EF Core context `WheelDbContext`, its fourteen tables and their migrations. In Development the
API applies the migrations at start-up (D-9); in staging and production nothing applies them yet. The Positions routes read and
write cycles and legs, and the Scanner stores every run and candidate (D-6), and the History job stores each scanned put's daily path once it has expired; the scan-candidate retention purge runs at start-up and every `ScanRetention__PurgeIntervalHours` hours (24 by default), in batches, keeping a candidate a Wheel cycle links and any put path that candidate shows. Money is
`decimal` and time is UTC `DateTimeOffset` in every column (NFR-4).

## Interface D — the HTTP API (exposed)

### D.1 HTTP endpoints

What the API serves today, and the permission each route requires. The OpenAPI document is generated from the
code, not written; none is committed yet.

| Method | Path | Purpose | Permission | Requirement |
|---|---|---|---|---|
| POST | `/api/scanner/runs` | Starts a scan with a `ScanFilter` document (`version` 1, `cash`, optional `minSharePrice`, `maxSharePrice`, `ruleSetId` and `entry` overrides); 202 with the stored run, `running`, and `Location` naming it. A field the document breaks is 400 under its name, a second scan while one runs 409. It leaves the scheduled scan's pinned filter alone (D-29) | `scanner:run` | FR-1–FR-6, FR-21, FR-22 |
| GET | `/api/scanner/runs/latest` | The newest scan that has ended: its filter and entry rules, `tickersRead` of `universeSize`, `status` with `stopReason`, `startTicker` (where it began when it resumed a scan cut short), `freshness` and `quotedAt` (the least live data read, share quotes and option chains alike, at the oldest time read at it, across the scans merged; the tab's badge), and each ticker listed with its best put, every input, 90 closes and liquidity by day, merged with the scans it resumed from (each ticker from the newest scan that read it; `slices` lists them); 404 before the first ends | `scanner:read` | FR-3, FR-4, FR-7, FR-17 |
| GET | `/api/scanner/runs/{runId}` | One scan, running or not; 404 when none has that id | `scanner:read` | FR-4 |
| GET | `/api/scanner/schedule` | The scheduled scan: `enabled`, `paused`, `intervalMinutes`, the `filter` it repeats as pinned with `filterPinnedAt` (both null until one is pinned), `nextRunAt`, the next slot in the market's sessions from the provider's calendar, so never on a holiday or after an early close (null when it is off or paused, no filter is pinned, or the calendar cannot be read), and whether a scan is `running` | `scanner:read` | FR-4 |
| PUT | `/api/scanner/schedule/filter` | Pins a `ScanFilter` document, refused as `POST /api/scanner/runs` refuses one, as the filter every scheduled scan repeats until another is pinned; a scan on demand never changes it. Kept across restarts; starts no scan | `scanner:run` | FR-4 |
| POST | `/api/scanner/schedule/pause` | Pauses the scheduled scan until it is resumed; a scan on demand runs either way. Kept across restarts | `scanner:run` | FR-4 |
| POST | `/api/scanner/schedule/resume` | Resumes it from the next slot. Kept across restarts | `scanner:run` | FR-4 |
| GET | `/api/scanner/filter-schema` | The `ScanFilter` document's JSON Schema. The API refuses what it refuses: its checks are written by hand, and a unit test holds every field, type and bound to this schema | `scanner:read` | FR-6 |
| GET | `/api/positions/cycles` | Wheel cycles, newest first, each with its legs, net premium, cost basis, breakeven and, while open, the four cutoffs against the latest prices; a leg filled as an assignment or called away before its option's expiry is marked early; `state` `open` or `closed`, `limit` 50 by default and 200 at most, `cursor` for the next page | `positions:read` | FR-8, FR-8.6, FR-9, FR-23 |
| GET | `/api/positions/cycles/{cycleId}` | One cycle, as the list shows it | `positions:read` | FR-9 |
| POST | `/api/positions/cycles` | Opens a cycle with the cash-secured put that starts it, a trade already made at the broker, under the rule set named (its newest version, which the cycle keeps) or the default one | `positions:write` | FR-8.2, D-3 |
| POST | `/api/positions/cycles/{cycleId}/legs` | Records a leg; a leg the cycle cannot take is a 400 with its field named. A buy to close, expiry, assignment or called away may settle part of the open option, naming its contracts (an expiry, assignment or called away that names none settles all of them), and the rest stays open. A shares-sold leg sells every share held at its sale price and closes the cycle | `positions:write` | FR-8.1, FR-8.2, FR-8.5 |
| PUT | `/api/positions/cycles/{cycleId}/legs/{legId}` | Corrects a recorded leg; the whole cycle must still be legal, and the leg's earlier terms are kept | `positions:write` | FR-8.2, FR-8.4 |
| POST | `/api/positions/cycles/{cycleId}/legs/{legId}/void` | Marks a mistaken leg void; it stays listed and leaves the cycle's numbers | `positions:write` | FR-8.3 |
| POST | `/api/positions/cycles/{cycleId}/legs/{legId}/restore` | Counts a void leg again | `positions:write` | FR-8.3 |
| GET | `/api/positions/cycles/{cycleId}/legs/{legId}/revisions` | A leg's earlier versions | `positions:read` | FR-8.4, FR-23 |
| POST | `/api/positions/cycles/{cycleId}/void` | Marks a mistaken cycle void; it keeps its legs and is listed as void | `positions:write` | FR-8.3 |
| POST | `/api/positions/cycles/{cycleId}/restore` | Counts a void cycle again | `positions:write` | FR-8.3 |
| GET | `/api/positions/cycles/{cycleId}/revisions` | A cycle's voids and restores | `positions:read` | FR-8.4, FR-23 |
| PUT | `/api/positions/cycles/{cycleId}/scan-candidate` | Links the cycle to the scan candidate it came from, or unlinks it | `positions:write` | FR-10 |
| GET | `/api/history/` | The accuracy measures, overall or for one `ticker`, over New York dates `from` and `to` (inclusive, optional): projected against realized return for closed linked cycles, with the premium, collateral and DTE the projection came from and whether the cycle had an early assignment, the assignment rate by delta bucket at entry, every scanned put followed to expiry (as its first scan of all showed it; the dates keep the puts first scanned in them), and each cutoff's hit rate with the median price change after, over the puts that cutoff could be measured on; each with `sampleSize` and `thin` (under 20) | `history:read` | FR-10, FR-12, FR-20 |
| POST | `/api/backtest/runs` | Starts a backtest over 1 to 10 `tickers`, dates `from` to `to` (at most 1,096 days, no later than today) and `startingCash`, with optional `ruleSetId`, `spreadFraction` (0.25) and `commissionPerContract` (0) (D-12); 202 with the stored run, `running`, and its progress. A field it breaks is 400 under its name, a second backtest while one runs 409 | `backtest:run` | FR-13, FR-14, FR-21, FR-22 |
| GET | `/api/backtest/runs` | The stored backtests, newest first (`limit` 1 to 100, 20 by default), each with its inputs, status and, once complete, its statistics with their sample sizes | `backtest:read` | FR-14, FR-15 |
| GET | `/api/backtest/runs/{runId}` | One backtest: everything it was run on and every assumption, its progress while it runs, and once complete its statistics, cycles with their legs and equity curve; 404 when none has that id | `backtest:read` | FR-14, FR-15, FR-20 |
| POST | `/api/backtest/runs/{runId}/cancel` | Stops the running backtest; it is stored as cancelled, with no partial result. 404 when none has that id, 409 when it is not running, and 409 once it has started to store how it ended, its result or a failure, whose detail begins `Conflict: that backtest is already finishing`: the run then ends as that save stores it, complete or failed; a cancel answered 202 always ends cancelled | `backtest:run` | FR-15 |
| GET | `/api/rules` | Each rule set's newest version, by name: its version's `id` (what a scan, cycle or backtest names), `setId`, `version`, `name`, entry rules and four cutoffs, `createdAt` and `archivedAt`; archived ones only with `archived=true` | `positions:read` | FR-11, FR-26 |
| GET | `/api/rules/{ruleSetId}/versions` | Every version of a rule set, oldest first; 404 when none has that id | `positions:read` | FR-26 |
| POST | `/api/rules` | Saves a new rule set at version 1, with its name and every rule; 201 | `rules:write` | FR-26 |
| POST | `/api/rules/{ruleSetId}/versions` | Renames or changes a rule set by saving its next version; the version named, which must be the newest, is kept as it was, with everything that used it, and an open cycle stays on it (D-30). 200 with nothing saved when nothing changed | `rules:write` | FR-26 |
| POST | `/api/rules/{ruleSetId}/archive` | Archives a rule set: nothing new can pick it, what uses it keeps working. There is no delete route | `rules:write` | FR-26 |
| GET | `/metrics` | Prometheus metrics, bounded labels only; Prometheus presents its key from a file ([`OBSERVABILITY.md`](OBSERVABILITY.md)) | `metrics:read` (D-24) | NFR-7 |
| GET | `/openapi/v1.json` | The OpenAPI document, served in Development only | A key, but no permission | — |

Positions errors are RFC 9457 problems: a refused leg or field is 400 with `errors` keyed by the request's field
(`kind` for an illegal transition), and a cycle or leg that does not exist is 404. A body that cannot be read is a
400 too, naming the field of the wrong type, or `body` when the JSON does not parse; a body not sent as JSON is a
415 problem. A JSON body is UTF-8, and one leading byte-order mark is ignored on every route; a second one is 400
under `body`, as is a UTF-16 body to the scanner or backtest routes (D-25). A price the provider cannot give is null, never an error. Scanner errors are RFC 9457 problems too: a
document the schema refuses is 400 keyed by its field (`cash`, `entry.minDelta`), contradicting entry rules 400 under
`entry`, an unknown rule set 400 under `ruleSetId`, and a second scan while one runs 409. A scan the provider stops short is stored as `partial` with its
`stopReason`, not an error. History errors are RFC 9457 problems too: a `ticker` that is not a ticker is 400 under
`ticker`, a `to` before `from` 400 under `to`. Backtest errors are RFC 9457 problems
too: a field the request breaks is 400 under its name, a body that is not such JSON, or is over 16 KiB, 400 under
`body`, a second backtest while one runs 409, as is a cancel of one that is not running or has started to store how it ended, and an unknown run 404.
Rule-set errors are RFC 9457 problems too: a field the body breaks
is 400 under its path (`name`, `rules.entry.minDelta`) with the bound it broke, a rule left out 400 under its path,
a name another rule set holds, or "Default" in any case for any other rule set, 400 under `name`, an unknown rule set 404, and an edit or archive of a version that is
no longer the newest, an edit of an archived rule set or archiving the Default rule set 409. A scan, cycle or
backtest started with an archived rule set is 400 under `ruleSetId`. No route places, changes or cancels an order (D-8, FR-18).

**Authentication** (D-15, D-18, NFR-1). When a key is configured, every request presents it in the `X-Api-Key` header, once. Each route
requires one permission; a key holds exactly the permissions it lists, and none includes another. The key is held
in memory only as its SHA-256 hash. With no key configured the API serves without one, in every environment.

| Permission | Allows |
|---|---|
| `scanner:read` | Read scan runs, their candidates and the rule sets a scan used (UC-1) |
| `scanner:run` | Start a scan, and pause or resume the scan job (UC-1) |
| `positions:read` | Read legs and cycles with their levels, and the saved rule sets (UC-2) |
| `positions:write` | Record, edit and close legs and cycles (UC-2) |
| `rules:write` | Create, edit and archive rule sets; an edit saves a new version (UC-2, UC-3, UC-4; FR-26) |
| `history:read` | Read the accuracy measures (UC-3) |
| `backtest:read` | Read past backtest runs and their results (UC-4) |
| `backtest:run` | Start and cancel a backtest, and load its data (UC-4) |

A key may be issued from a group, a convenience and not a role: `ReadOnly` holds the four `:read` permissions,
`Owner` holds all eight. Keys come from the environment (`ApiKeys__Keys__0__Name`, `__Key`, `__Group`,
`__Permissions__0`, …); [`compose.yaml`](compose.yaml) gives the API one `Owner` key from `WHEEL_API_KEY` in
`.env` ([`.env.example`](.env.example)).

The refusals are RFC 9457 problem responses with fixed text that names no key:

| Case | Status | Body `detail` |
|---|---|---|
| No key, an unknown key, or the header sent twice | 401, `WWW-Authenticate: ApiKey` | `Unauthorized: present a valid API key in the X-Api-Key header.` |
| A valid key without the route's permission | 403 | `Forbidden: this API key does not hold the permission this route requires.` |

An unknown route is 401 to a caller without a key, so a caller without a key learns nothing about which routes
exist. `GET /metrics` follows the same rule: it needs a key holding `metrics:read` (D-24, T-7).

**Cross-origin calls** (D-16). The dashboard calls the API from the browser, on another origin. The API answers CORS
only for the origins in `Cors__AllowedOrigins__<n>` (none by default): `GET`, `POST` and `PUT`, the request headers
`X-Api-Key`, `Content-Type` and `X-Correlation-Id`, no credentials. A preflight carries no key and is answered
before authentication; the request that follows still needs its key and permission. An origin not on the list gets
no `Access-Control-Allow-Origin`, so the browser withholds the answer, and a wildcard origin stops start-up.

### D.2 Streaming

None. The dashboard polls; real-time streaming quotes are out of scope.

## Non-functional contract

| Interface | Timeouts | Retry / backoff | Circuit breaking | Idempotency | Versioning |
|---|---|---|---|---|---|
| A — Alpaca | `Alpaca__AttemptTimeout` per attempt (default 10 s) and a 60 s total budget per call (NFR-3, NFR-8) | Up to three retries, exponential backoff with jitter (base `Alpaca__RetryDelay`, default 2 s), on 408, 429 (honouring `Retry-After`), 5xx and network failures; never on 401 or 403. On exhaustion the call fails with its typed error; nothing is fabricated | Yes: the standard pipeline of `Microsoft.Extensions.Http.Resilience` ([`CONVENTIONS.md`](CONVENTIONS.md) §5) | Every call is a `GET`, so a retry is safe | The vendor's version is in each path (`/v2`, `/v1beta1`, `/v1`), pinned in the adapter's Refit clients |
| B — Postgres | Npgsql's defaults | None in the code today | None | Writes are transactional (EF Core) | The schema by EF Core migrations |
| D — the API | Each route's time budget ([`CONVENTIONS.md`](CONVENTIONS.md) §4.4) | The caller's concern; `GET`s are safe to retry | None | `GET`s are safe; a `POST` that starts work (a scan, a backtest) is not: a second start while one runs is 409, never queued | Not decided yet |

## Open questions

| # | Question | Interface |
|---|---|---|
| 1 | The request limit of the key's Alpaca plan. The adapter does not budget calls: it maps a 429 to `RateLimited` and honours `Retry-After` (A.5) | A |
| 2 | Options history depth (February 2024, per Alpaca's guide) and the absence of historical option quotes, against the live API | A |
| 3 | Whether the chain snapshot carries `dailyBar`, the volume source, on the `indicative` feed | A |
| 4 | What `/v2/stocks/{symbol}/snapshot` returns for an unknown symbol (the adapter assumes 404) | A |

Questions 1 to 4 are answered by the Alpaca contract suite's first run with a key. Already settled: the universe
and the option contracts come from two read-only `GET`s on the Trading API host (A.2), the key is a paper-account
key (A.4), the API key travels in `X-Api-Key`, on `/metrics` too (D.1, D-24), and the dashboard calls the API
directly with CORS for its own origin (D.1, D-16).
