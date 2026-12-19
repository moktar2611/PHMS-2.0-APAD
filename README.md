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
docker compose up -d --wait                                   # PostgreSQL :5432, Keycloak :8080, Mosquitto :1883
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
python3 scripts/simulasi_telematik.py                         # SF-TB demo: overspeed, harsh braking, crash, geofence, fatigue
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
- **Alerts**: overspeed uses the vehicle's limit (its own, else its mode's default, else the
  `amaran.had_laju_tanpa_daftar_kmj` parameter). Since Q2 it must last `amaran.tempoh_laju_berterusan_saat` (10 s)
  before one `LAJU_BERLEBIHAN` alert is raised; see the SF-TB section for the full trigger engine.
- **Map**: the page loads MapLibre GL JS 5.24.2 (vendored in `wwwroot/lib`, BSD-3-Clause) and polls
  `/papan-pemuka/data`, which the portal proxies to the API with the user's token, so the browser never holds it.
  Tiles come from `Peta:UrlJubin`. The default is OpenStreetMap's public server, which is fine for development only;
  production on MyGovCloud needs its own tile server.

Guesses that need APAD confirmation are marked GUESS in the code and screens: role names, vehicle mode codes and
default speed limits, parameter starting values, company ID format, and the 90-day retention of login events.

## Phase 1 Q2: Telematik Berpusat (SF-TB)

| Screen | Path | Who |
|---|---|---|
| Main semula jejak: replay any vehicle's track for a time window, speed chart, alerts on the timeline | `/telematik/main-semula` | all monitoring roles |
| Rakaman hentaman: crash recordings (3 min before, 30 s after), open one manually | `/telematik/rakaman` | monitoring roles; opening needs `pentadbir-sistem`, `pegawai-bppp` or `pegawai-uppl` |
| Zon geofence: draw polygons on the map, type, modes, zone speed limit | `/pentadbiran/zon` | `pentadbir-sistem` |
| Penyedia telematik: register providers, pull URL and interval, last pull status, pull now | `/pentadbiran/penyedia` | `pentadbir-sistem` |

The dashboard map now shows active zones, and each alert links to its playback.

**Three ways in, one pipeline** (`Telematik/PemprosesTelematik.cs`): every channel validates, stores and runs the
trigger engine the same way.

1. **Push (REST)**, `sistem-telematik` service accounts: `POST /api/telematik/kedudukan` (1–1000 fixes),
   `/peristiwa` (1–500 device events such as `HARSH_BRAKING`, `COLLISION`, `SOS`, `DEVICE_TAMPER`) and `/rakaman`
   (device crash samples, up to 7200).
2. **Pull (REST)**, matching the proposal's model where providers host the API: `PerkhidmatanTarik` polls each active
   provider at its own interval with OAuth client credentials (secret from config
   `Telematik:RahsiaPenyedia:<kod>`, never the database). It pages vehicles, positions and events with cursors that
   are committed in the same transaction as the data, then fetches pending crash recordings. A Postgres advisory lock
   keeps two API instances from pulling the same provider.
3. **MQTT** (MQTTnet, MQTT v5): subscribes to `pmhs/telematik/{provider}/{plate}`. Off unless `Mqtt:Hos` is set
   (`appsettings.Development.json` points at the compose broker, which allows anonymous access for development only).

**Trigger engine** (`Telematik/EnjinPencetus.cs`, pure and unit-tested). Per-vehicle state lives in
`telematik.keadaan_kenderaan` and is row-locked, so late or parallel batches stay consistent.

| Alert | Rule |
|---|---|
| `LAJU_BERLEBIHAN` | above the limit for 10 s; a zone's lower limit wins; `KRITIKAL` at limit + `amaran.laju_kritikal_lebih_kmj` (30 km/h) |
| `BREK_KASAR`, `PECUTAN_KASAR`, `BELOKAN_KASAR` | speed change or lateral g between fixes at most 5 s apart (400 / 300 / 400 mg) |
| `HENTAMAN_DISYAKI` | deceleration ≥ 1000 mg, opens a recording from GPS history |
| `HENTAMAN`, `SOS`, `GANGGUAN_PERANTI` | provider events; `COLLISION` opens a recording and fetches the device's samples |
| `MASUK_ZON_LARANGAN`, `KELUAR_ZON_PERMIT` | entering a ban zone or leaving a permit zone, filtered by the zone's modes |
| `KELETIHAN` | driving 240 min without a 30 min stop (or data gap), per vehicle |

All thresholds are ranged parameters on `/pentadbiran/parameter`. Repeat alerts of the same kind stay quiet for
`amaran.tempoh_senyap_peristiwa_saat`.

**Pre-crash playback**: `GET /api/telematik/rakaman/{id}` returns the device's samples when the provider sent them,
otherwise the hub's GPS fixes (`GPS_HUB`), plus alerts in the window and other vehicles within
`rakaman.radius_berdekatan_m` (500 m) as witnesses. `rakaman.saat_sebelum` cannot go below 180 s.

Other monitoring endpoints: `GET /api/telematik/jejak`, `/berdekatan`, `/zon` (GeoJSON), `/rakaman`. Company users
only ever see their own company's vehicles.

**Open-source only**: zones are PostGIS `MultiPolygon` with a GiST index; positions stay in an Apache-2 TimescaleDB
hypertable (no compression or continuous aggregates, which are under the Timescale License).

SF-TB guesses that need APAD confirmation (marked GUESS in code): every threshold above, acceleration samples in g,
the provider pull API shape (`items` / `nextCursor` / `hasMore`), no alert on a vehicle's first fix inside a ban
zone, fatigue counted per vehicle rather than per driver, and who may open a recording.

