# PMHS 2.0

Skeleton for the PMHS 2.0 hub (APAD). One stack, open source only, aimed at MyGovCloud@PDSA:

| Layer | Choice |
|---|---|
| Portal | Blazor Web App (.NET 11, static server rendering for now) |
| API | ASP.NET Core minimal APIs (.NET 11) |
| Identity | Keycloak 26: OIDC, realm roles (RBAC), mandatory TOTP 2FA |
| Database | PostgreSQL 18 + PostGIS + TimescaleDB |
| Migrations | Plain SQL in `src/Pmhs.Api/Migrations`, applied by DbUp |
| CI | GitHub Actions: build, format, vulnerable-package check, integration tests, end-to-end login, image build |

## Run locally

Needs Docker, the .NET 11 SDK and Python 3.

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
`PMHS_KEYCLOAK_IMAGE=keycloak/keycloak:26.8.4 docker compose up -d --wait`.

**Databases created before the PostgreSQL 18 upgrade** live in the old volumes (`pgdata`, `kcdata`). Copy them once, with the
API and portal stopped: `docker compose down` (without `-v`), then `scripts/sandaran/naik_taraf_pg.sh`, then
`docker compose up -d --wait`. The script compares the row count of every table and leaves the old volumes untouched.
Skip it to start with an empty database.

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
python3 scripts/ujian_e2e_penuh.py                            # after the 5 data_demo_* scripts: every portal page per role,
                                                              # company isolation, driver-app token scope (resets TOTP itself)
npm install --no-save playwright@1 && npx playwright install chromium   # once
node scripts/pelayar/ujian_pelayar.mjs                        # real browser: maps after clicking, phone menu and width, script errors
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
- **Map**: the page loads MapLibre GL JS 6 (vendored in `wwwroot/lib` by `scripts/bina_maplibre.sh`, BSD-3-Clause) and polls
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

## Phase 1 Q3: Mod Bas (SF-BAS) and Mod Barangan (SF-BRG)

Migration `V0005` adds schemas `bas` and `barangan`, permit categories (`teras.kategori_permit`: BE, BJ, BS, BB, BF,
BOD for buses, LA, LC for goods), vehicle permit/capacity/BTM/BDM/PUSPAKOM fields, and time/weight/dangerous-goods
rules on geofence zones.

| Screen | Path | Who edits |
|---|---|---|
| Daily trips with planned vs actual, lateness, stops visited, km, passengers | `/bas/perjalanan`, `/bas/perjalanan/{id}` | admin, BPPP, operator (own company) |
| Routes, stop sequence, BOP timetable (Borang Operasi Perkhidmatan) | `/bas/laluan`, `/bas/laluan/{id}` | admin, BPPP, operator (own company) |
| Shared stops and terminals (map click to place) | `/bas/hentian` | admin, BPPP |
| Monthly service compliance per route (data for ISBSF/SBST in Phase 2) | `/bas/pematuhan` | read only |
| GTFS static + GTFS-Realtime downloads, operator GTFS import | `/bas/gtfs` | import: admin, BPPP, operator |
| Goods deliveries: overload check, live ETA, start/arrive/cancel | `/barangan/penghantaran` | admin, BPPP, operator (own company) |
| Permit and PUSPAKOM status of bus and goods vehicles | `/barangan/pematuhan` | PUSPAKOM refresh: admin, BPPP |

How it works:

- **Trips** are generated from the BOP for today and tomorrow every minute (`PerkhidmatanOperasi`, setting
  `ModBas:SelangSaat`). Each trip is evaluated from telematics fixes (`PenilaiPerjalanan`, pure logic, unit tested):
  departure = leaving the first stop's radius, stops matched in order, punctuality, compliance, route deviation and
  actual km. Alerts go into the existing alert table: `LEWAT_BERTOLAK`, `PERJALANAN_TIDAK_DIJALANKAN`,
  `SISIHAN_LALUAN`, `HENTIAN_DILANGKAU`. The driver is taken from the driver database's vehicle assignment at departure.
- **Passengers and fares** come from ticket machines (`POST /api/bas/penumpang`, role `sistem-telematik`) or are typed in.
  With planned/run trips and actual km per route, this is what the ISBSF/SBST fund calculation needs later.
- **GTFS**: `/api/bas/gtfs.zip`, `/api/bas/gtfs-rt/kedudukan-kenderaan`, `/api/bas/gtfs-rt/kemas-kini-perjalanan`
  (protobuf, or `?format=json`) are public and rate limited. Bindings are generated from the vendored Apache-2.0
  `gtfs-realtime.proto` with Google.Protobuf.
- **Deliveries** start and end automatically when the lorry leaves the origin / enters the destination radius. ETA is
  recalculated every minute; `LEBIH_MUATAN` (BTM + load > BDM) and `LEWAT_TIBA` alerts. Dangerous-goods deliveries
  make the lorry subject to zones marked "muatan berbahaya sahaja".
- **Goods zones**: a zone can apply only above a BDM, only to dangerous goods, in a daily time window (may wrap
  midnight), on chosen weekdays and between dates (`telematik.zon_berkuat_kuasa`, Malaysia time).
- **Documents**: `PUSPAKOM_TAMAT` / `PERMIT_TAMAT` alerts once a day when a vehicle with an expired or failed
  document is moving. PUSPAKOM is a **STUB** (`StubPuspakom`, plate last digit: 0 no record, 1 expired, 2 failed).

Demo: `python3 scripts/data_demo_bas_brg.py` after `scripts/data_demo_pdp.py` (fresh database; results appear after
about a minute). Screenshots: `bas-*.png`, `brg-*.png` in the project's screenshot folder.

GUESSes to confirm with APAD: meaning of the permit codes; parameters `bas.*`, `brg.*`, `dokumen.hari_amaran_tamat`
(on time = 1 min early to 5 min late, not run after 30 min, compliant = 90% of stops, deviation 300 m for 3 min,
arrival radius 300 m, ETA road factor 1.3 and 60 km/h fallback, late arrival 30 min, 30-day expiry warning); stop
radius 50 m (terminal 150 m); stops kept centrally by APAD; operators can't edit other operators' routes; a planned
dangerous-goods delivery counts as on board from 1 h before to 12 h after its planned departure; cancelled trips with
a reason are not "not run"; GTFS import uses the most common stop pattern per route and direction.

## Phase 2 Q1: Pengiraan Dana ISBSF/SBST and Mod Pelancongan (PEL)

