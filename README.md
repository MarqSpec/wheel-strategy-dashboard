# Wheel Strategy Dashboard

A read-only dashboard for the Wheel options strategy. It scans optionable stocks that fit a cash budget, tracks
Wheel cycles and their exit levels, measures how accurate its own figures have been, and backtests the rules.

It is a single-user application the investor runs on their own machine: an ASP.NET Core API and a React dashboard
under `docker compose`, reading market data from Alpaca or, with no key, a deterministic synthetic market, and
keeping its records in Postgres 17. **Nothing in it can place, change or cancel an order** (D-8), paper included: the
investor trades at their own broker.

> [!NOTE]
> **What is built.** The Scanner, Positions, History, Backtest and Rules tabs and the API routes behind them, API-key
> authentication, the Alpaca and synthetic market-data providers, the data model, and the Wheel math with its one
> shared rule model, all tested. A rule set is created, edited (each edit a new version) and archived on the Rules
> tab; what is still partial is in [`REQUIREMENTS.md`](REQUIREMENTS.md) §4.

## At a glance

**How it fits together**: the browser, the dashboard, the API and Postgres on your machine under `docker compose`,
and the market-data provider. The browser loads the dashboard and calls the API directly, with CORS (D-16).

![Diagram: a browser loads the dashboard; the API, Core, Providers and Postgres 17 run on the investor's machine under docker compose with every port on 127.0.0.1; Providers reads Alpaca market data over HTTPS, or a synthetic market with no key; the browser calls the API directly with the API key, through CORS; nothing places, changes or cancels an order](images/architecture.svg)

**One Wheel cycle**: the steps the dashboard is built around, from a cash-secured put to the shares being called away.

![Diagram: from cash, sell a cash-secured put; if it expires or is bought back, start again; if it is assigned, hold 100 shares per contract and sell covered calls, each expiring or bought back until one is called away, which sells the shares at the call's strike and closes the cycle](images/wheel-cycle.svg)

## Screenshots

Taken from a local run on the synthetic market (`SIMULATED`), with no Alpaca key: every ticker, price and trade
below is generated or made up, and the API key typed into the page is never shown.

**Scanner**: the tickers whose put the cash can secure, the best put for each under the rule set, with the
90-day closes and liquidity sparklines.

![Screenshot: the Scanner tab on the synthetic market, listing two made-up tickers with price, strike, expiry, DTE, delta, premium, collateral, annualized return, open interest, spread and sparklines](images/screenshot-scanner.png)

**Positions**: Wheel cycles recorded by hand, each with its cost basis, breakeven, current price and the four
cutoffs of its rule set, marking the one that has been hit.

![Screenshot: the Positions tab with two open made-up cycles, one with a put open and one holding shares with a covered call open, each showing its levels, cutoffs and legs, and the three closed cycles below them](images/screenshot-positions.png)

**History**: how accurate the dashboard's own figures have been, each with its sample size. A fresh install has
nothing to measure until scanned puts expire and cycles linked to a scan close, as here.

![Screenshot: the History tab on a fresh synthetic install, with its ticker and date filters and the note that there is nothing to measure yet](images/screenshot-history.png)

**Backtest**: a run set up, and its results: the statistics with their sample sizes, the equity curve and the
cycles it traded.

![Screenshot: the Backtest tab showing a completed synthetic run over two made-up tickers, with total and annualized return, max drawdown, ending equity, assignments, an equity curve, every cycle it traded, the assumptions it applied and the list of past runs](images/screenshot-backtest.png)

## Documents

| Document | What it covers |
|---|---|
| [`REQUIREMENTS.md`](REQUIREMENTS.md) | Users and permissions, use cases (`UC-n`), requirements (`FR-n`, `NFR-n`), what is out of scope, the glossary |
| [`ARCHITECTURE.md`](ARCHITECTURE.md) | The system, the projects and how they depend on one another, the major components, the decision log (`D-n`), the threat model (`T-n`) and performance baselines |
| [`INTERFACES.md`](INTERFACES.md) | The Alpaca market-data interface, Postgres, and the HTTP surface the API exposes |
| [`DEPLOYMENT.md`](DEPLOYMENT.md) | Configuration, first run, images, deploying, rolling back and versioning |
| [`OBSERVABILITY.md`](OBSERVABILITY.md) | What each service exposes: metrics, health and logs |
| [`CONVENTIONS.md`](CONVENTIONS.md) | The stack, coding and testing standards, configuration, security and versioning rules the code follows |

The code cites these by section (`DEPLOYMENT.md §3`, `CONVENTIONS.md §8.1`) and by ID (`FR-5`, `D-15`).

## Repository layout

| Path | What's there |
|---|---|
| `src/` | The .NET solution (`.slnx`) and its projects, named for the base namespace MarqSpec.WheelStrategyDashboard |
| `src/*.Api/` | The HTTP API: routes, API-key authentication (`Auth/`), configuration, the composition root |
| `src/*.Providers/` | `IMarketDataProvider` and its Alpaca and synthetic adapters |
| `src/*.Core/` | The Wheel math, the rule model, and the EF Core entities and migrations |
| `src/dashboard/` | The React + TypeScript (Vite) dashboard, served by nginx |
| `src/tests/` | The unit and integration test projects (xUnit, FakeItEasy) |
| `scripts/` | `check-versions.sh` (one version everywhere), `run-app-image.sh` (the integration tests against a built image, [`DEPLOYMENT.md`](DEPLOYMENT.md) §5), and their tests in `scripts/tests/`, with `compose-ports.test.sh` (every port on 127.0.0.1 only, NFR-6) |
| [`Dockerfile`](Dockerfile) · [`compose.yaml`](compose.yaml) | The API image, and the local stack with Postgres, published on 127.0.0.1 only |
| `images/` | The diagrams and screenshots in this README |
| [`.env.example`](.env.example) | The names of the variables compose needs; copy it to `.env` |

## Prerequisites

- **Docker** with Compose, for the local stack. Nothing else is needed to run it.
- To build outside a container: the **.NET SDK** pinned in `global.json` (.NET 10), and **Node 24** with
  Corepack, which runs the pnpm version pinned in `package.json`.

## Build, run and test

In short: build with `dotnet build src`, test with `dotnet test src/tests/*.UnitTests` (and the integration tests
with Postgres running), and lint with `pnpm lint` and `dotnet format src/*.slnx --verify-no-changes`. The details
follow.

**With Docker**, the same images that ship:

```bash
cp .env.example .env                            # then set POSTGRES_PASSWORD; compose refuses to start without it. WHEEL_API_KEY is optional (D-18)
docker compose up --build                       # the API, the dashboard and Postgres 17, on 127.0.0.1
docker compose --profile test build unit-tests  # the unit tests, inside the image build
```

The API is on `http://localhost:5080` and the dashboard on `http://localhost:5173`. Positions is the first tab and the default view, so opening the dashboard lands on Positions (`/positions`). The window title is Wheel Strategy Dashboard. Generate the API key with
`openssl rand -hex 32` (at least 32 characters). `ALPACA_KEY_ID` and `ALPACA_SECRET_KEY` are optional: unset, the API
runs on the synthetic market and nothing leaves the machine.

**With the .NET SDK**, from the repository root (in bash, `src/*.Api` names the API project and
`src/tests/*.UnitTests` the unit tests):

```bash
dotnet build src
dotnet test src/tests/*.UnitTests
dotnet test src/tests/*.IntegrationTests   # needs Postgres; starts the API itself, with keys of its own
```

To run the API on its own, a key is optional. With none configured it serves without one (D-18). With one configured, present it:

```bash
export ApiKeys__Keys__0__Name=owner ApiKeys__Keys__0__Group=Owner
export ApiKeys__Keys__0__Key=$(openssl rand -hex 32)
dotnet run --project src/*.Api --urls http://localhost:5080
curl -H "X-Api-Key: $ApiKeys__Keys__0__Key" http://localhost:5080/api/scanner/filter-schema
```

**The dashboard** (a pnpm workspace):

```bash
corepack enable && pnpm install
pnpm --filter dashboard run dev     # http://localhost:5173
```

**Checks:**

```bash
pnpm lint                         # oxlint across the frontends, warnings are errors
pnpm build                        # type-check and production build
pnpm test                         # the dashboard's component tests (Vitest)
dotnet format src/*.slnx --verify-no-changes
bash scripts/check-versions.sh    # every project carries the one version
bash scripts/tests/compose-ports.test.sh  # every published port on 127.0.0.1 only (Python 3 with PyYAML)
```

## API keys

Every route needs an API key in the `X-Api-Key` header holding the route's permission
([`REQUIREMENTS.md`](REQUIREMENTS.md) §2, D-15): no key or an unknown one is 401, a key without the permission 403.
`/metrics` is no exception: it needs a key holding `metrics:read` (D-24), which Prometheus reads from a file. Keys come from the environment (`ApiKeys__Keys__<n>__*`,
[`DEPLOYMENT.md`](DEPLOYMENT.md) §3), are held in memory only as hashes, and are never printed or logged.

## Market data

With no Alpaca key the API uses a seeded synthetic market (`SyntheticMarket__Seed`): the same seed gives the same
market, and every value is labelled `SIMULATED`. With `Alpaca__KeyId` and `Alpaca__SecretKey` set (both or neither),
it reads Alpaca's market-data API; free Alpaca options data is labelled `DELAYED`. Use a **paper-account** key: an
Alpaca key is not scoped to market data ([`ARCHITECTURE.md`](ARCHITECTURE.md) T-2), though this code declares no
order call. The interface is in [`INTERFACES.md`](INTERFACES.md) Interface A.

## Releases

Every project carries one SemVer version, `<Version>` in `Directory.Build.props`, held together by
`scripts/check-versions.sh`. Images are tagged by that version only. How to build, deploy, check and roll back
a release is [`DEPLOYMENT.md`](DEPLOYMENT.md) §5–§13.

## Licence

Copyright (c) 2026 Adam Marquette. Released under the MIT License: see [`LICENSE`](LICENSE).
