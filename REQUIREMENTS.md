# Requirements

What the Wheel Strategy Dashboard was built to do, and for whom. Use cases are `UC-n`, functional requirements
`FR-n` and non-functional requirements `NFR-n`; the code cites these IDs. A requirement split into sub-rows `FR-n.m`
keeps `FR-n` as their heading, so a citation of `FR-n` names all of them (D-26). Each requirement's status says what the
code does today: **Built**, **Partial** (built and tested, with a part still missing) or **Proposed** (not built
yet). A `D-n` in brackets names the design decision behind a requirement; the requirement states what it decides,
and the decisions recorded so far are in [`ARCHITECTURE.md`](ARCHITECTURE.md).

**The system is read-only.** It reads market data and the investor's own records, and it never places, changes or
cancels an order (FR-18, D-8).

**Where it stands today.** Built: the market-data providers (Alpaca and a synthetic market), the data model, the
Wheel math with its shared rule model, API-key access, the Positions routes that record cycles and legs by hand and
the Positions tab that shows them, and the Scanner routes that scan on demand and every 15 minutes in market hours
with the Scanner tab that shows them, the rule-set routes and the Rules tab that create, edit and archive rule sets, and the History route with its accuracy measures, each with its sample size, and the History tab that shows them, and the Backtest's data, loaded and cached with each option bar's IV and delta, and its engine, which runs the Wheel over it and stores each run
behind the Backtest routes, and the Backtest tab that sets a run up and shows what it came to.

## 1. Purpose

A read-only Wheel strategy dashboard: scan optionable stocks within a cash budget, track Wheel cycles and their exit
levels, measure accuracy and backtest the rules.

The **Wheel** is an options strategy run on one underlying at a time: sell a **cash-secured put**; if it is
**assigned**, hold the shares and sell **covered calls** against them until the shares are **called away**; then
start again (*Glossary*, below). The dashboard supports the investor who runs it. It finds the optionable US stocks
and ETFs whose put the investor's cash can secure (UC-1), tracks each cycle the investor records with its cost basis
and exit levels (UC-2), measures how accurate the dashboard's own figures have been (UC-3), and replays the
investor's rules over past data (UC-4). Without a vendor key it runs on a deterministic synthetic market (UC-5).

It is a single-user application the investor runs on their own machine: a browser dashboard (`src/dashboard`) over
an HTTP API (`MarqSpec.WheelStrategyDashboard.Api`), which reads market data through one provider interface (Alpaca
first) and stores its records in Postgres ([`ARCHITECTURE.md`](ARCHITECTURE.md)).

**Principles every requirement below relies on.**

1. **No order path** (D-8). The product reads market data and the user's own records only. It never places, changes
   or cancels an order, even though Alpaca supports orders: the user buys the underlying and sells premium
   themselves, at their broker (FR-18).
2. **Every score shows its inputs, and nothing is worded as a recommendation to buy.** A ranking, a "best" put or a
   projected return is shown with the figures it was computed from, and the copy says what a figure *is*, never
   what the user should *do* (FR-19).
3. **Delayed or simulated data is always labelled.** Every market value carries its freshness (`LIVE`, `DELAYED` or
   `SIMULATED`) and its as-of time, and the dashboard shows the label wherever the data is not live. Free Alpaca
   options data is `DELAYED`; the synthetic market is `SIMULATED` (FR-17).
4. **Every statistic shows its sample size, and a sample under 20 is flagged as thin.** No figure is called an edge,
   a grade or a forecast (FR-20).

## 2. Users and permissions

**Users** are people or programs that use the dashboard. Each holds a set of **permissions**, each granted with a
**scope**.

Access is decided by **API key**: a request presents a key, and the key holds a set of permissions (NFR-1).
**Nothing is implied by a role name or a group name**: a key can do exactly what its permissions list, and no
permission includes another. The product is single-user, so every permission's **scope is the whole instance**, the
one investor's data; there is no narrower scope (per ticker, per cycle) and grants are not inherited. **No permission
places, changes or cancels an order** (D-8).