Migration `V0006` adds schemas `dana` and `pelancongan`, the mode `KERETA_PELANCONGAN`, permit categories BP (bas
persiaran) and TPP (teksi/kereta sewa pelancongan), and fund/TOBTAB parameters.

| Screen | Path | Who edits |
|---|---|---|
| Monthly fund claims: generate, filter, totals | `/dana/tuntutan` | generate: admin, BPPP, operator (own company) |
| Claim detail: calculation, per-route table, trip lines, disputes, status history, CSV | `/dana/tuntutan/{id}` | see workflow below |
| Fund contracts (SBST / ISBSF, rate per km, targets, routes, monthly cap) | `/dana/kontrak` | admin, BPPP |
| Fund report by month, scheme and company | `/dana/laporan` | read only |
| Tourism vehicle repository: TOBTAB, driver + PSV, live GPS, permit, PUSPAKOM, today's alerts | `/pelancongan` | read only |
| TOBTAB licences per company, MOTAC check | `/pelancongan/tobtab` | admin, BPPP |
| Notices to operators / MOTAC, operator acknowledges | `/pelancongan/notifikasi` | send: admin, BPPP; acknowledge: operator |

How the fund claim works (`PengiraDana`, pure logic, unit tested):

- A claim is one contract for one finished month. It is only allowed when every trip on the contract's routes has
  been evaluated. Lines are built from `bas.perjalanan`.
- A trip is paid at its **planned km** x the contract rate when it ran and was compliant, or when a dispute on it was
  accepted. Cancelled trips earn nothing and draw no penalty.
- Punctuality and compliance are measured over run + not-run trips. Shortfall below the contract target costs
  `dana.penalti_tepat_masa_bp` / `dana.penalti_patuh_bp` basis points of the base per point, capped together at
  `dana.penalti_kpi_maks_peratus` of the base. Each not-run trip costs `dana.penalti_tidak_dijalankan_sen`.
- SBST (gross cost) nets the farebox by default; ISBSF does not. Result floored at 0, then the monthly cap.
- Workflow: DRAF -> DIHANTAR (operator or APAD; terms and parameters frozen) -> DISAHKAN (BPPP) -> DILULUSKAN (a
  different officer: maker-checker) -> DIBAYAR (payment reference). APAD can send back (DIKEMBALIKAN) with a note.
  Operators can dispute a trip line; an accepted dispute recalculates the claim.

Mod Pelancongan:

- A tourism vehicle has permit category BP/TPP (or mode BAS_PERSIARAN/KERETA_PELANCONGAN with no category).
- TOBTAB licences are checked with MOTAC hourly and on save. MOTAC is a **STUB** (`StubMotac`, licence last digit:
  0 no record, 1 expired, 2 suspended). A tourism vehicle moving without a valid licence raises `TOBTAB_TIDAK_SAH`.
- Overspeed, fatigue and "out of permit zone" (`KELUAR_ZON_PERMIT`, geofence zones of type Permit) come from the
  existing trigger engine.

Demo: `python3 scripts/data_demo_dana_pel.py` after the PDP and Bas/Barangan demo scripts. It **writes last month's
trips straight into the database** (env `PMHS_DB`) so there is something to claim: demo only, never on real data.
Screenshots: `dana-*.png`, `pel-*.png`.

Settings APAD can change without a release (migration `V0007`):

- **Per contract** (`/dana/kontrak`): km basis (planned BOP km, measured km, or the lower of the two), on-time and
  compliance targets, farebox netting, monthly cap, and its own penalty rates. Blank fields follow the system parameters.
- **System parameters** (`/pentadbiran/parameter`): `dana.penalti_*` (default penalties), `dana.sasaran_*_lalai`
  (default targets), `dana.tolak_tambang_sbst` / `_isbsf` (default farebox netting per scheme), `dana.pegawai_berbeza`
  (maker-checker on/off), `pel.semak_tobtab_jam`. A submitted claim keeps the terms and penalties it was calculated with.
- **Permit categories** (`/pentadbiran/kategori-permit`, administrators): code, name, group (Bas, Barangan, Pelancongan)
  and mode. A vehicle counts as a tourism vehicle because its category is in the Pelancongan group, so new tourism
  classes need no code change. Vehicle modes are edited in *Mod kenderaan* (shared settings).
- Uses the shared settings mechanism: parameter groups `dana` and `pel`, Ya/Tidak choices, the not-run penalty shown in
  RM, and editable labels in *Senarai kod* for claim statuses (`status_tuntutan_dana`), line reasons
  (`sebab_baris_dana`), TOBTAB statuses (`status_tobtab`) and the `TOBTAB_TIDAK_SAH` alert.

GUESSes to confirm with APAD (now only the starting values): paid on planned km, farebox netted for SBST, penalty 50 bp
per point, 10% KPI cap, RM50 per not-run trip, targets 90% / 95%, maker-checker on, one claim per contract per month,
claim number format, TOBTAB licence held per company (not per vehicle), MOTAC check every 24 h, the permit codes. Not
done: a state (negeri) filter on the repository (no state boundaries stored yet), real MOTAC connector, payment link to
iGFMAS.

## Phase 2 Q2: Mod Teksi & Kereta Sewa (SF-TEK) and Mod E-Hailing (SF-EH)

Migration `V0008` adds schemas `teksi` and `ehailing`, state/district boundaries (`teras.kawasan`, PostGIS
MultiPolygon, function `teras.kawasan_bagi(lon, lat)`), permit categories TB, TE, TLT (taxi), KS, KSPS (hire car) and
EH (e-hailing vehicle), taxi tariffs and `tek.*` / `eh.*` parameters.

| Screen | Path | Who edits |
|---|---|---|
| Taxi and hire-car repository: permit, driver + PSV, live GPS, today's alerts | `/teksi` | read only |
| Taxi trips: meter vs GPS distance, fare vs tariff, flags, route map | `/teksi/perjalanan` | read only |
| Tariffs per category (and per state), fare calculator | `/teksi/tarif` | admin, BPPP |
| GPS records and trips per state / district, boundary import (GeoJSON) | `/teksi/kawasan` | import: admin |
| Notices to operators, operator acknowledges | `/teksi/notifikasi` | send: admin, BPPP; acknowledge: operator |
| E-hailing drivers, vehicles and eVP, per platform | `/ehailing` | read only (data comes from the platforms) |
| E-hailing trips with route | `/ehailing/perjalanan` | read only |
| Platform integration status (last data, 24 h counts, errors), register a platform | `/ehailing/platform` | register: admin |

How it works:

