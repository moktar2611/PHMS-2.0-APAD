# Semakan keselamatan dan ujian hujung ke hujung, selepas gabungan PR 1 hingga 7

Date: 2026-12-19. Scope: `main` after PRs 1 to 7 were merged (API, portal, Keycloak realm, compose, MQTT, Flutter apps).

## How it was checked

- `dotnet test`: 157 unit and integration tests (150 before plus 7 new security tests), all pass.
- `scripts/ujian_asap_api.sh` and the three browser login tests (TOTP enrolment, wrong OTP, re-login), pass.
- All five demo data scripts run in order on a fresh stack.
- New `scripts/ujian_e2e_penuh.py` (now in CI): signs in `pentadbir`, `bppp1` and `operator1` through Keycloak with TOTP
  and opens all 49 portal pages plus 7 detail pages each, 5 public pages anonymously, then tries to read and change
  another company's records with an operator token, and checks driver-app token scope. 198 checks pass.
- Code read: every endpoint's authorization policy, the company filter on records, SQL building (all parameterised,
  no string-built SQL from input), the Keycloak realm export, compose, appsettings and the portal pipeline.

## Fixed in this PR

| # | Finding | Severity | Fix |
|---|---|---|---|
| 1 | Bus routes, route detail and GTFS pages returned **500 for BPPP officers and operators**: they called the admin-only `/api/pentadbiran/kategori-permit` (moved there in PR 5). | Bug (high: pages unusable) | New read-only `GET /api/rujukan/kategori-permit` for monitoring roles; editing stays admin-only. |
| 2 | **Any user could sign in through the driver app's public client** and get a token with full staff roles (verified: `pentadbir` got `pentadbir-sistem` and could call `/api/pentadbiran/*`). The client also allows `http://localhost:5300/*` redirects. | High | API keeps only `pemandu` (and drops `syarikat_id`) on tokens from `Keycloak:KlienAplikasiPemandu`. |
| 3 | **Dev secrets and insecure defaults in the base `appsettings.json`** of API and portal (Keycloak admin client secret, portal client secret, DB password, `RequireHttpsMetadata=false`, trusting `X-Pmhs-Ip-Awam`). A production container would have run with them silently. | High | Moved to `appsettings.Development.json`. Outside Development both apps refuse to start with dev values, plain-HTTP Keycloak metadata, or an MQTT broker without TLS and credentials. |
| 4 | Public rate limit could be bypassed by sending a fake `X-Pmhs-Ip-Awam` header when the API is reachable directly (trusted by default). | Medium | Default off; on only in Development. Turn it on in production only when the API is reachable from the portal/Kong alone. |
| 5 | **GTFS import zip bomb**: an operator could upload a 50 MB zip that expands to many GB in memory and stop the API. | Medium | Unzipped content capped at 300 MB, read with a bounded reader. |
| 6 | Portal auth cookie was not `Secure` behind a TLS-terminating proxy, and no forwarded-headers support (OIDC redirect would be `http://`). | Medium | Cookie `Secure` + `HttpOnly` outside Development; opt-in forwarded headers with a trusted-proxy list. |
| 7 | No browser security headers (clickjacking, MIME sniffing). | Low | nosniff, `X-Frame-Options: DENY`, CSP `frame-ancestors 'none'; object-src 'none'; base-uri 'self'`, Referrer-Policy, Permissions-Policy; API sends nosniff and `no-referrer`. |
| 8 | MQTT: PMHS trusts the provider code in the topic, and the only broker config allows anonymous access. | Medium (prod) | Production example config with TLS, no anonymous access, and an ACL that lets each provider publish only under its own code. |

## Checked and fine

- Every API route needs a token except health, the three public OpenAPI documents, the Journey Planner open API, GTFS
  feeds and the public portal endpoints (QR check, complaints, ratings), which are rate limited.
- Company isolation holds on every list and record tried (bus trips, fund claims, SOS, readiness, deliveries, taxi
  trips, alerts, driver cards and messages): another company's record gives 404, including writes (cancel trip,
  recalculate and submit claim).
- Mandatory TOTP is in the browser flow itself; password policy, brute-force lockout, 5-minute access tokens;
  `syarikat_id` is admin-editable only; usernames (driver IC) cannot be changed by users.
- Audit log is append-only (trigger). SQL is parameterised throughout. CI fails on vulnerable NuGet packages.

## Open items (need a decision or production work)

1. **Production Keycloak realm**: build it separately from `keycloak/realm-pmhs.json`. Drop every `*-ujian` client
   (one has `pentadbir-sistem` through client credentials, i.e. admin without 2FA), the localhost redirect URIs and all
   seeded users; set `sslRequired: all`.
2. **Operators can create shared bus stops through GTFS import**, although stop editing is otherwise admin/BPPP only.
   APAD to decide whether imported stops should wait for BPPP approval.
3. ~~**Full Content Security Policy**~~ (done 2026-12-20: `script-src 'self'` with no inline scripts or handlers, tile
   host and Keycloak taken from config, `Keselamatan:CspLaporSahaja` for a report-only trial).
4. ~~CAPTCHA on public complaint/rating forms~~ (done 2026-12-20: proof-of-work check, `captcha.*`), ~~IC encryption at
   rest~~ (done 2026-12-20: V0020, pgcrypto + HMAC index, secret `Kripto:KunciKp`), ~~PostgreSQL row-level security as a second line
   behind the API filter~~ (done 2026-12-20: V0023, role `pmhs_pengendali`, see docs/operasi.md), ~~API gateway (Kong) rate
   limits and mTLS for agency/provider clients~~ (done 2026-12-20: `deploy/kong/kong.yml`, compose profile `gateway`).
5. API audit IP behind Kong (forwarded headers for the API, like the portal now has).
