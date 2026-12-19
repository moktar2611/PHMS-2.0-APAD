-- Public information about APAD shown in the portal (Hubungi kami, Soalan lazim, footer helplines) plus official
-- licence class descriptions on kategori_permit. Everything here is admin-editable in Pentadbiran > Maklumat awam
-- and Pentadbiran > Kategori permit.
--
-- Source: the official APAD portal, read on 19 Dec 2026. Each row keeps the page it came from in sumber_url so an
-- administrator can re-check it. Office details and counter hours are copied as facts; FAQ answers are short
-- summaries written for PMHS, not the portal's own wording. APAD should review all of it before go-live.

-- ---------- Offices and counter hours ----------
CREATE TABLE tadbir.pejabat (
    id                  integer     GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    nama                text        NOT NULL CHECK (length(nama) BETWEEN 3 AND 200),
    wilayah             text        NOT NULL CHECK (length(wilayah) BETWEEN 2 AND 60),
    alamat              text        NOT NULL CHECK (length(alamat) BETWEEN 5 AND 500),
    telefon             text        CHECK (length(telefon) <= 100),
    faks                text        CHECK (length(faks) <= 100),
    waktu_operasi       text        CHECK (length(waktu_operasi) <= 1000),
    susunan             smallint    NOT NULL DEFAULT 100,
    aktif               boolean     NOT NULL DEFAULT true,
    sumber_url          text        CHECK (sumber_url ~ '^https?://'),
    dikemas_kini_pada   timestamptz NOT NULL DEFAULT now(),
    dikemas_kini_oleh   text        NOT NULL DEFAULT 'sistem'
);

INSERT INTO tadbir.pejabat (nama, wilayah, alamat, telefon, faks, waktu_operasi, susunan, sumber_url) VALUES
    ('Ibu Pejabat APAD (Wilayah Tengah)', 'Tengah',
     E'Aras G, M, 19 dan 20 Menara Tun Ismail Mohamed Ali,\nNo. 25 Jalan Raja Laut, 50350 Kuala Lumpur',
     '03-2602 5060 (utama) · 03-2603 6600 (umum)', NULL,
     E'Isnin – Khamis: pejabat 8:00 pg – 5:00 ptg (rehat 1:00 – 2:00 ptg), kaunter 8:30 pg – 4:30 ptg\nJumaat: rehat 12:15 – 2:45 ptg',
     10, 'https://www.apad.gov.my/index.php/pejabat-wilayah-apad'),
    ('APAD Wilayah Utara (Pulau Pinang)', 'Utara',
     E'L4-03, L4-18, L4-19 & L4-20, No. 5130 Terminal Pengangkutan Penang Sentral,\nJalan Bagan Dalam, 12100 Butterworth, Pulau Pinang',
     '04-332 5210', NULL,
     E'Isnin – Khamis: pejabat 8:00 pg – 5:00 ptg (rehat 1:00 – 2:00 ptg), kaunter 8:30 pg – 4:30 ptg\nJumaat: rehat 12:15 – 2:45 ptg',
     20, 'https://www.apad.gov.my/index.php/pejabat-wilayah-apad'),
    ('APAD Cawangan JPJ Alor Setar (Kedah)', 'Utara',
     E'JPJ Negeri Kedah, Jalan Suka Menanti,\n05150 Alor Setar, Kedah',
     '04-730 9372', NULL,
     E'Ahad – Rabu: pejabat 8:00 pg – 5:00 ptg (rehat 1:00 – 2:00 ptg), kaunter 8:30 pg – 4:30 ptg\nKhamis: pejabat 8:00 pg – 3:30 ptg, kaunter 8:30 pg – 3:00 ptg',
     30, 'https://www.apad.gov.my/index.php/pejabat-wilayah-apad'),
    ('APAD Cawangan JPJ Ipoh (Perak)', 'Utara',
     E'JPJ Negeri Perak, Tingkat 2, Blok D JPJ Perak,\nJln Jg. Simee, 31400 Ipoh, Perak',
     '05-547 8000', NULL,
     E'Isnin – Khamis: pejabat 8:00 pg – 5:00 ptg (rehat 1:00 – 2:00 ptg), kaunter 8:30 pg – 4:30 ptg\nJumaat: rehat 12:15 – 2:45 ptg',
     40, 'https://www.apad.gov.my/index.php/pejabat-wilayah-apad'),
    ('APAD Wilayah Timur (Terengganu)', 'Timur',
     E'Wisma APAD, Lot 2182, Jalan Bukit Kecil,\n21100 Kuala Terengganu, Terengganu',
     '09-624 1111', '09-624 1212',
     E'Ahad – Rabu: pejabat 8:00 pg – 5:00 ptg (rehat 1:00 – 2:00 ptg), kaunter 8:30 pg – 4:30 ptg\nKhamis: pejabat 8:00 pg – 3:30 ptg, kaunter 8:30 pg – 3:00 ptg',
     50, 'https://www.apad.gov.my/index.php/pejabat-wilayah-apad'),
    ('APAD Cawangan Kota Bharu (Kelantan)', 'Timur',
     E'JPJ Negeri Kelantan, Taman JPJ Panji,\n16100 Kota Bharu, Kelantan',
     '09-766 6155', '09-764 1685',
     E'Ahad – Rabu: pejabat 8:00 pg – 5:00 ptg (rehat 1:00 – 2:00 ptg), kaunter 8:30 pg – 4:30 ptg\nKhamis: pejabat 8:00 pg – 3:30 ptg, kaunter 8:30 pg – 3:00 ptg',
     60, 'https://www.apad.gov.my/index.php/pejabat-wilayah-apad'),
    ('APAD Cawangan Pahang', 'Timur',
     E'JPJ Negeri Pahang, Kompleks JPJ Jalan IM 14/10,\nBandar Indera Mahkota, 25200 Kuantan, Pahang',
     '09-572 1817', NULL,
     E'Isnin – Khamis: pejabat 8:00 pg – 5:00 ptg (rehat 1:00 – 2:00 ptg), kaunter 8:30 pg – 4:30 ptg\nJumaat: rehat 12:15 – 2:45 ptg',
     70, 'https://www.apad.gov.my/index.php/pejabat-wilayah-apad'),
    ('APAD Wilayah Selatan (Johor Bahru)', 'Selatan',
     E'Level LG, Jalan Bukit Meldrum, Tanjung Puteri,\n80300 Johor Bahru, Johor',
     '07-218 8488', '07-218 8588',
     E'Isnin – Khamis: pejabat 8:00 pg – 5:00 ptg (rehat 1:00 – 2:00 ptg), kaunter 8:30 pg – 4:30 ptg\nJumaat: rehat 12:15 – 2:45 ptg',
     80, 'https://www.apad.gov.my/index.php/pejabat-wilayah-apad'),
    ('APAD Cawangan JPJ Melaka', 'Selatan',
     E'Kompleks JPJ,\n75990 Melaka Tengah, Melaka',
     '018-253 4765', '06-232 8564',
     E'Isnin – Khamis: pejabat 8:00 pg – 5:00 ptg (rehat 1:00 – 2:00 ptg), kaunter 8:30 pg – 4:30 ptg\nJumaat: rehat 12:15 – 2:45 ptg',
     90, 'https://www.apad.gov.my/index.php/pejabat-wilayah-apad');
