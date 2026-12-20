-- =============================================================================================
-- Journey Planner for every public transport mode (follow-up to V0009).
--   * Outside timetables (GTFS static) for rail and other operators PMHS does not monitor: MRT, LRT, Monorel, BRT,
--     ERL, KTM Komuter / ETS / antarabandar, Rapid bus, ferries. APAD adds a feed (URL or uploaded zip) and PMHS
--     imports it into jp.g_* tables; the planner combines those trips with PMHS bus trips.
--   * Taxi and e-hailing as the first or last leg ("teksi ke stesen MRT"), with fare estimates and booking links.
-- Every guessed rule is a row in tadbir.parameter, tadbir.senarai_kod or an admin table so APAD can change it.
-- =============================================================================================

-- ---------------------------------------------------------------------------------------------
-- GTFS feeds. url NULL = uploaded by hand only. muat_auto = download again every jp.jam_muat_semula_gtfs hours.
-- ---------------------------------------------------------------------------------------------
CREATE TABLE jp.suapan_gtfs (
    id                  integer     GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    kod                 text        NOT NULL UNIQUE CHECK (kod ~ '^[A-Z0-9_]{2,32}$'),
    nama                text        NOT NULL CHECK (length(nama) BETWEEN 2 AND 200),
    pengendali          text        CHECK (length(pengendali) <= 200),
    url                 text        CHECK (url IS NULL OR (url ~ '^https://' AND length(url) <= 1000)),
    muat_auto           boolean     NOT NULL DEFAULT false,
    aktif               boolean     NOT NULL DEFAULT true,
    atribusi            text        CHECK (length(atribusi) <= 300),   -- licence / credit shown with results
    -- last import
    diimport_pada       timestamptz,
    disemak_pada        timestamptz,                                    -- last download, even when unchanged
    status_import       text        CHECK (status_import IN ('BERJAYA', 'GAGAL', 'SEDANG')),
    mesej_import        text,
    cincang_sha256      text,
    bil_hentian         integer     NOT NULL DEFAULT 0,
    bil_laluan          integer     NOT NULL DEFAULT 0,
    bil_perjalanan      integer     NOT NULL DEFAULT 0,
    sah_dari            date,
    sah_hingga          date,
    dikemas_kini_oleh   text        NOT NULL,
    dikemas_kini_pada   timestamptz NOT NULL DEFAULT now(),
    CHECK (NOT muat_auto OR url IS NOT NULL)
);

-- Which PMHS mode code (mod_awam_jp) a GTFS route belongs to. First active match by susunan wins.
-- suapan_id NULL = applies to every feed. corak = case-insensitive regular expression on "route_id|short name|long name".
CREATE TABLE jp.peraturan_mod_gtfs (
    id                  integer     GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    suapan_id           integer     REFERENCES jp.suapan_gtfs (id) ON DELETE CASCADE,
    jenis_laluan        smallint    CHECK (jenis_laluan BETWEEN 0 AND 1700),   -- GTFS route_type
    corak               text        CHECK (length(corak) BETWEEN 1 AND 200),
    mod                 text        NOT NULL,
    susunan             integer     NOT NULL DEFAULT 100,
    aktif               boolean     NOT NULL DEFAULT true,
    dikemas_kini_oleh   text        NOT NULL DEFAULT 'sistem',
    dikemas_kini_pada   timestamptz NOT NULL DEFAULT now(),
    CHECK (jenis_laluan IS NOT NULL OR corak IS NOT NULL)
);

-- How a mode looks in the planner (colour, group for the icon, English name).
CREATE TABLE jp.paparan_mod (
    kod                 text        PRIMARY KEY CHECK (kod ~ '^[A-Z0-9_]{2,32}$'),
    kumpulan            text        NOT NULL CHECK (kumpulan IN ('BAS', 'REL', 'FERI', 'TEKSI', 'EHAILING', 'LAIN')),
    warna               text        NOT NULL CHECK (warna ~ '^#[0-9A-Fa-f]{6}$'),
    nama_en             text        CHECK (length(nama_en) <= 100),
    dikemas_kini_oleh   text        NOT NULL DEFAULT 'sistem',
    dikemas_kini_pada   timestamptz NOT NULL DEFAULT now()
);