| Permission | Allows |
|---|---|
| `scanner:read` | Read scan runs and their candidates, and query them with a `ScanFilter` (UC-1); read the rule sets a scan used |
| `scanner:run` | Start a scan on demand and pause or resume the scheduled scan job: the scan job's admin surface (UC-1) |
| `positions:read` | Read legs and Wheel cycles with their cost basis, breakeven and cutoff levels, and the rule sets they use (UC-2) |
| `positions:write` | Record, edit and close legs and cycles, and link a position to the scan candidate it came from (UC-2) |
| `rules:write` | Create, edit and archive rule sets, the entry rules and cutoffs that Positions, History and Backtest share (UC-2, UC-3, UC-4; FR-26). An edit saves a new version; nothing deletes a rule set |
| `history:read` | Read the accuracy measures, per ticker and overall (UC-3) |
| `backtest:read` | Read past backtest runs and their results (UC-4) |
| `backtest:run` | Start and cancel a backtest run, and load the historical data it needs (UC-4) |
| `metrics:read` | Read the Prometheus metrics at `GET /metrics`, and nothing else: the key Prometheus scrapes with (NFR-7, D-24) |

UC-5 needs no permission of its own: synthetic mode is the server's configuration, not something a caller switches,
and every permission above works the same under it.

**Permission groups.** A group is a convenience for issuing a key, not a role: a key issued from a group holds that
group's permissions and nothing else.

| Group | Permissions |
|---|---|
| **Read-only** | `scanner:read`, `positions:read`, `history:read`, `backtest:read` |
| **Owner** | every permission in the table above |

`metrics:read` is in no group but **Owner**: the Read-only group reads the investor's data, not the operator's
metrics (D-24).

**Typical users**, described by what they hold, not as roles:

| ID | Requirement | Serves | Status |
|---|---|---|
| **U-1** | **Maintainer**: the investor running the Wheel, who buys the underlying and sells the options themselves | **Owner** |
| **U-2** | **Metrics scraper**: the Prometheus the maintainer runs, a program that reads `GET /metrics` (NFR-7) | `metrics:read` only (D-24) |

## 3. Use cases

| ID | Requirement | Serves | Status |
|---|---|---|---|
| UC-1 | Maintainer (`scanner:read`, `scanner:run`) | **Scanner:** list the optionable US stocks and ETFs whose cash-secured put my available cash can secure, each with the best put under my entry rules, every input it was chosen on, and its price and liquidity history | I can pick the puts I sell myself from a short list I can afford, seeing why each one is there |
| UC-2 | Maintainer (`positions:read`, `positions:write`, `rules:write`) | **Positions:** record each leg of my Wheel by hand, grouped into cycles, and see each open cycle's premium to date, cost basis, breakeven and where its cutoff levels sit against the current price | I know where every cycle stands and which of my own rules has fired, without the dashboard telling me what to do |
| UC-3 | Maintainer (`history:read`) | **History:** see how accurate the dashboard has been (projected against realized return, assignment rate by delta at entry, every scan candidate followed to expiry, and how often each cutoff fired), per ticker and overall, each with its sample size | I can judge how far to trust the dashboard's figures |
| UC-4 | Maintainer (`backtest:read`, `backtest:run`, `rules:write`) | **Backtest:** replay the whole Wheel under a rule set over chosen tickers and dates within a cash budget, with its fill and data assumptions stated | I can see how my rules would have behaved before I trade them |
| UC-5 | Maintainer (any permission) | **Synthetic mode:** run every tab on a deterministic synthetic market, labelled `SIMULATED`, when no vendor key is configured | the product can be developed, demonstrated and tested without market-data credentials or real data |

UC-6 is reserved for an LLM filter, in which a model turns the user's words into the scanner's `ScanFilter` document
and nothing else (D-7). It is not specified and not built.

## 4. Requirements

