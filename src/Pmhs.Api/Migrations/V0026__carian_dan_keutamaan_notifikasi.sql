-- 1. Global search (Carian) in the portal's top bar: one box for vehicles, companies, drivers, complaints and bus stops.
-- 2. Personal notification settings (Notifikasi > Tetapan saya): each user may turn a notification type off for the
--    bell and phone (in-app) and/or for e-mail. Administrators still decide who receives a type at all
--    (Pentadbiran > Notifikasi); this only lets a recipient opt out of it. KRITIKAL notifications cannot be turned off
--    while notifikasi.kritikal_wajib = 1.

CREATE TABLE notifikasi.keutamaan (
    pengguna            text        NOT NULL,                      -- the token's sub (Keycloak user id)
    jenis               text        NOT NULL REFERENCES notifikasi.jenis (kod) ON DELETE CASCADE,
    dalam_aplikasi      boolean     NOT NULL DEFAULT true,         -- bell, inbox and driver-app push
    emel                boolean     NOT NULL DEFAULT true,
    dikemas_kini_pada   timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (pengguna, jenis)
);

-- True when the user has turned this type off on this channel ('APLIKASI' or 'EMEL') and the level allows it.
CREATE FUNCTION notifikasi.disenyapkan(p_pengguna text, p_jenis text, p_tahap text, p_saluran text)
RETURNS boolean LANGUAGE sql STABLE AS $$
    SELECT EXISTS (
        SELECT 1 FROM notifikasi.keutamaan k
        WHERE k.pengguna = p_pengguna AND k.jenis = p_jenis
          AND CASE p_saluran WHEN 'EMEL' THEN NOT k.emel ELSE NOT k.dalam_aplikasi END
          AND NOT (p_tahap = 'KRITIKAL'
                   AND coalesce((SELECT nilai FROM tadbir.parameter WHERE kunci = 'notifikasi.kritikal_wajib'), 1) = 1))
$$;

INSERT INTO tadbir.kumpulan_parameter (kod, nama, susunan) VALUES ('carian', 'Carian', 270)
ON CONFLICT (kod) DO NOTHING;

-- GUESS: all values; editable in Parameter sistem.
INSERT INTO tadbir.parameter (kunci, nilai, minimum, maksimum, unit, keterangan, skala, pilihan) VALUES
    ('notifikasi.kritikal_wajib', 1, 0, 1, '',
     'Notifikasi bertahap KRITIKAL tetap dihantar walaupun pengguna mematikan jenis itu dalam Tetapan notifikasi saya. GUESS: Ya.', 0,
     '{"0": "Tidak", "1": "Ya"}'),
    ('carian.aksara_minimum', 2, 1, 10, 'aksara', 'Bilangan aksara paling sedikit sebelum carian dijalankan.', 0, NULL),
    ('carian.had_kumpulan', 8, 1, 50, 'baris',
     'Bilangan hasil paling banyak bagi setiap kumpulan (kenderaan, syarikat, pemandu, aduan, hentian) dalam carian. GUESS.', 0, NULL)
ON CONFLICT (kunci) DO NOTHING;