-- Booking links for taxi / e-hailing legs. templat_url placeholders: {dari_lat} {dari_lon} {ke_lat} {ke_lon} {dari_nama} {ke_nama}.
CREATE TABLE jp.pautan_tempahan (
    id                  integer     GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    nama                text        NOT NULL CHECK (length(nama) BETWEEN 2 AND 100),
    jenis               text        NOT NULL CHECK (jenis IN ('TEKSI', 'EHAILING')),
    templat_url         text        NOT NULL CHECK (length(templat_url) <= 1000 AND templat_url ~ '^(https://|[a-z][a-z0-9+.-]{1,30}://)'),
    susunan             integer     NOT NULL DEFAULT 100,
    aktif               boolean     NOT NULL DEFAULT true,
    dikemas_kini_oleh   text        NOT NULL,
    dikemas_kini_pada   timestamptz NOT NULL DEFAULT now()
);

-- ---------------------------------------------------------------------------------------------
-- Imported timetable. Replaced as a whole for a feed on every import.
-- ---------------------------------------------------------------------------------------------
CREATE TABLE jp.g_hentian (
    id                  integer     GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    suapan_id           integer     NOT NULL REFERENCES jp.suapan_gtfs (id) ON DELETE CASCADE,
    stop_id             text        NOT NULL,
    kod                 text,                                   -- stop_code
    nama                text        NOT NULL,
    lokasi              geography(Point, 4326) NOT NULL,
    jenis               smallint    NOT NULL DEFAULT 0,         -- location_type: 0 stop/platform, 1 station, 2 entrance
    induk_stop_id       text,                                   -- parent_station
    mesra_oku           boolean     NOT NULL DEFAULT false,     -- wheelchair_boarding = 1
    UNIQUE (suapan_id, stop_id)
);
CREATE INDEX ix_g_hentian_lokasi ON jp.g_hentian USING gist (lokasi);
CREATE INDEX ix_g_hentian_nama ON jp.g_hentian (lower(nama));

