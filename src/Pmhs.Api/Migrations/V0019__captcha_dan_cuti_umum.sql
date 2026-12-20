-- V0019: anti-robot proof of work on public forms, and public holidays for bus schedules (module audit 2026-12-20).

-- ---------- Anti-robot check (self-hosted proof of work, ALTCHA-compatible) ----------
INSERT INTO tadbir.kumpulan_parameter (kod, nama, susunan) VALUES
    ('captcha', 'Anti-robot borang awam', 240)
ON CONFLICT (kod) DO NOTHING;

INSERT INTO tadbir.parameter (kunci, nilai, minimum, maksimum, unit, keterangan, skala, pilihan) VALUES
    ('captcha.aktif', 1, 0, 1, '',
     'Borang aduan dan penilaian awam (portal dan aplikasi) mesti menyelesaikan cabaran anti-robot sebelum dihantar. Tiada perkhidmatan luar; pelayar mengira sendiri.', 0, '{"0": "Tidak", "1": "Ya"}'),
    ('captcha.nombor_maks', 50000, 1000, 1000000, 'cubaan',
     'Kesukaran cabaran: bilangan cubaan maksimum yang mungkin diperlukan pelayar. 50 000 lebih kurang 1 saat pada telefon. Lebih tinggi = lebih sukar bagi robot dan lebih lambat bagi rakyat.', 0, NULL),
    ('captcha.sah_minit', 10, 1, 120, 'minit',
     'Tempoh cabaran sah selepas diberi. Borang yang dihantar selepas tempoh ini diminta cuba semula.', 0, NULL)
ON CONFLICT (kunci) DO NOTHING;

-- Each solved challenge works once; rows are removed by the retention job an hour after they expire.
CREATE TABLE tadbir.cabaran_digunakan (
    cabaran     text        PRIMARY KEY,
    tamat       timestamptz NOT NULL,
    digunakan   timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_cabaran_digunakan_tamat ON tadbir.cabaran_digunakan (tamat);

-- ---------- Public holidays ----------
CREATE TABLE tadbir.cuti_umum (
    id                  integer     GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    tarikh              date        NOT NULL,
    nama                text        NOT NULL,
    catatan             text,
    aktif               boolean     NOT NULL DEFAULT true,
    dicipta_pada        timestamptz NOT NULL DEFAULT now(),
    dikemas_kini_pada   timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tarikh, nama)
);

-- GUESS: fixed-date federal holidays only. Holidays set by the moon calendar (Hari Raya, Deepavali, Thaipusam, Wesak,
-- Awal Muharram, Maulidur Rasul, Tahun Baru Cina) and state holidays are added by the administrator from the gazette.
INSERT INTO tadbir.cuti_umum (tarikh, nama, catatan) VALUES
    ('2027-05-01', 'Hari Pekerja', 'Tarikh tetap. Semak dengan warta.'),
    ('2027-06-07', 'Hari Keputeraan Seri Paduka Baginda Yang di-Pertuan Agong', 'Isnin pertama Jun. Semak dengan warta.'),
    ('2027-08-31', 'Hari Kebangsaan', 'Tarikh tetap. Semak dengan warta.'),
    ('2027-09-16', 'Hari Malaysia', 'Tarikh tetap. Semak dengan warta.'),
    ('2027-12-25', 'Hari Krismas', 'Tarikh tetap. Semak dengan warta.')
ON CONFLICT DO NOTHING;

ALTER TABLE bas.jadual
    ADD COLUMN cuti text NOT NULL DEFAULT 'BIASA' CHECK (cuti IN ('BIASA', 'IKUT_AHAD', 'TIDAK'));

INSERT INTO tadbir.kategori_kod (kod, nama, keterangan, boleh_tambah) VALUES
    ('cuti_jadual', 'Perjalanan BOP pada hari cuti umum', 'Apa yang berlaku kepada perjalanan berjadual pada hari cuti umum.', false)
ON CONFLICT (kod) DO NOTHING;
INSERT INTO tadbir.senarai_kod (kategori, kod, nama, susunan) VALUES
    ('cuti_jadual', 'BIASA',     'Seperti hari biasa (ikut hari dalam minggu)', 10),
    ('cuti_jadual', 'IKUT_AHAD', 'Ikut jadual Ahad',                            20),
    ('cuti_jadual', 'TIDAK',     'Tidak beroperasi',                            30)
ON CONFLICT DO NOTHING;