-- Counter hours: https://www.apad.gov.my/index.php/waktu-operasi-kaunter-cawangan-apad (page dated 24 May 2025).
-- The portal lists Terengganu's Thursday hours as "8:00 PM – 3:30 PM"; stored here as morning hours (looks like a typo).

-- ---------- Helplines and links (footer, Hubungi kami) ----------
CREATE TABLE tadbir.talian_awam (
    id                  integer     GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    label               text        NOT NULL CHECK (length(label) BETWEEN 2 AND 100),
    nilai               text        NOT NULL CHECK (length(nilai) BETWEEN 2 AND 200),
    pautan              text        CHECK (pautan ~ '^(https?://|tel:|mailto:)'),
    di_kaki             boolean     NOT NULL DEFAULT false,
    susunan             smallint    NOT NULL DEFAULT 100,
    aktif               boolean     NOT NULL DEFAULT true,
    sumber_url          text        CHECK (sumber_url ~ '^https?://'),
    dikemas_kini_pada   timestamptz NOT NULL DEFAULT now(),
    dikemas_kini_oleh   text        NOT NULL DEFAULT 'sistem'
);

INSERT INTO tadbir.talian_awam (label, nilai, pautan, di_kaki, susunan, sumber_url) VALUES
    ('Telefon utama APAD', '03-2602 5060', 'tel:+60326025060', true, 10, 'https://www.apad.gov.my/index.php/pejabat-wilayah-apad'),
    ('Telefon umum APAD', '03-2603 6600', 'tel:+60326036600', true, 20, 'https://www.apad.gov.my/index.php/pejabat-wilayah-apad'),
    ('Talian aduan pengangkutan (MOT)', '1-800-88-7723', 'tel:1800887723', true, 30, 'https://www.apad.gov.my/index.php/soalan-lazim-apad'),
    ('Aduan MOT dalam talian', 'mot.spab.gov.my', 'https://mot.spab.gov.my', false, 40, 'https://www.apad.gov.my/index.php/soalan-lazim-apad'),
    ('Permohonan lesen (iSPKP)', 'iportal.ispkp.gov.my', 'https://iportal.ispkp.gov.my', false, 50, 'https://www.apad.gov.my/index.php/soalan-lazim-apad'),
    ('Portal rasmi APAD', 'www.apad.gov.my', 'https://www.apad.gov.my', false, 60, 'https://www.apad.gov.my/');

