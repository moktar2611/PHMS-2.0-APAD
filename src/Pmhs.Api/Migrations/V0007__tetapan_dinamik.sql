-- Makes the Phase 2 Q1 guesses settings APAD can change without a code release:
--  * per contract: km basis for payment and optional penalty rates that override the system parameters;
--  * system parameters for contract defaults, farebox netting per scheme and the maker-checker rule;
--  * permit categories become editable master data (vehicle modes are edited in Mod kenderaan, V0002a);
--  * the dana / pel parameter groups, Ya/Tidak choices, RM display and status labels plug into the shared
--    settings mechanism (V0002a: tadbir.kumpulan_parameter, tadbir.senarai_kod).

ALTER TABLE dana.kontrak
    -- RANCANG = BOP (planned) km, SEBENAR = km measured by telematics, TERENDAH = the lower of the two.
    ADD COLUMN asas_km                     text    NOT NULL DEFAULT 'RANCANG' CHECK (asas_km IN ('RANCANG', 'SEBENAR', 'TERENDAH')),
    -- NULL = use the system parameter dana.penalti_* in force when the claim is calculated.
    ADD COLUMN penalti_tepat_masa_bp       integer CHECK (penalti_tepat_masa_bp BETWEEN 0 AND 1000),
    ADD COLUMN penalti_patuh_bp            integer CHECK (penalti_patuh_bp BETWEEN 0 AND 1000),
    ADD COLUMN penalti_kpi_maks_peratus    integer CHECK (penalti_kpi_maks_peratus BETWEEN 0 AND 100),
    ADD COLUMN penalti_tidak_dijalankan_sen integer CHECK (penalti_tidak_dijalankan_sen BETWEEN 0 AND 1000000);

INSERT INTO tadbir.parameter (kunci, nilai, minimum, maksimum, unit, keterangan, pilihan) VALUES
    ('dana.sasaran_tepat_masa_lalai', 90, 0, 100, '%',
     'Sasaran ketepatan masa lalai bagi kontrak dana baharu (boleh diubah dalam setiap kontrak).', NULL),
    ('dana.sasaran_patuh_lalai',      95, 0, 100, '%',
     'Sasaran pematuhan perjalanan lalai bagi kontrak dana baharu (boleh diubah dalam setiap kontrak).', NULL),
    ('dana.tolak_tambang_sbst',        1, 0, 1, '',
     'Kontrak SBST baharu menolak kutipan tambang daripada tuntutan secara lalai (model kos kasar).', '{"0": "Tidak", "1": "Ya"}'),
    ('dana.tolak_tambang_isbsf',       0, 0, 1, '',
     'Kontrak ISBSF baharu menolak kutipan tambang daripada tuntutan secara lalai.', '{"0": "Tidak", "1": "Ya"}'),
    ('dana.pegawai_berbeza',           1, 0, 1, '',
     'Tuntutan mesti diluluskan oleh pegawai lain daripada pegawai yang mengesahkannya (pembuat-penyemak).', '{"0": "Tidak", "1": "Ya"}')
ON CONFLICT (kunci) DO NOTHING;

-- Shown in RM with two decimals; still stored (and read by BacaAsync) in sen.
UPDATE tadbir.parameter SET skala = 2, unit = 'RM' WHERE kunci = 'dana.penalti_tidak_dijalankan_sen';

INSERT INTO tadbir.kumpulan_parameter (kod, nama, susunan) VALUES
    ('dana', 'Dana ISBSF/SBST', 70),
    ('pel',  'Mod Pelancongan', 80)
ON CONFLICT (kod) DO NOTHING;

-- ---------- Labels (editable in Senarai kod; codes drive program logic, so none can be added) ----------
INSERT INTO tadbir.kategori_kod (kod, nama, keterangan, boleh_tambah) VALUES
    ('status_tuntutan_dana', 'Status tuntutan dana',  'Peringkat aliran kerja tuntutan ISBSF/SBST.', false),
    ('sebab_baris_dana',     'Sebab baris tuntutan',  'Sebab sesuatu perjalanan layak atau tidak layak dibayar.', false),
    ('status_tobtab',        'Status lesen TOBTAB',   'Status lesen TOBTAB syarikat seperti yang dilaporkan MOTAC.', false)
ON CONFLICT (kod) DO NOTHING;

INSERT INTO tadbir.senarai_kod (kategori, kod, nama, susunan) VALUES
    ('jenis_amaran',         'TOBTAB_TIDAK_SAH',     'Lesen TOBTAB tidak sah', 280),
    ('status_tuntutan_dana', 'DRAF',                 'Draf',                   10),
    ('status_tuntutan_dana', 'DIHANTAR',             'Dihantar',               20),
    ('status_tuntutan_dana', 'DISAHKAN',             'Disahkan',               30),
    ('status_tuntutan_dana', 'DILULUSKAN',           'Diluluskan',             40),
    ('status_tuntutan_dana', 'DIBAYAR',              'Dibayar',                50),
    ('status_tuntutan_dana', 'DIKEMBALIKAN',         'Dikembalikan',           60),
    ('sebab_baris_dana',     'LAYAK',                'Layak',                  10),
    ('sebab_baris_dana',     'PERTIKAIAN_DITERIMA',  'Layak (pertikaian diterima)', 20),
    ('sebab_baris_dana',     'TIDAK_PATUH',          'Tidak patuh (hentian)',  30),
    ('sebab_baris_dana',     'TIDAK_DIJALANKAN',     'Tidak dijalankan',       40),
    ('sebab_baris_dana',     'DIBATALKAN',           'Dibatalkan',             50),
    ('sebab_baris_dana',     'BELUM_DINILAI',        'Belum dinilai',          60),
    ('status_tobtab',        'SAH',                  'Sah',                    10),
    ('status_tobtab',        'TAMAT',                'Tamat tempoh',           20),
    ('status_tobtab',        'DIGANTUNG',            'Digantung',              30),
    ('status_tobtab',        'TIADA_REKOD',          'Tiada rekod MOTAC',      40),
    ('status_tobtab',        'BELUM_DISEMAK',        'Belum disemak',          50),
    ('status_tobtab',        'BELUM_DIDAFTAR',       'Belum didaftar',         60)
ON CONFLICT (kategori, kod) DO NOTHING;
