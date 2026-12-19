-- Phase 1 Q3 (milestone M4): Mod Bas (SF-BAS: BE/BJ/BS/BB/BF/BOD) and Mod Kenderaan Barangan (SF-BRG: LA/LC).
-- Bus: stops/terminals, routes, the Bus Operation Plan (BOP = scheduled trips), daily trip instances evaluated
-- against telematics for punctuality and trip compliance, GTFS/GTFS-RT. Goods: permit, BTM/BDM, PUSPAKOM,
-- deliveries with ETA, and restricted zones by weight, time window and dangerous goods.
-- bas.perjalanan keeps every per-trip figure that the Phase 2 fund module (SF-DANA, ISBSF/SBST) will need:
-- planned vs actual departure, stops served, planned vs actual km, passengers and farebox.

CREATE SCHEMA IF NOT EXISTS bas;
CREATE SCHEMA IF NOT EXISTS barangan;

-- ---------------------------------------------------------------------------------------------
-- Permit / licence categories named in the proposal. GUESS: what each code stands for and which vehicle mode it
-- maps to; APAD to confirm against its own licence classes.
-- ---------------------------------------------------------------------------------------------
CREATE TABLE teras.kategori_permit (
    kod         text PRIMARY KEY,
    nama        text NOT NULL,
    kumpulan    text NOT NULL CHECK (kumpulan IN ('BAS', 'BARANGAN')),
    mod_kod     text NOT NULL REFERENCES teras.mod_kenderaan (kod)
);

INSERT INTO teras.kategori_permit (kod, nama, kumpulan, mod_kod) VALUES
    ('BE',  'Bas ekspres',                          'BAS',      'BAS_EKSPRES'),
    ('BJ',  'Bas jemputan (pekerja / kilang)',      'BAS',      'BAS_KILANG'),
    ('BS',  'Bas sekolah',                          'BAS',      'BAS_KILANG'),
    ('BB',  'Bas berhenti-henti (bandar)',          'BAS',      'BAS_HENTI'),
    ('BF',  'Bas perantara (feeder)',               'BAS',      'BAS_HENTI'),
    ('BOD', 'Bas atas permintaan (on-demand)',      'BAS',      'BAS_HENTI'),
    ('LA',  'Lesen A: pembawa awam (sewa upah)',    'BARANGAN', 'BARANGAN'),
    ('LC',  'Lesen C: pembawa persendirian',        'BARANGAN', 'BARANGAN');

-- Vehicle details for both modes (category D of the 56 fields). BTM = berat tanpa muatan (unladen),
-- BDM = berat dengan muatan (maximum permitted laden weight). Payload allowed = BDM - BTM.
ALTER TABLE teras.kenderaan
    ADD COLUMN kategori_permit      text     REFERENCES teras.kategori_permit (kod),
    ADD COLUMN no_permit            text     CHECK (length(no_permit) <= 64),
    ADD COLUMN permit_luput         date,
    ADD COLUMN kapasiti_penumpang   smallint CHECK (kapasiti_penumpang BETWEEN 1 AND 200),
    ADD COLUMN btm_kg               integer  CHECK (btm_kg BETWEEN 300 AND 60000),
    ADD COLUMN bdm_kg               integer  CHECK (bdm_kg BETWEEN 500 AND 80000),
    ADD COLUMN puspakom_luput       date,
    ADD COLUMN puspakom_keputusan   text     CHECK (puspakom_keputusan IN ('LULUS', 'GAGAL')),
    ADD COLUMN puspakom_disemak_pada timestamptz,
    ADD CONSTRAINT ck_kenderaan_bdm_btm CHECK (btm_kg IS NULL OR bdm_kg IS NULL OR bdm_kg > btm_kg);

-- ---------------------------------------------------------------------------------------------
-- Restricted zones for goods vehicles: a zone may apply only to vehicles at or above a BDM, only while carrying
-- dangerous goods, and only at certain local times (e.g. peak-hour lorry bans, festive-season bans).
-- ---------------------------------------------------------------------------------------------
ALTER TABLE telematik.zon_geofence
    ADD COLUMN bdm_minimum_kg          integer    CHECK (bdm_minimum_kg BETWEEN 500 AND 80000),
    ADD COLUMN muatan_berbahaya_sahaja boolean    NOT NULL DEFAULT false,
    ADD COLUMN waktu_mula              time,      -- Malaysia local time; a window may wrap past midnight
    ADD COLUMN waktu_tamat             time,
    ADD COLUMN hari                    smallint[] CHECK (hari <@ ARRAY[1, 2, 3, 4, 5, 6, 7]::smallint[]),  -- ISO weekday, NULL = every day
    ADD COLUMN tarikh_mula             date,
    ADD COLUMN tarikh_tamat            date,
    ADD CONSTRAINT ck_zon_waktu CHECK ((waktu_mula IS NULL) = (waktu_tamat IS NULL) AND (waktu_mula IS NULL OR waktu_mula <> waktu_tamat)),
    ADD CONSTRAINT ck_zon_tarikh CHECK (tarikh_mula IS NULL OR tarikh_tamat IS NULL OR tarikh_tamat >= tarikh_mula);

