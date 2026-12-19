# PMHS 2.0

Skeleton for the PMHS 2.0 hub (APAD). One stack, open source only, aimed at MyGovCloud@PDSA:

| Layer | Choice |
|---|---|
| Portal | Blazor Web App (.NET 10, static server rendering for now) |
| API | ASP.NET Core minimal APIs (.NET 10) |
| Identity | Keycloak 26: OIDC, realm roles (RBAC), mandatory TOTP 2FA |
| Database | PostgreSQL 17 + PostGIS + TimescaleDB |
| Migrations | Plain SQL in `src/Pmhs.Api/Migrations`, applied by DbUp |
| CI | GitHub Actions: build, format, vulnerable-package check, integration tests, end-to-end login, image build |

## Run locally

Needs Docker, the .NET 10 SDK and Python 3.

```bash
docker compose up -d --wait                                   # PostgreSQL :5432, Keycloak :8080
dotnet run --project src/Pmhs.Api --launch-profile http       # API    http://localhost:5100
dotnet run --project src/Pmhs.Web --launch-profile http       # Portal http://localhost:5200
```

Open http://localhost:5200 and sign in with a seeded user. All passwords are `Pmhs#Dev2026!`.
The first sign-in makes you enrol an authenticator app (FreeOTP, Google or Microsoft Authenticator).

| User | Role | Sees |
|---|---|---|
| `pentadbir` | `pentadbir-sistem` | everything, plus `/api/pentadbiran/*` |
| `bppp1` | `pegawai-bppp` | every company's vehicles |
| `operator1` | `pengendali-syarikat`, `syarikat_id=SYK001` | only SYK001 vehicles |

Keycloak admin console: http://localhost:8080/admin (`admin` / `admin-dev-only`).

Push some sample positions so the dashboard has data:

```bash
scripts/ujian_asap_api.sh
```

## Tests

```bash
dotnet test                                                   # unit + integration (Testcontainers starts its own database)
scripts/ujian_asap_api.sh                                     # API smoke test against the running stack
python3 scripts/ujian_log_masuk.py operator1 'Pmhs#Dev2026!' WXY1234 BKK9   # browser login with 2FA (fresh realm only)
```

`docker compose down -v` resets Keycloak and the database, which the login test needs because it enrols TOTP.

## Security model

- **Login**: authorization code + PKCE through Keycloak. The realm's browser flow (`pmhs-browser`) makes the OTP step
  REQUIRED for every user, so 2FA cannot be skipped by forgetting a required action.
- **Password and lockout**: 12+ characters with mixed classes, history of 5, brute-force lockout after 5 failures.
- **RBAC**: realm roles arrive in a flat `roles` claim. API policies live in `src/Pmhs.Api/Auth/Peranan.cs`.
- **Company data**: users with `pengendali-syarikat` only get rows for the `syarikat_id` on their Keycloak profile.
  Only administrators can change that attribute.
- **Machine access**: telematics providers use client-credentials service accounts with the `sistem-telematik` role.
  Clients ending in `-ujian` and all secrets in this repo are for development and CI only and must not reach production.

## Not done yet

- Production config: secrets from OpenBao, TLS, Kong in front of the API, Helm charts.
- Token refresh in the portal (the cookie currently expires with the Keycloak idle timeout, 30 minutes).
- PostgreSQL row-level security as a second line behind the API's company filter.
- Malay translations for Keycloak's login pages (Keycloak ships no `ms` bundle).