-- ---------- Frequently asked questions (short PMHS summaries) ----------
CREATE TABLE tadbir.soalan_lazim (
    id                  integer     GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    kategori            text        NOT NULL CHECK (length(kategori) BETWEEN 2 AND 60),
    soalan              text        NOT NULL CHECK (length(soalan) BETWEEN 5 AND 300),
    jawapan             text        NOT NULL CHECK (length(jawapan) BETWEEN 5 AND 4000),
    susunan             smallint    NOT NULL DEFAULT 100,
    aktif               boolean     NOT NULL DEFAULT true,
    sumber_url          text        CHECK (sumber_url ~ '^https?://'),
    dikemas_kini_pada   timestamptz NOT NULL DEFAULT now(),
    dikemas_kini_oleh   text        NOT NULL DEFAULT 'sistem'
);

INSERT INTO tadbir.soalan_lazim (kategori, soalan, jawapan, susunan, sumber_url) VALUES
    ('Mengenai APAD', 'Apakah APAD?',
     'Agensi Pengangkutan Awam Darat (APAD) ialah agensi di bawah Kementerian Pengangkutan Malaysia yang merancang, melesen dan mengawal selia pengangkutan awam darat di Semenanjung Malaysia.',
     10, 'https://www.apad.gov.my/index.php/soalan-lazim-apad'),
    ('Mengenai APAD', 'Lesen apakah yang dikeluarkan oleh APAD?',
     E'Lesen pengendali bas, teksi dan kereta sewa, kenderaan barangan serta perniagaan pengantaraan (syarikat e-hailing). Senarai kelas lesen penuh boleh dilihat dalam Kategori permit.',
     20, 'https://www.apad.gov.my/index.php/soalan-lazim-apad'),
    ('Lesen', 'Bagaimana memohon lesen pengendali atau lesen kenderaan?',
     'Mohon dalam talian melalui sistem iSPKP (iportal.ispkp.gov.my) atau di pejabat APAD berhampiran, bersama dokumen sokongan seperti kad pengenalan, geran kenderaan dan sijil pendaftaran syarikat. PMHS tidak memproses permohonan lesen.',
     30, 'https://www.apad.gov.my/index.php/soalan-lazim-apad'),
    ('Lesen', 'Apakah beza lesen pengendali dengan lesen kenderaan?',
     'Lesen pengendali diberi kepada syarikat atau individu untuk menjalankan perkhidmatan. Lesen kenderaan diberi kepada setiap kenderaan yang beroperasi di bawah lesen pengendali tersebut.',
     40, 'https://www.apad.gov.my/index.php/soalan-lazim-apad'),
    ('Lesen', 'Berapa lama permohonan lesen pengendali diproses?',
     'Mengikut Piagam Pelanggan APAD, permohonan baharu lesen pengendali bagi semua kelas diproses dalam 14 hari bekerja. Pembaharuan lesen pengendali bas berhenti-henti dan bas ekspres juga 14 hari bekerja.',
     50, 'https://www.apad.gov.my/index.php/korporat/piagam-pelanggan'),
    ('Pengendali', 'Apakah tanggungjawab pengendali selepas mendapat lesen?',
     'Memastikan kenderaan selamat dan diselenggara, mematuhi laluan, jadual dan syarat lesen, serta mematuhi Akta Pengangkutan Awam Darat 2010 (Akta 715). Pelanggaran boleh menyebabkan lesen digantung atau dibatalkan.',
     60, 'https://www.apad.gov.my/index.php/soalan-lazim-apad'),
    ('Pengendali', 'Adakah APAD membantu pengendali bas?',
     'Ya. Dana Sokongan Sementara Bas Berhenti-Henti (ISBSF, sejak 2012) membantu pengendali di laluan sosial, dan Program Transformasi Bas Berhenti-Henti (SBST, jenama myBAS sejak 2015) beroperasi di Kangar, Seremban, Ipoh dan Kuala Terengganu. Tuntutan dana diurus dalam modul Dana ISBSF/SBST PMHS.',
     70, 'https://www.apad.gov.my/index.php/projek-program/bas-projek-program/dana-sokongan-sementara-bas-henti-henti-isbsf'),
    ('Pengendali', 'Adakah APAD menganjurkan latihan untuk pengendali dan pemandu?',
     'Ya. APAD mengadakan Latihan ICOP Keselamatan secara berkala untuk pengendali dan pemandu berdaftar.',
     80, 'https://www.apad.gov.my/index.php/soalan-lazim-apad'),
    ('Telematik', 'Siapakah syarikat perintis sistem telematik kenderaan perdagangan?',
     'APAD mengumumkan lima syarikat perintis: BSMART, MYLORRY, NAVIPULSE, THETA EDGE dan ANSA DIGITAL. Penyedia telematik yang berdaftar menghantar data kenderaan ke PMHS melalui API Telematik Berpusat.',
     90, 'https://www.apad.gov.my/index.php/pengumuman/hebahan-poster-5-syarikat-perintis-sistem-telematik-bagi-kenderaan-perdagangan'),
    ('Aduan', 'Bagaimana membuat aduan tentang pemandu atau perkhidmatan?',
     'Imbas kod QR pada kad pemandu atau gunakan borang Buat aduan dalam portal ini. Aduan juga boleh dibuat melalui Aduan MOT (mot.spab.gov.my) atau talian 1-800-88-7723.',
     100, 'https://www.apad.gov.my/index.php/soalan-lazim-apad'),
    ('Aduan', 'Adakah e-hailing dikawal selia oleh APAD?',
     'Ya. APAD melesenkan syarikat e-hailing (perniagaan pengantaraan) dan kenderaan e-hailing. Kenderaan e-hailing hanya boleh menerima tempahan melalui aplikasi.',
     110, 'https://www.apad.gov.my/index.php/perkhidmatan/pengenalan-teksi1');