## Phase 1 Q2: Pangkalan Data Pemandu (SF-PDP) and API integration (SF-API)

Demo data: `python3 scripts/data_demo_pdp.py` (two operators, five drivers whose IC numbers make the agency stubs return
valid, unpaid-summons, failed-screening and suspended-PSV results, assignments, telematics events, a complaint).

| Screen | Path | Who |
|---|---|---|
| Portal awam: announcements, links to complaints | `/awam` | anyone |
| Semakan QR: driver's name, operator, PSV/GDL status, score, safety record, operator rating | `/semak/{kod}` | anyone |
| Buat aduan, semak status aduan | `/awam/aduan`, `/awam/aduan/status` | anyone |
| Pemandu syarikat: register drivers, assign to vehicles, release, print QR card | `/pengendali/pemandu` | `pengendali-syarikat` |
| Carian pemandu (paid), search history | `/pengendali/carian` | `pengendali-syarikat` |
| Bil carian, aduan about the company | `/pengendali/bil`, `/pengendali/aduan` | `pengendali-syarikat` |
| Pangkalan Data Pemandu: list, full profile, refresh agency data | `/pemandu`, `/pemandu/{id}` | APAD roles; editing, QR re-issue and discipline records need `pentadbir-sistem` |
| Aduan awam: triage, close as upheld or not, reply to complainant | `/aduan` | `pentadbir-sistem`, `pegawai-bppp`, `pegawai-uppl` |
| Bil carian pemandu, Pengumuman, Integrasi agensi | `/pentadbiran/bil`, `/pentadbiran/pengumuman`, `/pentadbiran/integrasi` | `pentadbir-sistem` |

How it fits together (`src/Pmhs.Api/Pemandu`, `src/Pmhs.Api/Integrasi`, migration V0004):

- **One driver record per IC number** (`pemandu.pemandu`), with licences from MySIKAP, summonses from PDRM, screening
  status from AADK and APAD discipline notes. Each agency refresh replaces only that agency's rows; if one agency is
  down its old rows stay and the screen says which agency failed. Data older than `pdp.had_umur_data_agensi_jam` is
  refreshed when an operator searches or views its own driver.
- **Driver performance comes from SF-TB.** Operators assign drivers to vehicles (`pemandu.penugasan`, one open
  assignment per driver and per vehicle). Alerts raised on a vehicle during an assignment count against that driver.
  Score = 100 minus weighted alerts, upheld complaints and unpaid summonses (weights are parameters).
- **Paid search** (decided 2026-12-19: monthly postpaid bill). Exact IC only, purpose and declaration required. A match
  costs `pdp.caj_carian_sen`; the same company re-opening the same driver within `pdp.jam_lihat_semula_percuma` is
  free; no match is free. The search log stores the driver found, never the IC typed. After a month ends the
  administrator generates one bill per company and sends it to iSPKP/iGFMAS, then records the receipt.
- **Public module**: the QR card carries a random 128-bit token, not personal data; re-issuing it kills the old card.
  The public page never shows IC, phone or summons details. Complaints get an unguessable reference
  (`ADU-yyMMdd-XXXXXX`); operators see complaints about them without the complainant's contact details.
  Public endpoints are rate limited per visitor IP (`Awam:HadPermintaanSeminit`; the portal passes the IP in
  `X-Pmhs-Ip-Awam`, which the gateway must strip from outside traffic).
- **Agency connectors** (`IMySikap`, `IPdrm`, `IAadk`, `IGerbangBayaran`) are interfaces with **stub**
  implementations only. Every call goes through `PencatatIntegrasi` (timeout `Integrasi:TamatMasaSaat`, one row in
  `integrasi.log_panggilan`, no IC numbers), which feeds the Integrasi agensi page and its "Uji capaian" button.
  `Integrasi:StubGagal` makes a stub fail on purpose for demos and tests.
- **External API v1** for agency systems: `GET /api/luaran/v1/pemandu/{noKp}` and
  `GET /api/luaran/v1/syarikat/{id}/prestasi`, client-credentials tokens with role `sistem-agensi` (dev client
  `pmhs-agensi-ujian`), rate limited per client, every call logged. OpenAPI: `GET /api/openapi/luaran-v1.json`.

SF-PDP guesses that need APAD confirmation (marked GUESS in code and screens): search fee and free re-view window,
score weights and risk bands, which fields the public sees, that an operator cannot take over a driver still
registered to another operator, the complaint categories and status flow, BAT read access to driver profiles, the
`sistem-agensi` role name, and the card design.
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
  announcements. Welcome emails need an SMTP relay; until then the
  administrator hands over the temporary password.
- Forwarded-headers config so the audit trail records the user's IP rather than Kong's once the gateway is in place.
- SF-PDP: real agency connectors (need JPJ/PDRM/AADK/iSPKP specs and access), driver photos (object store), CAPTCHA
  on public forms (e.g. ALTCHA, MIT), encryption of IC numbers at rest, PMHS 1.0 driver data migration, using the
  device's driver id (`kedudukan.pemandu_rujukan`) to attribute alerts automatically.
- SF-TB: driver-level fatigue and the "BOP" item (wait for the driver database, SF-PDP); asking a device to start a
  recording (needs a provider command API); HMAC-signed webhooks (OAuth used instead); per-provider MQTT
  credentials and topic ACLs on the production broker; the map's own tile server.
- Push updates to the dashboard (WebSocket/SSE). The map polls every `Peta:SelangMuatSemulaSaat` seconds (30).
- Push updates to the dashboard (WebSocket/SSE). Screens poll every `papan_pemuka.selang_muat_semula_saat` seconds (30).