- **Taxi meter trips** arrive through the telematics provider (`POST /api/teksi/perjalanan`, role `sistem-telematik`).
  Each trip gets a GPS distance from the vehicle's track in the hub, the expected fare from the tariff
  (`KalkulatorTambang`: flag fall + km after the included km + waiting minutes + night surcharge), the state and district
  at start and end, and the driver (IC on the trip, else the open assignment). Flags: `TAMBANG_BERLEBIHAN` (fare more
  than `tek.toleransi_tambang_peratus` above the tariff), `JARAK_TIDAK_SEPADAN` (meter km vs GPS km beyond
  `tek.toleransi_jarak_peratus` and `tek.toleransi_jarak_minimum_m`), `PEMANDU_TIDAK_SAH` (PSV not valid on the trip
  date). Hire cars (KS/KSPS) get no tariff check.
- **E-hailing platform API v1** (`/api/ehailing/v1`, OpenAPI `/api/openapi/ehailing-v1.json`): each platform (EHO)
  has its own OAuth client with role `sistem-ehailing`, linked to its company by an administrator. It pushes driver,
  vehicle and eVP profiles (`/pemandu`), live positions (`/kedudukan`, into the same trigger engine as telematics) and
  completed hires with route, distance and fare (`/perjalanan`). Driver agency data (PSV, AADK, PDRM) is refreshed
  through the existing SF-PDP connectors. `EVP_TIDAK_SAH` is raised on a trip and once a day per vehicle by the document
  check. PSV and eVP alerts do **not** lower the driver score (decision of 19/12/2026).
- **Settings APAD can change without a release**: `tek.*` and `eh.*` parameters (fare and distance tolerances, night
  surcharge hours, eVP warning days) appear under their own groups in Parameter sistem; tariffs are edited at
  `/teksi/tarif`; taxi, hire-car and e-hailing permit categories are master data (groups TEKSI and EHAILING at
  `/pentadbiran/kategori-permit`); the code lists `kaedah_bayaran` (codes can be added, and trip intake accepts any active
  code), `status_evp`, `status_pendaftaran_eh` and the four new alert labels are edited in Senarai kod.
  Further guessed rules are parameters too: alert level of each new alert type (`tek.tahap_*`, `eh.tahap_evp_tidak_sah`),
  fare rounding unit (`tek.bundar_tambang_sen`), whether an e-hailing trip by an unknown driver is flagged
  (`eh.pemandu_wajib_dikenali`), whether a platform may register a vehicle owned by another company
  (`eh.kenderaan_syarikat_lain`), agency checks per upload (`eh.maks_semakan_agensi`), oldest/longest trip accepted
  (`tek.hari_maks_lewat`, `tek.jam_maks_perjalanan`) and report/export date ranges (`tek.hari_maks_laporan`,
  `eh.hari_maks_eksport_laluan`). A category with no tariff row (e.g. hire cars) simply gets no fare check; add a
  tariff at `/teksi/tarif` to switch it on.
- **Areas**: the report counts trips by start location and GPS fixes inside each boundary. The bundled boundaries are
  DEMO boxes only; import official ones as a GeoJSON FeatureCollection (properties `kod`, `jenis`, `nama`, `negeri`).

Demo: `python3 scripts/data_demo_teksi_eh.py` (works on a fresh database). It loads DEMO boundaries, two taxi/hire-car
companies with GPS tracks and meter trips (one overcharged, one meter distance mismatch, one driver with an expired PSV),
registers two e-hailing platforms and runs `scripts/simulasi_ehailing.py`, which plays a platform: five drivers (eVP
expired, suspended, expiring soon; one PSV expired), positions and seven hires. `simulasi_ehailing.py --ulang 30` keeps
sending positions. Screenshots: `tek-*.png`, `eh-*.png`.

GUESSes to confirm with APAD: permit codes; tariff values (SPAD 2015 Klang Valley rates: TB RM3.00 + RM1.25/km after
1 km + 42 sen/min, TE RM6.00 + RM2.50/km + 50 sen/min, +50% from 00:00 to 06:00) and rounding up to the next sen;
tolerances (10% fare, 25% / 1 km distance); eVP reported by the platform rather than read from iSPKP; one eVP per
vehicle; platforms push (not PMHS pulling); the vehicle stays with the first company that registers it; role name
`sistem-ehailing`; boundary source (JUPEM / PLANMalaysia). Not done: official boundaries, real iSPKP eVP check, pull
mode for platforms, airport coupon (TLT) fares, self-drive rental (KSPS) contracts.

## Phase 2 Q3: Journey Planner and mobile apps

Migration `V0009` adds schemas `jp` (places `jp.poi`, travel notices `jp.notis`) and `apl` (driver app: signed daily
checks, SOS, messages, reward points), `bas.hentian.mesra_oku`, parameter groups **Journey Planner** (`jp.*`) and
**Aplikasi pemandu** (`apl.*`), code lists and the realm role `pemandu` with the public client `pmhs-aplikasi-pemandu`.

| Screen | Path | Who |
|---|---|---|
| Public journey planner (BM/EN, text size, high contrast, "my location", taxi estimate, notices, map) | `/perancang` | anyone, no login |
| Stop departure board with live ETA, nearby stops, wheelchair access | `/perancang/hentian` | anyone |
| Trip timeline, stop by stop | `/perancang/perjalanan/{id}` | anyone |
| Places (POI) and travel notices | `/perancang/urus` | admin, BPPP |
| Driver app oversight: readiness today, signed checks (with signature), SOS (handle), messages, points | `/aplikasi-pemandu` | admin, officers; operator for own company |

APIs:

- **Journey Planner API v1** `/api/jp/v1` (anonymous, rate limited by `Awam:HadJpSeminit`, OpenAPI
  `/api/openapi/jp-v1.json`): `cari`, `mod`, `hentian/utama`, `hentian/berdekatan`, `hentian/{kod}/ketibaan`,
  `perancang`, `perjalanan/{id}`, `notis`, `status`. The planner (`PerancangPerjalanan`, pure, unit tested) is a
  round-based (RAPTOR-style) search over today's and tomorrow's trips generated from the BOP, with walking to/from and
  between stops; ETA = schedule + the bus's last observed delay (same rule as GTFS-RT). Taxi estimates reuse the
  Phase 2 Q2 tariff calculator. Which modes appear is the code list `mod_awam_jp`.
