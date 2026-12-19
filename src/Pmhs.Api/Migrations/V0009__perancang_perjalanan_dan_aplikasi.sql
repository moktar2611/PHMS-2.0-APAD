-- =============================================================================================
-- Phase 2 Q3: Journey Planner (SF-JP) and mobile apps (SF-MOB).
--   jp   : public journey planning over PMHS bus trips (POI for search, notices to riders)
--   apl  : driver app (daily checklists with signature, SOS, two-way messages, reward points)
-- Every guessed rule is a row in tadbir.parameter or tadbir.senarai_kod so APAD can change it in
-- Parameter sistem / Senarai kod without a release.
-- =============================================================================================

CREATE SCHEMA IF NOT EXISTS jp;
CREATE SCHEMA IF NOT EXISTS apl;

-- Stop accessibility shown on the public board ("Kebolehcapaian OKU tersedia").
ALTER TABLE bas.hentian ADD COLUMN mesra_oku boolean NOT NULL DEFAULT false;

-- ---------------------------------------------------------------------------------------------
-- Points of interest: search targets for the planner ("carian lokasi cepat dengan autofill") and facilities
-- shown to drivers along their route (R&R, fuel, food). Kept by APAD (UrusHentian).
-- ---------------------------------------------------------------------------------------------
CREATE TABLE jp.poi (
    id                  integer     GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    nama                text        NOT NULL CHECK (length(nama) BETWEEN 2 AND 200),
    kategori            text        NOT NULL,                 -- tadbir.senarai_kod kategori_poi
    lokasi              geography(Point, 4326) NOT NULL,
    alamat              text        CHECK (length(alamat) <= 300),
    aktif               boolean     NOT NULL DEFAULT true,
    dikemas_kini_oleh   text        NOT NULL,
    dikemas_kini_pada   timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_poi_lokasi ON jp.poi USING gist (lokasi) WHERE aktif;
CREATE INDEX ix_poi_nama ON jp.poi (lower(nama));

-- Notices to riders: disruptions, route changes, delays. Optional link to a route and/or stop.
CREATE TABLE jp.notis (
    id                  integer     GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    jenis               text        NOT NULL,                 -- tadbir.senarai_kod jenis_notis_jp
    tajuk               text        NOT NULL CHECK (length(tajuk) BETWEEN 3 AND 200),
    isi                 text        NOT NULL CHECK (length(isi) BETWEEN 3 AND 2000),
    tajuk_en            text        CHECK (length(tajuk_en) <= 200),
    isi_en              text        CHECK (length(isi_en) <= 2000),
    laluan_id           integer     REFERENCES bas.laluan (id),
    hentian_id          integer     REFERENCES bas.hentian (id),
    mula                timestamptz NOT NULL,
    tamat               timestamptz,
    dicipta_oleh        text        NOT NULL,
    dicipta_pada        timestamptz NOT NULL DEFAULT now(),
    CHECK (tamat IS NULL OR tamat > mula)
);
CREATE INDEX ix_notis_masa ON jp.notis (mula DESC);

-- ---------------------------------------------------------------------------------------------
-- Driver app. Every write from the app carries a client UUID so the offline queue can resend safely.
-- ---------------------------------------------------------------------------------------------
CREATE TABLE apl.semakan_harian (
    id                  bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    uuid_klien          uuid        NOT NULL UNIQUE,
    pemandu_id          uuid        NOT NULL REFERENCES pemandu.pemandu (id),
    syarikat_id         text        REFERENCES teras.syarikat (id),
    no_pendaftaran      text        REFERENCES teras.kenderaan (no_pendaftaran),
    jenis               text        NOT NULL CHECK (jenis IN ('KENDERAAN', 'PEMANDU')),
    tarikh              date        NOT NULL,                 -- Malaysia service day of masa_klien
    masa_klien          timestamptz NOT NULL,                 -- when the driver signed (may be earlier than received if offline)
    item                jsonb       NOT NULL,                 -- [{kod, nama, ok, catatan}]
    lulus               boolean     NOT NULL,
    tandatangan_png     bytea       NOT NULL,
    cincang_sha256      text        NOT NULL,                 -- hash of the signed content (integrity check)
    lokasi              geography(Point, 4326),
    diterima_pada       timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_semakan_pemandu_tarikh ON apl.semakan_harian (pemandu_id, tarikh DESC);
CREATE INDEX ix_semakan_syarikat_tarikh ON apl.semakan_harian (syarikat_id, tarikh DESC);

CREATE TABLE apl.sos (
    id                  bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    uuid_klien          uuid        NOT NULL UNIQUE,
    pemandu_id          uuid        NOT NULL REFERENCES pemandu.pemandu (id),
    syarikat_id         text        REFERENCES teras.syarikat (id),
    no_pendaftaran      text,
    masa_klien          timestamptz NOT NULL,
    lokasi              geography(Point, 4326),
    catatan             text        CHECK (length(catatan) <= 500),
    amaran_id           bigint      REFERENCES telematik.amaran (id),
    rakaman_id          bigint      REFERENCES telematik.rakaman_hentaman (id),
    diterima_pada       timestamptz NOT NULL DEFAULT now(),
    ditangani_pada      timestamptz,
    ditangani_oleh      text,
    tindakan            text        CHECK (length(tindakan) <= 500),
    CHECK ((ditangani_pada IS NULL) = (ditangani_oleh IS NULL))
);
CREATE INDEX ix_sos_syarikat ON apl.sos (syarikat_id, masa_klien DESC);

-- SOS from the driver app opens a crash recording like a device collision does.
ALTER TABLE telematik.rakaman_hentaman DROP CONSTRAINT IF EXISTS rakaman_hentaman_punca_check;
ALTER TABLE telematik.rakaman_hentaman ADD CONSTRAINT rakaman_hentaman_punca_check
    CHECK (punca IN ('PENYEDIA', 'PMHS', 'MANUAL', 'APLIKASI'));

CREATE TABLE apl.mesej (
    id                  bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    uuid_klien          uuid        UNIQUE,                   -- driver messages only
    pemandu_id          uuid        NOT NULL REFERENCES pemandu.pemandu (id),
    syarikat_id         text        REFERENCES teras.syarikat (id),
    arah                text        NOT NULL CHECK (arah IN ('DARI_PEMANDU', 'KE_PEMANDU')),
    pengirim            text        NOT NULL,                 -- username; for KE_PEMANDU also shows who (operator / APAD)
    pihak               text        NOT NULL CHECK (pihak IN ('PEMANDU', 'PENGENDALI', 'APAD')),
    isi                 text        NOT NULL CHECK (length(isi) BETWEEN 1 AND 1000),
    masa                timestamptz NOT NULL DEFAULT now(),
    dibaca_pada         timestamptz
);
CREATE INDEX ix_mesej_pemandu ON apl.mesej (pemandu_id, id DESC);
CREATE INDEX ix_mesej_belum_dibaca ON apl.mesej (syarikat_id) WHERE arah = 'DARI_PEMANDU' AND dibaca_pada IS NULL;

-- Reward point ledger. One row per driver, day and reason, so the award job can rerun safely.
CREATE TABLE apl.mata_ganjaran (
    id                  bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    pemandu_id          uuid        NOT NULL REFERENCES pemandu.pemandu (id),
    tarikh              date        NOT NULL,
    sebab               text        NOT NULL,                 -- tadbir.senarai_kod sebab_mata_ganjaran
    mata                integer     NOT NULL,
    butiran             text,
    dicipta_pada        timestamptz NOT NULL DEFAULT now(),
    UNIQUE (pemandu_id, tarikh, sebab)
);
CREATE INDEX ix_mata_pemandu ON apl.mata_ganjaran (pemandu_id, tarikh DESC);

-- =============================================================================================
-- Settings. GUESS: every value; APAD to confirm. Editable in Parameter sistem.
-- =============================================================================================
INSERT INTO tadbir.kumpulan_parameter (kod, nama, susunan) VALUES
    ('jp',  'Journey Planner',          110),
    ('apl', 'Aplikasi mudah alih pemandu', 120)
ON CONFLICT (kod) DO NOTHING;

INSERT INTO tadbir.parameter (kunci, nilai, minimum, maksimum, unit, keterangan, skala, pilihan) VALUES
    ('jp.jalan_maks_m',            800, 100, 3000, 'm',
     'Jarak jalan kaki maksimum dari lokasi pelepasan ke hentian pertama, dan dari hentian terakhir ke destinasi.', 0, NULL),
    ('jp.radius_pertukaran_m',     300, 0, 1000, 'm',
     'Jarak jalan kaki maksimum antara dua hentian untuk bertukar bas (0 = tukar di hentian yang sama sahaja).', 0, NULL),
    ('jp.laju_jalan_m_minit',       75, 30, 150, 'm/minit', 'Kelajuan jalan kaki yang digunakan untuk anggaran masa berjalan.', 0, NULL),
    ('jp.faktor_jalan',             13, 10, 30, '×',
     'Jarak jalan kaki sebenar dianggarkan sebagai jarak garis lurus didarab faktor ini (lencongan jalan).', 1, NULL),
    ('jp.minit_tukar_minimum',       3, 0, 30, 'minit', 'Masa minimum antara turun dan naik bas lain semasa pertukaran.', 0, NULL),
    ('jp.maks_pertukaran',           2, 0, 3, 'kali', 'Bilangan maksimum pertukaran bas dalam satu cadangan perjalanan.', 0, NULL),
    ('jp.jam_tetingkap',             3, 1, 12, 'jam', 'Perjalanan bas yang bertolak dalam tempoh ini selepas masa dipilih sahaja dipertimbangkan.', 0, NULL),
    ('jp.bilangan_cadangan',         3, 1, 6, 'cadangan', 'Bilangan maksimum cadangan perjalanan dipaparkan bagi satu carian.', 0, NULL),
    ('jp.minit_papan_ketibaan',    120, 15, 720, 'minit', 'Papan ketibaan hentian memaparkan bas yang dijadualkan tiba dalam tempoh ini.', 0, NULL),
    ('jp.minit_lewat_dipaparkan',    2, 0, 30, 'minit', 'Kelewatan sekurang-kurangnya nilai ini dipaparkan sebagai "Lewat" kepada orang awam.', 0, NULL),
    ('jp.radius_berdekatan_m',    1000, 100, 5000, 'm', 'Radius carian "Hentian berdekatan".', 0, NULL),
    ('jp.minit_data_langsung',      15, 1, 60, 'minit',
     'Kedudukan kenderaan lebih lama daripada nilai ini tidak digunakan untuk ETA atau peta langsung.', 0, NULL),
    ('jp.anggaran_teksi',            1, 0, 1, '',
     'Paparkan anggaran tambang teksi (ikut tarif teksi) bagi perjalanan dari pelepasan ke destinasi.', 0, '{"0": "Tidak", "1": "Ya"}'),
    ('jp.faktor_jalan_raya',        14, 10, 30, '×', 'Jarak jalan raya bagi anggaran teksi = jarak garis lurus × faktor ini.', 1, NULL),
    ('jp.laju_purata_teksi_kmj',    30, 5, 100, 'km/j', 'Kelajuan purata teksi bagi anggaran masa perjalanan teksi.', 0, NULL),
    ('apl.radius_kemudahan_m',    5000, 500, 50000, 'm',
     'Aplikasi pemandu memaparkan kemudahan (R&R, stesen minyak, tempat makan) dan zon larangan dalam radius ini.', 0, NULL),
    ('apl.saiz_maks_tandatangan_kb', 200, 10, 1000, 'KB', 'Saiz maksimum imej tandatangan digital yang diterima.', 0, NULL),
    ('apl.jam_maks_luar_talian',    72, 1, 720, 'jam',
     'Rekod yang disimpan semasa luar talian dan dihantar lebih lewat daripada tempoh ini ditolak.', 0, NULL),
    ('apl.amaran_semakan_gagal',     1, 0, 1, '',
     'Cipta amaran kepada pengendali apabila senarai semak harian kenderaan ada item tidak lulus.', 0, '{"0": "Tidak", "1": "Ya"}'),
    ('apl.tahap_semakan_gagal',      2, 1, 4, '', 'Tahap amaran senarai semak kenderaan tidak lulus.', 0,
     '{"1": "Rendah", "2": "Sederhana", "3": "Tinggi", "4": "Kritikal"}'),
    ('apl.amaran_tanpa_semakan',     1, 0, 1, '',
     'Cipta amaran apabila bas memulakan perjalanan sedangkan pemandunya belum lulus senarai semak harian (kenderaan dan pemandu).', 0,
     '{"0": "Tidak", "1": "Ya"}'),
    ('apl.tahap_tanpa_semakan',      2, 1, 4, '', 'Tahap amaran perjalanan dimulakan tanpa senarai semak harian.', 0,
     '{"1": "Rendah", "2": "Sederhana", "3": "Tinggi", "4": "Kritikal"}'),
    ('apl.mata_semakan_lengkap',     5, 0, 100, 'mata', 'Mata ganjaran apabila kedua-dua senarai semak harian (kenderaan dan pemandu) lulus pada hari itu.', 0, NULL),
    ('apl.mata_hari_tanpa_amaran',  10, 0, 100, 'mata',
     'Mata ganjaran bagi setiap hari bertugas tanpa amaran pemanduan (laju, brek/pecutan/belokan kasar, keletihan).', 0, NULL),
    ('apl.mata_perjalanan_tepat',    2, 0, 100, 'mata', 'Mata ganjaran bagi setiap perjalanan bas yang tepat masa.', 0, NULL),
    ('apl.skor_minimum_ganjaran',   60, 0, 100, 'skor',
     'Pemandu dengan skor prestasi di bawah nilai ini tidak menerima mata ganjaran harian.', 0, NULL)
ON CONFLICT (kunci) DO NOTHING;

-- =============================================================================================
-- Code lists (Senarai kod). boleh_tambah = APAD may add codes; the app reads the active ones.
-- =============================================================================================
INSERT INTO tadbir.kategori_kod (kod, nama, keterangan, boleh_tambah) VALUES
    ('kategori_poi',            'Kategori lokasi (POI)', 'Kategori lokasi untuk carian Journey Planner dan kemudahan dalam aplikasi pemandu.', true),
    ('kategori_poi_pemandu',    'Kemudahan untuk pemandu', 'Kategori POI yang dipaparkan sebagai kemudahan sepanjang laluan dalam aplikasi pemandu (kod mesti wujud dalam Kategori lokasi).', true),
    ('jenis_notis_jp',          'Jenis notis Journey Planner', 'Jenis notis perjalanan kepada orang awam.', true),
    ('mod_awam_jp',             'Mod dalam Journey Planner', 'Mod kenderaan (kod Mod kenderaan) yang laluannya dipaparkan kepada orang awam dalam Journey Planner.', true),
    ('item_semakan_kenderaan',  'Senarai semak harian kenderaan', 'Item yang wajib disemak pemandu setiap hari sebelum perkhidmatan (aplikasi pemandu).', true),
    ('item_semakan_pemandu',    'Senarai semak harian pemandu', 'Item kesediaan memandu yang wajib diakui pemandu setiap hari (aplikasi pemandu).', true),
    ('sebab_mata_ganjaran',     'Sebab mata ganjaran', 'Sebab mata ganjaran pemandu.', false),
    ('jenis_amaran_ganjaran',   'Amaran yang membatalkan mata harian', 'Jenis amaran (kod Jenis amaran) yang menyebabkan pemandu tidak layak mata "Hari tanpa amaran".', true)
ON CONFLICT (kod) DO NOTHING;

INSERT INTO tadbir.senarai_kod (kategori, kod, nama, susunan) VALUES
    ('kategori_poi', 'STESEN_REL',        'Stesen rel', 10),
    ('kategori_poi', 'TERMINAL',          'Terminal pengangkutan', 20),
    ('kategori_poi', 'HOSPITAL',          'Hospital / klinik', 30),
    ('kategori_poi', 'PEJABAT_KERAJAAN',  'Pejabat kerajaan', 40),
    ('kategori_poi', 'PUSAT_BELI_BELAH',  'Pusat beli-belah', 50),
    ('kategori_poi', 'PENDIDIKAN',        'Institusi pendidikan', 60),
    ('kategori_poi', 'TARIKAN_PELANCONG', 'Tarikan pelancong', 70),
    ('kategori_poi', 'RNR',               'Hentian rehat (R&R)', 80),
    ('kategori_poi', 'STESEN_MINYAK',     'Stesen minyak', 90),
    ('kategori_poi', 'TEMPAT_MAKAN',      'Tempat makan', 100),
    ('kategori_poi', 'LAIN',              'Lain-lain', 900),
    ('kategori_poi_pemandu', 'RNR',           'Hentian rehat (R&R)', 10),
    ('kategori_poi_pemandu', 'STESEN_MINYAK', 'Stesen minyak', 20),
    ('kategori_poi_pemandu', 'TEMPAT_MAKAN',  'Tempat makan', 30),
    ('kategori_poi_pemandu', 'HOSPITAL',      'Hospital / klinik', 40),
    ('jenis_notis_jp', 'GANGGUAN',         'Gangguan perkhidmatan', 10),
    ('jenis_notis_jp', 'PERUBAHAN_LALUAN', 'Perubahan laluan', 20),
    ('jenis_notis_jp', 'KELEWATAN',        'Kelewatan', 30),
    ('jenis_notis_jp', 'MAKLUMAN',         'Makluman', 40),
    ('mod_awam_jp', 'BAS_HENTI',   'Bas berhenti-henti', 10),
    ('mod_awam_jp', 'BAS_EKSPRES', 'Bas ekspres', 20),
    ('item_semakan_kenderaan', 'BREK',            'Brek berfungsi dengan baik', 10),
    ('item_semakan_kenderaan', 'TAYAR',           'Tayar: bunga dan tekanan mencukupi, tiada kerosakan', 20),
    ('item_semakan_kenderaan', 'LAMPU',           'Lampu hadapan, belakang, brek dan isyarat', 30),
    ('item_semakan_kenderaan', 'CERMIN',          'Cermin sisi dan cermin hadapan bersih, tiada retak', 40),
    ('item_semakan_kenderaan', 'PENGELAP',        'Pengelap cermin (wiper)', 50),
    ('item_semakan_kenderaan', 'PEMADAM_API',     'Alat pemadam api tersedia dan belum tamat tempoh', 60),
    ('item_semakan_kenderaan', 'PINTU_KECEMASAN', 'Pintu / tingkap kecemasan dan tukul pemecah', 70),
    ('item_semakan_kenderaan', 'TALI_PINGGANG',   'Tali pinggang keledar', 80),
    ('item_semakan_pemandu', 'LESEN_DIBAWA',  'Lesen memandu dan lesen PSV/GDL sah dibawa', 10),
    ('item_semakan_pemandu', 'REHAT_CUKUP',   'Rehat / tidur mencukupi sebelum bertugas', 20),
    ('item_semakan_pemandu', 'TIADA_UBAT',    'Tidak mengambil ubat yang menyebabkan mengantuk', 30),
    ('item_semakan_pemandu', 'BEBAS_DADAH',   'Bebas dadah dan alkohol', 40),
    ('item_semakan_pemandu', 'SIHAT',         'Sihat dan bersedia untuk memandu', 50),
    ('sebab_mata_ganjaran', 'SEMAKAN_LENGKAP',  'Senarai semak harian lengkap', 10),
    ('sebab_mata_ganjaran', 'HARI_TANPA_AMARAN', 'Hari bertugas tanpa amaran pemanduan', 20),
    ('sebab_mata_ganjaran', 'PERJALANAN_TEPAT',  'Perjalanan bas tepat masa', 30),
    ('jenis_amaran_ganjaran', 'LAJU_BERLEBIHAN', 'Laju berlebihan', 10),
    ('jenis_amaran_ganjaran', 'BREK_KASAR',      'Brek kasar', 20),
    ('jenis_amaran_ganjaran', 'PECUTAN_KASAR',   'Pecutan kasar', 30),
    ('jenis_amaran_ganjaran', 'BELOKAN_KASAR',   'Belokan kasar', 40),
    ('jenis_amaran_ganjaran', 'KELETIHAN',       'Keletihan pemandu', 50),
    ('jenis_amaran_ganjaran', 'HENTAMAN_DISYAKI', 'Hentaman disyaki', 60),
    ('jenis_amaran', 'SEMAKAN_KENDERAAN_GAGAL', 'Senarai semak kenderaan tidak lulus', 330),
    ('jenis_amaran', 'TANPA_SEMAKAN_HARIAN',    'Perjalanan tanpa senarai semak harian', 340)
ON CONFLICT (kategori, kod) DO NOTHING;
