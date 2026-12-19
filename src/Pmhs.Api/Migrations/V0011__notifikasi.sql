-- In-app notifications (notifikasi dalam aplikasi): bell and inbox in the portal, notifications screen in the driver app.
--
-- How it works
--   * notifikasi.jenis lists every event that can notify someone. An administrator decides, per event, whether it is on,
--     which roles receive it, the minimum alert level (telematics alerts only) and the wording. Edited in
--     Pentadbiran > Notifikasi. The roles themselves stay in code (Peranan.cs); only the routing is data.
--   * Source tables call notifikasi.cipta() from triggers, so every writer (API, background jobs, MQTT ingestion, the
--     e-hailing platform API) notifies the same way without each module knowing about notifications.
--   * One row per event, not per user. Who sees it is decided when it is read: roles that see every company get it
--     if their role is a recipient; an operator only for its own company (or a broadcast to all operators); a driver
--     only when it is about them (or a broadcast to drivers). Read state is per user in notifikasi.bacaan.
--   * notifikasi.cipta() sends pg_notify('pmhs_notifikasi') so a listener can push immediately (not used yet: the
--     portal and app poll at notifikasi.selang_tinjau_saat).
--
-- GUESS: every event's recipients, levels, wording and the numbers below; APAD to confirm. All are admin-editable.

CREATE SCHEMA IF NOT EXISTS notifikasi;

CREATE TABLE notifikasi.jenis (
    kod                     text        PRIMARY KEY CHECK (kod ~ '^[A-Z0-9_]{2,64}$'),
    modul                   text        NOT NULL,                  -- grouping on the admin screen
    nama                    text        NOT NULL CHECK (length(nama) BETWEEN 3 AND 120),
    keterangan              text        NOT NULL,                  -- when it fires
    aktif                   boolean     NOT NULL DEFAULT true,
    peranan                 text[]      NOT NULL DEFAULT '{}',     -- recipient roles (subset of Peranan.BolehDiurusPentadbir)
    peranan_dibenarkan      text[]      NOT NULL,                  -- roles that make sense for this event (fixed, drives the checkboxes)
    tahap                   text        NOT NULL DEFAULT 'MAKLUMAN'
                                        CHECK (tahap IN ('MAKLUMAN', 'RENDAH', 'SEDERHANA', 'TINGGI', 'KRITIKAL')),
    tahap_minimum           text        CHECK (tahap_minimum IN ('RENDAH', 'SEDERHANA', 'TINGGI', 'KRITIKAL')),
    tajuk_templat           text        NOT NULL CHECK (length(tajuk_templat) BETWEEN 3 AND 200),
    isi_templat             text        NOT NULL CHECK (length(isi_templat) BETWEEN 3 AND 1000),
    pemboleh_ubah           text        NOT NULL DEFAULT '',       -- placeholders the templates may use, for the admin screen
    pautan_pegawai          text,                                  -- portal link for APAD roles ({placeholders} allowed)
    pautan_pengendali       text,                                  -- portal link for operators
    susunan                 smallint    NOT NULL DEFAULT 100,
    dikemas_kini_pada       timestamptz NOT NULL DEFAULT now(),
    dikemas_kini_oleh       text        NOT NULL DEFAULT 'sistem',
    CHECK (peranan <@ peranan_dibenarkan)
);