- **Driver app API v1** `/api/aplikasi-pemandu/v1` (role `pemandu`; the Keycloak username is the driver's 12-digit
  IC and must exist in the driver database): `saya`, `tetapan`, `tugasan`, `semakan/item`, `semakan`, `sos`,
  `mesej`, `mesej/dibaca`, `kemudahan` (places + goods restricted zones), `ganjaran`. Every POST carries a client UUID,
  so the offline queue can resend safely. Checks store the PNG signature and a SHA-256 hash of the signed content; a
  failed vehicle check raises `SEMAKAN_KENDERAAN_GAGAL`, and `TANPA_SEMAKAN_HARIAN` is raised when a driver with a trip
  today has not checked in. SOS creates a KRITIKAL alert and an incident record (`punca = APLIKASI`).
- **Points** (job `PerkhidmatanAplikasi`): complete daily checks, an alert-free day (alert types in code list
  `jenis_amaran_ganjaran`, only for drivers above `apl.skor_minimum_ganjaran`), on-time trips. All values are `apl.*`.

Mobile apps (Flutter, `mobile/`, see `mobile/README.md`): `pmhs_awam` (public: planner, departures, nearby,
notices, complaint with QR scan) and `pmhs_pemandu` (driver: home with licence/score/points/assignments, daily check
with handwritten signature, SOS on every screen with one confirmation, messages, nearby facilities map, offline queue,
sign-in through Keycloak with PKCE and OTP), sharing `pmhs_teras`. Both are BM/EN with larger text and high contrast.

Settings APAD can change without a release: walking distance/speed/detour, transfer radius and minimum time, max
transfers, search window, number of suggestions, board window, "late" threshold, nearby radius, live-data age, taxi
estimate on/off and road factor/speed (`jp.*`); facilities radius, signature size, offline age, alert on/off and level
for failed/missing checks, points per reason, minimum score for points (`apl.*`); checklist items, POI categories and
driver facility categories, notice types, public modes (Senarai kod); places and notices (`/perancang/urus`).

Demo: `python3 scripts/data_demo_jp_apl.py` after `data_demo_pdp.py` and `data_demo_bas_brg.py` (and
`data_demo_teksi_eh.py` for taxi estimates). It adds route T200 crossing T100, a live bus 4 minutes late, places, a
diversion notice and, for driver 880512145523, signed checks, messages, SOS and points. `scripts/token_pemandu_dev.py`
signs that driver in like the app does (dev only). Screenshots: `jp-*.png`, `apl-*.png`, `mob-*.png`.

GUESSes to confirm with APAD: driver login = PMHS account with IC as username (not MyDigital ID); role name
`pemandu`; handwritten PNG signature + SHA-256 is enough (no PKI / digital certificate); all `jp.*` and `apl.*`
values; public modes = stopping and express buses; checklist items; points rules and that there is no redemption yet;
taxi estimate method; one driver session per phone kept by refresh token. Not done: rail and other operators' GTFS
feeds, traffic-aware ETA (no routing engine), push notifications (FCM/HMS), app store publishing and signing, e-wallet,
weather, vehicle sensor status, document scanning, APAD tile server (OSM public tiles are dev only).

## Security model

- **Login**: authorization code + PKCE through Keycloak. The realm's browser flow (`pmhs-browser`) makes the OTP step
  REQUIRED for every user, so 2FA cannot be skipped by forgetting a required action.
- **Password and lockout**: 12+ characters with mixed classes, history of 5, brute-force lockout after 5 failures.
- **RBAC**: realm roles arrive in a flat `roles` claim. API policies live in `src/Pmhs.Api/Auth/Peranan.cs`.
- **Company data**: users with `pengendali-syarikat` only get rows for the `syarikat_id` on their Keycloak profile.
  Only administrators can change that attribute.
- **Machine access**: telematics providers use client-credentials service accounts with the `sistem-telematik` role.
  Clients ending in `-ujian` and all secrets in this repo are for development and CI only and must not reach production.
- **Driver-app tokens**: the driver app is a public client, so the API keeps only the `pemandu` role (and drops
  `syarikat_id`) on tokens whose `azp` is `Keycloak:KlienAplikasiPemandu`. A staff account signed in through the app
  cannot reach officer or admin endpoints.
- **Config guard**: dev values live in `appsettings.Development.json` only. Outside Development, the API and portal refuse
  to start with any `dev-secret`/`dev-only` value, plain-HTTP Keycloak metadata, or (API) an MQTT broker without TLS and
  credentials. `Keselamatan:BenarkanNilaiDev=true` overrides this for a throwaway demo server only.
- **Portal**: the auth cookie is `Secure` outside Development; `ProksiTerbalik:Aktif` + `ProksiTerbalik:AlamatDipercayai`
  enable X-Forwarded-For/Proto from the load balancer; baseline headers (nosniff, `X-Frame-Options: DENY`,
  `frame-ancestors 'none'`, Referrer-Policy, Permissions-Policy). The portal also sends a full Content-Security-Policy
  (`script-src 'self'`, no inline scripts or handlers, MapLibre workers from `blob:`, tile host from `Peta:*`; see
  `src/Pmhs.Web/DasarKandungan.cs`, `Keselamatan:CspLaporSahaja` for report-only rollout).
- **Uploads**: GTFS import caps the upload at 50 MB and everything it unzips at 300 MB (zip bomb guard).
- **MQTT in production**: `mosquitto/mosquitto-produksi.conf` and `mosquitto/acl` (TLS, no anonymous access, one account per
  provider named after its provider code, publish only under `pmhs/telematik/<own code>/#`).
- **Row-level security** (V0023): operator requests use a per-company database connection as role `pmhs_pengendali`,
  and PostgreSQL policies hide other companies' rows even if an API query forgets its company filter
  (`KeselamatanBaris:*`, see [docs/operasi.md](docs/operasi.md)).
- **API gateway**: Kong OSS in DB-less mode (`deploy/kong/kong.yml`, `docker compose --profile gateway up kong`) with
  rate limits per route group and mTLS for agency, telematics-provider and e-hailing-platform clients
  (`scripts/kong/jana_sijil_dev.sh` makes dev certificates, `scripts/kong/ujian_gateway.sh` checks the routes).
- **Bulk import** (V0024): Pentadbiran > Import data pukal loads companies, vehicles and drivers from CSV (PMHS 1.0
  migration, onboarding). Each file is checked first and written in one transaction only when every row is valid; job
  `SEGAR_AGENSI_PEMANDU` then fetches agency data for new drivers a few at a time (`import.*` parameters, see
  [docs/operasi.md](docs/operasi.md)).
