-- Bulk CSV import of companies, vehicles and drivers (Pentadbiran > Import data): PMHS 1.0 migration and onboarding.
-- Every file is checked first (dry run) and written in one transaction only when no row has an error.
-- Drivers imported without agency data are refreshed by job SEGAR_AGENSI_PEMANDU in small batches.

ALTER TABLE pemandu.pemandu ADD COLUMN IF NOT EXISTS agensi_dicuba_pada timestamptz;
CREATE INDEX IF NOT EXISTS ix_pemandu_belum_disemak ON pemandu.pemandu (dicipta_pada) WHERE agensi_disemak_pada IS NULL;

INSERT INTO tadbir.kumpulan_parameter (kod, nama, susunan) VALUES ('import', 'Import data pukal', 240)
ON CONFLICT (kod) DO NOTHING;

-- GUESS: all values; editable in Parameter sistem.
INSERT INTO tadbir.parameter (kunci, nilai, minimum, maksimum, unit, keterangan, skala, pilihan) VALUES
    ('import.baris_maks', 20000, 10, 200000, 'baris',
     'Bilangan baris maksimum dalam satu fail import CSV (syarikat, kenderaan, pemandu). GUESS.', 0, NULL),
    ('import.segar_agensi', 1, 0, 1, '',
     'Pemandu yang belum pernah disemak dengan JPJ/PDRM/AADK (contohnya selepas import) disemak secara berperingkat oleh kerja latar.', 0,
     '{"0": "Tidak", "1": "Ya"}'),
    ('import.segar_agensi_sekali', 50, 1, 1000, 'pemandu',
     'Bilangan pemandu yang disemak dengan agensi dalam satu kitaran kerja latar. GUESS: kecil supaya tidak membebankan sistem agensi.', 0, NULL),
    ('import.segar_agensi_selang_saat', 300, 60, 86400, 'saat',
     'Selang antara kitaran semakan agensi untuk pemandu baharu.', 0, NULL),
    ('import.segar_agensi_cuba_semula_jam', 6, 1, 168, 'jam',
     'Pemandu yang semakan agensinya gagal dicuba semula selepas tempoh ini.', 0, NULL)
ON CONFLICT (kunci) DO NOTHING;