CREATE TABLE jp.g_laluan (
    id                  integer     GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    suapan_id           integer     NOT NULL REFERENCES jp.suapan_gtfs (id) ON DELETE CASCADE,
    route_id            text        NOT NULL,
    agensi              text,
    nama_pendek         text,
    nama_panjang        text,
    jenis_gtfs          smallint    NOT NULL,
    warna               text,                                   -- route_color (hex without #)
    warna_teks          text,
    mod                 text,                                   -- from jp.peraturan_mod_gtfs; NULL = not shown
    UNIQUE (suapan_id, route_id)
);

CREATE TABLE jp.g_kalendar (
    suapan_id           integer     NOT NULL REFERENCES jp.suapan_gtfs (id) ON DELETE CASCADE,
    service_id          text        NOT NULL,
    hari                smallint    NOT NULL,                   -- bit 0 = Monday ... bit 6 = Sunday
    mula                date        NOT NULL,
    tamat               date        NOT NULL,
    PRIMARY KEY (suapan_id, service_id)
);

CREATE TABLE jp.g_kalendar_tarikh (
    suapan_id           integer     NOT NULL REFERENCES jp.suapan_gtfs (id) ON DELETE CASCADE,
    service_id          text        NOT NULL,
    tarikh              date        NOT NULL,
    jenis               smallint    NOT NULL CHECK (jenis IN (1, 2)),   -- 1 added, 2 removed
    PRIMARY KEY (suapan_id, service_id, tarikh)
);

CREATE TABLE jp.g_perjalanan (
    id                  bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    suapan_id           integer     NOT NULL REFERENCES jp.suapan_gtfs (id) ON DELETE CASCADE,
    trip_id             text        NOT NULL,
    laluan_id           integer     NOT NULL REFERENCES jp.g_laluan (id) ON DELETE CASCADE,
    service_id          text        NOT NULL,
    papan_tanda         text,                                   -- trip_headsign
    arah                smallint,
    UNIQUE (suapan_id, trip_id)
);
CREATE INDEX ix_g_perjalanan_servis ON jp.g_perjalanan (suapan_id, service_id);

-- Seconds after midnight of the service day (may pass 24:00:00). Missing times are interpolated on import.
CREATE TABLE jp.g_waktu (
    perjalanan_id       bigint      NOT NULL REFERENCES jp.g_perjalanan (id) ON DELETE CASCADE,
    urutan              integer     NOT NULL,
    hentian_id          integer     NOT NULL REFERENCES jp.g_hentian (id) ON DELETE CASCADE,
    tiba_s              integer     NOT NULL,
    bertolak_s          integer     NOT NULL,
    PRIMARY KEY (perjalanan_id, urutan)
);

-- frequencies.txt: the trip's stop_times are a template repeated every sela_s from mula_s to tamat_s.
CREATE TABLE jp.g_frekuensi (
    perjalanan_id       bigint      NOT NULL REFERENCES jp.g_perjalanan (id) ON DELETE CASCADE,
    mula_s              integer     NOT NULL,
    tamat_s             integer     NOT NULL,
    sela_s              integer     NOT NULL CHECK (sela_s > 0),
    PRIMARY KEY (perjalanan_id, mula_s)
);

-- Maps every route of a feed (or all feeds) to a mode with the rules above.
CREATE FUNCTION jp.terap_peraturan_mod(p_suapan integer) RETURNS integer LANGUAGE sql AS $$
    WITH dikemas AS (
        UPDATE jp.g_laluan l SET mod = (
            SELECT r.mod FROM jp.peraturan_mod_gtfs r
            WHERE r.aktif AND (r.suapan_id IS NULL OR r.suapan_id = l.suapan_id)
              AND (r.jenis_laluan IS NULL OR r.jenis_laluan = l.jenis_gtfs)
              AND (r.corak IS NULL OR (l.route_id || '|' || coalesce(l.nama_pendek, '') || '|' || coalesce(l.nama_panjang, '')) ~* r.corak)
            ORDER BY (r.suapan_id IS NULL), r.susunan, r.id LIMIT 1)
        WHERE p_suapan IS NULL OR l.suapan_id = p_suapan
        RETURNING 1)
    SELECT count(*)::int FROM dikemas;
$$;

-- =============================================================================================
-- Modes. GUESS: the list, names and colours; APAD edits them in Senarai kod and Rangkaian & mod.
-- =============================================================================================
INSERT INTO tadbir.senarai_kod (kategori, kod, nama, susunan) VALUES
    ('mod_awam_jp', 'BAS_BANDAR',       'Bas bandar (Rapid dan lain-lain)', 30),
    ('mod_awam_jp', 'MRT',              'MRT', 40),
    ('mod_awam_jp', 'LRT',              'LRT', 50),
    ('mod_awam_jp', 'MONOREL',          'Monorel', 60),
    ('mod_awam_jp', 'BRT',              'BRT', 70),
    ('mod_awam_jp', 'ERL',              'ERL (KLIA Ekspres / KLIA Transit)', 80),
    ('mod_awam_jp', 'KTM_KOMUTER',      'KTM Komuter', 90),
    ('mod_awam_jp', 'KTM_ETS',          'KTM ETS', 100),
    ('mod_awam_jp', 'KTM_ANTARABANDAR', 'KTM antarabandar', 110),
    ('mod_awam_jp', 'FERI',             'Feri', 120)
ON CONFLICT (kategori, kod) DO NOTHING;

INSERT INTO tadbir.kategori_kod (kod, nama, keterangan, boleh_tambah) VALUES
    ('mod_akses_kereta_jp', 'Stesen untuk teksi / e-hailing', 'Mod (kod Mod dalam Journey Planner) yang stesennya boleh dicadangkan sebagai tempat naik atau turun teksi / e-hailing (sambungan pertama atau terakhir).', true)
ON CONFLICT (kod) DO NOTHING;

INSERT INTO tadbir.senarai_kod (kategori, kod, nama, susunan) VALUES
    ('mod_akses_kereta_jp', 'MRT', 'MRT', 10),
    ('mod_akses_kereta_jp', 'LRT', 'LRT', 20),
    ('mod_akses_kereta_jp', 'MONOREL', 'Monorel', 30),
    ('mod_akses_kereta_jp', 'BRT', 'BRT', 40),
    ('mod_akses_kereta_jp', 'ERL', 'ERL', 50),
    ('mod_akses_kereta_jp', 'KTM_KOMUTER', 'KTM Komuter', 60),
    ('mod_akses_kereta_jp', 'KTM_ETS', 'KTM ETS', 70),
    ('mod_akses_kereta_jp', 'KTM_ANTARABANDAR', 'KTM antarabandar', 80),
    ('mod_akses_kereta_jp', 'BAS_EKSPRES', 'Bas ekspres', 90),
    ('mod_akses_kereta_jp', 'FERI', 'Feri', 100)
ON CONFLICT (kategori, kod) DO NOTHING;

INSERT INTO jp.paparan_mod (kod, kumpulan, warna, nama_en) VALUES
    ('BAS_HENTI',        'BAS',      '#1545B3', 'Stage bus'),
    ('BAS_EKSPRES',      'BAS',      '#00428A', 'Express bus'),
    ('BAS_BANDAR',       'BAS',      '#2A6FDB', 'City bus'),
    ('MRT',              'REL',      '#047940', 'MRT'),
    ('LRT',              'REL',      '#C5007A', 'LRT'),
    ('MONOREL',          'REL',      '#7DB72F', 'Monorail'),
    ('BRT',              'BAS',      '#115740', 'BRT'),
    ('ERL',              'REL',      '#6A2C91', 'ERL (KLIA Ekspres / KLIA Transit)'),
    ('KTM_KOMUTER',      'REL',      '#1F4E9C', 'KTM Komuter'),
    ('KTM_ETS',          'REL',      '#E8641B', 'KTM ETS'),
    ('KTM_ANTARABANDAR', 'REL',      '#0B5394', 'KTM intercity'),
    ('FERI',             'FERI',     '#00838F', 'Ferry'),
    ('TEKSI',            'TEKSI',    '#C99700', 'Taxi'),
    ('EHAILING',         'EHAILING', '#00965E', 'E-hailing')
ON CONFLICT (kod) DO NOTHING;

-- Default mapping. Name rules first (they are more specific), then the GTFS route_type.
INSERT INTO jp.peraturan_mod_gtfs (suapan_id, jenis_laluan, corak, mod, susunan) VALUES
    (NULL, NULL, 'KLIA|\mERL\M|Ekspres Rel', 'ERL', 10),
    (NULL, NULL, '\mETS\M|Electric Train', 'KTM_ETS', 20),
    (NULL, NULL, 'Komuter|Commuter', 'KTM_KOMUTER', 30),
    (NULL, NULL, 'Intercity|Antarabandar|Ekspres Rakyat|Shuttle Tebrau|Timuran', 'KTM_ANTARABANDAR', 40),
    (NULL, NULL, 'Monorel|Monorail|^MR\||\|MR\|', 'MONOREL', 50),
    (NULL, NULL, '\mBRT\M', 'BRT', 60),
    (NULL, NULL, '\mMRT\M|^KG\||^PY\||Kajang|Putrajaya Line|Laluan Putrajaya', 'MRT', 70),
    (NULL, NULL, '\mLRT\M|^KJ\||^AG\||^SP\||^SA\||Kelana Jaya|Ampang|Sri Petaling|Shah Alam', 'LRT', 80),
    (NULL, 12,   NULL, 'MONOREL', 500),
    (NULL, 1,    NULL, 'MRT', 510),
    (NULL, 0,    NULL, 'LRT', 520),
    (NULL, 2,    NULL, 'KTM_KOMUTER', 530),
    (NULL, 3,    NULL, 'BAS_BANDAR', 540),
    (NULL, 4,    NULL, 'FERI', 550),
    (NULL, 700,  NULL, 'BAS_BANDAR', 560),
    (NULL, 100,  NULL, 'KTM_ANTARABANDAR', 570),
    (NULL, 109,  NULL, 'KTM_KOMUTER', 580),
    (NULL, 401,  NULL, 'MRT', 590),
    (NULL, 900,  NULL, 'LRT', 600),
    (NULL, 1000, NULL, 'FERI', 610);

-- =============================================================================================
-- Settings. GUESS: every value; APAD to confirm. Editable in Parameter sistem (group Journey Planner).
-- =============================================================================================
INSERT INTO tadbir.parameter (kunci, nilai, minimum, maksimum, unit, keterangan, skala, pilihan) VALUES
    ('jp.akses_kereta',              1, 0, 1, '',
     'Benarkan orang awam memilih teksi atau e-hailing sebagai sambungan pertama / terakhir ke stesen (cth. teksi ke stesen MRT).', 0,
     '{"0": "Tidak", "1": "Ya"}'),
    ('jp.kereta_maks_km',           15, 1, 100, 'km', 'Jarak jalan raya maksimum bagi sambungan teksi / e-hailing ke atau dari stesen.', 0, NULL),
    ('jp.kereta_bilangan_stesen',    6, 1, 30, 'stesen',
     'Bilangan stesen terdekat (mod dalam senarai "Stesen untuk teksi / e-hailing") yang dipertimbangkan bagi sambungan teksi / e-hailing.', 0, NULL),
    ('jp.kereta_maks_peratus',      60, 20, 100, '%',
     'Sambungan teksi / e-hailing ke atau dari stesen tidak melebihi peratus ini daripada jarak keseluruhan perjalanan (supaya ia kekal sambungan pertama / terakhir).', 0, NULL),
    ('jp.minit_keutamaan_jalan',     3, 0, 30, 'minit',
     'Sambungan teksi / e-hailing dari stesen terakhir hanya dicadangkan jika ia lebih pantas daripada berjalan kaki dari stesen lain melebihi minit ini.', 0, NULL),
    ('jp.minit_menunggu_teksi',      8, 0, 60, 'minit', 'Anggaran masa menunggu teksi sebelum sambungan bermula.', 0, NULL),
    ('jp.minit_menunggu_ehailing',   5, 0, 60, 'minit', 'Anggaran masa menunggu pemandu e-hailing tiba.', 0, NULL),
    ('jp.anggaran_ehailing',         1, 0, 1, '', 'Paparkan anggaran tambang e-hailing bagi perjalanan terus dari pelepasan ke destinasi.', 0,
     '{"0": "Tidak", "1": "Ya"}'),
    ('jp.eh_tambang_asas_sen',     200, 0, 2000, 'sen', 'Anggaran tambang asas e-hailing (bukan tarif rasmi; platform menetapkan tambang sendiri).', 0, NULL),
    ('jp.eh_sen_per_km',            80, 0, 1000, 'sen/km', 'Anggaran tambang e-hailing per kilometer.', 0, NULL),
    ('jp.eh_sen_per_minit',         25, 0, 500, 'sen/minit', 'Anggaran tambang e-hailing per minit perjalanan.', 0, NULL),
    ('jp.eh_tambang_minimum_sen',  600, 0, 5000, 'sen', 'Anggaran tambang minimum e-hailing.', 0, NULL),
    ('jp.jam_muat_semula_gtfs',     24, 1, 720, 'jam', 'Suapan GTFS dengan "Muat turun automatik" dimuat turun semula selepas tempoh ini.', 0, NULL),
    ('jp.saiz_maks_gtfs_mb',       100, 1, 1000, 'MB', 'Saiz maksimum fail zip GTFS yang diterima (muat naik atau muat turun).', 0, NULL),
    ('jp.minit_papan_ketibaan_rel', 60, 10, 720, 'minit', 'Papan pelepasan stesen (jadual GTFS) memaparkan perkhidmatan dalam tempoh ini.', 0, NULL)
ON CONFLICT (kunci) DO NOTHING;