-- ---------- Official licence classes on kategori_permit ----------
ALTER TABLE teras.kategori_permit
    ADD COLUMN keterangan text CHECK (length(keterangan) <= 1000),
    ADD COLUMN sumber_url text CHECK (sumber_url ~ '^https?://');

UPDATE teras.kategori_permit SET nama = v.nama, keterangan = v.keterangan, sumber_url = v.sumber
FROM (VALUES
    ('BE',  'Bas ekspres',
     'Laluan dan jadual tetap tanpa peringkat tambang; jenis Ekonomi atau Eksekutif; tiket ditempah.',
     'https://www.apad.gov.my/index.php/perkhidmatan/pengenalan-bas'),
    ('BJ',  'Bas pekerja',
     'Membawa pekerja ke dan dari tempat kerja; sewaan khas atau kontrak lantikan.',
     'https://www.apad.gov.my/index.php/perkhidmatan/pengenalan-bas'),
    ('BS',  'Bas sekolah',
     'Khusus untuk murid atau kakitangan sekolah/institusi pendidikan, tanpa peringkat tambang; sewaan khas atau kontrak.',
     'https://www.apad.gov.my/index.php/perkhidmatan/pengenalan-bas'),
    ('BB',  'Bas berhenti-henti',
     'Berulang-alik di laluan yang diluluskan dengan peringkat tambang; mengambil dan menurunkan penumpang di hentian sepanjang laluan.',
     'https://www.apad.gov.my/index.php/perkhidmatan/pengenalan-bas'),
    ('BF',  'Bas pengantara',
     'Perjalanan pusingan dari pangkalan tetap tanpa peringkat tambang, dalam lingkungan tidak melebihi 7 km.',
     'https://www.apad.gov.my/index.php/perkhidmatan/pengenalan-bas'),
    ('LA',  'Lesen Pembawa ''A'' (sewa atau upah)',
     'Membawa barangan untuk sewa atau upah. Penanda badan ''KA'' (kontena) atau ''A'' (bukan kontena). Seluruh Semenanjung; kadar rujuk Pekeliling Bil. 8 Tahun 2009.',
     'https://www.apad.gov.my/index.php/perkhidmatan/pengenalan-kenderaan-barangan'),
    ('LC',  'Lesen Pembawa ''C'' (barangan sendiri)',
     'Membawa barangan sendiri bagi perniagaan pemilik. Penanda badan ''C''. Kenderaan BDM 7,500 kg ke bawah ialah De-Controlled (barangan sendiri sahaja).',
     'https://www.apad.gov.my/index.php/perkhidmatan/pengenalan-kenderaan-barangan'),
    ('BP',  'Bas persiaran',
     'Membawa pelancong sahaja tanpa peringkat tambang; pengendali perlu lesen perniagaan pelancongan (Akta Industri Pelancongan 1992).',
     'https://www.apad.gov.my/index.php/perkhidmatan/kenderaan-pelancongan'),
    ('TPP', 'Kereta sewa dan pandu pelancongan',
     'Kereta disewa untuk dipandu oleh penyewa, khusus membawa pelancong; perlu lesen perniagaan pelancongan daripada Pesuruhjaya Pelancongan.',
     'https://www.apad.gov.my/index.php/perkhidmatan/kenderaan-pelancongan'),
    ('TB',  'Teksi (bajet)',
     'Muatan tidak melebihi 6 orang termasuk pemandu; kawasan Lembah Klang, Bandar Johor Bahru dan Pulau Pinang (pulau).',
     'https://www.apad.gov.my/index.php/perkhidmatan/pengenalan-teksi1'),
    ('TE',  'Teksi (eksekutif)',
     'Teksi jenis perkhidmatan Eksekutif; kawasan operasi sama seperti teksi bajet.',
     'https://www.apad.gov.my/index.php/perkhidmatan/pengenalan-teksi1'),
    ('TLT', 'Teksi lapangan terbang',
     'Muatan tidak melebihi 7 orang; khusus ke dan dari lapangan terbang dari pangkalan tetap; jenis Bajet, Premier atau Keluarga.',
     'https://www.apad.gov.my/index.php/perkhidmatan/pengenalan-teksi1'),
    ('KS',  'Kereta sewa',
     'Muatan tidak melebihi 6 orang (12 di kawasan yang dibenarkan) dengan tambang berasingan; di luar kawasan operasi teksi.',
     'https://www.apad.gov.my/index.php/perkhidmatan/pengenalan-teksi1'),
    ('KSPS','Kereta sewa dan pandu',
     'Disewa untuk dipandu oleh penyewa atau penamanya; seluruh Semenanjung.',
     'https://www.apad.gov.my/index.php/perkhidmatan/pengenalan-teksi1'),
    ('EH',  'Kenderaan e-hailing (eVP)',
     'Muatan 4 hingga 11 orang termasuk pemandu; tempahan dan tambang melalui aplikasi perniagaan pengantaraan sahaja; seluruh Semenanjung.',
     'https://www.apad.gov.my/index.php/perkhidmatan/pengenalan-teksi1')
) AS v (kod, nama, keterangan, sumber)
WHERE teras.kategori_permit.kod = v.kod;

