-- Phase 2 Q2 (milestone M7): Mod Teksi & Kereta Sewa (SF-TEK) and Mod E-Hailing (SF-EH).
--
-- SF-TEK (proposal s.5): trip information (distance / trip / fare), driver information, exceptional triggers, GPS
-- records by district / state, notices. Taxi meters report each hire through the operator's telematics provider;
-- PMHS checks the fare against the APAD tariff and the distance against the hub's own GPS track.
--
-- SF-EH (proposal s.5 and s.9.2): operator / driver profile and eVP, and direct integration with e-hailing operator
-- apps for GPS and movement (distance, trip count, route, latitude/longitude/altitude, direction, departure and
-- arrival time) in a form the Journey Planner can use. Platforms push to /api/ehailing/v1 with their own Keycloak
-- client (role sistem-ehailing). No platform is connected yet: scripts/simulasi_ehailing.py stands in for one.
--
-- States and districts (teras.kawasan) are shared master data for every mode. PMHS ships no boundaries: the
-- administrator imports GeoJSON from the official source (GUESS: JUPEM / PLANMalaysia, APAD to arrange).

CREATE SCHEMA IF NOT EXISTS teksi;
CREATE SCHEMA IF NOT EXISTS ehailing;

-- =============================================================================================
-- States and districts
-- =============================================================================================
CREATE TABLE teras.kawasan (
    kod                 text        PRIMARY KEY CHECK (kod ~ '^[A-Z0-9_-]{2,32}$'),
    jenis               text        NOT NULL CHECK (jenis IN ('NEGERI', 'DAERAH')),
    nama                text        NOT NULL CHECK (length(nama) BETWEEN 2 AND 120),
    negeri_kod          text        REFERENCES teras.kawasan (kod) ON DELETE CASCADE,   -- a district's state
    sempadan            geometry(MultiPolygon, 4326) NOT NULL,
    sumber              text        NOT NULL DEFAULT 'IMPORT',
    dikemas_kini_oleh   text        NOT NULL,
    dikemas_kini_pada   timestamptz NOT NULL DEFAULT now(),
    CHECK ((jenis = 'DAERAH') = (negeri_kod IS NOT NULL))
);
CREATE INDEX ix_kawasan_sempadan ON teras.kawasan USING gist (sempadan);

-- State and district for a point; NULLs when no imported boundary covers it. Smallest district wins on overlaps.
CREATE FUNCTION teras.kawasan_bagi(lon double precision, lat double precision)
RETURNS TABLE (negeri_kod text, daerah_kod text) LANGUAGE sql STABLE AS $$
    SELECT (SELECT k.kod FROM teras.kawasan k WHERE k.jenis = 'NEGERI' AND ST_Covers(k.sempadan, ST_SetSRID(ST_MakePoint(lon, lat), 4326))
            ORDER BY ST_Area(k.sempadan) LIMIT 1),
           (SELECT k.kod FROM teras.kawasan k WHERE k.jenis = 'DAERAH' AND ST_Covers(k.sempadan, ST_SetSRID(ST_MakePoint(lon, lat), 4326))
            ORDER BY ST_Area(k.sempadan) LIMIT 1)
$$;

-- =============================================================================================
-- Permit classes. GUESS: codes and names; APAD to confirm against its taxi / hire car / e-hailing licence classes.
-- =============================================================================================
ALTER TABLE teras.kategori_permit DROP CONSTRAINT kategori_permit_kumpulan_check;
ALTER TABLE teras.kategori_permit ADD CONSTRAINT kategori_permit_kumpulan_check
    CHECK (kumpulan IN ('BAS', 'BARANGAN', 'PELANCONGAN', 'TEKSI', 'EHAILING'));

INSERT INTO teras.kategori_permit (kod, nama, kumpulan, mod_kod) VALUES
    ('TB',   'Teksi bajet / bandar (bermeter)',              'TEKSI',    'TEKSI'),
    ('TE',   'Teksi eksekutif (bermeter)',                   'TEKSI',    'TEKSI'),
    ('TLT',  'Teksi lapangan terbang (kupon)',               'TEKSI',    'TEKSI'),
    ('KS',   'Kereta sewa antara bandar (dengan pemandu)',   'TEKSI',    'KERETA_SEWA'),
    ('KSPS', 'Kereta sewa pandu sendiri',                    'TEKSI',    'KERETA_SEWA'),
    ('EH',   'Kenderaan e-hailing (eVP)',                    'EHAILING', 'E_HAILING');

