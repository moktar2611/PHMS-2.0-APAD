-- Phase 1 Q2 (milestone M3): Telematik Berpusat (SF-TB).
-- Ingestion from telematics providers (REST push, REST pull, MQTT), the exceptional trigger engine
-- (overspeed, harsh braking/acceleration/turning, geofence, fatigue) and 3-minute pre-crash playback.
-- Uses only Apache-2.0 TimescaleDB features (hypertables). No compression or continuous aggregates.

-- ---------------------------------------------------------------------------------------------
-- Telematics providers (MOT-recognised telematics companies). Category H metadata of the proposal.
-- ---------------------------------------------------------------------------------------------
CREATE TABLE telematik.penyedia (
    kod                 text        PRIMARY KEY CHECK (kod ~ '^[a-z0-9-]{2,32}$'),
    nama                text        NOT NULL CHECK (length(nama) BETWEEN 2 AND 200),
    -- Keycloak client (service account with role sistem-telematik) the provider uses to PUSH over REST.
    klien_id            text        UNIQUE,
    -- PULL: base URL of the provider's API (data-model-api/pmhs2-api-telematik.yaml). NULL = no pulling.
    url_tarik           text        CHECK (url_tarik ~ '^https?://'),
    -- OAuth2 client credentials issued by the provider to APAD. The secret is NOT stored here: it comes from
    -- configuration key Telematik:RahsiaPenyedia:<kod> (OpenBao in production).
    url_token           text        CHECK (url_token ~ '^https?://'),
    klien_tarik         text,
    selang_tarik_saat   integer     NOT NULL DEFAULT 30 CHECK (selang_tarik_saat BETWEEN 10 AND 3600),
    kursor_kedudukan    text,
    kursor_peristiwa    text,
    terakhir_tarik      timestamptz,
    terakhir_tarik_ok   timestamptz,
    ralat_tarik         text,
    aktif               boolean     NOT NULL DEFAULT true,
    dicipta_pada        timestamptz NOT NULL DEFAULT now(),
    dikemas_kini_pada   timestamptz NOT NULL DEFAULT now()
);

-- Provider vehicle reference -> registration number, refreshed from the provider's GET /vehicles when pulling.
CREATE TABLE telematik.pautan_kenderaan (
    penyedia_kod        text        NOT NULL REFERENCES telematik.penyedia (kod) ON DELETE CASCADE,
    rujukan_penyedia    text        NOT NULL,
    no_pendaftaran      text        NOT NULL,
    dikemas_kini_pada   timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (penyedia_kod, rujukan_penyedia)
);

-- Extra Category A fields from the OpenAPI draft (A06 engine status, A07 odometer) and the device driver id.
ALTER TABLE telematik.kedudukan
    ADD COLUMN status_enjin    text CHECK (status_enjin IN ('ON', 'OFF', 'IDLE')),
    ADD COLUMN odometer_km     real,
    ADD COLUMN pemandu_rujukan text;

