# Observability

What the API exposes for monitoring: Prometheus metrics, health and logs. Section numbers (`§2`) are cited from the
code. Requirement IDs (`FR-n`, `NFR-n`) are in [`REQUIREMENTS.md`](REQUIREMENTS.md) and decisions (`D-n`) and
threats (`T-n`) in [`ARCHITECTURE.md`](ARCHITECTURE.md).

## 1. Scraping

The API serves **`GET /metrics`** in Prometheus format (NFR-7). Any Prometheus can scrape it; the monitoring stack
the system was developed with (Prometheus and Grafana, scraping every 15 s) is not part of this copy. Under
[`compose.yaml`](compose.yaml) the API is published on `127.0.0.1:5080`, so a local scrape target is
`127.0.0.1:5080/metrics`; check it answers with `curl -s http://127.0.0.1:5080/metrics`.

`/metrics` is the one route that answers **without an API key** (`AllowAnonymous`, D-15, T-7), so a scrape
configuration holds no key. Because anyone who reaches the port can read it, every label on it stays bounded.

Staging and production send their metrics nowhere yet, because they are not running environments; where they will
is not decided yet.

## 2. What the API exposes

The API is instrumented with OpenTelemetry and its Prometheus exporter
([`Program.cs`](src/MarqSpec.WheelStrategyDashboard.Api/Program.cs): `AddOpenTelemetry`,
`MapPrometheusScrapingEndpoint`). Its service name is `wheelstrategydashboard.api`.

| Metric | Type | From | Shows |
|---|---|---|---|
| `up` | gauge | Prometheus itself, per scrape | Whether the target answered the scrape |
| `http_server_request_duration_seconds` | histogram | ASP.NET Core instrumentation | Request rate, server error ratio and latency |

**No custom metric is recorded yet**: the API registers ASP.NET Core's instrumentation only. A custom metric (a
scan run's duration or its partial count, for example) is named in snake_case with a
unit suffix. Labels never carry personal data or unbounded values (ids, tickers taken from input, raw paths).

A scan's cadence and duration (FR-4, NFR-8) are not measured yet: they will come from the stored scan runs, not
from request latency.

## 3. Health

The API maps no health-check endpoint of its own. `GET /metrics` answering is the sign it is up, and the one probe
that needs no key; every other route answers 401 to a caller without a key ([`INTERFACES.md`](INTERFACES.md)
D.1). In [`compose.yaml`](compose.yaml) Postgres has a health check (`pg_isready`), and the API starts only once
it passes.

## 4. Logs

The container's stdout carries diagnostics only, through ASP.NET Core's default console logging. No key, secret,
header or token appears in logs, traces, metrics, errors or results (NFR-2); the integration tests scan the API's
output and `/metrics` for key material after serving every authentication outcome.

## 5. Alerts

No alert ships in this copy. The monitoring stack the system was developed with defines two:

| Alert | Fires when | Check | Then |
|---|---|---|---|
| `TargetDown` | The API has answered no scrape for 2 minutes | Is the service running (`docker compose ps`)? Does `curl http://localhost:<port>/metrics` answer? Is the scrape target the service's current address? | Restart or fix the service |
| `HighErrorRate` | More than 5% of requests have answered 5xx for 10 minutes | The service's logs for the failing route; when the error ratio began; the last deploy | Roll back to the previous version if a release caused it ([`DEPLOYMENT.md`](DEPLOYMENT.md)), otherwise fix forward |
