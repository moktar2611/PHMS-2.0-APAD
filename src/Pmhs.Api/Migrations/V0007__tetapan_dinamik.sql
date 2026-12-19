-- Makes the Phase 2 Q1 guesses settings APAD can change without a code release:
--  * per contract: km basis for payment and optional penalty rates that override the system parameters;
--  * system parameters for contract defaults, farebox netting per scheme and the maker-checker rule;
--  * vehicle modes and permit categories become editable master data (Modul Pentadbiran).

ALTER TABLE dana.kontrak
    -- RANCANG = BOP (planned) km, SEBENAR = km measured by telematics, TERENDAH = the lower of the two.
    ADD COLUMN asas_km                     text    NOT NULL DEFAULT 'RANCANG' CHECK (asas_km IN ('RANCANG', 'SEBENAR', 'TERENDAH')),
    -- NULL = use the system parameter dana.penalti_* in force when the claim is calculated.
    ADD COLUMN penalti_tepat_masa_bp       integer CHECK (penalti_tepat_masa_bp BETWEEN 0 AND 1000),
    ADD COLUMN penalti_patuh_bp            integer CHECK (penalti_patuh_bp BETWEEN 0 AND 1000),
    ADD COLUMN penalti_kpi_maks_peratus    integer CHECK (penalti_kpi_maks_peratus BETWEEN 0 AND 100),
    ADD COLUMN penalti_tidak_dijalankan_sen integer CHECK (penalti_tidak_dijalankan_sen BETWEEN 0 AND 1000000);

INSERT INTO tadbir.parameter (kunci, nilai, minimum, maksimum, unit, keterangan) VALUES
    ('dana.sasaran_tepat_masa_lalai', 90, 0, 100, '%',
     'Sasaran ketepatan masa lalai bagi kontrak dana baharu (boleh diubah dalam setiap kontrak).'),
    ('dana.sasaran_patuh_lalai',      95, 0, 100, '%',
     'Sasaran pematuhan perjalanan lalai bagi kontrak dana baharu (boleh diubah dalam setiap kontrak).'),
    ('dana.tolak_tambang_sbst',        1, 0, 1, '1 = ya, 0 = tidak',
     'Kontrak SBST baharu menolak kutipan tambang daripada tuntutan secara lalai (model kos kasar).'),
    ('dana.tolak_tambang_isbsf',       0, 0, 1, '1 = ya, 0 = tidak',
     'Kontrak ISBSF baharu menolak kutipan tambang daripada tuntutan secara lalai.'),
    ('dana.pegawai_berbeza',           1, 0, 1, '1 = ya, 0 = tidak',
     'Tuntutan mesti diluluskan oleh pegawai lain daripada pegawai yang mengesahkannya (pembuat-penyemak).')
ON CONFLICT (kunci) DO NOTHING;
