-- Phase 1 Q2: Pangkalan Data Pemandu (SF-PDP) and the integration layer (SF-API).
-- Proposal s.5.3: one central driver repository with three access modules (Pengendali, Awam, Pentadbiran)
-- and status checks against MySIKAP (JPJ), PDRM and AADK. PMHS only reads screening STATUS; it does not run
-- screenings. The 56-field APAD dictionary is still pending, so columns cover category D (profile, licence)
-- and the parts of B/E the modules need.

CREATE SCHEMA IF NOT EXISTS pemandu;    -- driver repository, operator searches, public complaints
CREATE SCHEMA IF NOT EXISTS integrasi;  -- agency connectors and external API call log

-- ---------------------------------------------------------------------------------------------
-- Drivers. no_kp is personal data under Akta 709 (PDPA): never shown to the public, masked for operators
-- outside their own search results. kod_qr is a random token printed on the driver's card; it carries no
-- personal data and can be re-issued (old cards stop working).
CREATE TABLE pemandu.pemandu (
    id                  uuid        PRIMARY KEY DEFAULT gen_random_uuid(),
    no_kp               text        NOT NULL UNIQUE CHECK (no_kp ~ '^[0-9]{12}$'),
    nama                text        NOT NULL CHECK (length(nama) BETWEEN 2 AND 150),
    no_telefon          text,
    syarikat_id         text        REFERENCES teras.syarikat (id),   -- current employer, NULL = none
    status              text        NOT NULL DEFAULT 'AKTIF' CHECK (status IN ('AKTIF', 'DIGANTUNG', 'TIDAK_AKTIF')),
    kod_qr              text        NOT NULL UNIQUE CHECK (kod_qr ~ '^[A-Za-z0-9_-]{16,64}$'),
    agensi_disemak_pada timestamptz,                                  -- last successful agency refresh
    dicipta_pada        timestamptz NOT NULL DEFAULT now(),
    dicipta_oleh        text        NOT NULL,
    dikemas_kini_pada   timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_pemandu_syarikat ON pemandu.pemandu (syarikat_id);
CREATE INDEX ix_pemandu_nama ON pemandu.pemandu (lower(nama));

-- Licences from MySIKAP (JPJ). PSV = vehicle for passengers, GDL = goods driving licence, CDL = competent driving
-- licence (class). The whole set for a driver is replaced on every successful MySIKAP refresh.
CREATE TABLE pemandu.lesen (
    pemandu_id      uuid        NOT NULL REFERENCES pemandu.pemandu (id) ON DELETE CASCADE,
    jenis           text        NOT NULL CHECK (jenis IN ('CDL', 'PSV', 'GDL')),
    kelas           text        NOT NULL DEFAULT '',
    tarikh_luput    date,
    status          text        NOT NULL CHECK (status IN ('SAH', 'TAMAT', 'DIGANTUNG', 'DIBATALKAN')),
    sumber          text        NOT NULL DEFAULT 'MYSIKAP',
    dikemas_kini_pada timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (pemandu_id, jenis, kelas)
);

-- Summons (JPJ/PDRM), drug/alcohol screening status (AADK) and disciplinary notes. Agency rows are replaced per
-- source on refresh; DISIPLIN rows are entered by APAD and kept.
CREATE TABLE pemandu.rekod (
    id              bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    pemandu_id      uuid        NOT NULL REFERENCES pemandu.pemandu (id) ON DELETE CASCADE,
    jenis           text        NOT NULL CHECK (jenis IN ('SAMAN', 'SARINGAN', 'DISIPLIN')),
    sumber          text        NOT NULL CHECK (sumber IN ('MYSIKAP', 'PDRM', 'AADK', 'APAD')),
    tarikh          date        NOT NULL,
    rujukan         text,
    keputusan       text        NOT NULL,   -- SARINGAN: LULUS / GAGAL; SAMAN: BELUM_SELESAI / SELESAI; DISIPLIN: free text
    keterangan      text,
    dicipta_pada    timestamptz NOT NULL DEFAULT now(),
    dicipta_oleh    text        NOT NULL DEFAULT 'sistem'
);
CREATE INDEX ix_rekod_pemandu ON pemandu.rekod (pemandu_id, tarikh DESC);

-- Driver <-> vehicle assignments. Alerts raised on the vehicle during an assignment count against the driver,
-- which is how SF-TB alerts (per vehicle) become driver performance. One open assignment per driver and per vehicle.
CREATE TABLE pemandu.penugasan (
    id              bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    pemandu_id      uuid        NOT NULL REFERENCES pemandu.pemandu (id),
    no_pendaftaran  text        NOT NULL REFERENCES teras.kenderaan (no_pendaftaran),
    syarikat_id     text        NOT NULL REFERENCES teras.syarikat (id),
    mula            timestamptz NOT NULL DEFAULT now(),
    tamat           timestamptz,
    dicipta_oleh    text        NOT NULL,
    CHECK (tamat IS NULL OR tamat > mula)
);
CREATE UNIQUE INDEX ux_penugasan_pemandu_terbuka ON pemandu.penugasan (pemandu_id) WHERE tamat IS NULL;
CREATE UNIQUE INDEX ux_penugasan_kenderaan_terbuka ON pemandu.penugasan (no_pendaftaran) WHERE tamat IS NULL;
CREATE INDEX ix_penugasan_kenderaan_masa ON pemandu.penugasan (no_pendaftaran, mula);

-- ---------------------------------------------------------------------------------------------
-- Modul Pengendali: paid searches. Each search that finds a driver is charged caj_sen; a search with no match is
-- logged but free. Searches are billed monthly per company (pemandu.bil). The IC typed is not stored, only the
-- driver found, so the log holds no personal data of people outside the repository.
CREATE TABLE pemandu.bil (
    id              bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    no_bil          text        NOT NULL UNIQUE,
    syarikat_id     text        NOT NULL REFERENCES teras.syarikat (id),
    bulan           date        NOT NULL CHECK (extract(day FROM bulan) = 1),
    bilangan_carian integer     NOT NULL,
    jumlah_sen      integer     NOT NULL CHECK (jumlah_sen >= 0),
    status          text        NOT NULL DEFAULT 'BELUM_DIBAYAR' CHECK (status IN ('BELUM_DIBAYAR', 'DIBAYAR', 'DIBATALKAN')),
    rujukan_gerbang text,           -- reference returned by iSPKP / iGFMAS when the bill is sent
    rujukan_bayaran text,           -- receipt number once paid
    dijana_pada     timestamptz NOT NULL DEFAULT now(),
    dijana_oleh     text        NOT NULL,
    dibayar_pada    timestamptz,
    CHECK ((status = 'DIBAYAR') = (dibayar_pada IS NOT NULL))
);
-- One live bill per company and month; a cancelled bill frees the slot for its replacement.
CREATE UNIQUE INDEX ux_bil_syarikat_bulan ON pemandu.bil (syarikat_id, bulan) WHERE status <> 'DIBATALKAN';

CREATE TABLE pemandu.carian (
    id              bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    masa            timestamptz NOT NULL DEFAULT now(),
    syarikat_id     text        NOT NULL REFERENCES teras.syarikat (id),
    pengguna        text        NOT NULL,
    tujuan          text        NOT NULL CHECK (tujuan IN ('PENGAMBILAN', 'SEMAKAN_BERKALA', 'SIASATAN')),
    pemandu_id      uuid        REFERENCES pemandu.pemandu (id),
    caj_sen         integer     NOT NULL CHECK (caj_sen >= 0),
    bil_id          bigint      REFERENCES pemandu.bil (id)
);
CREATE INDEX ix_carian_syarikat_masa ON pemandu.carian (syarikat_id, masa DESC);
CREATE INDEX ix_carian_belum_dibil ON pemandu.carian (syarikat_id, masa) WHERE bil_id IS NULL AND caj_sen > 0;

-- ---------------------------------------------------------------------------------------------
-- Modul Awam: complaints (aduan mutu perkhidmatan) and operator ratings, both anonymous-capable.
CREATE SEQUENCE pemandu.no_aduan_seq;

CREATE TABLE pemandu.aduan (
    id              bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    no_rujukan      text        NOT NULL UNIQUE,
    pemandu_id      uuid        REFERENCES pemandu.pemandu (id),
    syarikat_id     text        REFERENCES teras.syarikat (id),
    no_pendaftaran  text,
    kategori        text        NOT NULL CHECK (kategori IN ('PEMANDUAN_BAHAYA', 'KELAKUAN', 'KENDERAAN_TIDAK_SELAMAT', 'TAMBANG', 'LEWAT_TIDAK_HADIR', 'LAIN')),
    keterangan      text        NOT NULL CHECK (length(keterangan) BETWEEN 10 AND 2000),
    masa_kejadian   timestamptz,
    lokasi_kejadian text,
    nama_pengadu    text,
    telefon_pengadu text,
    emel_pengadu    text,
    status          text        NOT NULL DEFAULT 'BARU' CHECK (status IN ('BARU', 'DALAM_SIASATAN', 'SELESAI', 'DITOLAK')),
    berasas         boolean,    -- set when closed: TRUE counts against the driver's score
    catatan_pegawai text,       -- shown to the complainant on the status page
    ditugaskan_kepada text,
    dicipta_pada    timestamptz NOT NULL DEFAULT now(),
    dikemas_kini_pada timestamptz NOT NULL DEFAULT now(),
    dikemas_kini_oleh text,
    CHECK (status IN ('SELESAI', 'DITOLAK') OR berasas IS NULL)
);
CREATE INDEX ix_aduan_status ON pemandu.aduan (status, dicipta_pada DESC);
CREATE INDEX ix_aduan_pemandu ON pemandu.aduan (pemandu_id, dicipta_pada DESC);
CREATE INDEX ix_aduan_syarikat ON pemandu.aduan (syarikat_id, dicipta_pada DESC);

CREATE TABLE pemandu.penilaian_syarikat (
    id              bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    syarikat_id     text        NOT NULL REFERENCES teras.syarikat (id),
    pemandu_id      uuid        REFERENCES pemandu.pemandu (id),
    bintang         smallint    NOT NULL CHECK (bintang BETWEEN 1 AND 5),
    ulasan          text        CHECK (length(ulasan) <= 500),
    dicipta_pada    timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_penilaian_syarikat ON pemandu.penilaian_syarikat (syarikat_id, dicipta_pada DESC);

-- Announcements shown on the public portal (Modul Pentadbiran PDP: "pengumuman & kandungan portal").
CREATE TABLE tadbir.pengumuman (
    id              integer     GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    tajuk           text        NOT NULL CHECK (length(tajuk) BETWEEN 3 AND 200),
    isi             text        NOT NULL CHECK (length(isi) BETWEEN 3 AND 4000),
    mula            timestamptz NOT NULL DEFAULT now(),
    tamat           timestamptz,
    aktif           boolean     NOT NULL DEFAULT true,
    dicipta_pada    timestamptz NOT NULL DEFAULT now(),
    dikemas_kini_pada timestamptz NOT NULL DEFAULT now(),
    CHECK (tamat IS NULL OR tamat > mula)
);

-- ---------------------------------------------------------------------------------------------
-- Integration layer (SF-API): one row per call, outbound to an agency or inbound on the external API.
-- No personal data: the driver id at most, never an IC number.
CREATE TABLE integrasi.log_panggilan (
    id              bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    masa            timestamptz NOT NULL DEFAULT now(),
    arah            text        NOT NULL CHECK (arah IN ('KELUAR', 'MASUK')),
    sistem          text        NOT NULL,   -- MYSIKAP, PDRM, AADK, ISPKP for outbound; client id for inbound
    operasi         text        NOT NULL,
    berjaya         boolean     NOT NULL,
    tempoh_ms       integer     NOT NULL,
    kod_status      integer,
    ralat           text,
    pemandu_id      uuid
);
CREATE INDEX ix_log_panggilan_sistem_masa ON integrasi.log_panggilan (arah, sistem, masa DESC);
CREATE INDEX ix_log_panggilan_masa ON integrasi.log_panggilan (masa DESC);

-- ---------------------------------------------------------------------------------------------
-- GUESS: every value below; APAD/BPPP to confirm. Score = 100 minus weighted events in the window, floored at 0.
INSERT INTO tadbir.parameter (kunci, nilai, minimum, maksimum, unit, keterangan) VALUES
    ('pdp.caj_carian_sen',                500, 0, 100000, 'sen',
     'Caj bagi setiap carian pemandu oleh pengendali yang menjumpai rekod. Carian tanpa padanan tidak dicaj.'),
    ('pdp.jam_lihat_semula_percuma',       24, 0, 720,   'jam',
     'Pengendali boleh membuka semula keputusan carian yang sama dalam tempoh ini tanpa caj baharu.'),
    ('pdp.had_umur_data_agensi_jam',       24, 1, 720,   'jam',
     'Data MySIKAP/PDRM/AADK yang lebih lama daripada ini disegarkan semasa carian atau semakan profil.'),
    ('pdp.tetingkap_prestasi_hari',        90, 7, 730,   'hari',
     'Tempoh amaran telematik dan aduan yang dikira dalam skor prestasi pemandu.'),
    ('pdp.pemberat_laju',                   2, 0, 50,    'mata',
     'Mata ditolak bagi setiap amaran laju berlebihan semasa pemandu ditugaskan pada kenderaan.'),
    ('pdp.pemberat_kasar',                  1, 0, 50,    'mata',
     'Mata ditolak bagi setiap brek, pecutan atau belokan kasar.'),
    ('pdp.pemberat_keletihan',              3, 0, 50,    'mata',
     'Mata ditolak bagi setiap amaran keletihan.'),
    ('pdp.pemberat_hentaman',              10, 0, 100,   'mata',
     'Mata ditolak bagi setiap hentaman (disahkan peranti atau disyaki).'),
    ('pdp.pemberat_aduan',                  5, 0, 100,   'mata',
     'Mata ditolak bagi setiap aduan awam yang ditutup sebagai berasas.'),
    ('pdp.pemberat_saman',                  3, 0, 100,   'mata',
     'Mata ditolak bagi setiap saman JPJ/PDRM yang belum selesai.'),
    ('pdp.skor_risiko_sederhana',          80, 1, 100,   'skor',
     'Skor di bawah nilai ini dikategorikan risiko SEDERHANA.'),
    ('pdp.skor_risiko_tinggi',             60, 0, 99,    'skor',
     'Skor di bawah nilai ini dikategorikan risiko TINGGI.');

-- Name for the pdp parameter group in Parameter sistem (shared settings, V0002a).
INSERT INTO tadbir.kumpulan_parameter (kod, nama, susunan) VALUES ('pdp', 'Pangkalan data pemandu', 50);
