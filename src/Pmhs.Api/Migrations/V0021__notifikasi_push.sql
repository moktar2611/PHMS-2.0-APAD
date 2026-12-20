-- V0021: push notifications to the mobile apps (proposal 3.3: notifications by e-mail and mobile app).
-- Driver app: each signed-in phone registers its push token; notifications a driver can see in the app inbox are
-- pushed to their phones. Public app: phones subscribe to the topic "pmhs-awam" and get new public announcements.
-- Delivery goes through Firebase Cloud Messaging (Android and iOS); APAD's Firebase project is deployment config.

INSERT INTO tadbir.kumpulan_parameter (kod, nama, susunan) VALUES
    ('push', 'Notifikasi tolak (aplikasi mudah alih)', 250)
ON CONFLICT (kod) DO NOTHING;

INSERT INTO tadbir.parameter (kunci, nilai, minimum, maksimum, unit, keterangan, skala, pilihan) VALUES
    ('push.aktif', 1, 0, 1, '',
     'Hantar notifikasi tolak ke telefon pemandu (aplikasi pemandu) dan pengumuman awam ke aplikasi awam, apabila Firebase dikonfigurasi.', 0, '{"0": "Tidak", "1": "Ya"}'),
    ('push.butiran', 0, 0, 1, '',
     'Tunjuk tajuk dan isi notifikasi pemandu pada skrin kunci telefon. 0 = teks umum sahaja ("Anda ada notifikasi baharu"), supaya data peribadi tidak melalui pelayan Google; pemandu membuka aplikasi untuk membaca.', 0,
     '{"0": "Teks umum", "1": "Tajuk dan isi"}'),
    ('push.selang_saat', 30, 10, 3600, 'saat',
     'Kekerapan semakan notifikasi baharu untuk dihantar ke telefon.', 0, NULL),
    ('push.peranti_tamat_hari', 60, 7, 365, 'hari',
     'Telefon yang tidak mendaftar semula dalam tempoh ini dibuang daripada senarai penerima.', 0, NULL)
ON CONFLICT (kunci) DO NOTHING;

CREATE TABLE notifikasi.peranti (
    id              bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    token           text        NOT NULL UNIQUE CHECK (length(token) BETWEEN 20 AND 4096),
    pengguna        text        NOT NULL,               -- token sub
    pemandu_id      uuid        NOT NULL REFERENCES pemandu.pemandu (id) ON DELETE CASCADE,
    platform        text        NOT NULL CHECK (platform IN ('android', 'ios')),
    dicipta_pada    timestamptz NOT NULL DEFAULT now(),
    dilihat_pada    timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_peranti_pemandu ON notifikasi.peranti (pemandu_id);

-- Which notifications and announcements were already handed to the push service (sent once, never a backlog).
CREATE TABLE notifikasi.push_proses (
    sumber          text        NOT NULL,               -- 'notifikasi' | 'pengumuman'
    sumber_id       bigint      NOT NULL,
    bil_peranti     integer     NOT NULL DEFAULT 0,
    bil_gagal       integer     NOT NULL DEFAULT 0,
    diproses_pada   timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (sumber, sumber_id)
);
