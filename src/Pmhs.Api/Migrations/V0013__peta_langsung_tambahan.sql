-- Peta penjejakan langsung, more tools: incident heatmap, wall-screen (kiosk) mode and track export (GPX/KML).
-- The measure-distance tool needs no setting.

-- GUESS: every starting value below; APAD/BPPP to confirm. All are editable in Parameter sistem.
INSERT INTO tadbir.parameter (kunci, nilai, minimum, maksimum, unit, keterangan, pilihan) VALUES
    ('peta_langsung.haba_jam',               24, 1, 720, 'jam',
     'Tempoh amaran (laju berlebihan, pemanduan kasar, SOS dan lain-lain) yang dikira dalam lapisan peta haba insiden.', NULL),
    ('peta_langsung.haba_titik_maks',     20000, 1000, 200000, 'titik',
     'Bilangan maksimum amaran terbaharu yang dilukis dalam peta haba.', NULL),
    ('peta_langsung.haba_radius_px',         25, 5, 100, 'piksel',
     'Jejari setiap titik peta haba pada skrin. Lebih besar = kawasan panas lebih licin.', NULL),
    ('peta_langsung.kiosk_selang_saat',      30, 10, 600, 'saat',
     'Mod skrin dinding: tempoh setiap paparan (seluruh negara, kemudian setiap negeri yang ada kenderaan) sebelum bertukar.', NULL),
    ('peta_langsung.kiosk_kekal_aktif',       1, 0, 1, '',
     'Mod skrin dinding kekal log masuk walaupun tiada sesiapa menyentuh skrin (had sesi maksimum Keycloak masih terpakai).',
     '{"0": "Tidak", "1": "Ya"}')
ON CONFLICT (kunci) DO NOTHING;
