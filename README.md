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

Dev/CI service accounts (client credentials, secrets in `keycloak/realm-pmhs.json`): `pmhs-telematik-ujian`
(pushes positions), `pmhs-pemantau-ujian` (officer), `pmhs-pentadbir-ujian` (administrator, used by the smoke test).

Keycloak admin console: http://localhost:8080/admin (`admin` / `admin-dev-only`).

If `quay.io` is blocked on your network, use the same Keycloak image from Docker Hub:
`PMHS_KEYCLOAK_IMAGE=keycloak/keycloak:26.8 docker compose up -d --wait`.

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

## Phase 1 Q1 (milestone M2): Dashboard and Modul Pentadbiran

| Screen | Path | Who |
|---|---|---|
| Papan Pemuka: KPI cards, live MapLibre map, latest alerts, vehicle status table | `/` | all monitoring roles; company users see only their company |
| Amaran: list and acknowledge alerts | `/amaran` | all monitoring roles |
| Pengguna & akses: create users, roles (RBAC), company link, enable/disable, reset password, reset 2FA | `/pentadbiran/pengguna` | `pentadbir-sistem` |
| Syarikat pengendali, Kenderaan (with speed limits) | `/pentadbiran/syarikat`, `/pentadbiran/kenderaan` | `pentadbir-sistem` |
| Parameter sistem (dashboard and alert thresholds, ranged integers) | `/pentadbiran/parameter` | `pentadbir-sistem` |
| Jejak audit (append-only), Log masuk (Keycloak events), Status sistem | `/pentadbiran/audit`, `/pentadbiran/log-masuk`, `/pentadbiran/status` | `pentadbir-sistem` |

How it fits together:

- **Users stay in Keycloak.** `Pmhs.Api` manages them through the Keycloak Admin REST API as the service account of
  the `pmhs-api-pentadbiran` client, which holds only `view-users`, `query-users`, `manage-users`, `view-events` and
  `view-realm`. Keycloak 26.8 accepts Admin API tokens only when they carry the admin-API audience, so that client
  has the `kc-admin-api` client scope. New users get a 16-character temporary password (shown once to the
  administrator, never stored by PMHS) plus the `UPDATE_PASSWORD` and `CONFIGURE_TOTP` required actions.
- **Guard rails**: only the five human roles can be granted from PMHS; `pengendali-syarikat` needs an active company
  and cannot be combined with an officer role (that would lift the company filter); administrators cannot disable
  themselves or drop their own admin role.
- **Audit**: every change made through PMHS is written to `tadbir.log_audit` in the same transaction as the change
  (database changes) or right after it (Keycloak changes). A trigger rejects UPDATE, DELETE and TRUNCATE on that table.
- **Alerts**: the first rule is overspeed. A fix above the vehicle's limit (its own, else its mode's default, else
  the `amaran.had_laju_tanpa_daftar_kmj` parameter) raises one `LAJU_BERLEBIHAN` alert, then that vehicle stays quiet
  for `amaran.tempoh_senyap_laju_minit`. Harsh events, geofences and fatigue belong to the Q2 trigger engine.
- **Map**: the page loads MapLibre GL JS 5.24.2 (vendored in `wwwroot/lib`, BSD-3-Clause) and polls
  `/papan-pemuka/data`, which the portal proxies to the API with the user's token, so the browser never holds it.
  Tiles come from `Peta:UrlJubin`. The default is OpenStreetMap's public server, which is fine for development only;
  production on MyGovCloud needs its own tile server.

Guesses that need APAD confirmation are marked GUESS in the code and screens: role names, vehicle mode codes and
default speed limits, parameter starting values, single-fix overspeed (no sustain time), company ID format, and the
90-day retention of login events.

## Shared settings (reuse in later modules)

Nothing a business officer may want to change is hardcoded. Later modules plug into the same mechanism:

- **Numeric rules and thresholds**: insert a row in `tadbir.parameter` in the module's migration. The key prefix
  (`dana.`, `pelancongan.`) is the group; add a `tadbir.kumpulan_parameter` row to give the group a name and order.
  `nilai` stays an integer; set `skala` (0 to 4) for decimals, e.g. `skala = 2` stores RM12.50 as 1250. Set
  `pilihan` (`{"0":"Tidak","1":"Ya"}`) for a choice shown as a drop-down. Read with `ParameterSistem.BacaTetapanAsync`
  (`Integer`, `Perpuluhan`, `Ya`) or the older `BacaAsync`. It appears in *Parameter sistem* with no UI work.
- **Code lists and labels**: add a `tadbir.kategori_kod` row and seed `tadbir.senarai_kod`. Use `boleh_tambah = false`
  when the code drives logic (only labels, order and status are editable) and `true` for pure pick-lists. Read with
  `GET /api/rujukan/kod/{kategori}`; show labels in Razor with `<NamaKod Kategori="..." Kod="..." Lalai="..." />`.
  Edited in *Senarai kod*.
- **Vehicle modes**: rows in `teras.mod_kenderaan`, edited in *Mod kenderaan*; inactive modes can't be chosen for new vehicles.
- **Live pages**: put `data-langsung-selang="@selang"` on a root element and `data-langsung="name"` on each block,
  then load `js/langsung.js`. Blocks are refreshed from the same URL at the interval set by
  `papan_pemuka.selang_muat_semula_saat`, pausing while the tab is hidden or the user is typing.

Every change is audited in `tadbir.log_audit`.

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
- SF-ADM items not in M2 yet: backup and restore screens, database maintenance, integration/API supervision,
  announcements, geofence zones (with the Q2 trigger engine). Welcome emails need an SMTP relay; until then the
  administrator hands over the temporary password.
- Forwarded-headers config so the audit trail records the user's IP rather than Kong's once the gateway is in place.
- Push updates to the dashboard (WebSocket/SSE). Screens poll every `papan_pemuka.selang_muat_semula_saat` seconds (30).
