-- 1. Weekly summary (job RINGKASAN_MINGGUAN): one notification for APAD officers with the whole picture and one per
--    operator company with its own figures. Delivered by the bell and, when "E-mel" is ticked, by e-mail.
-- 2. Data quality page (Pentadbiran > Kualiti data): settings for what counts as a gap.

INSERT INTO notifikasi.jenis (kod, modul, nama, keterangan, peranan, peranan_dibenarkan, tahap, tahap_minimum,
                              tajuk_templat, isi_templat, pemboleh_ubah, pautan_pegawai, pautan_pengendali, susunan, emel) VALUES
    ('RINGKASAN_MINGGUAN', 'Laporan berkala', 'Ringkasan mingguan (APAD)',
     'Setiap minggu pada hari dan jam dalam Parameter sistem (ringkasan.*): jumlah amaran, SOS, aduan, kenderaan tanpa isyarat GPS dan dokumen yang akan tamat bagi semua syarikat.',
     '{pentadbir-sistem,pegawai-bppp,pegawai-uppl}', '{pentadbir-sistem,pegawai-bppp,pegawai-bat,pegawai-uppl}', 'MAKLUMAN', NULL,
     'Ringkasan mingguan PMHS: {tempoh}',
     'Amaran: {amaran} ({amaran_kritikal} kritikal). SOS pemandu: {sos}. Aduan baharu: {aduan_baru}; belum selesai: {aduan_terbuka}. Kenderaan aktif tanpa isyarat GPS lebih {jam_senyap} jam: {kenderaan_senyap} daripada {kenderaan}. Permit tamat atau akan tamat dalam {hari_dokumen} hari: {permit_luput}. PUSPAKOM: {puspakom_luput}. Lesen PSV pemandu: {psv_luput}.',
     '{tempoh} {amaran} {amaran_kritikal} {sos} {aduan_baru} {aduan_terbuka} {kenderaan} {kenderaan_senyap} {jam_senyap} {permit_luput} {puspakom_luput} {psv_luput} {hari_dokumen}',
     '/kualiti-data', NULL, 900, true),
    ('RINGKASAN_SYARIKAT', 'Laporan berkala', 'Ringkasan mingguan (syarikat)',
     'Setiap minggu, kepada setiap syarikat pengendali yang mempunyai kenderaan aktif: angka syarikat itu sahaja.',
     '{pengendali-syarikat}', '{pengendali-syarikat}', 'MAKLUMAN', NULL,
     'Ringkasan mingguan {syarikat}: {tempoh}',
     'Amaran: {amaran} ({amaran_kritikal} kritikal). SOS pemandu: {sos}. Aduan baharu: {aduan_baru}; belum selesai: {aduan_terbuka}. Kenderaan aktif tanpa isyarat GPS lebih {jam_senyap} jam: {kenderaan_senyap} daripada {kenderaan}. Permit tamat atau akan tamat dalam {hari_dokumen} hari: {permit_luput}. PUSPAKOM: {puspakom_luput}. Lesen PSV pemandu: {psv_luput}.',
     '{syarikat} {tempoh} {amaran} {amaran_kritikal} {sos} {aduan_baru} {aduan_terbuka} {kenderaan} {kenderaan_senyap} {jam_senyap} {permit_luput} {puspakom_luput} {psv_luput} {hari_dokumen}',
     NULL, '/kualiti-data', 910, true)
ON CONFLICT (kod) DO NOTHING;

INSERT INTO tadbir.kumpulan_parameter (kod, nama, susunan) VALUES
    ('ringkasan', 'Ringkasan mingguan', 250),
    ('kualiti',   'Kualiti data',       260)
ON CONFLICT (kod) DO NOTHING;

-- GUESS: all values; editable in Parameter sistem.
INSERT INTO tadbir.parameter (kunci, nilai, minimum, maksimum, unit, keterangan, skala, pilihan) VALUES
    ('ringkasan.aktif', 1, 0, 1, '', 'Hantar ringkasan mingguan (jenis notifikasi RINGKASAN_MINGGUAN dan RINGKASAN_SYARIKAT).', 0,
     '{"0": "Tidak", "1": "Ya"}'),
    ('ringkasan.hari', 1, 1, 7, '', 'Hari ringkasan dihantar. Ringkasan meliputi 7 hari sebelum hari ini. GUESS: Isnin.', 0,
     '{"1": "Isnin", "2": "Selasa", "3": "Rabu", "4": "Khamis", "5": "Jumaat", "6": "Sabtu", "7": "Ahad"}'),
    ('ringkasan.jam', 8, 0, 23, 'jam', 'Jam (waktu Malaysia) paling awal ringkasan dihantar pada hari itu. GUESS: 8 pagi.', 0, NULL),
    ('kualiti.jam_senyap', 24, 1, 720, 'jam',
     'Kenderaan aktif tanpa kedudukan GPS lebih lama daripada ini dikira "senyap" dalam Kualiti data dan ringkasan mingguan. GUESS.', 0, NULL),
    ('kualiti.hari_dokumen', 30, 1, 365, 'hari',
     'Permit, PUSPAKOM dan lesen PSV yang tamat dalam tempoh ini (atau sudah tamat) disenaraikan dalam Kualiti data dan ringkasan. GUESS.', 0, NULL),
    ('kualiti.baris_senarai', 200, 10, 5000, 'baris', 'Bilangan baris maksimum bagi setiap senarai dalam Kualiti data.', 0, NULL)
ON CONFLICT (kunci) DO NOTHING;