- **Data quality and weekly summary** (V0025): page Kualiti data (`/kualiti-data`, officers see all companies, an
  operator its own) lists silent vehicles, missing or expiring permits/PUSPAKOM/PSV, drivers never checked with the
  agencies, drivers without a company and companies without vehicles. Job `RINGKASAN_MINGGUAN` sends a weekly summary
  notification to APAD roles and to each operator (bell and e-mail; `ringkasan.*`, `kualiti.*` parameters).
- **Global search and personal notification settings** (V0026): a search box in the top strip (`/carian`,
  `GET /api/carian?q=`) finds vehicles, companies, drivers (name or full IC), complaints and bus stops in one go, with
  each group following its own page's access rules (operators only their own company). Searches that reach drivers or
  complaints are written to the access log (`CARIAN_SISTEM`). Under Notifikasi > Tetapan notifikasi saya
  (`/notifikasi/tetapan`) each user can turn a notification type off for the bell/app and for e-mail; KRITIKAL is always
  sent while `notifikasi.kritikal_wajib` = 1 (`carian.*` parameters, see [docs/operasi.md](docs/operasi.md)).
- **English**: the BM | EN switch in the top strip (cookie `pmhs_bahasa`, BM default) covers the public pages and every
  signed-in page: page texts, API messages, notifications, code lists, parameters, the live map, exports and the browser
  scripts. The BM text is the key; a text without an entry stays in BM. Text that people typed (names, notes, complaints)
  and content the admin writes (FAQ, office details) is shown as written, and e-mails and push messages stay in BM.
  - Entries: `src/Pmhs.Web/TerjemahanEn.cs` (public pages), `TerjemahanEnStaf.cs` (signed-in pages),
    `TerjemahanEnMesej.cs` (API and database texts, `{0}` matches a value), `TerjemahanEnLajur.cs` (export headings).
  - In a page use `@B.T("BM text")`, `@B.F("BM {0}", x)` or `@B.D(x)` for text from the API; in a script `pmhsT("BM text")`.
  - `python3 scripts/semak_terjemahan.py` (also in CI) fails when a text has no English entry.
- Review notes and open items: [docs/semakan-keselamatan.md](docs/semakan-keselamatan.md).

## Not done yet

- Production config: secrets from OpenBao, TLS (a Helm chart and a Kong declarative config now exist, see
  [docs/operasi.md](docs/operasi.md)).
- Token refresh in the portal (the cookie currently expires with the Keycloak idle timeout, 30 minutes).
- Malay translations for Keycloak's login pages (Keycloak ships no `ms` bundle).
- SF-ADM items not in M2 yet: backup and restore screens (status is on Pentadbiran > Status sistem; runbook in
  [docs/sandaran-dan-pemulihan.md](docs/sandaran-dan-pemulihan.md)), database maintenance, integration/API supervision,
  announcements. Welcome emails need an SMTP relay; until then the
  administrator hands over the temporary password.