| ID | Requirement | Serves | Status |
|---|---|---|---|
| FR-1 | **Universe.** The scanner considers the US stocks and ETFs the provider marks optionable; no index options | UC-1 | Built |
| FR-2 | **Budget fit (D-4).** The user enters available cash; a ticker is listed only when at least one put strike satisfies 100 × strike ≤ cash, with an optional minimum and maximum share price on top. Collateral exactly equal to cash is listed | UC-1 | Built |
| FR-3 | **Best put per ticker.** For each listed ticker the best cash-secured put under the rule set's entry rules is chosen (defaults: 30–45 DTE, put delta 0.20–0.30, open interest ≥ 100, spread ≤ 10% of mid, all configurable, each range inclusive at both ends) and returned with every input it was chosen on: price, strike, expiry, DTE, delta, premium, collateral, annualized return, open interest and spread %. *Best* is the highest projected annualized return, the premium at the mid of bid and ask ÷ the collateral (100 × strike) × 365 ÷ DTE (calendar days from the scan's New York date), before fees, among the puts that meet every entry rule and whose collateral fits the cash. A tie goes to the larger open interest, then the nearer expiry, then the lower strike, then the OCC symbol in ordinal order, so the same chain always gives the same pick. A put the vendor gives no delta for fails the delta rule and is never chosen, and so does one with no open interest or no bid and ask to take a spread from; a ticker none of whose puts qualifies has no candidate | UC-1 | Built |
| FR-4 | **Refresh (D-5, D-29).** A background job scans every 15 minutes during market hours; no streaming. *Market hours* are the sessions of the provider's market calendar, from open to close, so no scheduled scan starts on a US market holiday or after an early close. The scheduled scan repeats the filter the user pins as the schedule's; a scan on demand never changes it, and no scheduled scan runs until one is pinned. A key holding `scanner:run` pauses and resumes the schedule; the pause survives a restart, a scan already running finishes, and a scan on demand runs either way. The Scanner tab shows whether the schedule is on, paused or off, and the filter it repeats. A rate limit backs off without dropping the run silently, and a run that could not finish is stored and shown as partial | UC-1 | Built |
| FR-5 | **Scans kept for the retention window (D-6).** Every scan run and every candidate it showed is stored with the inputs it was shown with, traded or not, and kept for `ScanRetention__CandidateDays` days counted from the run's start: **730** by default, 1 to 36500, and a run that started exactly at the cutoff is kept. A purge at start-up and then every `ScanRetention__PurgeIntervalHours` hours (24 by default) deletes older candidates, except one a Wheel cycle links (open or void), which is kept whatever its age with the put path it shows; a run left with no candidate is deleted with them | UC-1, UC-3 | Built |
| FR-6 | **One filter document (D-7).** Scanner filters are one versioned, schema-validated `ScanFilter` document the API accepts; the dashboard builds the same document and restores the last one used on reload. An invalid document is refused with a validation error | UC-1 | Built |
| FR-7 | **Scanner tab.** Each row shows ticker, price, strike, expiry, DTE, delta, premium, collateral, annualized return, open interest, spread %, a sparkline of 90 daily closes and a liquidity sparkline (option volume, open interest, spread %); rows sort, and the empty and error states are shown | UC-1 | Built |
| FR-8 | **Legs entered by hand (D-3).** Stated in FR-8.1–FR-8.6 below, one requirement to a row (D-26) | UC-2 | Built: see its sub-rows |
| FR-8.1 | **Leg kinds.** The user records sell CSP, buy to close, roll, expire, assignment, sell covered call, called away and shares sold | UC-2 | Built |
| FR-8.2 | **The cycle's transitions.** A cycle opens with its first cash-secured put and closes once it holds no shares and no open option: the open put expires unassigned or is bought back before any assignment, or, after assignment, the last of the shares are called away or sold; an illegal transition (a covered call with no shares) is refused with a typed error | UC-2 | Built |
| FR-8.3 | **Void and restore.** Every trade stays on record: a mistaken leg or cycle is marked void, never deleted, and can be restored | UC-2 | Built |
| FR-8.4 | **Kept revisions.** An edit keeps the leg's earlier terms, and each void and restore of a cycle is kept as its history | UC-2 | Built |
| FR-8.5 | **Partial settlement.** A buy to close, expiry, assignment or called away may settle part of the open option: it names the contracts it settles (an expiry, assignment or called away that names none settles every open contract), a count above the open contracts is refused, and the rest stays open on the same terms, so a cycle can hold shares and the rest of its put at once; a roll moves every open contract, and a covered call or a sale of the shares waits until no option is open | UC-2 | Built |
| FR-8.6 | **Early assignment.** An assignment or called away filled, New York time, before the expiry of the option it settles is accepted and marked early on its leg and on the cycle's row in History | UC-2, UC-3 | Built |
| FR-9 | **Cycle levels.** Each open cycle shows its entry price, premium to date, cost basis, breakeven, current price and the four cutoff levels of its rule set, with which have been hit and the rule that fired; nothing tells the user what to do. Closed cycles show their realized return | UC-2 | Partial |
| FR-10 | **Linked to its scan.** A position can be linked to the scan candidate it was opened from, so projected and realized results can be compared (FR-12) | UC-2, UC-3 | Built |
| FR-11 | **One rule model (D-11).** A `RuleSet` holds the entry rules (DTE range, delta range, minimum open interest, maximum spread %) and four cutoffs: profit-take at X% of max profit (default 50%), roll at N DTE (default 21), roll when the strike is tested, and stop where the loss exceeds M × premium collected (default 2×). Positions, History and Backtest read the same `RuleSet` | UC-2, UC-3, UC-4 | Built: the rule model and the Wheel math, which Positions, History and the Backtest read; rule sets are created, edited and archived under FR-26 |
| FR-12 | **Accuracy measures.** Per ticker and overall, each with its sample size: projected against realized annualized return for each closed linked cycle; assignment calibration, the actual assignment rate per delta-at-entry bucket over the puts held to a known expiry, the buckets 0.05 wide on the absolute delta at entry, each holding its low edge and not its high (0.20 counts in 0.20–0.25), only those holding a put shown, and a put with no delta at entry counted apart; picks tracked forward, every scanned put counted once, as the first scan of all showed it, and followed on daily closes to the first of *would have hit a cutoff*, assigned or expired worthless; and each cutoff's hit rate over the puts it could be measured on, with the median change in the underlying's close over the following `History__FollowingDays` trading days after it fired (**10** by default, 1 to 10; not the N of roll at N DTE). *Would have hit a cutoff* means one of the rule set's price cutoffs fired on a close from the day after the first scan to the day before expiry: the profit-take when the put's own close is at or below premium × (1 − X%), strike tested (when the rule set uses it) when the underlying's close is at or below the strike, the stop when the put's own close is above premium × (1 + M); a day the put did not trade leaves the profit-take and the stop unknown, and roll at N DTE counts in the hit rates but never comes first. Held to expiry, a put is assigned when the underlying's last close on or before expiry, at most 4 days before it, is below the strike, expired worthless otherwise, and unknown with no such close. The History tab filters by ticker and date range (a put's first scan, a cycle's close) | UC-3 | Built |
| FR-13 | **Backtest data (D-10, D-21).** Stated in FR-13.1–FR-13.6 below, one requirement to a row (D-26) | UC-4 | Built: see its sub-rows |
| FR-13.1 | **The cache and its key.** Option and underlying daily bars are loaded from the provider once and cached. The cache key names the provider that served the bars and the dividends (`synthetic`, or `alpaca` and its feeds). History and the scanner read completed sessions through this cache; a live quote or today's session is not cached | UC-4 | Built |
| FR-13.2 | **The purge window.** Rows older than a configured window, 3 years by default (the longest range one backtest covers), measured from today's New York date, are purged and the coverage is trimmed with them | UC-4 | Built |
| FR-13.3 | **Gap fills.** A later request calls the provider only for the dates that key does not already cover, including a gap between two loads, and for the bars a contract it holds across two loads is missing. A read of a request matches loading that same request on its own, for that feed and rate | UC-4 | Built |
| FR-13.4 | **The IV and delta solve.** IV is solved with Black-Scholes from the bar close, with a configured risk-free rate and the dividends from corporate actions, and delta follows from it | UC-4 | Built |
| FR-13.5 | **Unknown values.** A bar whose IV does not converge, or with no trades, is stored as unknown, never as zero or the last value | UC-4 | Built |
| FR-13.6 | **The spread assumption.** Without historical quotes the bar close is taken as mid and a configured spread (default 5%) applied, and the run is labelled with that assumption | UC-4 | Built |
| FR-14 | **Backtest engine (D-12).** Stated in FR-14.1–FR-14.6 below, one requirement to a row (D-26) | UC-4 | Built: see its sub-rows |
| FR-14.1 | **Simulated events.** Simulates CSP entry, profit-take, roll, stop, expiry, assignment, covered calls and called away under a `RuleSet` within a cash budget | UC-4 | Built |
| FR-14.2 | **Assignment timing.** Assignment happens at expiry only, when the option is in the money (early assignment is not modelled, and the run says so) | UC-4 | Built |
| FR-14.3 | **Dividends.** Dividends are credited while shares are held | UC-4 | Built |
| FR-14.4 | **The fill model.** Fills sell at mid − a fraction of the spread and buy at mid + the same fraction, plus a configured commission per contract; the fraction is a run setting, 25% by default | UC-4 | Built |
| FR-14.5 | **Determinism.** The same inputs give the same result | UC-4 | Built |
| FR-14.6 | **Stored inputs and assumptions.** The run stores its inputs, its data range and every assumption applied | UC-4 | Built |
| FR-15 | **Backtest tab.** A form sets tickers, date range, cash, rule set and fill-model settings; a run shows progress and can be cancelled. Results show the per-cycle list, equity curve, total and annualized return, max drawdown and assignment count, with sample sizes and every assumption; past runs are listed and reopen | UC-4 | Built: the form checks its fields before it asks the API and shows the API's refusal beside its field; a run shows its progress and cancels; a completed run shows its statistics with their sample sizes, equity curve, cycles and every assumption; past runs list and reopen |
| FR-16 | **Synthetic provider.** A synthetic market, deterministic from a seed, implements the same provider interface as Alpaca and is the default when no Alpaca key is configured; everything it returns is `SIMULATED` | UC-5 | Built |
| FR-17 | **Provenance on every value.** Every market value carries its freshness (`LIVE`, `DELAYED`, `SIMULATED`) and as-of time, and a missing value is null, never zero. The dashboard shows a `DELAYED` or `SIMULATED` badge wherever the data is not live | UC-1, UC-2, UC-4, UC-5 | Built: the providers label every value, and the Scanner, Positions, History and Backtest tabs show the label |
| FR-18 | **No order path (D-8).** No route, permission, provider method or job places, changes or cancels an order. The provider interface has no order method, and neither the API's routes nor the permissions (§2) include an order operation | UC-1, UC-2, UC-3, UC-4, UC-5 | Built: the provider interface, the permissions and the Scanner, Positions, History and Backtest routes hold no order operation; `ProviderSurfaceTests` pins the provider's surface, and `ApiSurfaceTests` fails on a route or permission named for an order |
| FR-19 | **Scores show their inputs.** Every score, rank or projection the dashboard shows comes with the inputs it was computed from (on hover in a table), and no copy is worded as a recommendation to buy, sell or act | UC-1, UC-2, UC-3, UC-4 | Built: the Scanner, History and Backtest show each score's inputs on hover, and a test reads every string the dashboard can show and fails on a word of a maintained list of recommendation words |
| FR-20 | **Sample sizes.** Every statistic shows its sample size; a sample under 20 is visibly flagged as thin; no figure is called an edge, a grade or a forecast | UC-3, UC-4 | Built: the History and Backtest tabs show every sample size and mark a thin one |
| FR-21 | **One run at a time (T-9).** One scan and one backtest run at a time: a second start of either while one is running is refused with 409 and is not queued, and a scheduled scan slot that comes while a scan is running is skipped, not queued | UC-1, UC-4 | Built |
| FR-22 | **Request limits.** A backtest covers 1 to 10 tickers (`BacktestService.MaxTickers`), at most 1,096 days from its first date to its last, both counted (`BacktestService.MaxDays`), ending no later than today, on a starting cash above 0 and at most 100,000,000 (`BacktestService.MaxStartingCash`); the body of a scan or backtest start is read to 16 KiB (16,384 bytes) at most (`MaxBodyBytes` in `ScannerEndpoints` and `BacktestEndpoints`). A request past a limit is a 400 naming the field (`tickers`, `to`, `startingCash`, `body`). Each limit is a constant in the code, with no setting | UC-1, UC-4 | Built |
| FR-23 | **Revisions and pages read back.** A leg's earlier versions (`GET /api/positions/cycles/{cycleId}/legs/{legId}/revisions`: each edit, void and restore, oldest first, with the terms the leg had before it) and a cycle's voids and restores (`GET /api/positions/cycles/{cycleId}/revisions`, oldest first, with the void's reason) are served behind `positions:read`, an unknown cycle being 404. The cycle list is paged newest first: `limit` is 50 by default, 1 to 200 (`IWheelCycles.DefaultLimit`, `IWheelCycles.MaxLimit`), and the response's `nextCursor`, passed as `cursor`, gives the next page | UC-2 | Built |
| FR-24 | **Put paths read in the background (T-10).** The API's `PutPathJob` reads the daily path of each scanned put once it expired 16 calendar days ago (`PutPathReader.SettleDays`), so the History route reads no market data: one pass at start-up and then every `History__ReadIntervalMinutes` minutes (60 by default, 5 to 1440), each reading at most `History__ReadBatch` puts (100, 1 to 1000); `History__ReadEnabled` false runs none. Each put's path is read once and stored; a read with no bars is tried again a day later, three reads in all (`PutPathReader.MaxReads`). A pass that fails is logged by its exception type, and the next pass tries again | UC-3 | Built |
| FR-25 | **Two themes (D-19).** The header offers Wireframe and Terminal, and Wireframe is the default. The choice is kept in the browser's localStorage under `wheel-strategy-dashboard.theme`, another tab of the same origin follows it, and it is applied before the first paint; a stored value that is not a theme, or storage the browser blocks, leaves Wireframe | UC-1, UC-2, UC-3, UC-4 | Built |
| FR-26 | **Rule sets (D-30).** The user creates, renames and edits a rule set and archives one; nothing deletes a rule set. Each field is validated: name 1–100 characters, unique among rule sets regardless of case, and "Default" only for the Default rule set; days to expiry 0–1,095 with the fewest not above the most; delta above 0, at most 1, the lowest not above the highest; open interest 0–1,000,000; spread 0–1,000% of mid; profit-take above 0, at most 100%; roll at 0–1,095 DTE; stop above 0, at most 100 × premium; every rule is required. An edit saves the rule set's next version and changes none already saved: a scan run, a closed cycle and a backtest run keep the rules they used, an open cycle stays on the version it opened with, and new work takes the newest version. An archived rule set cannot start a new cycle, scan or backtest; what already uses it keeps working. The Default rule set keeps its name and is never archived | UC-2, UC-4 | Built: the rule-set routes behind `rules:write` and the Rules tab; moving an open cycle to a newer version is not built |
| NFR-1 | **API keys (D-15, D-18, D-24).** When a key is configured, every route requires one holding the route's permission (§2), `GET /metrics` included (`metrics:read`, D-24): a missing or unknown key is 401, a key without the permission is 403, and neither response says which keys exist. With no key configured the API serves without one, in every environment, and logs a warning naming the environment. Keys come from the environment through the Options pattern and are compared in constant time. In Development the keys are read from `.env` like every other secret ([`.env.example`](.env.example) lists them empty), and a Prometheus reads its key from a file, never from source (D-24); the API never prints or logs a key. The synthetic provider (UC-5) still runs without an Alpaca key | UC-1, UC-2, UC-3, UC-4, UC-5 | Built |
| NFR-2 | **No secret or personal data in output.** No API key, vendor key or secret, header or token appears in logs, traces, metrics, errors or results; diagnostic output holds no user data; development and tests use synthetic data only | UC-1, UC-2, UC-3, UC-4, UC-5 | Partial: tested for API-key material; the wider diagnostic-log scan is not built |
| NFR-3 | **Resilient provider calls.** Every call to a market-data vendor has a timeout, retries transient failures with jittered backoff and sits behind a circuit breaker; a rate-limit or authentication failure maps to a typed error, and on exhaustion the work degrades deterministically (a partial scan, an unknown value), never to a fabricated value | UC-1, UC-4 | Built |
| NFR-4 | **Exact money, unambiguous time.** Money is `decimal`, never floating point; times are UTC `DateTimeOffset`; every option leg stores underlying, strike, expiry, right, contracts, premium per share, fees and fill time | UC-1, UC-2, UC-3, UC-4 | Built: the data model enforces it, and the routes serve the values as stored |
| NFR-5 | **Deterministic.** The same backtest inputs give the same result, and the synthetic provider gives the same market for the same seed | UC-4, UC-5 | Built: the synthetic market is deterministic, and the same backtest inputs give the same run |
| NFR-6 | **Runs on the maintainer's machine.** Every service runs under [`compose.yaml`](compose.yaml) with its ports published on 127.0.0.1 only; nothing is reachable from the network | UC-1, UC-2, UC-3, UC-4, UC-5 | Built: a test fails on any published port not bound to 127.0.0.1 |
| NFR-7 | **Observable.** The API exposes Prometheus metrics at `GET /metrics`, behind `metrics:read` when a key is configured (NFR-1, D-24), with bounded labels only ([`OBSERVABILITY.md`](OBSERVABILITY.md)) | UC-1, UC-2, UC-3, UC-4, UC-5 | Partial: the endpoint is built; a Prometheus scrape of it is not yet shown |
| NFR-8 | **A scan fits its interval.** A scheduled scan finishes before the next one is due, and a run still going when the next is due is not overlapped by it: that slot is skipped (FR-21). The budget: the 95th percentile of a scheduled scan's duration, the stored run's finish minus its start, is at most **7.5 minutes**, half of the 15-minute interval (FR-4), so a run that retries still fits. It is measured on the synthetic and the Alpaca provider by the method under *Performance baselines* in [`ARCHITECTURE.md`](ARCHITECTURE.md) | UC-1 | Partial |
| NFR-9 | **Charts and contrast for every reader (D-19, D-20).** Every chart (the price ladder, the sparklines, the equity curve, the History rate charts) is drawn with `d3-scale` and `d3-shape` in the theme's colours, with a title, an accessible name and a text alternative that gives its readings; the `SIMULATED` badge and form placeholders keep a contrast of at least 4.5:1 in both themes | UC-1, UC-2, UC-3, UC-4 | Built |

## 5. Out of scope

- **Placing, changing or cancelling orders**, through Alpaca or any broker (FR-18, D-8).
- **Investment advice.** No figure is worded as a recommendation, an edge, a grade or a forecast (FR-19, FR-20).
- **Broker position sync**: positions are entered by hand (FR-8, D-3).
- **Other brokers and data vendors**, for now: Alpaca is the first vendor (FR-16, D-2).
- **The LLM filter**, beyond reserving UC-6 (§3).
- **A buy-and-hold benchmark** for the backtest (FR-15).
- **Index options** (FR-1).
- **Real-time streaming quotes** (OPRA): the scan polls every 15 minutes (FR-4, D-5).
- **Early assignment** in the backtest (FR-14.2).
- **IV rank**: no requirement shows or filters on it, so it is not defined until one does.
- **User accounts, sign-in, SSO and multi-user data separation**: one investor, API keys only (NFR-1, §2).

## Glossary

Figures are per share unless they say otherwise; one option contract covers **100 shares**, and `contracts` is the
number of contracts in a leg.

| Term | Means | Formula |
|---|---|---|
| **Wheel** | The strategy this product supports: sell a cash-secured put; if assigned, hold the shares and sell covered calls until they are called away; start again | — |
| **Wheel cycle** | One pass of the Wheel on one underlying, from its first cash-secured put until it holds no shares and no open option (FR-8.2): the open put expires unassigned or is bought back before any assignment, or the last of the assigned shares are called away or sold | — |
| **Leg** | One recorded option or share event in a cycle: sell CSP, buy to close, roll, expire, assignment, sell covered call, called away, shares sold | — |
| **CSP** (cash-secured put) | Selling a put while holding enough cash to buy the shares at the strike if assigned | collateral = 100 × strike × contracts |
| **Covered call** | Selling a call against shares already held, 100 shares per contract | — |
| **Assignment** | The put buyer exercises: the seller buys 100 × contracts shares at the put's strike. The backtest assigns only at expiry, when the put is in the money (FR-14.2) | shares bought = 100 × contracts |
| **Called away** | The call buyer exercises: the shares are sold at the call's strike, which closes the cycle | proceeds = 100 × call strike × contracts |
| **Roll** | Buying back an open option and selling another on the same underlying, usually later and often at another strike, recorded as one leg | net credit = premium sold − premium paid − fees |
| **Premium** | An option's price per share: received when selling, paid when buying back | credit = premium × 100 × contracts − fees |
| **DTE** (days to expiry) | Calendar days from the as-of date to the option's expiry | DTE = expiry date − as-of date |
| **Delta** | How much the option's price moves for a $1 move in the underlying, from the vendor or computed with Black-Scholes. A put's delta is negative; ranges here are absolute values (0.20–0.30). It is often read as a rough chance of expiring in the money; the dashboard never presents it as a forecast | Black-Scholes put delta = e^(−qT) × (N(d₁) − 1), with dividend yield q and T in years |
| **IV** (implied volatility) | The volatility at which the Black-Scholes price equals the option's observed price: mid, or the bar close in the backtest (FR-13.4) | solve BS(σ) = observed price for σ |
| **Open interest** | The number of contracts of an option series still open at the end of the previous session | — |
| **Mid** | The midpoint of the bid and the ask | mid = (bid + ask) ÷ 2 |
| **Spread %** | The bid-ask spread as a share of mid | spread % = (ask − bid) ÷ mid × 100 |
| **Max profit** | For a sold option, the premium received; the profit-take cutoff fires at X% of it | profit-take when buy-back price ≤ premium × (1 − X%) |
| **Cost basis** (per share) | What the shares cost net of every premium the cycle has collected (puts, calls and rolls, net of fees and buy-backs) | cost basis = assignment strike − (net premium collected in the cycle, in dollars) ÷ (100 × contracts assigned); a cycle whose put was assigned in part spreads every premium over the shares assigned |
| **Breakeven** (per share) | The underlying price at which the cycle neither gains nor loses | before assignment: strike − net premium per share of the contracts still open; after any assignment, even with part of the put still open: the cost basis |
| **Annualized return on capital** | A sold option's premium as a yearly rate on the capital it ties up, premium and capital in dollars, premium being the credit net of fees. For a put the capital is its collateral, 100 × strike × contracts; for a covered call it is the collateral the shares tied up at assignment, 100 × assignment strike × contracts, so a cycle's put and calls are measured on one capital (D-27) | annualized return = premium ÷ capital × 365 ÷ DTE |
| **Cutoff** | One of a rule set's four exit levels: profit-take, roll at N DTE, roll when the strike is tested, stop at M × premium collected (FR-11) | stop when loss > M × premium collected |
| **`LIVE` · `DELAYED` · `SIMULATED`** | A value's freshness: current vendor data, vendor data published late (free Alpaca options data), or the synthetic market (FR-17) | — |
| **Thin sample** | A statistic computed from fewer than 20 observations, flagged as such (FR-20) | n < 20 |