-- =============================================================================================
-- SF-TEK: tariffs
-- =============================================================================================
-- Metered fare = flag fall (covers km_termasuk) + per km after that + per minute of waiting, plus a night surcharge
-- between 00:00 and 06:00 Malaysia time. A state-specific row beats the national row (negeri_kod NULL).
-- GUESS: starting values are SPAD's March 2015 Klang Valley rates (RM3 flag fall, RM1.25/km, 42 sen/min; executive
-- RM6, RM2.50/km, 50 sen/min) and a 50% night surcharge. Airport coupon taxis, intercity hire cars and self-drive
-- rentals have no meter tariff, so their fares are not checked.
CREATE TABLE teksi.tarif (
    id                      integer     GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    kategori_permit         text        NOT NULL REFERENCES teras.kategori_permit (kod),
    negeri_kod              text        REFERENCES teras.kawasan (kod) ON DELETE CASCADE,
    tambang_permulaan_sen   integer     NOT NULL CHECK (tambang_permulaan_sen BETWEEN 0 AND 10000),
    km_termasuk             numeric(5,2) NOT NULL DEFAULT 1 CHECK (km_termasuk BETWEEN 0 AND 50),
    sen_per_km              integer     NOT NULL CHECK (sen_per_km BETWEEN 0 AND 2000),
    sen_per_minit_menunggu  integer     NOT NULL DEFAULT 0 CHECK (sen_per_minit_menunggu BETWEEN 0 AND 500),
    surcaj_malam_peratus    smallint    NOT NULL DEFAULT 50 CHECK (surcaj_malam_peratus BETWEEN 0 AND 200),
    sah_dari                date        NOT NULL DEFAULT CURRENT_DATE,
    dikemas_kini_oleh       text        NOT NULL DEFAULT 'sistem',
    dikemas_kini_pada       timestamptz NOT NULL DEFAULT now()
);
CREATE UNIQUE INDEX ux_tarif_kategori_negeri ON teksi.tarif (kategori_permit, COALESCE(negeri_kod, ''));

INSERT INTO teksi.tarif (kategori_permit, tambang_permulaan_sen, km_termasuk, sen_per_km, sen_per_minit_menunggu, surcaj_malam_peratus, sah_dari) VALUES
    ('TB', 300, 1, 125, 42, 50, DATE '2015-03-20'),
    ('TE', 600, 1, 250, 50, 50, DATE '2015-03-20');

-- =============================================================================================
-- Trips: one row per hire, for both TEK (taxi meter via the telematics provider) and EH (e-hailing platform).
-- Both modes are point-to-point hires with the same questions (distance, fare, driver, where), so they share a table.
-- =============================================================================================
CREATE TABLE teksi.perjalanan (
    id                      bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    modul                   text        NOT NULL CHECK (modul IN ('TEK', 'EH')),
    sumber                  text        NOT NULL,                -- provider / platform code
    rujukan_sumber          text        NOT NULL CHECK (length(rujukan_sumber) BETWEEN 1 AND 100),
    no_pendaftaran          text        NOT NULL REFERENCES teras.kenderaan (no_pendaftaran),
    syarikat_id             text        NOT NULL REFERENCES teras.syarikat (id),
    kategori_permit         text,
    pemandu_id              uuid        REFERENCES pemandu.pemandu (id),
    mula                    timestamptz NOT NULL,
    tamat                   timestamptz NOT NULL,
    lokasi_mula             geography(Point, 4326) NOT NULL,
    lokasi_tamat            geography(Point, 4326) NOT NULL,
    -- EH: the route the platform recorded. Z = altitude (m), M = Unix time (s): everything the Journey Planner needs
    -- (lat/lon/alt, direction between points, departure/arrival times) in one column.
    laluan                  geometry(LineStringZM, 4326),
    jarak_dilapor_km        numeric(8,2) NOT NULL CHECK (jarak_dilapor_km BETWEEN 0 AND 2000),
    jarak_gps_km            numeric(8,2),                         -- from the route, else the hub's GPS fixes; NULL = no track
    masa_menunggu_saat      integer     CHECK (masa_menunggu_saat BETWEEN 0 AND 86400),
    tambang_sen             integer     CHECK (tambang_sen BETWEEN 0 AND 10000000),
    tambang_jangkaan_sen    integer,                              -- from teksi.tarif; NULL = no metered tariff
    kaedah_bayaran          text        CHECK (kaedah_bayaran IN ('TUNAI', 'KAD', 'EWALLET', 'KUPON', 'LAIN')),
    bilangan_penumpang      smallint    CHECK (bilangan_penumpang BETWEEN 1 AND 20),
    negeri_mula             text,
    daerah_mula             text,
    negeri_tamat            text,
    daerah_tamat            text,
    -- Check results (exceptional triggers): fare above tariff, reported vs GPS distance, driver without a valid PSV,
    -- e-hailing vehicle without a valid eVP.
    tambang_berlebihan      boolean     NOT NULL DEFAULT false,
    jarak_tidak_sepadan     boolean     NOT NULL DEFAULT false,
    pemandu_tidak_sah       boolean     NOT NULL DEFAULT false,
    evp_tidak_sah           boolean     NOT NULL DEFAULT false,
    diterima_pada           timestamptz NOT NULL DEFAULT now(),
    UNIQUE (sumber, rujukan_sumber),
    CHECK (tamat >= mula)
);
CREATE INDEX ix_perjalanan_teksi_masa ON teksi.perjalanan (modul, mula DESC);
CREATE INDEX ix_perjalanan_teksi_syarikat ON teksi.perjalanan (syarikat_id, mula DESC);
CREATE INDEX ix_perjalanan_teksi_kenderaan ON teksi.perjalanan (no_pendaftaran, mula DESC);
CREATE INDEX ix_perjalanan_teksi_pemandu ON teksi.perjalanan (pemandu_id, mula DESC);
CREATE INDEX ix_perjalanan_teksi_daerah ON teksi.perjalanan (daerah_mula, mula DESC);

