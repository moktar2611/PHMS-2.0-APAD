-- Peta Penjejakan Langsung (live GPS tracking map): every vehicle moving in near real time, pushed to the portal with
-- Server-Sent Events, plus breadcrumb trails, a details panel and history playback for any vehicle.
--
-- The push loop (PenyiarLangsung) looks for fixes *received* since its last look, so it needs an index on diterima_pada.
-- Queries also bound masa to the last day, which lets TimescaleDB skip old chunks.
CREATE INDEX IF NOT EXISTS ix_kedudukan_diterima ON telematik.kedudukan (diterima_pada DESC);

INSERT INTO tadbir.kumpulan_parameter (kod, nama, susunan) VALUES ('peta_langsung', 'Peta penjejakan langsung', 15)
ON CONFLICT (kod) DO NOTHING;

-- GUESS: every starting value below; APAD/BPPP to confirm. All are editable in Parameter sistem.
INSERT INTO tadbir.parameter (kunci, nilai, minimum, maksimum, unit, keterangan, pilihan) VALUES
    ('peta_langsung.selang_tolak_saat',        2, 1, 60, 'saat',
     'Kekerapan pelayan menyemak bacaan GPS baharu dan menolaknya ke peta langsung (Server-Sent Events).', NULL),
    ('peta_langsung.selang_tinjau_saat',      15, 5, 300, 'saat',
     'Jika pelayar tidak dapat menerima tolakan langsung, peta meninjau semula data pada selang ini.', NULL),
    ('peta_langsung.minit_jejak',             15, 1, 240, 'minit',
     'Panjang jejak (breadcrumb) terkini yang dilukis di belakang kenderaan.', NULL),
    ('peta_langsung.titik_jejak_maks',       300, 10, 5000, 'titik',
     'Bilangan maksimum titik jejak yang disimpan bagi setiap kenderaan dalam pelayar.', NULL),
    ('peta_langsung.kluster',                  1, 0, 1, '',
     'Himpunkan kenderaan yang berdekatan menjadi satu bulatan berangka apabila peta dizum keluar.', '{"0": "Tidak", "1": "Ya"}'),
    ('peta_langsung.kluster_zum_maks',        11, 3, 18, 'tahap zum',
     'Kenderaan tidak lagi dihimpunkan apabila peta dizum melebihi tahap ini.', NULL),
    ('peta_langsung.kluster_radius_px',       50, 10, 200, 'piksel',
     'Jarak (pada skrin) bagi kenderaan dihimpunkan dalam satu kluster.', NULL),
    ('peta_langsung.animasi_gerakan',          1, 0, 1, '',
     'Gerakkan ikon kenderaan dengan lancar ke kedudukan baharu (matikan jika pelayar perlahan).', '{"0": "Tidak", "1": "Ya"}'),
    ('peta_langsung.zum_ikut',                15, 10, 19, 'tahap zum',
     'Tahap zum apabila pengguna memilih "Ikut kenderaan".', NULL),
    ('peta_langsung.julat_main_semula_maks_jam', 24, 1, 168, 'jam',
     'Julat masa maksimum bagi main semula jejak sejarah satu kenderaan (juga had skrin Main semula jejak).', NULL)
ON CONFLICT (kunci) DO NOTHING;
