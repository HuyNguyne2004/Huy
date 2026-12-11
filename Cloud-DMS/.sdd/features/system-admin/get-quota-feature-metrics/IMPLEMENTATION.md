# Quota metrics MySQL compatibility correction — 2026-12-06

## Scope and execution record

User reported that GET `/api/admin/quota-requests/metrics` throws `InvalidOperationException: No coercion operator is defined between Nullable<DateTime> and Nullable<TimeSpan>`, including after an empty database reset. The scoped correction addresses that query failure without changing authorization, quota allocation/locking, schema or the response contract.

Plan executed: reproduce with the real Pomelo/MySQL query compiler; keep SQL filtering and timestamp-only projection; calculate elapsed durations after materialization; verify empty/populated/date-filtered results and build the API. No deployment, live database changes, dependency updates or commits are included.

## Cause and implemented behavior

`GetQuotaFeatureMetricsQueryHandler` projected `(DecidedAt.Value - CreatedAt).Ticks` inside an EF query. Pomelo fails while compiling that expression, before reading any rows. An empty database therefore encounters the same failure. EF InMemory tests did not exercise this provider-specific translation.

The decided-request query now filters dates and non-null `DecidedAt` in SQL and selects only `CreatedAt`/`DecidedAt`. It then calculates the average duration in hours using .NET DateTime subtraction. Status counts and failed-provisioning counts retain their existing queries. This avoids introducing MySQL-specific functions or dependencies into Application.

Contract retained:

- SystemAdmin policy `system.manage` protects the endpoint; this correction adds no feature-gate bypass or permission change.
- Optional from/to dates filter request `CreatedAt`, inclusively, for both status counts and the average.
- Only requests with `DecidedAt` contribute to the average. Fractional hours are retained.
- No decided rows produce `averageProcessingTimeHours: null`; empty request data produce zero status counts.
- Failed-provisioning account count reflects current users and is independent of the request date range. It can remain nonzero when there are no requests.
- No file/folder/storage or quota-locking mutation occurs.

## Verification

- Added `GetQuotaFeatureMetricsMySqlQueryTests`: real Pomelo/MySQL 8.4 compilation and result materialization, using suppressed connections and controlled command readers. Tests cover empty and decided data, with and without date filters. Before the fix, the empty cases reproduced the exact nullable DateTime/TimeSpan coercion exception.
- Extended `GetQuotaFeatureMetricsQueryHandlerTests`: empty database; inclusive CreatedAt boundaries; excluded rows; fractional-hour averages; empty filtered ranges. Existing status/undecided/failed-provisioning tests remain.
- Command: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --no-restore --filter 'FullyQualifiedName~GetQuotaFeatureMetrics' --logger 'console;verbosity=normal'` — 10 passed, 0 failed.
- API verification command: `dotnet build src/CleanArchCqrs.API/CleanArchCqrs.API.csproj --configuration Release --no-restore --disable-build-servers -m:1 -p:UseSharedCompilation=false` — passed, 0 errors; 15 existing warnings in other components.

These are local automated checks. The MySQL-provider tests execute the real query compiler/materializer, but suppress actual database I/O; they are not a live MySQL endpoint test. The query still retrieves all matching decided timestamp pairs, as the earlier implementation retrieved all matching durations; server-side aggregation/streaming optimization is outside this correction. No database migration or reset is required.