-- Licence classes on the APAD portal that PMHS did not have yet.
INSERT INTO teras.kategori_permit (kod, nama, kumpulan, mod_kod, keterangan, sumber_url) VALUES
    ('BC', 'Bas carter', 'BAS', 'BAS_KILANG',
     'Bas disewa sepenuhnya bagi satu perjalanan; mengikut kontrak perkhidmatan.',
     'https://www.apad.gov.my/index.php/perkhidmatan/pengenalan-bas'),
    ('TM', 'Teksi mewah', 'TEKSI', 'TEKSI',
     'Muatan tidak melebihi 7 orang; dari pangkalan tetap atau kawasan yang dibenarkan; sewaan khas, kontrak atau tempahan.',
     'https://www.apad.gov.my/index.php/perkhidmatan/pengenalan-teksi1')
ON CONFLICT (kod) DO NOTHING;

-- BOD (bas atas permintaan) is not a licence class on the APAD portal; kept without a description (so it stays off
-- the public page) because routes may use it. APAD to confirm.

-- ---------- APAD's pilot telematics providers ----------
-- Listed by APAD on 9 Oct 2026. Seeded INACTIVE: each needs a Keycloak client or pull credentials before it can send data.
INSERT INTO telematik.penyedia (kod, nama, aktif) VALUES
    ('bsmart',       'BSMART (perintis APAD)',       false),
    ('mylorry',      'MYLORRY (perintis APAD)',      false),
    ('navipulse',    'NAVIPULSE (perintis APAD)',    false),
    ('theta-edge',   'THETA EDGE (perintis APAD)',   false),
    ('ansa-digital', 'ANSA DIGITAL (perintis APAD)', false)
ON CONFLICT (kod) DO NOTHING;