-- ---------------------------------------------------------------------------------------------
-- Geofence zones.
--   LARANGAN  : alert when an applicable vehicle ENTERS (e.g. heavy-vehicle ban zone).
--   PERMIT    : alert when an applicable vehicle LEAVES (e.g. tour-bus permit area) = "Luar Zon Permit".
--   PEMANTAUAN: no entry/exit alert; used for zone speed limits and "vehicles nearby" searches (terminals, depots).
-- Any zone may carry its own speed limit, which overrides a higher vehicle limit while inside it.
-- ---------------------------------------------------------------------------------------------
CREATE TABLE telematik.zon_geofence (
    id                  integer     GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    nama                text        NOT NULL CHECK (length(nama) BETWEEN 2 AND 200),
    jenis               text        NOT NULL CHECK (jenis IN ('LARANGAN', 'PERMIT', 'PEMANTAUAN')),
    -- NULL = applies to every vehicle mode.
    mod_kod             text[],
    had_laju_kmj        smallint    CHECK (had_laju_kmj BETWEEN 10 AND 200),
    sempadan            geometry(MultiPolygon, 4326) NOT NULL CHECK (ST_IsValid(sempadan)),
    aktif               boolean     NOT NULL DEFAULT true,
    dicipta_pada        timestamptz NOT NULL DEFAULT now(),
    dikemas_kini_pada   timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_zon_geofence_sempadan ON telematik.zon_geofence USING gist (sempadan) WHERE aktif;

-- ---------------------------------------------------------------------------------------------
-- Per-vehicle state of the trigger engine. Kept in the database (not in memory) so that several API
-- instances can share the work; the engine locks the row with SELECT ... FOR UPDATE.
-- ---------------------------------------------------------------------------------------------
CREATE TABLE telematik.keadaan_kenderaan (
    no_pendaftaran      text        PRIMARY KEY,
    masa                timestamptz,               -- newest fix evaluated; older (late) fixes are stored but not evaluated
    kelajuan_kmj        real,
    arah_darjah         real,
    lebih_laju_sejak    timestamptz,               -- start of the current overspeed episode
    lebih_laju_maks     real,
    lebih_laju_diamaran boolean     NOT NULL DEFAULT false,
    zon                 integer[]   NOT NULL DEFAULT '{}',
    memandu_sejak       timestamptz,               -- start of the current continuous-driving stint
    berhenti_sejak      timestamptz,               -- start of the current stop
    keletihan_diamaran  boolean     NOT NULL DEFAULT false,
    amaran_terakhir     jsonb       NOT NULL DEFAULT '{}'  -- {"BREK_KASAR": "2026-12-19T01:00:00Z", ...} for quiet periods
);

-- ---------------------------------------------------------------------------------------------
-- Alerts: now raised by the PMHS engine and also received from providers.
-- ---------------------------------------------------------------------------------------------
ALTER TABLE telematik.amaran
    ADD COLUMN sumber         text  NOT NULL DEFAULT 'PMHS',   -- PMHS (own engine) or the provider code
    ADD COLUMN rujukan_sumber text,                            -- provider's eventId, for de-duplication
    ADD COLUMN butiran        jsonb,
    ADD COLUMN rakaman_id     bigint;
CREATE UNIQUE INDEX ux_amaran_rujukan_sumber ON telematik.amaran (sumber, rujukan_sumber) WHERE rujukan_sumber IS NOT NULL;

-- ---------------------------------------------------------------------------------------------
-- Accident reconstruction: second-by-second data for at least 3 minutes before the impact (E07).
-- Samples come from the device (provider push or GET /accident-recordings/{eventId}). When the device sends
-- none, playback falls back to the GPS fixes the hub already holds for the same window.
-- ---------------------------------------------------------------------------------------------
CREATE TABLE telematik.rakaman_hentaman (
    id                  bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    no_pendaftaran      text        NOT NULL,
    syarikat_id         text        NOT NULL,
    masa_hentaman       timestamptz NOT NULL,
    punca               text        NOT NULL CHECK (punca IN ('PENYEDIA', 'PMHS', 'MANUAL')),
    penyedia_kod        text,
    rujukan_penyedia    text,
    lokasi              geography(Point, 4326),
    catatan             text,
    dicipta_oleh        text        NOT NULL,
    dicipta_pada        timestamptz NOT NULL DEFAULT now(),
    sampel_diterima_pada timestamptz,
    UNIQUE (penyedia_kod, rujukan_penyedia)
);
CREATE INDEX ix_rakaman_syarikat_masa ON telematik.rakaman_hentaman (syarikat_id, masa_hentaman DESC);

ALTER TABLE telematik.amaran
    ADD CONSTRAINT fk_amaran_rakaman FOREIGN KEY (rakaman_id) REFERENCES telematik.rakaman_hentaman (id);

CREATE TABLE telematik.sampel_rakaman (
    rakaman_id          bigint      NOT NULL REFERENCES telematik.rakaman_hentaman (id) ON DELETE CASCADE,
    masa                timestamptz NOT NULL,
    latitud             double precision NOT NULL,
    longitud            double precision NOT NULL,
    kelajuan_kmj        real,
    arah_darjah         real,
    -- GUESS: unit g; the OpenAPI draft leaves it open until the MOT minimum specification is known.
    pecutan_x           real,
    pecutan_y           real,
    pecutan_z           real,
    brek                boolean,
    PRIMARY KEY (rakaman_id, masa)
);

-- ---------------------------------------------------------------------------------------------
-- Trigger engine parameters. GUESS: every starting value below awaits APAD/BPPP confirmation and the
-- MOT "Syarat Minima Sistem Telematik", which was not available when this was written.
-- ---------------------------------------------------------------------------------------------
INSERT INTO tadbir.parameter (kunci, nilai, minimum, maksimum, unit, keterangan) VALUES
    ('amaran.tempoh_laju_berterusan_saat', 10, 0, 300, 'saat',
     'Kelajuan mesti kekal melebihi had selama tempoh ini sebelum amaran laju berlebihan dicetuskan (menapis lonjakan GPS). 0 = satu bacaan sudah cukup.'),
    ('amaran.brek_kasar_mg',            400, 100, 2000, 'mg',
     'Nyahpecutan (1000 mg = 1 g) yang dikira brek kasar, dikira daripada dua bacaan GPS berturut-turut.'),
    ('amaran.pecutan_kasar_mg',         300, 100, 2000, 'mg',
     'Pecutan yang dikira pecutan kasar.'),
    ('amaran.belokan_kasar_mg',         400, 100, 2000, 'mg',
     'Pecutan sisi semasa membelok yang dikira belokan kasar.'),
    ('amaran.hentaman_disyaki_mg',     1000, 300, 5000, 'mg',
     'Nyahpecutan yang dianggap hentaman disyaki; rakaman 3 minit dibuka secara automatik.'),
    ('amaran.selang_maks_kasar_saat',     5, 1, 30, 'saat',
     'Peristiwa kasar hanya dikira daripada GPS jika jarak masa antara dua bacaan tidak melebihi nilai ini.'),
    ('amaran.tempoh_senyap_peristiwa_saat', 60, 0, 3600, 'saat',
     'Selepas amaran brek/pecutan/belokan kasar atau geofence, amaran jenis sama bagi kenderaan yang sama ditahan selama tempoh ini.'),
    ('keletihan.had_memandu_berterusan_minit', 240, 30, 720, 'minit',
     'Amaran keletihan apabila kenderaan dipandu berterusan melebihi tempoh ini tanpa rehat.'),
    ('keletihan.rehat_minimum_minit',    30, 5, 240, 'minit',
     'Berhenti (atau tiada data) sekurang-kurangnya tempoh ini dikira sebagai rehat dan memulakan semula kiraan pemanduan berterusan.'),
    ('rakaman.saat_sebelum',            180, 180, 900, 'saat',
     'Tempoh sebelum hentaman yang dipaparkan dalam playback (minimum 3 minit mengikut keperluan SF-TB).'),
    ('rakaman.saat_selepas',             30, 0, 600, 'saat',
     'Tempoh selepas hentaman yang turut dipaparkan dalam playback.'),
    ('rakaman.radius_berdekatan_m',     500, 50, 10000, 'meter',
     'Radius carian kenderaan berdekatan pada masa hentaman.');

-- ---------- Labels in the shared code lists and parameter groups (V0002a) ----------
INSERT INTO tadbir.kumpulan_parameter (kod, nama, susunan) VALUES
    ('keletihan', 'Keletihan pemandu', 30),
    ('rakaman',   'Rakaman hentaman',  40);

INSERT INTO tadbir.senarai_kod (kategori, kod, nama, susunan) VALUES
    ('jenis_amaran', 'BREK_KASAR',         'Brek kasar',         20),
    ('jenis_amaran', 'PECUTAN_KASAR',      'Pecutan kasar',      30),
    ('jenis_amaran', 'BELOKAN_KASAR',      'Belokan kasar',      40),
    ('jenis_amaran', 'HENTAMAN_DISYAKI',   'Hentaman disyaki',   50),
    ('jenis_amaran', 'HENTAMAN',           'Hentaman',           60),
    ('jenis_amaran', 'SOS',                'SOS kecemasan',      70),
    ('jenis_amaran', 'MASUK_ZON_LARANGAN', 'Masuk zon larangan', 80),
    ('jenis_amaran', 'KELUAR_ZON_PERMIT',  'Luar zon permit',    90),
    ('jenis_amaran', 'KELETIHAN',          'Keletihan pemandu', 100),
    ('jenis_amaran', 'GANGGUAN_PERANTI',   'Gangguan peranti',  110);