-- Notice from APAD to a taxi / hire car / e-hailing operator about a vehicle, acknowledged in the portal.
CREATE TABLE teksi.notifikasi (
    id                  bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    modul               text        NOT NULL CHECK (modul IN ('TEK', 'EH')),
    no_pendaftaran      text        NOT NULL REFERENCES teras.kenderaan (no_pendaftaran),
    syarikat_id         text        NOT NULL REFERENCES teras.syarikat (id),
    mesej               text        NOT NULL CHECK (length(mesej) BETWEEN 5 AND 1000),
    amaran_id           bigint      REFERENCES telematik.amaran (id),
    perjalanan_id       bigint      REFERENCES teksi.perjalanan (id),
    dihantar_oleh       text        NOT NULL,
    dihantar_pada       timestamptz NOT NULL DEFAULT now(),
    diakui_oleh         text,
    diakui_pada         timestamptz,
    CHECK ((diakui_pada IS NULL) = (diakui_oleh IS NULL))
);
CREATE INDEX ix_notifikasi_teksi_syarikat ON teksi.notifikasi (syarikat_id, dihantar_pada DESC);

-- =============================================================================================
-- SF-EH
-- =============================================================================================
-- An e-hailing operator (EHO) is a teras.syarikat. Its platform pushes data with one Keycloak client (role
-- sistem-ehailing); klien_id ties the token to the company, so a platform can only send data for itself.
CREATE TABLE ehailing.platform (
    syarikat_id         text        PRIMARY KEY REFERENCES teras.syarikat (id),
    nama_platform       text        NOT NULL CHECK (length(nama_platform) BETWEEN 2 AND 100),
    klien_id            text        NOT NULL UNIQUE CHECK (klien_id ~ '^[A-Za-z0-9_.-]{2,64}$'),
    no_lesen_eho        text        CHECK (length(no_lesen_eho) <= 64),
    lesen_luput         date,
    aktif               boolean     NOT NULL DEFAULT true,
    terakhir_terima     timestamptz,
    dicipta_oleh        text        NOT NULL,
    dicipta_pada        timestamptz NOT NULL DEFAULT now(),
    dikemas_kini_pada   timestamptz NOT NULL DEFAULT now()
);

-- e-Hailing Vehicle Permit. GUESS: one eVP per vehicle, reported by the platform the driver applied through; APAD to
-- confirm whether PMHS should instead read eVPs from its own licensing system (iSPKP).
CREATE TABLE ehailing.evp (
    no_pendaftaran      text        PRIMARY KEY REFERENCES teras.kenderaan (no_pendaftaran),
    no_evp              text        NOT NULL UNIQUE CHECK (no_evp ~ '^[A-Z0-9/-]{3,40}$'),
    syarikat_id         text        NOT NULL REFERENCES teras.syarikat (id),
    tarikh_luput        date        NOT NULL,
    status              text        NOT NULL DEFAULT 'SAH' CHECK (status IN ('SAH', 'DIGANTUNG', 'DIBATALKAN')),
    dikemas_kini_pada   timestamptz NOT NULL DEFAULT now()
);

