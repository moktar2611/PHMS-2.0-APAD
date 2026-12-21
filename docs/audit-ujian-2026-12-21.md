# End-to-end audit and fuzz test, 2026-12-21

Run against `main` at 4e1188e on a fresh dev stack (PostgreSQL/TimescaleDB, Keycloak 26.8, Mosquitto).

## What passed before any change

- `dotnet build` (0 warnings), `dotnet format --verify-no-changes`, vulnerable-package check (none).
- 260 API integration tests.
- CI end-to-end sequence: API smoke test, browser login with TOTP for three roles, demo data for every module,
  `scripts/ujian_e2e_penuh.py` (281 checks). No error lines in the API or portal logs.
- Every non-public API endpoint answers 401 without a token.

## What fuzzing found

Every one of the 308 API routes was called as an administrator and as an operator with a missing or broken JSON body,
strings containing NUL, numbers and dates at their limits, and the same in query values. Every one of the 91 portal
pages was opened with unparseable, NUL, oversized and out-of-range query values.

| # | Finding | Count | Fix |
|---|---------|-------|-----|
| 1 | Missing or broken JSON body, missing required query value, or a query value that is not a date or number answered **500** (and was logged as a server error) | 813 | `Sistem/RalatPermintaanHandler.cs`: 400 (413 for oversized) with the reason |
| 2 | NUL character in a query value or JSON string answered 500 (PostgreSQL error 22021) | 72 | `Sistem/PengesahanInput.cs`: 400 for NUL in path/query; JSON strings with NUL refused |
| 3 | Dates such as 0001-01-01 or 9999-12-31 overflowed date arithmetic (taxi trips, taxi area report, e-hailing routes, driver rewards) | 8 | Query dates must be in 1900-2199, else 400 |
| 4 | `halaman=2147483647` overflowed the page offset (audit, export log, drivers, complaints, users) | 5 | Page number clamped to 1-100000 |
| 5 | Audit log filter with a non-UTC offset (`dari=...-12:00`) answered 500 | 1 | Converted to UTC (also the vehicle track history) |
| 6 | Portal pages failed when a query value could not be parsed (`/pemandu?halaman=abc`, `/dana/laporan?tahun=x`, `/amaran?semua=x`) | 112 | `Pmhs.Web/SemakanPertanyaan.cs`: the bad value is dropped and the page opens with its defaults |
| 7 | Portal pages failed with a bare 500 when the API refused a call (400, 429) | 44 | `/Error` keeps the meaning (400, 403, 404, 429, 502, 504) and explains it in BM/EN |
| 8 | `/Error` was the ASP.NET template ("Development Mode ... ASPNETCORE_ENVIRONMENT") and `/not-found` was in English | - | Both rewritten in BM with English translation, with a help-desk reference |
| 9 | **Production config**: Helm values left `Awam:PercayaPengepalaIpPortal` off although the API is only reached through the portal and Kong, so every citizen shared the portal pod's IP and one bucket of 30 public requests (120 journey-planner requests) a minute | - | `Awam__PercayaPengepalaIpPortal: "true"` in both Helm values files (Kong already strips the header from outside callers) |
| 10 | The public journey planner fetched four reference lists from the API on every page load | - | `Pmhs.Web/RujukanJpCache.cs`: cached 30 s to 2 min and shared; the page still opens if the API is busy |

After the fixes: 0 server errors from both fuzz runs, 271 tests pass and the full end-to-end run passes.

## Regression guards

- `tests/Pmhs.Api.Tests/PengesahanInputTests.cs` walks every registered endpoint with the same malformed inputs and
  fails on any 500, so a new endpoint is covered automatically.
- `scripts/ujian_e2e_penuh.py` section "malformed input" checks the API answers and the portal's handling of bad
  query values and the BM 404 page.

## Not covered here

Flutter apps (no Flutter SDK in the audit sandbox; CI runs `flutter analyze` and `flutter test`), load (k6 workflow),
and container image scanning (CI Trivy job).
