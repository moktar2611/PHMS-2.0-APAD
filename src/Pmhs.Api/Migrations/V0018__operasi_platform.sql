-- Platform operations (audit follow-up, 2026-12-20):
--   * background job health (tadbir.status_kerja), shown on Status sistem
--   * GPS fixes de-duplicated: one row per vehicle per timestamp
--   * data retention settings (group "simpan"), applied by a nightly job
--   * read-access audit switch (group "audit")
--   * report export log (tadbir.log_eksport)
--   * notification e-mails: per-rule switch, outbox, settings (group "emel")
--   * backup runs reported by the backup scripts (tadbir.log_sandaran)
--
-- GUESS: every number and default below; all are admin-editable in Parameter sistem.

-- ---------- Background job health ----------
CREATE TABLE tadbir.status_kerja (
    kod                 text        NOT NULL,                   -- job code, e.g. OPERASI_BAS_BARANGAN
    contoh              text        NOT NULL,                   -- host:pid, one row per replica
    mula_terakhir       timestamptz,
    berjaya_terakhir    timestamptz,
    gagal_terakhir      timestamptz,
    ralat_terakhir      text,                                   -- exception type and message only
    bil_berjaya         bigint      NOT NULL DEFAULT 0,
    bil_gagal           bigint      NOT NULL DEFAULT 0,
    tempoh_ms           integer,
    dikemas_kini_pada   timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (kod, contoh)
);

-- ---------- GPS fixes: no duplicates ----------
-- MQTT QoS 1 and REST retries deliver at least once, so the same fix can arrive twice. Keep the first copy and replace
-- the plain (vehicle, time) index with a unique one (a unique index on a hypertable must include the time column).
DELETE FROM telematik.kedudukan a
USING telematik.kedudukan b
WHERE a.no_pendaftaran = b.no_pendaftaran AND a.masa = b.masa AND a.ctid > b.ctid;

DROP INDEX IF EXISTS telematik.ix_kedudukan_kenderaan_masa;
CREATE UNIQUE INDEX ux_kedudukan_kenderaan_masa ON telematik.kedudukan (no_pendaftaran, masa DESC);

-- ---------- Settings ----------
INSERT INTO tadbir.kumpulan_parameter (kod, nama, susunan) VALUES
    ('simpan', 'Pengekalan data',       200),
    ('audit',  'Jejak audit',           210),
    ('emel',   'Notifikasi e-mel',      220),
    ('eksport', 'Eksport laporan',      230)
ON CONFLICT (kod) DO NOTHING;

INSERT INTO tadbir.parameter (kunci, nilai, minimum, maksimum, unit, keterangan, skala, pilihan) VALUES
    ('simpan.kedudukan_hari', 0, 0, 3650, 'hari',
     'Kedudukan GPS lebih lama daripada nilai ini dipadam setiap malam (sepanjang hari penuh). 0 = simpan selama-lamanya. Pastikan sandaran telah diambil sebelum menurunkan nilai ini.', 0, NULL),
    ('simpan.log_integrasi_hari', 0, 0, 3650, 'hari',
     'Log panggilan integrasi agensi dan penyedia lebih lama daripada nilai ini dipadam setiap malam. 0 = simpan selama-lamanya.', 0, NULL),
    ('audit.log_capaian', 1, 0, 1, '',
     'Catat dalam jejak audit setiap kali pegawai membuka profil pemandu, butiran aduan atau mencari pemandu (data peribadi).', 0, '{"0": "Tidak", "1": "Ya"}'),
    ('emel.aktif', 1, 0, 1, '',
     'Hantar notifikasi melalui e-mel bagi jenis notifikasi yang ditandakan "E-mel". Pelayan SMTP ditetapkan dalam konfigurasi pemasangan.', 0, '{"0": "Tidak", "1": "Ya"}'),
    ('emel.selang_saat', 60, 15, 3600, 'saat',
     'Kekerapan kerja berkala menghantar e-mel notifikasi yang menunggu.', 0, NULL),
    ('emel.cubaan_maks', 5, 1, 20, 'kali',
     'Bilangan cubaan menghantar satu e-mel sebelum ia ditanda gagal.', 0, NULL),
    ('emel.maks_penerima', 200, 1, 5000, 'orang',
     'Bilangan maksimum penerima e-mel bagi satu notifikasi (perlindungan daripada e-mel pukal tidak sengaja).', 0, NULL),
    ('eksport.baris_maks', 50000, 100, 1000000, 'baris',
     'Bilangan baris maksimum dalam satu fail eksport laporan (CSV atau Excel).', 0, NULL)