-- Which driver drives which vehicle on which platform. A driver may be on several platforms with the same car, so
-- this is many-to-many; teras.kenderaan.syarikat_id stays with the first platform that registered the car (GUESS).
CREATE TABLE ehailing.pendaftaran (
    syarikat_id         text        NOT NULL REFERENCES teras.syarikat (id),
    pemandu_id          uuid        NOT NULL REFERENCES pemandu.pemandu (id),
    no_pendaftaran      text        NOT NULL REFERENCES teras.kenderaan (no_pendaftaran),
    status              text        NOT NULL DEFAULT 'AKTIF' CHECK (status IN ('AKTIF', 'DIGANTUNG', 'TAMAT')),
    didaftar_pada       timestamptz NOT NULL DEFAULT now(),
    dikemas_kini_pada   timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (syarikat_id, pemandu_id, no_pendaftaran)
);
CREATE INDEX ix_pendaftaran_eh_pemandu ON ehailing.pendaftaran (pemandu_id);
CREATE INDEX ix_pendaftaran_eh_kenderaan ON ehailing.pendaftaran (no_pendaftaran);

-- One row per batch a platform sent, for the integration status page.
CREATE TABLE ehailing.log_terima (
    id                  bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    syarikat_id         text        NOT NULL REFERENCES teras.syarikat (id),
    jenis               text        NOT NULL CHECK (jenis IN ('PEMANDU', 'PERJALANAN', 'KEDUDUKAN')),
    diterima            integer     NOT NULL,
    ditolak             integer     NOT NULL,
    ralat               jsonb,
    masa                timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_log_terima_eh ON ehailing.log_terima (syarikat_id, masa DESC);

-- =============================================================================================
-- Parameters. GUESS: every value; APAD/BPPP to confirm.
-- =============================================================================================
INSERT INTO tadbir.parameter (kunci, nilai, minimum, maksimum, unit, keterangan) VALUES
    ('tek.toleransi_tambang_peratus',      10, 0, 200, '%',
     'Tambang meter yang melebihi tambang jangkaan tarif lebih daripada peratus ini mencetuskan amaran "Tambang berlebihan".'),
    ('tek.toleransi_jarak_peratus',        25, 5, 500, '%',
     'Jarak yang dilaporkan (meter / platform) berbeza daripada jarak jejak GPS lebih daripada peratus ini dicetuskan "Jarak tidak sepadan".'),
    ('tek.toleransi_jarak_minimum_m',    1000, 0, 50000, 'm',
     'Perbezaan jarak di bawah nilai ini tidak dikira, supaya perjalanan pendek tidak dicetuskan kerana selang GPS.'),
    ('tek.surcaj_malam_mula_jam',           0, 0, 23, 'jam',
     'Surcaj malam tarif teksi bermula pada jam ini (waktu Malaysia).'),
    ('tek.surcaj_malam_tamat_jam',          6, 0, 23, 'jam',
     'Surcaj malam tarif teksi tamat pada jam ini (waktu Malaysia).'),
    ('eh.hari_amaran_evp',                 30, 0, 365, 'hari',
     'eVP yang tamat dalam tempoh ini dipaparkan sebagai "Hampir tamat".');

-- ---------- Shared settings (V0002a): parameter groups and editable labels ----------
INSERT INTO tadbir.kumpulan_parameter (kod, nama, susunan) VALUES
    ('tek', 'Mod Teksi & Kereta Sewa', 90),
    ('eh',  'Mod E-Hailing',           100)
ON CONFLICT (kod) DO NOTHING;

INSERT INTO tadbir.kategori_kod (kod, nama, keterangan, boleh_tambah) VALUES
    ('status_evp',            'Status eVP',                 'Status permit kenderaan e-hailing (eVP) seperti dipaparkan.', false),
    ('status_pendaftaran_eh', 'Status pendaftaran e-hailing', 'Status pemandu dan kenderaan dengan sesuatu platform.', false),
    -- Codes can be added: the trip intake accepts every active code in this list.
    ('kaedah_bayaran',        'Kaedah bayaran tambang',     'Kaedah bayaran yang diterima daripada meter teksi dan platform e-hailing.', true)
ON CONFLICT (kod) DO NOTHING;

INSERT INTO tadbir.senarai_kod (kategori, kod, nama, susunan) VALUES
    ('jenis_amaran',          'TAMBANG_BERLEBIHAN', 'Tambang melebihi tarif',   290),
    ('jenis_amaran',          'JARAK_TIDAK_SEPADAN', 'Jarak tidak sepadan',     300),
    ('jenis_amaran',          'PEMANDU_TIDAK_SAH',  'Pemandu tanpa PSV sah',    310),
    ('jenis_amaran',          'EVP_TIDAK_SAH',      'eVP tidak sah',            320),
    ('status_evp',            'SAH',                'Sah',                      10),
    ('status_evp',            'HAMPIR_TAMAT',       'Hampir tamat',             20),
    ('status_evp',            'TAMAT',              'Tamat',                    30),
    ('status_evp',            'DIGANTUNG',          'Digantung',                40),
    ('status_evp',            'DIBATALKAN',         'Dibatalkan',               50),
    ('status_evp',            'TIADA',              'Tiada eVP',                60),
    ('status_pendaftaran_eh', 'AKTIF',              'Aktif',                    10),
    ('status_pendaftaran_eh', 'DIGANTUNG',          'Digantung',                20),
    ('status_pendaftaran_eh', 'TAMAT',              'Tamat',                    30),
    ('kaedah_bayaran',        'TUNAI',              'Tunai',                    10),
    ('kaedah_bayaran',        'KAD',                'Kad',                      20),
    ('kaedah_bayaran',        'EWALLET',            'e-Dompet',                 30),
    ('kaedah_bayaran',        'KUPON',              'Kupon',                    40),
    ('kaedah_bayaran',        'LAIN',               'Lain-lain',                50)
ON CONFLICT (kategori, kod) DO NOTHING;

-- ---------- More guessed rules as settings (Moktar 19/12/2026: "make all guess dynamic") ----------
INSERT INTO tadbir.parameter (kunci, nilai, minimum, maksimum, unit, keterangan, pilihan) VALUES
    ('tek.bundar_tambang_sen',       1, 1, 100, 'sen',
     'Jumlah tambang meter dibundarkan ke atas kepada gandaan nilai ini (1 = ke sen terdekat, 10 = ke 10 sen).', NULL),
    ('tek.tahap_tambang_berlebihan', 2, 1, 4, '', 'Tahap amaran apabila tambang melebihi tarif.',
     '{"1": "Rendah", "2": "Sederhana", "3": "Tinggi", "4": "Kritikal"}'),
    ('tek.tahap_jarak_tidak_sepadan', 1, 1, 4, '', 'Tahap amaran apabila jarak dilaporkan tidak sepadan dengan jejak GPS.',
     '{"1": "Rendah", "2": "Sederhana", "3": "Tinggi", "4": "Kritikal"}'),
    ('tek.tahap_pemandu_tidak_sah',  3, 1, 4, '', 'Tahap amaran perjalanan oleh pemandu tanpa PSV sah (teksi dan e-hailing).',
     '{"1": "Rendah", "2": "Sederhana", "3": "Tinggi", "4": "Kritikal"}'),
    ('eh.tahap_evp_tidak_sah',       3, 1, 4, '', 'Tahap amaran perjalanan e-hailing tanpa eVP sah.',
     '{"1": "Rendah", "2": "Sederhana", "3": "Tinggi", "4": "Kritikal"}'),
    ('eh.pemandu_wajib_dikenali',    1, 0, 1, '',
     'Perjalanan e-hailing oleh pemandu yang tiada dalam Pangkalan Data Pemandu dibenderakan sebagai pemandu tidak sah.',
     '{"0": "Tidak", "1": "Ya"}'),
    ('eh.kenderaan_syarikat_lain',   1, 0, 1, '',
     'Platform boleh mendaftarkan kenderaan yang sudah berdaftar di bawah syarikat lain (cth. teksi yang turut mengambil tempahan e-hailing).',
     '{"0": "Tidak", "1": "Ya"}'),
    ('eh.maks_semakan_agensi',      50, 0, 500, 'pemandu',
     'Bilangan pemandu baharu sekelompok yang disemak terus dengan agensi (PSV, saman, saringan); selebihnya disemak apabila dibuka.', NULL),
    ('tek.hari_maks_lewat',         30, 1, 90, 'hari', 'Perjalanan yang lebih lama daripada nilai ini ditolak semasa diterima.', NULL),
    ('tek.jam_maks_perjalanan',     24, 1, 72, 'jam', 'Tempoh maksimum satu perjalanan teksi atau e-hailing.', NULL),
    ('tek.hari_maks_laporan',       31, 1, 366, 'hari', 'Julat tarikh maksimum senarai perjalanan dan laporan negeri/daerah.', NULL),
    ('eh.hari_maks_eksport_laluan',  7, 1, 31, 'hari', 'Julat tarikh maksimum eksport laluan e-hailing (GeoJSON).', NULL)
ON CONFLICT (kunci) DO NOTHING;