- API audit trail IP behind Kong (the portal has forwarded-headers support; the API still logs the gateway's IP).
- SF-PDP: real agency connectors (need JPJ/PDRM/AADK/iSPKP specs and access), driver photos (object store),
  encryption of IC numbers at rest, PMHS 1.0 driver data migration, using the
  device's driver id (`kedudukan.pemandu_rujukan`) to attribute alerts automatically.
- SF-TB: driver-level fatigue and the "BOP" item (wait for the driver database, SF-PDP); asking a device to start a
  recording (needs a provider command API); HMAC-signed webhooks (OAuth used instead); per-provider MQTT
  credentials and topic ACLs on the production broker; the map's own tile server.
- SF-BAS/SF-BRG: real PUSPAKOM and iSPKP permit connectors; a routing engine (OSRM or Valhalla) for ETA and route
  shapes; state public holidays and GTFS `calendar_dates.txt`/`frequencies.txt` in the BOP import/export; drawing route shapes on the map; driver-level
  fatigue across vehicles; on-demand (BOD) bookings.
- Push updates to the dashboard (WebSocket/SSE). Screens poll every `papan_pemuka.selang_muat_semula_saat` seconds (30).

## Look and feel, icons and public APAD information

- The portal follows the look of the official APAD portal (www.apad.gov.my): palette and layout in `src/Pmhs.Web/wwwroot/app.css`
  (CSS variables `--biru`, `--biru-gelap`, `--biru-tua`, `--emas`), Open Sans self-hosted under `wwwroot/lib/open-sans` (SIL OFL).
- `wwwroot/img/logo.svg` is a **placeholder**: replace it with the official logo supplied by APAD (same file name).
- Menu icons come from `Components/Shared/Ikon.razor` (Material Icons shapes, Apache 2.0). The 3D vehicle-mode pictures in
  `wwwroot/img/ikon/` are original PMHS artwork generated by `python3 scripts/jana_ikon_mod.py`.
- Migration V0010 seeds public information read from the APAD portal on 19 Dec 2026 (offices and counter hours, helplines, FAQ
  summaries, official licence class descriptions on `kategori_permit`, and APAD's five pilot telematics providers as **inactive**
  rows). Every row keeps its `sumber_url`. Administrators edit it in *Pentadbiran > Maklumat awam APAD* and *Kategori permit*; the
  public sees it at `/awam/hubungi`, `/awam/soalan-lazim`, `/awam/kategori-lesen` and in the footer. APAD should review it before go-live.

## In-app notifications (notifikasi dalam aplikasi)

| Screen | Path | Who |
|---|---|---|
| Bell with unread count, drop-down and pop-ups for new items | top strip of every page | every human role |
| Inbox: all / unread, open, mark read, mark all read | `/notifikasi` | every human role |
| Rules per event (on/off, recipient roles, level, minimum alert level, wording), internal announcements, latest sent | `/pentadbiran/notifikasi` | `pentadbir-sistem` |
| Driver app: bell in the app bar and a notifications screen | `mobile/pmhs_pemandu` | `pemandu` |

- **Events come from database triggers** (`V0011__notifikasi.sql`): telematics alerts, app SOS (new and handled), driver
  messages both ways, fund claim steps and disputes, public complaints (new and closed), APAD notices to taxi and tourism
  operators. `PenyemakLuput` runs hourly for PSV, eVP, permit and PUSPAKOM expiry (first reminder, last reminder, expiry day,
  each sent once). Every writer notifies the same way without the module knowing about notifications.
- **One row per event**; who sees it is decided when read: all-company roles if their role is a recipient, operators only
  for their company, drivers only about themselves. Read state per user (`notifikasi.bacaan`, keyed by token `sub`).
- **Dynamic**: event routing and wording in `notifikasi.jenis`, numbers in Parameter sistem group `notifikasi.`
  (poll interval, retention, reminder days). Roles themselves stay in code.
- **Delivery** is polling at `notifikasi.selang_tinjau_saat` (15 s). `notifikasi.cipta()` already sends
  `pg_notify('pmhs_notifikasi')` for a future SSE/WebSocket push. Push to phones (FCM/HMS) is not done.
- **Session**: the portal now renews the 5-minute API token with the refresh token (`PembaharuiSesi`), and background polls
  (`X-Pmhs-Tinjau`, `X-Langsung`) do not count as activity, so an idle tab is still signed out after `Sesi:MinitTerbiar` (30).

## Live GPS tracking map (Peta penjejakan langsung)

`/telematik/peta-langsung` (all monitoring roles; company users see only their company) shows every vehicle moving in near
real time: filters by mode, company, state and status, plate search, a follow-vehicle mode, a breadcrumb trail of the
recent track, a details panel (speed against limit, heading, last signal, state/district, assigned driver, running bus
trip with its route shape, permit, alerts), history playback of any vehicle for any range, geofence and alert overlays,
and clustering when zoomed out.

- **Server push**: `GET /api/peta-langsung/strim` is a Server-Sent Events stream: a `snapshot` first, then `kedudukan`
  and `amaran` batches. `PenyiarLangsung` (hosted service) looks for fixes *received* since its last look every
  `peta_langsung.selang_tolak_saat` while at least one browser is connected, so every ingestion channel and every API
  instance feeds every stream. The stream ends when the caller's token expires; the browser's EventSource reconnects
  through the portal (`/peta-langsung/strim`), which renews the token, so revoked or idle sessions stop within one token
  lifetime. If streaming fails (a proxy that buffers), the page polls `/peta-langsung/data` every
  `peta_langsung.selang_tinjau_saat`.
- **Other endpoints**: `GET /api/peta-langsung` (snapshot), `GET /api/peta-langsung/kenderaan/{no}` (details, 404 for
  another company's vehicle). Playback uses `GET /api/telematik/jejak`, whose longest range is now
  `peta_langsung.julat_main_semula_maks_jam`.
- **Settings** (Parameter sistem, group "Peta penjejakan langsung", migration V0012): push and poll intervals, trail
  minutes and points, clustering on/off, cluster zoom and radius, smooth movement, follow zoom, playback range.
- **Demo**: after the demo data scripts, `python3 scripts/simulasi_peta_langsung.py --tambah 60` keeps a fleet moving.
- Nginx/Kong in front of the portal must not buffer `text/event-stream` (both services send `X-Accel-Buffering: no`).

## Self-hosted street map (peta asas)

Every portal map (dashboard, live tracking, playback, bus routes and stops, zones, deliveries, journey planner)
now draws real streets from map data that PMHS hosts itself. No public tile service is called, so it suits
MyGovCloud and works without internet access once the file is in place.

How it works:

- `scripts/bina_peta_asas.py` downloads open OpenStreetMap-derived data for Malaysia from the Overture Maps
  Foundation's public bucket (anonymous reads, only the area asked for) and turns it into one vector tile file,
  `data/peta/malaysia.pmtiles`, with tippecanoe. Layers: land and water, green areas, land use, roads by class
  with names, rail, state and country borders, place names, rail/bus stations, and optionally buildings.
- The portal serves that file itself under `/peta-asas/` (HTTP range requests, no tile server process) and the
  map style at `/peta/gaya.json` (`wwwroot/peta/gaya-pmhs.json`, PMHS colours, Noto Sans labels whose glyphs are
  vendored under `wwwroot/peta/fon/`). MapLibre reads the file through the vendored `pmtiles` protocol
  (`wwwroot/lib/pmtiles`). All map scripts get their style from `js/peta-asas.js`.
- If the file is missing, `/peta/gaya.json` falls back to raster tiles from `Peta:UrlJubin`, so a fresh checkout
  still shows a map.

Build the map (about 6 minutes and 270 MB for all of Malaysia without buildings; buildings in the Klang Valley
add about 1.7 million footprints):

```bash
sudo apt install tippecanoe && pip install pyarrow shapely
python3 scripts/bina_peta_asas.py                                         # all of Malaysia
python3 scripts/bina_peta_asas.py --kotak-bangunan 101.2,2.7,102.0,3.45   # plus Klang Valley buildings
python3 scripts/bina_peta_asas.py --kawasan lembah-klang --keluaran data/peta/ujian.pmtiles   # quick test area
```

Settings (`appsettings.json` or environment variables such as `Peta__Jubin`). These are deployment settings,
like the API address, so they stay in configuration rather than the admin parameter screens:

| Setting | Default | Meaning |
| --- | --- | --- |
| `Peta:Jubin` | `pmtiles:///peta-asas/malaysia.pmtiles` | Vector source. Also accepts a TileJSON URL or a tile server template such as `https://jubin.example.gov.my/malaysia/{z}/{x}/{y}` (Martin or TileServer GL serving the same file), or `raster` to force the fallback. |
| `Peta:FolderPetaAsas` | `../../data/peta` (container: `/data/peta`) | Folder whose `.pmtiles` files the portal serves under `/peta-asas/`. |
| `Peta:AtribusiVektor` | © OpenStreetMap contributors, Overture Maps Foundation | Attribution shown on vector maps (required by the data licence). |
| `Peta:UrlJubin`, `Peta:Atribusi` | OpenStreetMap raster | Fallback when no vector tiles are installed. |

For production, rebuild the file when APAD wants fresher streets (Overture publishes monthly), copy it to the
portal's `/data/peta` volume, and restart nothing: the next page load uses it. Data licence: ODbL
(OpenStreetMap) and CDLA Permissive 2.0 (Overture); keep the attribution visible.

Not done: the Flutter apps still use raster tiles (`flutter_map` needs a vector plugin to read PMTiles), no
satellite imagery, place search (geocoding) still uses the PMHS database only, labels are Latin script only
(non-Latin names fall back to the Malay or English name).

## Live map tools (wall screen, incident heatmap, track export, distance)

Added to the live tracking map (`/telematik/peta-langsung`):

- **Wall-screen mode** for control rooms: the "Mod skrin dinding" button, or open `/telematik/peta-langsung?paparan=dinding`
  on the wall PC. The page goes full screen without menus, shows the counters, a clock and the newest unacknowledged
  alert, and rotates through the whole country and then each state with vehicles. When allowed, it keeps itself
  signed in past the idle timeout (Keycloak's maximum session length still applies).
- **Incident heatmap** layer: where alerts (speeding, harsh driving, SOS, zone breaches ...) happened, with a filter by
  alert type and counts per type. Operators only see their own company's incidents.
- **Track export**: the vehicle details panel downloads the selected time range as GPX (GPS tools, QGIS) or KML
  (Google Earth). Same range limit and company rule as playback; every export is written to the audit log
  (`EKSPORT_JEJAK`). API: `GET /api/peta-langsung/eksport?no=&dari=&hingga=&format=gpx|kml`.
- **Measure distance**: the ruler button on the map; click points, Esc or double-click to finish, click again to clear.

New settings in Parameter sistem, group "Peta penjejakan langsung" (V0013, all GUESSes for APAD to confirm):

| Key | Default | Meaning |
| --- | --- | --- |
| `peta_langsung.haba_jam` | 24 | Hours of alerts in the heatmap |
| `peta_langsung.haba_titik_maks` | 20000 | Most recent alerts drawn |
| `peta_langsung.haba_radius_px` | 25 | Heat point radius on screen |
| `peta_langsung.kiosk_selang_saat` | 30 | Seconds per view in wall-screen mode |
| `peta_langsung.kiosk_kekal_aktif` | 1 (Ya) | Wall screen stays signed in while idle |

## Pembantu AI: on-premise open-source LLM

| Screen | Path | Who (default, admin-editable) |
|---|---|---|
| Chat assistant in Bahasa Melayu, streamed, with references from the knowledge base; own conversation history | `/pembantu-ai` | admin, BPPP, BAT, UPPL |
| Incident root-cause summary for one alert (link in the Amaran list) | `/pembantu-ai/insiden/{id}` | admin, BPPP, BAT, UPPL |
| Complaint triage suggestion (category, priority, summary, first action) | panel on `/aduan/{id}` | admin, BPPP, UPPL |
| Model server status, per-feature switch/roles/model/temperature/tokens/prompt, test prompt, knowledge base, usage | `/pentadbiran/pembantu-ai` | `pentadbir-sistem` |

- **On premise and open source only.** The API talks to any OpenAI-compatible server: vLLM on a GPU node in production,
  Ollama for development (`docker compose --profile llm up -d` pulls `qwen2.5:7b`, Apache-2.0). The server address is
  deployment configuration (`Llm:UrlAsas`, `Llm:ModelLalai`, optional `Llm:KunciApi` from OpenBao), deliberately not an admin
  setting. No text leaves the PMHS network. Sizing and the production recipe are in [docs/pembantu-ai.md](docs/pembantu-ai.md).
- **Grounded answers.** The chat searches admin documents (`ai.dokumen`, split into passages) and the public FAQ with
  PostgreSQL full-text search and gives the best passages to the model, which cites them as [1], [2]. No embedding model needed.
- **Privacy.** IC numbers, phone numbers and e-mail addresses are masked before text reaches the model (`llm.samar_data_peribadi`);
  incident data carries no driver identity; complaint text is fenced and treated as data. The call log (`ai.log_panggilan`)
  keeps counts and timings only, never text. Conversations belong to their user and expire (`llm.simpan_perbualan_hari`).
- **Suggestions, not decisions.** The model has no tools and cannot change data. Triage output is validated against the
  complaint categories and never applied automatically.
- **Dynamic.** Feature switches, roles, model, prompts in `ai.kegunaan`; numbers in Parameter sistem group `llm.` (main switch,
  default temperature and length, timeout, per-user per-minute and per-day limits, history length, passages per question,
  masking, retention). Admin changes are audited.
- **Dev without a GPU:** `python3 scripts/llm_palsu.py` answers on Ollama's port with canned text (used by CI e2e).

### Tanya APAD: public chatbot (portal and public app)

| Screen | Path | Who |
|---|---|---|
| Chat bubble on every public page (hidden after login), BM/EN toggle, suggested questions, sources, thumbs feedback | widget, full page `/awam/sembang` | anyone, no login |
| "Tanya" tab in the public app (`pmhs_awam`) | app | anyone |
| Usage tiles, transcripts with feedback filter, greeting/disclaimer/off/busy texts, suggested questions | `/pentadbiran/chatbot-awam` | `pentadbir-sistem` |
| Public prompt, model, temperature (feature `SEMBANG_AWAM`), "Awam" flag per knowledge document | `/pentadbiran/pembantu-ai` | `pentadbir-sistem` |

- **Same on-prem model** as Pembantu AI. API: `GET /api/awam/sembang/status`, `POST /api/awam/sembang` (SSE),
  `POST /api/awam/sembang/maklum-balas`. The portal relays these and requires the `X-Pmhs-Sembang` header.
- **Public knowledge only.** Searches documents marked *Awam*, the public FAQ, APAD offices, hotlines and licence classes.
  Staff-only documents never reach the public prompt.
- **Live data without tool calling.** A complaint reference (`ADU-yymmdd-XXXXXX`) in the question adds its status, a stop
  code or name adds the next arrivals, and notice words add matching service notices. Each is switchable.
- **Abuse limits.** Per-visitor minute/day limits (visitor = HMAC of IP, never stored raw), an all-visitors daily budget,
  max concurrent answers, max message length and messages per session. Personal data in questions is masked before the model.
- **Dynamic.** Parameter group `llm_awam.` (main switch, show on portal/app, all limits, live-data switches, how many
  context messages and passages, store transcript text, retention days), texts and suggestions in BM and EN, prompt in `ai.kegunaan`.

## Pelepasan & Kredit Karbon (carbon emissions and credits)

Emission per registered vehicle and operator, computed from the telematics GPS fixes the hub already stores, and an
internal credit scheme that rewards operators whose fleet emits less than the baseline (electric, hybrid, gas).

| Screen | Path | Who |
|---|---|---|
| Papan pelepasan: tCO2e, km, g/km, saving vs baseline, credit balance; 12-month and daily charts; by mode, energy type and operator | `/karbon` | all monitoring roles; operators see their own company |
| Pelepasan kenderaan: per vehicle per month, CSV download | `/karbon/kenderaan` | same |
| Kredit karbon: monthly statements (generate, verify, issue, cancel), balances, transfers, retirement, ledger | `/karbon/kredit`, `/karbon/kredit/{id}` | statements: `pentadbir-sistem`, `pegawai-bppp`; transfers/retirement also operators for their own account |
| Faktor karbon: energy types (kg CO2e per L / kg / kWh), consumption per 100 km per mode, baseline per mode, recompute | `/pentadbiran/karbon` | `pentadbir-sistem` |
| Vehicle energy type and year of manufacture | `/pentadbiran/kenderaan` | `pentadbir-sistem` |

How it is computed (migration `V0016__karbon.sql`):

* `karbon.kira_harian(date)` sums the distance between consecutive GPS fixes per vehicle per Malaysian day, skipping
  signal gaps (`karbon.jurang_maks_saat`) and GPS jumps (`karbon.laju_maks_kmj`). A background job recomputes today and
  the last `karbon.hari_kira_semula` days every `karbon.selang_kira_minit` (off with `Karbon:Aktif=false`).
* Emission = km x consumption per 100 km (mode, energy) x emission factor of the energy. Baseline = the same km on the
  mode's baseline energy (diesel for buses and lorries, petrol for taxis and e-hailing). A vehicle with no energy type
  counts as baseline.
* A monthly statement per operator freezes the vehicle lines and factors. Net saving after the buffer
  (`karbon.penampan_peratus`, kept by APAD) becomes whole credits of 1 tCO2e with serial numbers
  `PMHS-KRB-yyyyMM-<company>-000001`. One officer verifies, a different one issues (`karbon.pengesah_berbeza`).
  Issued credits can be cancelled only while the operator still holds them all.
* Notifications: statement verified (BPPP), credits issued and credits received (operator).

GUESS, all admin-editable: every factor and consumption figure (fuels from IPCC 2006 defaults, electricity from the
Energy Commission's 2024 provisional grid factors: Peninsular 0.740, Sabah 0.539, Sarawak 0.199 kg CO2/kWh), the buffer,
the reference price (RM48/t, display only), roles and the four-eyes rule. Scope is tank-to-wheel CO2 for fuels and grid
average for electricity. **These are PMHS internal credits, not verified carbon credits**: selling them (for example on
Bursa Carbon Exchange) would need an accredited methodology and third-party verification.

Demo data: `python3 scripts/data_demo_karbon.py` (five operators, 25 vehicles, 12 months of backfilled GPS, statements
for the last three months). DEMO ONLY: it writes GPS history straight into the database.

## Operations: monitoring, backup, e-mail, exports, load test

From the 2026-12-20 module audit ("Now" and "Next" batches). Full guide: [docs/operasi.md](docs/operasi.md);
backup and recovery runbook: [docs/sandaran-dan-pemulihan.md](docs/sandaran-dan-pemulihan.md).

- Background jobs can no longer stop the API; each run is logged in `tadbir.status_kerja` and shown on
  Pentadbiran > Status sistem with its last error.
- Process roles (`Proses__Peranan` = web | pengambilan | kerja) and a Helm chart (`deploy/helm/pmhs`) with a
  migration Job; production Keycloak realm without test clients (`keycloak/realm-pmhs-produksi.json`).
- OpenTelemetry traces, metrics and logs from API and portal; `docker compose --profile pemantauan up -d` starts
  Collector, Prometheus, Loki, Tempo and Grafana with a PMHS dashboard and 9 alert rules.
- GPS duplicates dropped by a unique key (counted as `pendua`); data retention parameters (`simpan.*`, 0 = keep).
- Retries and circuit breakers on outbound calls (Keycloak, provider pulls, GTFS downloads).
- Audit of reads of personal data (driver profile, driver search, complaint, exports), switch `audit.log_capaian`.
- CSV / Excel / Print on the main list pages, every export in Pentadbiran > Log eksport (`eksport.baris_maks`).
- E-mail notifications per rule (SMTP, queue with retries, `emel.*` parameters); Mailpit with `--profile emel`.
- pgBackRest backup and monthly restore drill scripts (`scripts/sandaran/`), backup status on the Status page.
- CodeQL, Trivy, SBOM, Dependabot, coverage report in CI; k6 load test (`tests/beban/pmhs.js`, manual workflow).
- Anti-robot check on the public complaint and rating forms (portal and public app): self-hosted proof of work in the
  ALTCHA format (MIT scheme, no third-party service or cookies), each answer usable once. Parameters `captcha.aktif`,
  `captcha.nombor_maks` (difficulty, 50 000 = about a second on a phone, GUESS), `captcha.sah_minit`; deployment
  secret `Captcha:Kunci` (same on every API pod; startup refuses to run without it outside Development).
- Content Security Policy on every portal page: scripts only from the portal itself (no inline scripts or `onclick`),
  map tiles and Keycloak origins from config, extra origins in `Keselamatan:CspSumberTambahan`, and
  `Keselamatan:CspLaporSahaja=true` to try it as report-only first.
- Driver IC numbers encrypted at rest (V0020): pgcrypto AES-256 plus an HMAC index for search and uniqueness; deployment
  secret `Kripto:KunciKp` (required outside Development). Key handling and rotation in `docs/operasi.md`.
- Push notifications (V0021) through Firebase Cloud Messaging: the driver app registers its phone and gets the same
  notifications as its inbox; the public app subscribes to topic `pmhs-awam` for public announcements. Off until
  `Push:Fcm:*` and the apps' `--dart-define` values are set; lock-screen text is generic unless `push.butiran=1`.
- Taxi tariff versions (V0022): each rate change is a new version with its own start date, so a fare can be scheduled
  ahead and each trip is priced (and linked, `teksi.perjalanan.tarif_id`) by the version in force on the trip date.
  Versions already in force are locked (`tek.kunci_tarif_lalu`).
- Driver-level fatigue (V0022, job `KELETIHAN_PEMANDU`): driving time per driver across every vehicle in their
  assignments; alerts for the daily total (`keletihan.had_memandu_harian_minit`, 10 h GUESS) and for non-stop driving
  across a vehicle swap (same limit and rest as the per-vehicle check). Both count towards the driver score.
- Optional BPPP approval of stops created by an operator's GTFS import (`bas.hentian_import_perlu_kelulusan`, off by
  default): pending stops stay out of the journey planner, public stop search and public GTFS feed until approved on
  Mod Bas > Hentian.
- Accessibility: an automated WCAG 2.1 A/AA scan (axe-core) of every portal page for each role found no remaining
  violations after labelling table form fields, keyboard access to scrolling tables and underlined in-text links.
- Public holidays (Pentadbiran > Cuti umum, migration V0019): each BOP trip has a holiday rule (as usual, follow the
  Sunday timetable, or not running) used when trips are generated. Only fixed-date federal holidays for 2027 are seeded
  (GUESS, check the gazette); the administrator adds the rest every year.