-- True when a zone's time rules allow it at instant m (evaluated in Malaysia local time).
CREATE FUNCTION telematik.zon_berkuat_kuasa(
    waktu_mula time, waktu_tamat time, hari smallint[], tarikh_mula date, tarikh_tamat date, m timestamptz)
RETURNS boolean LANGUAGE sql STABLE AS $$
    WITH t AS (SELECT (m AT TIME ZONE 'Asia/Kuala_Lumpur') AS w)
    SELECT (tarikh_mula IS NULL OR w::date >= tarikh_mula)
       AND (tarikh_tamat IS NULL OR w::date <= tarikh_tamat)
       AND (hari IS NULL OR extract(isodow FROM w)::smallint = ANY (hari))
       AND (waktu_mula IS NULL
            OR (waktu_mula < waktu_tamat AND w::time >= waktu_mula AND w::time < waktu_tamat)
            OR (waktu_mula > waktu_tamat AND (w::time >= waktu_mula OR w::time < waktu_tamat)))
    FROM t
$$;

-- ---------------------------------------------------------------------------------------------
-- MOD BAS
-- ---------------------------------------------------------------------------------------------
-- Stops and terminals (GTFS stops.txt). Shared master data: several operators can serve one stop.
CREATE TABLE bas.hentian (
    id                  integer     GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    kod                 text        NOT NULL UNIQUE CHECK (kod ~ '^[A-Z0-9_-]{2,32}$'),
    nama                text        NOT NULL CHECK (length(nama) BETWEEN 2 AND 200),
    jenis               text        NOT NULL DEFAULT 'HENTIAN' CHECK (jenis IN ('HENTIAN', 'TERMINAL')),
    lokasi              geography(Point, 4326) NOT NULL,
    -- A bus within this distance counts as having served the stop. GUESS: 50 m default, terminals larger.
    radius_m            smallint    NOT NULL DEFAULT 50 CHECK (radius_m BETWEEN 10 AND 1000),
    aktif               boolean     NOT NULL DEFAULT true,
    dicipta_pada        timestamptz NOT NULL DEFAULT now(),
    dikemas_kini_pada   timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_hentian_lokasi ON bas.hentian USING gist (lokasi);

-- Routes (GTFS routes.txt). One stop pattern per route; the other direction is its own route (e.g. "E1-A", "E1-B").
CREATE TABLE bas.laluan (
    id                  integer     GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    syarikat_id         text        NOT NULL REFERENCES teras.syarikat (id),
    kod                 text        NOT NULL CHECK (kod ~ '^[A-Za-z0-9_.-]{1,32}$'),
    nama                text        NOT NULL CHECK (length(nama) BETWEEN 2 AND 200),
    kategori_permit     text        NOT NULL REFERENCES teras.kategori_permit (kod),
    -- Route shape (GTFS shapes.txt). NULL: straight lines between stops are used for deviation checks.
    bentuk              geometry(LineString, 4326) CHECK (bentuk IS NULL OR ST_IsValid(bentuk)),
    aktif               boolean     NOT NULL DEFAULT true,
    dicipta_pada        timestamptz NOT NULL DEFAULT now(),
    dikemas_kini_pada   timestamptz NOT NULL DEFAULT now(),
    UNIQUE (syarikat_id, kod)
);

CREATE TABLE bas.laluan_hentian (
    laluan_id           integer     NOT NULL REFERENCES bas.laluan (id) ON DELETE CASCADE,
    urutan              smallint    NOT NULL CHECK (urutan >= 1),
    hentian_id          integer     NOT NULL REFERENCES bas.hentian (id),
    minit_dari_mula     smallint    NOT NULL CHECK (minit_dari_mula BETWEEN 0 AND 2880),
    PRIMARY KEY (laluan_id, urutan)
);

-- Bus Operation Plan (BOP): the approved scheduled trips of a route (GTFS trips.txt + calendar.txt).
CREATE TABLE bas.jadual (
    id                  integer     GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    laluan_id           integer     NOT NULL REFERENCES bas.laluan (id),
    kod                 text        NOT NULL CHECK (kod ~ '^[A-Za-z0-9_.:-]{1,64}$'),
    masa_bertolak       time        NOT NULL,                 -- Malaysia local time at the first stop
    hari                smallint[]  NOT NULL CHECK (cardinality(hari) BETWEEN 1 AND 7 AND hari <@ ARRAY[1, 2, 3, 4, 5, 6, 7]::smallint[]),
    sah_dari            date        NOT NULL,
    sah_hingga          date,
    no_pendaftaran_lalai text       REFERENCES teras.kenderaan (no_pendaftaran),
    aktif               boolean     NOT NULL DEFAULT true,
    dicipta_pada        timestamptz NOT NULL DEFAULT now(),
    dikemas_kini_pada   timestamptz NOT NULL DEFAULT now(),
    UNIQUE (laluan_id, kod),
    CHECK (sah_hingga IS NULL OR sah_hingga >= sah_dari)
);

-- One row per scheduled trip per service day, generated from the BOP and then evaluated against telematics.
-- These rows are the source data for ISBSF/SBST claims in Phase 2.
CREATE TABLE bas.perjalanan (
    id                  bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    jadual_id           integer     NOT NULL REFERENCES bas.jadual (id),
    laluan_id           integer     NOT NULL REFERENCES bas.laluan (id),
    syarikat_id         text        NOT NULL REFERENCES teras.syarikat (id),
    tarikh              date        NOT NULL,                 -- service day (Malaysia)
    rancang_bertolak    timestamptz NOT NULL,
    rancang_tiba        timestamptz NOT NULL,
    no_pendaftaran      text        REFERENCES teras.kenderaan (no_pendaftaran),
    pemandu_id          uuid        REFERENCES pemandu.pemandu (id),
    status              text        NOT NULL DEFAULT 'DIJADUALKAN'
                                    CHECK (status IN ('DIJADUALKAN', 'BERJALAN', 'SELESAI', 'TIDAK_DIJALANKAN', 'DIBATALKAN')),
    sebenar_bertolak    timestamptz,
    sebenar_tiba        timestamptz,
    lewat_bertolak_saat integer,                              -- negative = early
    hentian_jumlah      smallint    NOT NULL,
    hentian_dilawati    smallint    NOT NULL DEFAULT 0,
    jarak_rancang_km    real,
    jarak_sebenar_km    real,
    tepat_masa          boolean,                              -- punctuality (departure within the allowed window)
    patuh               boolean,                              -- trip compliance (enough stops served)
    lewat_diamaran      boolean     NOT NULL DEFAULT false,
    sisihan_diamaran    boolean     NOT NULL DEFAULT false,
    -- ISBSF/SBST inputs: from the operator's ticketing (ETM) through the API, or entered by hand.
    penumpang           integer     CHECK (penumpang >= 0),
    kutipan_tambang_sen bigint      CHECK (kutipan_tambang_sen >= 0),
    sumber_penumpang    text        CHECK (sumber_penumpang IN ('ETM', 'MANUAL')),
    sebab_batal         text,
    dinilai_pada        timestamptz,
    dicipta_pada        timestamptz NOT NULL DEFAULT now(),
    dikemas_kini_pada   timestamptz NOT NULL DEFAULT now(),
    UNIQUE (jadual_id, tarikh),
    CHECK (rancang_tiba >= rancang_bertolak),
    CHECK (status <> 'DIBATALKAN' OR sebab_batal IS NOT NULL)
);
CREATE INDEX ix_perjalanan_terbuka ON bas.perjalanan (rancang_bertolak) WHERE status IN ('DIJADUALKAN', 'BERJALAN');
CREATE INDEX ix_perjalanan_syarikat_tarikh ON bas.perjalanan (syarikat_id, tarikh);
CREATE INDEX ix_perjalanan_laluan_tarikh ON bas.perjalanan (laluan_id, tarikh);
CREATE INDEX ix_perjalanan_kenderaan ON bas.perjalanan (no_pendaftaran, rancang_bertolak);

CREATE TABLE bas.perjalanan_hentian (
    perjalanan_id       bigint      NOT NULL REFERENCES bas.perjalanan (id) ON DELETE CASCADE,
    urutan              smallint    NOT NULL,
    hentian_id          integer     NOT NULL REFERENCES bas.hentian (id),
    rancang             timestamptz NOT NULL,
    sebenar             timestamptz,
    beza_saat           integer,
    PRIMARY KEY (perjalanan_id, urutan)
);

-- ---------------------------------------------------------------------------------------------
-- MOD BARANGAN: deliveries (consignments). The operator declares the load; PMHS checks it against BTM/BDM, tracks
-- departure and arrival from telematics and keeps a live ETA.
-- ---------------------------------------------------------------------------------------------
CREATE TABLE barangan.penghantaran (
    id                  bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    no_rujukan          text        NOT NULL UNIQUE,
    syarikat_id         text        NOT NULL REFERENCES teras.syarikat (id),
    no_pendaftaran      text        NOT NULL REFERENCES teras.kenderaan (no_pendaftaran),
    pemandu_id          uuid        REFERENCES pemandu.pemandu (id),
    jenis_muatan        text        NOT NULL CHECK (jenis_muatan IN ('AM', 'BERBAHAYA', 'MUDAH_ROSAK', 'PUKAL', 'KONTENA', 'KENDERAAN', 'LAIN')),
    keterangan_muatan   text        CHECK (length(keterangan_muatan) <= 500),
    no_un               text        CHECK (no_un ~ '^UN[0-9]{4}$'),   -- UN number, dangerous goods only
    berat_muatan_kg     integer     NOT NULL CHECK (berat_muatan_kg BETWEEN 1 AND 100000),
    lebih_muatan        boolean     NOT NULL DEFAULT false,           -- BTM + load > BDM when declared
    asal_nama           text        NOT NULL CHECK (length(asal_nama) BETWEEN 2 AND 200),
    asal_lokasi         geography(Point, 4326),
    destinasi_nama      text        NOT NULL CHECK (length(destinasi_nama) BETWEEN 2 AND 200),
    destinasi_lokasi    geography(Point, 4326) NOT NULL,
    rancang_bertolak    timestamptz,
    eta_rancang         timestamptz,
    status              text        NOT NULL DEFAULT 'DIRANCANG' CHECK (status IN ('DIRANCANG', 'DALAM_PERJALANAN', 'TIBA', 'DIBATALKAN')),
    sebenar_bertolak    timestamptz,
    sebenar_tiba        timestamptz,
    eta_semasa          timestamptz,
    jarak_baki_km       real,
    eta_dikira_pada     timestamptz,
    lewat_diamaran      boolean     NOT NULL DEFAULT false,
    sebab_batal         text,
    dicipta_oleh        text        NOT NULL,
    dicipta_pada        timestamptz NOT NULL DEFAULT now(),
    dikemas_kini_pada   timestamptz NOT NULL DEFAULT now(),
    CHECK (jenis_muatan = 'BERBAHAYA' OR no_un IS NULL),
    CHECK (eta_rancang IS NULL OR rancang_bertolak IS NULL OR eta_rancang > rancang_bertolak)
);
-- A vehicle carries one delivery at a time.
CREATE UNIQUE INDEX ux_penghantaran_kenderaan_jalan ON barangan.penghantaran (no_pendaftaran) WHERE status = 'DALAM_PERJALANAN';
CREATE INDEX ix_penghantaran_syarikat ON barangan.penghantaran (syarikat_id, dicipta_pada DESC);
CREATE INDEX ix_penghantaran_terbuka ON barangan.penghantaran (status) WHERE status IN ('DIRANCANG', 'DALAM_PERJALANAN');

-- Daily de-duplication for document alerts (expired PUSPAKOM / permit seen on the road).
CREATE TABLE barangan.amaran_dokumen (
    no_pendaftaran      text        NOT NULL,
    jenis               text        NOT NULL,
    tarikh              date        NOT NULL,
    PRIMARY KEY (no_pendaftaran, jenis, tarikh)
);

-- ---------------------------------------------------------------------------------------------
-- GUESS: every value below; APAD/BPPP to confirm (SBST/ISBSF agreements define punctuality and compliance).
-- ---------------------------------------------------------------------------------------------
INSERT INTO tadbir.parameter (kunci, nilai, minimum, maksimum, unit, keterangan) VALUES
    ('bas.tepat_masa_awal_minit',        1, 0, 30,   'minit',
     'Bas yang bertolak lebih awal daripada ini berbanding jadual dikira tidak tepat masa.'),
    ('bas.tepat_masa_lewat_minit',       5, 0, 60,   'minit',
     'Bas yang bertolak lewat melebihi ini dikira tidak tepat masa dan amaran "Lewat bertolak" dicetuskan.'),
    ('bas.tidak_dijalankan_minit',      30, 5, 240,  'minit',
     'Perjalanan yang belum bertolak selepas tempoh ini dari masa jadual ditanda "Tidak dijalankan".'),
    ('bas.tamat_selepas_minit',         60, 10, 600, 'minit',
     'Perjalanan yang belum tiba di hentian akhir selepas tempoh ini dari masa tiba jadual ditutup dan dinilai.'),
    ('bas.peratus_hentian_patuh',       90, 10, 100, '%',
     'Perjalanan dikira patuh (trip compliance) jika peratus hentian yang dilawati sekurang-kurangnya nilai ini.'),
    ('bas.sisihan_laluan_m',           300, 50, 5000, 'meter',
     'Bas lebih jauh daripada jarak ini dari laluan dikira menyimpang.'),
    ('bas.sisihan_laluan_minit',         3, 1, 60,   'minit',
     'Amaran sisihan laluan dicetuskan jika bas kekal menyimpang selama tempoh ini.'),
    ('brg.radius_tiba_m',              300, 50, 5000, 'meter',
     'Kenderaan barangan dalam jarak ini dari destinasi dikira telah tiba; keluar dari jarak ini dari asal dikira bertolak.'),
    ('brg.laju_purata_kmj',             60, 10, 110, 'km/j',
     'Kelajuan purata untuk anggaran ETA apabila data kelajuan terkini tidak mencukupi.'),
    ('brg.faktor_jalan_peratus',       130, 100, 300, '%',
     'Jarak garis lurus ke destinasi didarab faktor ini untuk menganggar jarak jalan raya (tiada enjin penghalaan lagi).'),
    ('brg.lewat_tiba_minit',            30, 5, 720,  'minit',
     'Amaran "Lewat tiba" apabila ETA semasa melebihi ETA dirancang lebih daripada tempoh ini.'),
    ('dokumen.hari_amaran_tamat',       30, 1, 180,  'hari',
     'PUSPAKOM atau permit yang tamat dalam tempoh ini ditanda "Hampir tamat" dalam senarai pematuhan.');

-- Planned length of a route: its shape if drawn, otherwise straight lines between its stops in order.
CREATE FUNCTION bas.jarak_laluan_km(p_laluan integer) RETURNS real LANGUAGE sql STABLE AS $$
    SELECT round((COALESCE(
        (SELECT ST_Length(l.bentuk::geography) FROM bas.laluan l WHERE l.id = p_laluan AND l.bentuk IS NOT NULL),
        (SELECT ST_Length(ST_MakeLine(h.lokasi::geometry ORDER BY lh.urutan)::geography)
         FROM bas.laluan_hentian lh JOIN bas.hentian h ON h.id = lh.hentian_id WHERE lh.laluan_id = p_laluan)
    ) / 1000)::numeric, 2)::real
$$;

-- Names for this module's parameter groups in Parameter sistem (shared settings, V0002a).
INSERT INTO tadbir.kumpulan_parameter (kod, nama, susunan) VALUES
    ('bas',     'Mod bas',            60),
    ('brg',     'Mod barangan',       70),
    ('dokumen', 'Dokumen kenderaan',  80);

-- Labels for this module's alert types in the shared jenis_amaran code list (editable in Senarai kod).
INSERT INTO tadbir.senarai_kod (kategori, kod, nama, susunan) VALUES
    ('jenis_amaran', 'LEWAT_BERTOLAK',              'Bas lewat bertolak',          200),
    ('jenis_amaran', 'PERJALANAN_TIDAK_DIJALANKAN', 'Perjalanan tidak dijalankan', 210),
    ('jenis_amaran', 'SISIHAN_LALUAN',              'Sisihan laluan',              220),
    ('jenis_amaran', 'HENTIAN_DILANGKAU',           'Hentian dilangkau',           230),
    ('jenis_amaran', 'LEBIH_MUATAN',                'Lebih muatan (BDM)',          240),
    ('jenis_amaran', 'LEWAT_TIBA',                  'Penghantaran lewat tiba',     250),
    ('jenis_amaran', 'PUSPAKOM_TAMAT',              'PUSPAKOM tamat / gagal',      260),
    ('jenis_amaran', 'PERMIT_TAMAT',                'Permit tamat',                270);