CREATE TABLE notifikasi.notifikasi (
    id                  bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    jenis               text        NOT NULL REFERENCES notifikasi.jenis (kod),
    tahap               text        NOT NULL CHECK (tahap IN ('MAKLUMAN', 'RENDAH', 'SEDERHANA', 'TINGGI', 'KRITIKAL')),
    tajuk               text        NOT NULL,
    isi                 text        NOT NULL,
    pautan_pegawai      text,
    pautan_pengendali   text,
    peranan             text[]      NOT NULL,                      -- recipients at the time it was created
    syarikat_id         text,                                      -- NULL = not about one company
    pemandu_id          uuid,                                      -- NULL = not about one driver
    sumber              text,                                      -- e.g. telematik.amaran:123
    kunci               text        UNIQUE,                        -- de-duplication (expiry reminders)
    dicipta_oleh        text        NOT NULL DEFAULT 'sistem',
    dicipta_pada        timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_notifikasi_masa ON notifikasi.notifikasi (dicipta_pada DESC);
CREATE INDEX ix_notifikasi_syarikat ON notifikasi.notifikasi (syarikat_id, dicipta_pada DESC);
CREATE INDEX ix_notifikasi_pemandu ON notifikasi.notifikasi (pemandu_id, dicipta_pada DESC) WHERE pemandu_id IS NOT NULL;

-- Per-user read state. pengguna = the token's sub (Keycloak user id).
CREATE TABLE notifikasi.bacaan (
    notifikasi_id       bigint      NOT NULL REFERENCES notifikasi.notifikasi (id) ON DELETE CASCADE,
    pengguna            text        NOT NULL,
    dibaca_pada         timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (pengguna, notifikasi_id)
);

-- ---------------------------------------------------------------------------------------------
-- notifikasi.cipta: the one entry point. Returns the new id, or NULL when the event is off, below the minimum level,
-- has no recipients or was already sent (same kunci).
-- ---------------------------------------------------------------------------------------------
CREATE FUNCTION notifikasi.tahap_nombor(t text) RETURNS int LANGUAGE sql IMMUTABLE AS $$
    SELECT CASE t WHEN 'MAKLUMAN' THEN 0 WHEN 'RENDAH' THEN 1 WHEN 'SEDERHANA' THEN 2 WHEN 'TINGGI' THEN 3 WHEN 'KRITIKAL' THEN 4 ELSE 0 END
$$;

CREATE FUNCTION notifikasi.isi_templat(templat text, nilai jsonb) RETURNS text LANGUAGE plpgsql IMMUTABLE AS $$
DECLARE
    k text;
    v text;
    hasil text := templat;
BEGIN
    IF hasil IS NULL OR nilai IS NULL THEN RETURN hasil; END IF;
    FOR k, v IN SELECT key, value FROM jsonb_each_text(nilai) LOOP
        hasil := replace(hasil, '{' || k || '}', coalesce(v, ''));
    END LOOP;
    RETURN hasil;
END
$$;

CREATE FUNCTION notifikasi.cipta(
    p_jenis text, p_syarikat_id text, p_pemandu_id uuid, p_nilai jsonb,
    p_tahap text DEFAULT NULL, p_sumber text DEFAULT NULL, p_kunci text DEFAULT NULL, p_oleh text DEFAULT 'sistem')
RETURNS bigint LANGUAGE plpgsql AS $$
DECLARE
    j notifikasi.jenis%ROWTYPE;
    t text;
    baru bigint;
BEGIN
    SELECT * INTO j FROM notifikasi.jenis WHERE kod = p_jenis;
    IF NOT FOUND OR NOT j.aktif OR cardinality(j.peranan) = 0 THEN RETURN NULL; END IF;
    t := coalesce(p_tahap, j.tahap);
    IF j.tahap_minimum IS NOT NULL AND notifikasi.tahap_nombor(t) < notifikasi.tahap_nombor(j.tahap_minimum) THEN RETURN NULL; END IF;

    INSERT INTO notifikasi.notifikasi (jenis, tahap, tajuk, isi, pautan_pegawai, pautan_pengendali, peranan, syarikat_id, pemandu_id,
                                       sumber, kunci, dicipta_oleh)
    VALUES (p_jenis, t,
            left(notifikasi.isi_templat(j.tajuk_templat, p_nilai), 200),
            left(notifikasi.isi_templat(j.isi_templat, p_nilai), 2000),
            notifikasi.isi_templat(j.pautan_pegawai, p_nilai),
            notifikasi.isi_templat(j.pautan_pengendali, p_nilai),
            j.peranan, p_syarikat_id, p_pemandu_id, p_sumber, p_kunci, coalesce(p_oleh, 'sistem'))
    ON CONFLICT (kunci) DO NOTHING
    RETURNING id INTO baru;

    IF baru IS NOT NULL THEN
        PERFORM pg_notify('pmhs_notifikasi', baru::text);
    END IF;
    RETURN baru;
END
$$;

-- ---------------------------------------------------------------------------------------------
-- Event types. Roles: pentadbir-sistem, pegawai-bppp, pegawai-bat, pegawai-uppl, pengendali-syarikat, pemandu.
-- ---------------------------------------------------------------------------------------------
INSERT INTO notifikasi.jenis (kod, modul, nama, keterangan, peranan, peranan_dibenarkan, tahap, tahap_minimum,
                              tajuk_templat, isi_templat, pemboleh_ubah, pautan_pegawai, pautan_pengendali, susunan) VALUES
    ('AMARAN_TELEMATIK', 'Telematik', 'Amaran telematik',
     'Amaran baharu daripada enjin pencetus atau penyedia telematik (laju, hentaman, zon, keletihan dan lain-lain) pada atau melebihi tahap minimum.',
     '{pengendali-syarikat,pegawai-uppl}', '{pentadbir-sistem,pegawai-bppp,pegawai-bat,pegawai-uppl,pengendali-syarikat}', 'TINGGI', 'TINGGI',
     '{jenis}: {no_pendaftaran}', '{mesej} (tahap {tahap}).', '{jenis} {no_pendaftaran} {mesej} {tahap} {syarikat_id}',
     '/amaran', '/amaran', 10),

    ('SOS_BARU', 'Aplikasi pemandu', 'SOS daripada pemandu',
     'Pemandu menekan butang kecemasan SOS dalam aplikasi pemandu.',
     '{pentadbir-sistem,pegawai-bppp,pegawai-uppl,pengendali-syarikat}', '{pentadbir-sistem,pegawai-bppp,pegawai-bat,pegawai-uppl,pengendali-syarikat}', 'KRITIKAL', NULL,
     'SOS: {nama_pemandu}', 'Butang kecemasan ditekan oleh {nama_pemandu} ({no_pendaftaran}). {catatan}', '{nama_pemandu} {no_pendaftaran} {catatan}',
     '/aplikasi-pemandu?tab=sos', '/aplikasi-pemandu?tab=sos', 20),

    ('SOS_DITANGANI', 'Aplikasi pemandu', 'SOS telah ditangani',
     'Pengendali atau APAD menandakan SOS pemandu sebagai ditangani. Dihantar kepada pemandu berkenaan.',
     '{pemandu}', '{pemandu}', 'MAKLUMAN', NULL,
     'SOS anda telah ditangani', 'Tindakan oleh {oleh}: {tindakan}', '{oleh} {tindakan}',
     NULL, NULL, 30),

    ('MESEJ_DARI_PEMANDU', 'Aplikasi pemandu', 'Mesej daripada pemandu',
     'Pemandu menghantar mesej melalui aplikasi kepada syarikatnya.',
     '{pengendali-syarikat}', '{pengendali-syarikat}', 'MAKLUMAN', NULL,
     'Mesej daripada {nama_pemandu}', '{isi}', '{nama_pemandu} {isi}',
     NULL, '/aplikasi-pemandu?tab=mesej', 40),

    ('MESEJ_KE_PEMANDU', 'Aplikasi pemandu', 'Mesej kepada pemandu',
     'Pengendali atau APAD menghantar mesej kepada pemandu. Dihantar kepada pemandu berkenaan.',
     '{pemandu}', '{pemandu}', 'MAKLUMAN', NULL,
     'Mesej baharu daripada {pihak}', '{isi}', '{pihak} {pengirim} {isi}',
     NULL, NULL, 50),

    ('DANA_DIHANTAR', 'Dana ISBSF/SBST', 'Tuntutan dihantar untuk pengesahan',
     'Pengendali menghantar (atau menghantar semula) tuntutan dana bulanan.',
     '{pegawai-bppp}', '{pentadbir-sistem,pegawai-bppp}', 'SEDERHANA', NULL,
     'Tuntutan {no_tuntutan} perlu disahkan', '{nama_syarikat} menghantar tuntutan {skim} bulan {bulan}.', '{no_tuntutan} {skim} {bulan} {nama_syarikat} {catatan}',
     '/dana/tuntutan/{id}', '/dana/tuntutan/{id}', 60),

    ('DANA_DISAHKAN', 'Dana ISBSF/SBST', 'Tuntutan disahkan, menunggu kelulusan',
     'Pegawai mengesahkan tuntutan; pegawai kedua perlu meluluskannya.',
     '{pegawai-bppp}', '{pentadbir-sistem,pegawai-bppp,pengendali-syarikat}', 'SEDERHANA', NULL,
     'Tuntutan {no_tuntutan} menunggu kelulusan', 'Disahkan oleh {oleh}. {catatan}', '{no_tuntutan} {skim} {bulan} {nama_syarikat} {oleh} {catatan}',
     '/dana/tuntutan/{id}', '/dana/tuntutan/{id}', 70),

    ('DANA_DIKEMBALIKAN', 'Dana ISBSF/SBST', 'Tuntutan dikembalikan untuk pembetulan',
     'Pegawai mengembalikan tuntutan kepada pengendali.',
     '{pengendali-syarikat}', '{pentadbir-sistem,pegawai-bppp,pengendali-syarikat}', 'TINGGI', NULL,
     'Tuntutan {no_tuntutan} dikembalikan', 'Sila betulkan dan hantar semula. Catatan: {catatan}', '{no_tuntutan} {skim} {bulan} {nama_syarikat} {oleh} {catatan}',
     '/dana/tuntutan/{id}', '/dana/tuntutan/{id}', 80),

    ('DANA_DILULUSKAN', 'Dana ISBSF/SBST', 'Tuntutan diluluskan',
     'Pegawai kedua meluluskan tuntutan.',
     '{pengendali-syarikat}', '{pentadbir-sistem,pegawai-bppp,pengendali-syarikat}', 'MAKLUMAN', NULL,
     'Tuntutan {no_tuntutan} diluluskan', 'Tuntutan {skim} bulan {bulan} telah diluluskan oleh {oleh}.', '{no_tuntutan} {skim} {bulan} {nama_syarikat} {oleh} {catatan}',
     '/dana/tuntutan/{id}', '/dana/tuntutan/{id}', 90),

    ('DANA_DIBAYAR', 'Dana ISBSF/SBST', 'Tuntutan dibayar',
     'Pembayaran tuntutan direkodkan.',
     '{pengendali-syarikat}', '{pentadbir-sistem,pegawai-bppp,pengendali-syarikat}', 'MAKLUMAN', NULL,
     'Tuntutan {no_tuntutan} dibayar', 'Bayaran tuntutan {skim} bulan {bulan} telah direkodkan. {catatan}', '{no_tuntutan} {skim} {bulan} {nama_syarikat} {oleh} {catatan}',
     '/dana/tuntutan/{id}', '/dana/tuntutan/{id}', 100),

    ('DANA_PERTIKAIAN_BARU', 'Dana ISBSF/SBST', 'Pertikaian tuntutan dibuka',
     'Pengendali mempertikaikan satu perjalanan atau keseluruhan tuntutan.',
     '{pegawai-bppp}', '{pentadbir-sistem,pegawai-bppp}', 'SEDERHANA', NULL,
     'Pertikaian baharu: {no_tuntutan}', '{sebab}', '{no_tuntutan} {sebab} {oleh}',
     '/dana/tuntutan/{id}', '/dana/tuntutan/{id}', 110),

    ('DANA_PERTIKAIAN_DIPUTUSKAN', 'Dana ISBSF/SBST', 'Pertikaian diputuskan',
     'Pegawai menerima atau menolak pertikaian pengendali.',
     '{pengendali-syarikat}', '{pentadbir-sistem,pegawai-bppp,pengendali-syarikat}', 'MAKLUMAN', NULL,
     'Pertikaian {no_tuntutan} {keputusan_status}', '{keputusan}', '{no_tuntutan} {keputusan_status} {keputusan} {oleh}',
     '/dana/tuntutan/{id}', '/dana/tuntutan/{id}', 120),

    ('ADUAN_BARU', 'Pangkalan Data Pemandu', 'Aduan awam baharu',
     'Orang awam menghantar aduan mutu perkhidmatan.',
     '{pegawai-bppp,pegawai-uppl,pengendali-syarikat}', '{pentadbir-sistem,pegawai-bppp,pegawai-bat,pegawai-uppl,pengendali-syarikat}', 'SEDERHANA', NULL,
     'Aduan baharu {no_rujukan}', '{kategori}: {ringkasan}', '{no_rujukan} {kategori} {ringkasan} {no_pendaftaran}',
     '/aduan/{id}', '/pengendali/aduan', 130),

    ('ADUAN_DITUTUP', 'Pangkalan Data Pemandu', 'Aduan awam ditutup',
     'Pegawai menutup aduan (selesai atau ditolak).',
     '{pengendali-syarikat}', '{pentadbir-sistem,pegawai-bppp,pegawai-bat,pegawai-uppl,pengendali-syarikat}', 'MAKLUMAN', NULL,
     'Aduan {no_rujukan} {status}', '{catatan}', '{no_rujukan} {status} {catatan}',
     '/aduan/{id}', '/pengendali/aduan', 140),

    ('LESEN_PSV_LUPUT', 'Pangkalan Data Pemandu', 'Lesen PSV hampir / telah tamat',
     'Lesen PSV pemandu akan tamat dalam tempoh peringatan, atau telah tamat. Diperiksa setiap jam; setiap peringkat dihantar sekali.',
     '{pengendali-syarikat,pemandu}', '{pentadbir-sistem,pegawai-bppp,pegawai-uppl,pengendali-syarikat,pemandu}', 'SEDERHANA', NULL,
     'Lesen PSV {nama_pemandu} {status_luput}', 'Lesen PSV tamat pada {tarikh_luput}. Sila perbaharui di JPJ.', '{nama_pemandu} {tarikh_luput} {status_luput} {hari}',
     '/pemandu/{pemandu_id}', '/pengendali/pemandu/{pemandu_id}', 150),

    ('EVP_LUPUT', 'Mod E-Hailing', 'eVP hampir / telah tamat',
     'Permit kenderaan e-hailing (eVP) akan tamat dalam tempoh peringatan, atau telah tamat.',
     '{pengendali-syarikat}', '{pentadbir-sistem,pegawai-bppp,pegawai-uppl,pengendali-syarikat}', 'SEDERHANA', NULL,
     'eVP {no_pendaftaran} {status_luput}', 'eVP {no_evp} tamat pada {tarikh_luput}.', '{no_pendaftaran} {no_evp} {tarikh_luput} {status_luput} {hari}',
     '/ehailing', '/ehailing', 160),

    ('PERMIT_LUPUT', 'Mod Bas & Barangan', 'Permit kenderaan hampir / telah tamat',
     'Permit kenderaan (bas, barangan, teksi) akan tamat dalam tempoh peringatan, atau telah tamat.',
     '{pengendali-syarikat}', '{pentadbir-sistem,pegawai-bppp,pegawai-uppl,pengendali-syarikat}', 'SEDERHANA', NULL,
     'Permit {no_pendaftaran} {status_luput}', 'Permit {no_permit} tamat pada {tarikh_luput}.', '{no_pendaftaran} {no_permit} {tarikh_luput} {status_luput} {hari}',
     '/barangan/pematuhan', '/barangan/pematuhan', 170),

    ('PUSPAKOM_LUPUT', 'Mod Bas & Barangan', 'Pemeriksaan PUSPAKOM hampir / telah tamat',
     'Tarikh pemeriksaan PUSPAKOM kenderaan akan tamat dalam tempoh peringatan, atau telah tamat.',
     '{pengendali-syarikat}', '{pentadbir-sistem,pegawai-bppp,pegawai-uppl,pengendali-syarikat}', 'SEDERHANA', NULL,
     'PUSPAKOM {no_pendaftaran} {status_luput}', 'Pemeriksaan PUSPAKOM tamat pada {tarikh_luput}.', '{no_pendaftaran} {tarikh_luput} {status_luput} {hari}',
     '/barangan/pematuhan', '/barangan/pematuhan', 180),

    ('NOTIS_PELANCONGAN', 'Mod Pelancongan', 'Notis APAD (pelancongan)',
     'APAD menghantar notis kepada pengendali bas persiaran / kenderaan pelancongan.',
     '{pengendali-syarikat}', '{pengendali-syarikat}', 'SEDERHANA', NULL,
     'Notis APAD: {no_pendaftaran}', '{mesej}', '{no_pendaftaran} {mesej} {oleh}',
     '/pelancongan/notifikasi', '/pelancongan/notifikasi', 190),

    ('NOTIS_TEKSI', 'Mod Teksi & E-Hailing', 'Notis APAD (teksi / e-hailing)',
     'APAD menghantar notis kepada pengendali teksi, kereta sewa atau e-hailing.',
     '{pengendali-syarikat}', '{pengendali-syarikat}', 'SEDERHANA', NULL,
     'Notis APAD: {no_pendaftaran}', '{mesej}', '{no_pendaftaran} {mesej} {oleh}',
     '/teksi/notifikasi', '/teksi/notifikasi', 200),

    ('PENGUMUMAN_DALAMAN', 'Umum', 'Pengumuman dalaman',
     'Pentadbir menghantar pengumuman kepada peranan yang dipilih (dan syarikat tertentu jika dipilih) dari skrin Notifikasi. Penerima dipilih setiap kali dihantar.',
     '{pentadbir-sistem,pegawai-bppp,pegawai-bat,pegawai-uppl,pengendali-syarikat,pemandu}',
     '{pentadbir-sistem,pegawai-bppp,pegawai-bat,pegawai-uppl,pengendali-syarikat,pemandu}', 'MAKLUMAN', NULL,
     '{tajuk}', '{isi}', '{tajuk} {isi}',
     NULL, NULL, 210);

-- ---------------------------------------------------------------------------------------------
-- Triggers on source tables. Each builds the placeholder values and calls notifikasi.cipta().
-- ---------------------------------------------------------------------------------------------
CREATE FUNCTION notifikasi.label_kod(p_kategori text, p_kod text) RETURNS text LANGUAGE sql STABLE AS $$
    SELECT coalesce((SELECT nama FROM tadbir.senarai_kod WHERE kategori = p_kategori AND kod = p_kod), initcap(replace(p_kod, '_', ' ')))
$$;

CREATE FUNCTION notifikasi.tr_amaran() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    -- An SOS from the driver app also writes apl.sos, which has its own, more specific notification.
    IF NEW.jenis = 'SOS' AND NEW.sumber = 'APLIKASI' THEN RETURN NEW; END IF;
    PERFORM notifikasi.cipta('AMARAN_TELEMATIK', NEW.syarikat_id, NULL,
        jsonb_build_object('jenis', notifikasi.label_kod('jenis_amaran', NEW.jenis), 'no_pendaftaran', NEW.no_pendaftaran,
                           'mesej', NEW.mesej, 'tahap', initcap(NEW.tahap), 'syarikat_id', NEW.syarikat_id, 'id', NEW.id),
        NEW.tahap, 'telematik.amaran:' || NEW.id);
    RETURN NEW;
END
$$;
CREATE TRIGGER tr_notifikasi AFTER INSERT ON telematik.amaran FOR EACH ROW EXECUTE FUNCTION notifikasi.tr_amaran();

CREATE FUNCTION notifikasi.tr_sos() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
    nama text;
BEGIN
    SELECT p.nama INTO nama FROM pemandu.pemandu p WHERE p.id = NEW.pemandu_id;
    IF TG_OP = 'INSERT' THEN
        PERFORM notifikasi.cipta('SOS_BARU', NEW.syarikat_id, NEW.pemandu_id,
            jsonb_build_object('nama_pemandu', coalesce(nama, 'pemandu'), 'no_pendaftaran', coalesce(NEW.no_pendaftaran, 'tiada kenderaan'),
                               'catatan', coalesce(NEW.catatan, ''), 'id', NEW.id),
            NULL, 'apl.sos:' || NEW.id);
    ELSIF OLD.ditangani_pada IS NULL AND NEW.ditangani_pada IS NOT NULL THEN
        PERFORM notifikasi.cipta('SOS_DITANGANI', NEW.syarikat_id, NEW.pemandu_id,
            jsonb_build_object('oleh', NEW.ditangani_oleh, 'tindakan', coalesce(NEW.tindakan, '-'), 'id', NEW.id),
            NULL, 'apl.sos:' || NEW.id, NULL, NEW.ditangani_oleh);
    END IF;
    RETURN NEW;
END
$$;
CREATE TRIGGER tr_notifikasi AFTER INSERT OR UPDATE OF ditangani_pada ON apl.sos FOR EACH ROW EXECUTE FUNCTION notifikasi.tr_sos();

CREATE FUNCTION notifikasi.tr_mesej() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
    nama text;
BEGIN
    SELECT p.nama INTO nama FROM pemandu.pemandu p WHERE p.id = NEW.pemandu_id;
    IF NEW.arah = 'DARI_PEMANDU' THEN
        PERFORM notifikasi.cipta('MESEJ_DARI_PEMANDU', NEW.syarikat_id, NEW.pemandu_id,
            jsonb_build_object('nama_pemandu', coalesce(nama, 'pemandu'), 'isi', left(NEW.isi, 300), 'id', NEW.id),
            NULL, 'apl.mesej:' || NEW.id, NULL, NEW.pengirim);
    ELSE
        PERFORM notifikasi.cipta('MESEJ_KE_PEMANDU', NEW.syarikat_id, NEW.pemandu_id,
            jsonb_build_object('pihak', CASE NEW.pihak WHEN 'APAD' THEN 'APAD' ELSE 'syarikat anda' END,
                               'pengirim', NEW.pengirim, 'isi', left(NEW.isi, 300), 'id', NEW.id),
            NULL, 'apl.mesej:' || NEW.id, NULL, NEW.pengirim);
    END IF;
    RETURN NEW;
END
$$;
CREATE TRIGGER tr_notifikasi AFTER INSERT ON apl.mesej FOR EACH ROW EXECUTE FUNCTION notifikasi.tr_mesej();

-- Fund claims: every status change is logged in dana.log_status, so that is where we listen.
CREATE FUNCTION notifikasi.tr_dana_status() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
    t record;
    jenis text;
BEGIN
    jenis := CASE NEW.kepada
        WHEN 'DIHANTAR' THEN 'DANA_DIHANTAR'
        WHEN 'DISAHKAN' THEN 'DANA_DISAHKAN'
        WHEN 'DIKEMBALIKAN' THEN 'DANA_DIKEMBALIKAN'
        WHEN 'DILULUSKAN' THEN 'DANA_DILULUSKAN'
        WHEN 'DIBAYAR' THEN 'DANA_DIBAYAR'
    END;
    IF jenis IS NULL THEN RETURN NEW; END IF;
    SELECT d.id, d.no_tuntutan, d.syarikat_id, d.skim, to_char(d.bulan, 'MM/YYYY') AS bulan, s.nama AS nama_syarikat
      INTO t FROM dana.tuntutan d JOIN teras.syarikat s ON s.id = d.syarikat_id WHERE d.id = NEW.tuntutan_id;
    IF NOT FOUND THEN RETURN NEW; END IF;
    PERFORM notifikasi.cipta(jenis, t.syarikat_id, NULL,
        jsonb_build_object('id', t.id, 'no_tuntutan', t.no_tuntutan, 'skim', t.skim, 'bulan', t.bulan, 'nama_syarikat', t.nama_syarikat,
                           'oleh', NEW.oleh, 'catatan', coalesce(NEW.catatan, '')),
        NULL, 'dana.log_status:' || NEW.id, NULL, NEW.oleh);
    RETURN NEW;
END
$$;
CREATE TRIGGER tr_notifikasi AFTER INSERT ON dana.log_status FOR EACH ROW EXECUTE FUNCTION notifikasi.tr_dana_status();

CREATE FUNCTION notifikasi.tr_dana_pertikaian() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
    t record;
BEGIN
    SELECT d.id, d.no_tuntutan, d.syarikat_id INTO t FROM dana.tuntutan d WHERE d.id = NEW.tuntutan_id;
    IF NOT FOUND THEN RETURN NEW; END IF;
    IF TG_OP = 'INSERT' THEN
        PERFORM notifikasi.cipta('DANA_PERTIKAIAN_BARU', t.syarikat_id, NULL,
            jsonb_build_object('id', t.id, 'no_tuntutan', t.no_tuntutan, 'sebab', left(NEW.sebab, 300), 'oleh', NEW.dibuka_oleh),
            NULL, 'dana.pertikaian:' || NEW.id, NULL, NEW.dibuka_oleh);
    ELSIF OLD.status = 'TERBUKA' AND NEW.status <> 'TERBUKA' THEN
        PERFORM notifikasi.cipta('DANA_PERTIKAIAN_DIPUTUSKAN', t.syarikat_id, NULL,
            jsonb_build_object('id', t.id, 'no_tuntutan', t.no_tuntutan,
                               'keputusan_status', CASE NEW.status WHEN 'DITERIMA' THEN 'diterima' ELSE 'ditolak' END,
                               'keputusan', coalesce(NEW.keputusan, '-'), 'oleh', NEW.diputuskan_oleh),
            NULL, 'dana.pertikaian:' || NEW.id, NULL, NEW.diputuskan_oleh);
    END IF;
    RETURN NEW;
END
$$;
CREATE TRIGGER tr_notifikasi AFTER INSERT OR UPDATE OF status ON dana.pertikaian FOR EACH ROW EXECUTE FUNCTION notifikasi.tr_dana_pertikaian();

CREATE FUNCTION notifikasi.tr_aduan() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        PERFORM notifikasi.cipta('ADUAN_BARU', NEW.syarikat_id, NULL,
            jsonb_build_object('id', NEW.id, 'no_rujukan', NEW.no_rujukan,
                               'kategori', CASE NEW.kategori
                                   WHEN 'PEMANDUAN_BAHAYA' THEN 'Pemanduan berbahaya' WHEN 'KELAKUAN' THEN 'Kelakuan pemandu'
                                   WHEN 'KENDERAAN_TIDAK_SELAMAT' THEN 'Kenderaan tidak selamat' WHEN 'TAMBANG' THEN 'Tambang'
                                   WHEN 'LEWAT_TIDAK_HADIR' THEN 'Lewat atau tidak hadir' ELSE 'Lain-lain' END,
                               'ringkasan', left(NEW.keterangan, 160), 'no_pendaftaran', coalesce(NEW.no_pendaftaran, '-')),
            NULL, 'pemandu.aduan:' || NEW.id);
    ELSIF OLD.status NOT IN ('SELESAI', 'DITOLAK') AND NEW.status IN ('SELESAI', 'DITOLAK') THEN
        PERFORM notifikasi.cipta('ADUAN_DITUTUP', NEW.syarikat_id, NULL,
            jsonb_build_object('id', NEW.id, 'no_rujukan', NEW.no_rujukan,
                               'status', CASE NEW.status WHEN 'SELESAI' THEN 'selesai' ELSE 'ditolak' END,
                               'catatan', coalesce(NEW.catatan_pegawai, '')),
            NULL, 'pemandu.aduan:' || NEW.id, NULL, coalesce(NEW.dikemas_kini_oleh, 'sistem'));
    END IF;
    RETURN NEW;
END
$$;
CREATE TRIGGER tr_notifikasi AFTER INSERT OR UPDATE OF status ON pemandu.aduan FOR EACH ROW EXECUTE FUNCTION notifikasi.tr_aduan();

CREATE FUNCTION notifikasi.tr_notis_pengendali() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    -- teksi.notifikasi has no sasaran column; read it through jsonb so the same function serves both tables.
    IF TG_TABLE_SCHEMA = 'pelancongan' AND to_jsonb(NEW) ->> 'sasaran' <> 'PENGENDALI' THEN RETURN NEW; END IF;
    PERFORM notifikasi.cipta(CASE TG_TABLE_SCHEMA WHEN 'pelancongan' THEN 'NOTIS_PELANCONGAN' ELSE 'NOTIS_TEKSI' END,
        NEW.syarikat_id, NULL,
        jsonb_build_object('no_pendaftaran', NEW.no_pendaftaran, 'mesej', left(NEW.mesej, 500), 'oleh', NEW.dihantar_oleh, 'id', NEW.id),
        NULL, TG_TABLE_SCHEMA || '.notifikasi:' || NEW.id, NULL, NEW.dihantar_oleh);
    RETURN NEW;
END
$$;
CREATE TRIGGER tr_notifikasi AFTER INSERT ON pelancongan.notifikasi FOR EACH ROW EXECUTE FUNCTION notifikasi.tr_notis_pengendali();
CREATE TRIGGER tr_notifikasi AFTER INSERT ON teksi.notifikasi FOR EACH ROW EXECUTE FUNCTION notifikasi.tr_notis_pengendali();

-- ---------------------------------------------------------------------------------------------
-- Settings (Parameter sistem > Notifikasi). GUESS: values.
-- ---------------------------------------------------------------------------------------------
INSERT INTO tadbir.kumpulan_parameter (kod, nama, susunan) VALUES ('notifikasi', 'Notifikasi dalam aplikasi', 130)
ON CONFLICT (kod) DO NOTHING;

INSERT INTO tadbir.parameter (kunci, nilai, minimum, maksimum, unit, keterangan) VALUES
    ('notifikasi.selang_tinjau_saat',        15, 5, 300, 'saat',
     'Kekerapan loceng notifikasi di portal dan aplikasi pemandu menyemak notifikasi baharu.'),
    ('notifikasi.simpan_hari',               90, 7, 730, 'hari',
     'Notifikasi yang lebih lama daripada tempoh ini dipadam secara automatik.'),
    ('notifikasi.hari_peringatan_luput',     30, 1, 180, 'hari',
     'Peringatan pertama dihantar apabila lesen PSV, eVP, permit atau PUSPAKOM akan tamat dalam tempoh ini.'),
    ('notifikasi.hari_peringatan_akhir',      7, 0, 60, 'hari',
     'Peringatan kedua dihantar apabila tinggal tempoh ini (0 = tiada peringatan kedua). Satu lagi dihantar pada hari ia tamat.');