ON CONFLICT (kunci) DO NOTHING;

-- ---------- Report export log ("log eksport laporan", proposal 3.3) ----------
CREATE TABLE tadbir.log_eksport (
    id          bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    masa        timestamptz NOT NULL DEFAULT now(),
    pelaku      text        NOT NULL,
    tajuk       text        NOT NULL CHECK (length(tajuk) BETWEEN 1 AND 200),
    sumber      text        NOT NULL CHECK (length(sumber) BETWEEN 1 AND 500),   -- API path and query exported
    format      text        NOT NULL CHECK (format IN ('CSV', 'XLSX', 'GPX', 'KML', 'CETAK')),
    bil_baris   integer     NOT NULL CHECK (bil_baris >= 0),
    alamat_ip   text
);
CREATE INDEX ix_log_eksport_masa ON tadbir.log_eksport (masa DESC);
CREATE INDEX ix_log_eksport_pelaku ON tadbir.log_eksport (pelaku, masa DESC);

-- Append-only, like tadbir.log_audit.
CREATE FUNCTION tadbir.log_eksport_tolak_ubah() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'tadbir.log_eksport adalah tambah-sahaja';
END $$;
CREATE TRIGGER tr_log_eksport_tolak_ubah BEFORE UPDATE OR DELETE ON tadbir.log_eksport
    FOR EACH ROW EXECUTE FUNCTION tadbir.log_eksport_tolak_ubah();

-- ---------- Notification e-mails ----------
ALTER TABLE notifikasi.jenis ADD COLUMN emel boolean NOT NULL DEFAULT false;
-- GUESS: urgent events go by e-mail out of the box; administrators switch others on per event.
UPDATE notifikasi.jenis SET emel = true WHERE tahap IN ('TINGGI', 'KRITIKAL');

-- One row per notification once its recipients have been worked out (so a restart never sends twice).
CREATE TABLE notifikasi.emel_proses (
    notifikasi_id   bigint      PRIMARY KEY REFERENCES notifikasi.notifikasi (id) ON DELETE CASCADE,
    diproses_pada   timestamptz NOT NULL DEFAULT now(),
    bil_penerima    integer     NOT NULL
);

CREATE TABLE notifikasi.emel_keluar (
    id              bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    notifikasi_id   bigint      NOT NULL REFERENCES notifikasi.notifikasi (id) ON DELETE CASCADE,
    penerima        text        NOT NULL,                       -- e-mail address
    nama_penerima   text,
    peranan         text        NOT NULL,                       -- role that made them a recipient (decides the link)
    status          text        NOT NULL DEFAULT 'MENUNGGU' CHECK (status IN ('MENUNGGU', 'DIHANTAR', 'GAGAL')),
    cubaan          smallint    NOT NULL DEFAULT 0,
    ralat           text,
    dicipta_pada    timestamptz NOT NULL DEFAULT now(),
    dihantar_pada   timestamptz,
    UNIQUE (notifikasi_id, penerima)
);
CREATE INDEX ix_emel_keluar_menunggu ON notifikasi.emel_keluar (id) WHERE status = 'MENUNGGU';

INSERT INTO tadbir.kategori_kod (kod, nama, keterangan, boleh_tambah) VALUES
    ('status_emel', 'Status e-mel notifikasi', 'Status penghantaran e-mel notifikasi.', false)
ON CONFLICT (kod) DO NOTHING;
INSERT INTO tadbir.senarai_kod (kategori, kod, nama, susunan) VALUES
    ('status_emel', 'MENUNGGU', 'Menunggu', 10),
    ('status_emel', 'DIHANTAR', 'Dihantar', 20),
    ('status_emel', 'GAGAL',    'Gagal',    30)
ON CONFLICT DO NOTHING;

-- ---------- Backups ----------
-- Written by scripts/sandaran/*.sh after each pgBackRest run and restore drill; read by Status sistem.
CREATE TABLE tadbir.log_sandaran (
    id          bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    jenis       text        NOT NULL CHECK (jenis IN ('PENUH', 'BERBEZA', 'INKREMEN', 'UJI_PULIH', 'PEMULIHAN')),
    mula        timestamptz NOT NULL,
    tamat       timestamptz NOT NULL,
    berjaya     boolean     NOT NULL,
    saiz_bait   bigint,
    label       text,                                           -- pgBackRest backup label
    mesej       text
);
CREATE INDEX ix_log_sandaran_masa ON tadbir.log_sandaran (tamat DESC);
