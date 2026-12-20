-- Pelepasan Karbon & Kredit Karbon (carbon emissions and carbon credits), by registered vehicle and operator.
--
-- How it works
--   * Each registered vehicle (teras.kenderaan) has an energy type (jenis_tenaga). Empty = the baseline energy of its mode.
--   * Distance comes from the telematics GPS fixes the hub already stores (telematik.kedudukan). karbon.kira_harian()
--     sums the distance between consecutive fixes per vehicle per Malaysian calendar day, skipping gaps longer than
--     karbon.jurang_maks_saat and jumps faster than karbon.laju_maks_kmj (GPS noise).
--   * Emission (kg CO2e) = km x consumption per 100 km (karbon.faktor_mod, per mode and energy type) x emission factor of
--     the energy (karbon.jenis_tenaga, kg CO2e per litre / kg / kWh).
--   * Baseline = the same km driven with the mode's baseline energy (the faktor_mod row with garis_dasar, e.g. diesel for
--     buses and lorries, petrol for taxis and e-hailing cars). Saving = baseline - actual.
--   * Credits: once a month APAD computes a statement (penyata) per operator. Net saving after a buffer
--     (karbon.penampan_peratus, withheld against over-counting) becomes whole credit units of 1 tonne CO2e, with serial
--     numbers, in the operator's account (karbon.transaksi). Operators can transfer units to another operator or retire
--     (tebus) them against their own emissions. The buffer units stay with APAD.
--
-- Scope: tank-to-wheel for liquid and gas fuels (combustion CO2 only), grid average for electricity. These are PMHS
-- internal credits for monitoring and incentives. They are NOT verified carbon credits (Verra, Gold Standard, Bursa
-- Carbon Exchange) and cannot be sold as such without an accredited methodology and third-party verification.
--
-- GUESS: every factor, consumption figure and number below; APAD to confirm. All are admin-editable
-- (Pentadbiran > Faktor karbon, Parameter sistem group "karbon").

CREATE SCHEMA IF NOT EXISTS karbon;

-- ---------- Energy types and their emission factors ----------
CREATE TABLE karbon.jenis_tenaga (
    kod                 text          PRIMARY KEY CHECK (kod ~ '^[A-Z0-9_]{2,32}$'),
    nama                text          NOT NULL CHECK (length(nama) BETWEEN 2 AND 100),
    unit                text          NOT NULL CHECK (unit IN ('L', 'kg', 'kWh')),
    kg_co2e_per_unit    numeric(8,4)  NOT NULL CHECK (kg_co2e_per_unit BETWEEN 0 AND 100),
    keterangan          text,
    sumber              text,
    aktif               boolean       NOT NULL DEFAULT true,
    susunan             smallint      NOT NULL DEFAULT 100,
    dikemas_kini_pada   timestamptz   NOT NULL DEFAULT now(),
    dikemas_kini_oleh   text          NOT NULL DEFAULT 'sistem'
);

-- GUESS. Fuels: IPCC 2006 default CO2 factors (diesel 74.1, petrol 69.3, natural gas 56.1, LPG 63.1 t CO2/TJ).
-- Malaysian diesel is a B10 biodiesel blend; set DIESEL to about 2.41 if only the fossil share should count.
-- Electricity: Energy Commission (Suruhanjaya Tenaga) grid emission factor 2024, provisional, generation-weighted average.
INSERT INTO karbon.jenis_tenaga (kod, nama, unit, kg_co2e_per_unit, keterangan, sumber, susunan) VALUES
    ('DIESEL',           'Diesel',                         'L',   2.6800, 'Pembakaran diesel (CO2 sahaja).', 'IPCC 2006 Jilid 2 Bab 3', 10),
    ('PETROL',           'Petrol',                         'L',   2.3100, 'Pembakaran petrol RON95/97 (CO2 sahaja).', 'IPCC 2006 Jilid 2 Bab 3', 20),
    ('HIBRID_DIESEL',    'Hibrid diesel-elektrik',         'L',   2.6800, 'Hibrid tanpa palam: hanya diesel yang dibakar dikira.', 'IPCC 2006 Jilid 2 Bab 3', 30),
    ('HIBRID',           'Hibrid petrol-elektrik',         'L',   2.3100, 'Hibrid tanpa palam: hanya petrol yang dibakar dikira.', 'IPCC 2006 Jilid 2 Bab 3', 40),
    ('NGV',              'Gas asli (NGV / CNG)',           'kg',  2.6900, 'Gas asli termampat, per kg.', 'IPCC 2006 Jilid 2 Bab 3', 50),
    ('LPG',              'Gas petroleum cecair (LPG)',     'L',   1.5600, 'Autogas LPG, per liter.', 'IPCC 2006 Jilid 2 Bab 3', 60),
    ('ELEKTRIK',         'Elektrik (Semenanjung)',         'kWh', 0.7400, 'Faktor grid purata Semenanjung Malaysia.', 'Suruhanjaya Tenaga, GEF 2024 (sementara)', 70),
    ('ELEKTRIK_SABAH',   'Elektrik (Sabah)',               'kWh', 0.5390, 'Faktor grid purata Sabah.', 'Suruhanjaya Tenaga, GEF 2024 (sementara)', 80),
    ('ELEKTRIK_SARAWAK', 'Elektrik (Sarawak)',             'kWh', 0.1990, 'Faktor grid purata Sarawak.', 'Suruhanjaya Tenaga, GEF 2024 (sementara)', 90);

-- ---------- Consumption per 100 km by mode and energy type ----------
CREATE TABLE karbon.faktor_mod (
    mod_kod                 text          NOT NULL REFERENCES teras.mod_kenderaan (kod) ON UPDATE CASCADE,
    jenis_tenaga            text          NOT NULL REFERENCES karbon.jenis_tenaga (kod),
    penggunaan_per_100km    numeric(8,2)  NOT NULL CHECK (penggunaan_per_100km BETWEEN 0 AND 1000),
    garis_dasar             boolean       NOT NULL DEFAULT false,
    dikemas_kini_pada       timestamptz   NOT NULL DEFAULT now(),
    dikemas_kini_oleh       text          NOT NULL DEFAULT 'sistem',
    PRIMARY KEY (mod_kod, jenis_tenaga)
);
-- Exactly one baseline per mode at most.
CREATE UNIQUE INDEX ux_faktor_mod_dasar ON karbon.faktor_mod (mod_kod) WHERE garis_dasar;

-- GUESS: typical Malaysian fleet figures; operators' fuel records should replace them.
INSERT INTO karbon.faktor_mod (mod_kod, jenis_tenaga, penggunaan_per_100km, garis_dasar)
SELECT m, t, p, d FROM (VALUES
    ('BAS_EKSPRES',   'DIESEL', 35, true), ('BAS_EKSPRES',   'HIBRID_DIESEL', 26, false), ('BAS_EKSPRES',   'NGV', 38, false), ('BAS_EKSPRES',   'ELEKTRIK', 120, false),
    ('BAS_HENTI',     'DIESEL', 45, true), ('BAS_HENTI',     'HIBRID_DIESEL', 32, false), ('BAS_HENTI',     'NGV', 45, false), ('BAS_HENTI',     'ELEKTRIK', 110, false),
    ('BAS_PERSIARAN', 'DIESEL', 33, true), ('BAS_PERSIARAN', 'HIBRID_DIESEL', 25, false), ('BAS_PERSIARAN', 'NGV', 36, false), ('BAS_PERSIARAN', 'ELEKTRIK', 115, false),
    ('BAS_KILANG',    'DIESEL', 25, true), ('BAS_KILANG',    'HIBRID_DIESEL', 19, false), ('BAS_KILANG',    'NGV', 27, false), ('BAS_KILANG',    'ELEKTRIK', 80, false),
    ('BARANGAN',      'DIESEL', 30, true), ('BARANGAN',      'HIBRID_DIESEL', 24, false), ('BARANGAN',      'NGV', 33, false), ('BARANGAN',      'ELEKTRIK', 100, false),
    ('TEKSI',              'PETROL', 8.0, true), ('TEKSI',              'HIBRID', 5.0, false), ('TEKSI',              'NGV', 6.5, false), ('TEKSI',              'LPG', 11, false), ('TEKSI',              'DIESEL', 6.5, false), ('TEKSI',              'ELEKTRIK', 16, false),
    ('KERETA_SEWA',        'PETROL', 8.0, true), ('KERETA_SEWA',        'HIBRID', 5.0, false), ('KERETA_SEWA',        'NGV', 6.5, false), ('KERETA_SEWA',        'LPG', 11, false), ('KERETA_SEWA',        'DIESEL', 6.5, false), ('KERETA_SEWA',        'ELEKTRIK', 16, false),
    ('E_HAILING',          'PETROL', 7.0, true), ('E_HAILING',          'HIBRID', 4.5, false), ('E_HAILING',          'NGV', 6.0, false), ('E_HAILING',          'LPG', 10, false), ('E_HAILING',          'DIESEL', 6.0, false), ('E_HAILING',          'ELEKTRIK', 15, false),
    ('KERETA_PELANCONGAN', 'PETROL', 8.5, true), ('KERETA_PELANCONGAN', 'HIBRID', 5.5, false), ('KERETA_PELANCONGAN', 'DIESEL', 7.0, false), ('KERETA_PELANCONGAN', 'ELEKTRIK', 17, false)
) AS v (m, t, p, d)
WHERE EXISTS (SELECT 1 FROM teras.mod_kenderaan WHERE kod = v.m);

-- Electric rows for Sabah and Sarawak use the same consumption as the Peninsular row; only the grid factor differs.
INSERT INTO karbon.faktor_mod (mod_kod, jenis_tenaga, penggunaan_per_100km, garis_dasar)
SELECT f.mod_kod, e.kod, f.penggunaan_per_100km, false
FROM karbon.faktor_mod f CROSS JOIN (VALUES ('ELEKTRIK_SABAH'), ('ELEKTRIK_SARAWAK')) AS e (kod)
WHERE f.jenis_tenaga = 'ELEKTRIK';

-- ---------- Vehicles carry their energy type ----------
ALTER TABLE teras.kenderaan
    ADD COLUMN jenis_tenaga  text     REFERENCES karbon.jenis_tenaga (kod),
    ADD COLUMN tahun_dibuat  smallint CHECK (tahun_dibuat BETWEEN 1970 AND 2100);

-- ---------- Daily distance and emission per vehicle ----------
CREATE TABLE karbon.harian (
    tarikh              date          NOT NULL,
    no_pendaftaran      text          NOT NULL,
    syarikat_id         text          NOT NULL,
    mod_kod             text          NOT NULL,
    jenis_tenaga        text,                                   -- energy used for the calculation (vehicle's, else the mode baseline)
    jenis_tenaga_dasar  text,
    km                  numeric(10,3) NOT NULL DEFAULT 0,
    bacaan              integer       NOT NULL DEFAULT 0,       -- GPS fixes that day
    g_per_km            numeric(10,2),                          -- NULL = no factor for this mode/energy
    g_per_km_dasar      numeric(10,2),
    kg_co2e             numeric(12,3) NOT NULL DEFAULT 0,
    kg_co2e_dasar       numeric(12,3) NOT NULL DEFAULT 0,
    ada_faktor          boolean       NOT NULL DEFAULT false,   -- false: vehicle's energy has no factor for its mode, baseline used
    dikira_pada         timestamptz   NOT NULL DEFAULT now(),
    PRIMARY KEY (tarikh, no_pendaftaran)
);
CREATE INDEX ix_karbon_harian_syarikat ON karbon.harian (syarikat_id, tarikh);

-- Recomputes one Malaysian calendar day for every registered vehicle that reported GPS fixes.
CREATE FUNCTION karbon.kira_harian(p_tarikh date, p_jurang_saat integer, p_laju_maks_kmj integer) RETURNS integer
LANGUAGE plpgsql AS $$
DECLARE
    v_mula  timestamptz := p_tarikh::timestamp AT TIME ZONE 'Asia/Kuala_Lumpur';
    v_tamat timestamptz := (p_tarikh + 1)::timestamp AT TIME ZONE 'Asia/Kuala_Lumpur';
    v_n     integer;
BEGIN
    DELETE FROM karbon.harian WHERE tarikh = p_tarikh;
    WITH f AS (
        SELECT k.no_pendaftaran, k.masa, k.lokasi,
               lag(k.lokasi) OVER w AS lokasi0, lag(k.masa) OVER w AS masa0
        FROM telematik.kedudukan k
        WHERE k.masa >= v_mula AND k.masa < v_tamat
          AND EXISTS (SELECT 1 FROM teras.kenderaan v WHERE v.no_pendaftaran = k.no_pendaftaran)
        WINDOW w AS (PARTITION BY k.no_pendaftaran ORDER BY k.masa)
    ), s AS (
        SELECT no_pendaftaran, ST_Distance(lokasi, lokasi0) AS m, extract(epoch FROM masa - masa0)::float8 AS saat
        FROM f
    ), j AS (
        SELECT no_pendaftaran, count(*)::int AS bacaan,
               COALESCE(sum(m) FILTER (WHERE saat > 0 AND saat <= p_jurang_saat AND m / saat * 3.6 <= p_laju_maks_kmj), 0) / 1000.0 AS km
        FROM s GROUP BY no_pendaftaran
    ), v AS (
        SELECT j.no_pendaftaran, j.bacaan, j.km, k.syarikat_id, k.mod_kod,
               COALESCE(k.jenis_tenaga, d.jenis_tenaga) AS tenaga, d.jenis_tenaga AS tenaga_dasar,
               d.penggunaan_per_100km * td.kg_co2e_per_unit * 10 AS g_dasar   -- (unit/100 km) x (kg/unit) = kg/100 km = 10 g/km
        FROM j
        JOIN teras.kenderaan k ON k.no_pendaftaran = j.no_pendaftaran
        LEFT JOIN karbon.faktor_mod d ON d.mod_kod = k.mod_kod AND d.garis_dasar
        LEFT JOIN karbon.jenis_tenaga td ON td.kod = d.jenis_tenaga
    ), r AS (
        SELECT v.*, f.penggunaan_per_100km * t.kg_co2e_per_unit * 10 AS g_sebenar
        FROM v
        LEFT JOIN karbon.faktor_mod f ON f.mod_kod = v.mod_kod AND f.jenis_tenaga = v.tenaga
        LEFT JOIN karbon.jenis_tenaga t ON t.kod = v.tenaga
    )
    INSERT INTO karbon.harian (tarikh, no_pendaftaran, syarikat_id, mod_kod, jenis_tenaga, jenis_tenaga_dasar, km, bacaan,
                               g_per_km, g_per_km_dasar, kg_co2e, kg_co2e_dasar, ada_faktor)
    SELECT p_tarikh, no_pendaftaran, syarikat_id, mod_kod, tenaga, tenaga_dasar, round(km::numeric, 3), bacaan,
           round(COALESCE(g_sebenar, g_dasar)::numeric, 2), round(g_dasar::numeric, 2),
           round((km * COALESCE(g_sebenar, g_dasar, 0) / 1000)::numeric, 3),
           round((km * COALESCE(g_dasar, g_sebenar, 0) / 1000)::numeric, 3),
           g_sebenar IS NOT NULL
    FROM r;
    GET DIAGNOSTICS v_n = ROW_COUNT;
    RETURN v_n;
END
$$;

-- ---------- Monthly credit statements per operator ----------
CREATE TABLE karbon.penyata (
    id                  bigint        GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    no_penyata          text          NOT NULL UNIQUE,
    syarikat_id         text          NOT NULL REFERENCES teras.syarikat (id),
    bulan               date          NOT NULL CHECK (extract(day FROM bulan) = 1),
    status              text          NOT NULL DEFAULT 'DRAF' CHECK (status IN ('DRAF', 'DISAHKAN', 'DITERBITKAN', 'DIBATALKAN')),
    kenderaan           integer       NOT NULL DEFAULT 0,
    kenderaan_tanpa_faktor integer    NOT NULL DEFAULT 0,
    km                  numeric(14,3) NOT NULL DEFAULT 0,
    kg_co2e             numeric(16,3) NOT NULL DEFAULT 0,
    kg_co2e_dasar       numeric(16,3) NOT NULL DEFAULT 0,
    kg_penjimatan       numeric(16,3) NOT NULL DEFAULT 0,       -- baseline - actual (can be negative)
    penampan_peratus    smallint      NOT NULL DEFAULT 0,
    unit_kredit         integer       NOT NULL DEFAULT 0,       -- whole tonnes to the operator
    unit_penampan       integer       NOT NULL DEFAULT 0,       -- whole tonnes withheld by APAD
    siri_mula           text,
    siri_akhir          text,
    parameter           jsonb         NOT NULL DEFAULT '{}',    -- factors and settings used, for audit
    dikira_pada         timestamptz,
    catatan             text,
    disahkan_oleh       text,
    disahkan_pada       timestamptz,
    diterbitkan_oleh    text,
    diterbitkan_pada    timestamptz,
    dibatalkan_oleh     text,
    dibatalkan_pada     timestamptz,
    dicipta_oleh        text          NOT NULL,
    dicipta_pada        timestamptz   NOT NULL DEFAULT now()
);
CREATE UNIQUE INDEX ux_penyata_syarikat_bulan ON karbon.penyata (syarikat_id, bulan) WHERE status <> 'DIBATALKAN';

-- Vehicle lines frozen with the statement.
CREATE TABLE karbon.penyata_kenderaan (
    penyata_id          bigint        NOT NULL REFERENCES karbon.penyata (id) ON DELETE CASCADE,
    no_pendaftaran      text          NOT NULL,
    mod_kod             text          NOT NULL,
    jenis_tenaga        text,
    hari                integer       NOT NULL,
    km                  numeric(12,3) NOT NULL,
    kg_co2e             numeric(14,3) NOT NULL,
    kg_co2e_dasar       numeric(14,3) NOT NULL,
    ada_faktor          boolean       NOT NULL,
    PRIMARY KEY (penyata_id, no_pendaftaran)
);

-- ---------- Credit ledger ----------
-- unit is signed: + into the operator's account (TERBIT, PINDAH_MASUK), - out of it (PINDAH_KELUAR, TEBUS, BATAL).
CREATE TABLE karbon.transaksi (
    id                  bigint        GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    syarikat_id         text          NOT NULL REFERENCES teras.syarikat (id),
    jenis               text          NOT NULL CHECK (jenis IN ('TERBIT', 'PINDAH_MASUK', 'PINDAH_KELUAR', 'TEBUS', 'BATAL')),
    unit                integer       NOT NULL CHECK (unit <> 0),
    penyata_id          bigint        REFERENCES karbon.penyata (id),
    rujukan             text          NOT NULL,                 -- e.g. statement number or transfer reference
    pihak_lawan         text,                                   -- the other operator of a transfer
    catatan             text,
    oleh                text          NOT NULL,
    masa                timestamptz   NOT NULL DEFAULT now(),
    CHECK ((jenis IN ('TERBIT', 'PINDAH_MASUK')) = (unit > 0))
);
CREATE INDEX ix_karbon_transaksi_syarikat ON karbon.transaksi (syarikat_id, masa DESC);

-- ---------- Settings ----------
INSERT INTO tadbir.kumpulan_parameter (kod, nama, susunan) VALUES ('karbon', 'Pelepasan & kredit karbon', 120)
ON CONFLICT (kod) DO NOTHING;

-- GUESS: all values; editable in Parameter sistem.
INSERT INTO tadbir.parameter (kunci, nilai, minimum, maksimum, unit, keterangan, skala, pilihan) VALUES
    ('karbon.jurang_maks_saat', 300, 10, 3600, 'saat',
     'Jarak antara dua bacaan GPS hanya dikira jika selang masanya tidak melebihi nilai ini (isyarat terputus tidak dikira).', 0, NULL),
    ('karbon.laju_maks_kmj', 160, 50, 300, 'km/j',
     'Lompatan GPS yang membayangkan kelajuan melebihi nilai ini dianggap ralat dan tidak dikira.', 0, NULL),
    ('karbon.hari_kira_semula', 3, 1, 31, 'hari',
     'Kerja berkala mengira semula pelepasan bagi hari ini dan bilangan hari sebelumnya ini (data GPS lewat).', 0, NULL),
    ('karbon.selang_kira_minit', 60, 5, 1440, 'minit',
     'Kekerapan kerja berkala mengira jarak dan pelepasan karbon.', 0, NULL),
    ('karbon.penampan_peratus', 10, 0, 50, '%',
     'Peratus penjimatan bersih yang ditahan oleh APAD sebagai penampan sebelum kredit diterbitkan kepada pengendali.', 0, NULL),
    ('karbon.harga_rujukan_sen_per_tan', 4800, 0, 100000000, 'RM / tCO2e',
     'Harga rujukan untuk paparan anggaran nilai kredit sahaja (bukan harga dagangan).', 2, NULL),
    ('karbon.penerbitan_aktif', 1, 0, 1, '',
     'Benarkan penerbitan kredit karbon kepada pengendali.', 0, '{"0": "Tidak", "1": "Ya"}'),
    ('karbon.pengesah_berbeza', 1, 0, 1, '',
     'Pegawai yang menerbitkan kredit mesti berbeza daripada pegawai yang mengesahkan penyata.', 0, '{"0": "Tidak", "1": "Ya"}');

-- ---------- Code lists (labels only; codes come from program logic) ----------
INSERT INTO tadbir.kategori_kod (kod, nama, keterangan, boleh_tambah) VALUES
    ('status_penyata_karbon', 'Status penyata kredit karbon', 'Status penyata kredit karbon bulanan pengendali.', false),
    ('jenis_transaksi_karbon', 'Jenis transaksi kredit karbon', 'Jenis pergerakan dalam akaun kredit karbon pengendali.', false);

INSERT INTO tadbir.senarai_kod (kategori, kod, nama, susunan) VALUES
    ('status_penyata_karbon', 'DRAF',        'Draf',        10),
    ('status_penyata_karbon', 'DISAHKAN',    'Disahkan',    20),
    ('status_penyata_karbon', 'DITERBITKAN', 'Diterbitkan', 30),
    ('status_penyata_karbon', 'DIBATALKAN',  'Dibatalkan',  40),
    ('jenis_transaksi_karbon', 'TERBIT',        'Diterbitkan',     10),
    ('jenis_transaksi_karbon', 'PINDAH_MASUK',  'Pindahan masuk',  20),
    ('jenis_transaksi_karbon', 'PINDAH_KELUAR', 'Pindahan keluar', 30),
    ('jenis_transaksi_karbon', 'TEBUS',         'Ditebus',         40),
    ('jenis_transaksi_karbon', 'BATAL',         'Dibatalkan',      50);

-- ---------- Notifications ----------
INSERT INTO notifikasi.jenis (kod, modul, nama, keterangan, peranan, peranan_dibenarkan, tahap, tahap_minimum,
                              tajuk_templat, isi_templat, pemboleh_ubah, pautan_pegawai, pautan_pengendali, susunan) VALUES
    ('KARBON_DISAHKAN', 'Karbon', 'Penyata karbon disahkan',
     'Penyata kredit karbon bulanan disahkan dan menunggu penerbitan oleh pegawai kedua.',
     '{pegawai-bppp}', '{pentadbir-sistem,pegawai-bppp}', 'MAKLUMAN', NULL,
     'Penyata karbon {no_penyata} disahkan', '{nama_syarikat}, {bulan}: {unit} unit kredit menunggu penerbitan.', '{no_penyata} {nama_syarikat} {bulan} {unit}',
     '/karbon/kredit/{id}', NULL, 300),
    ('KARBON_DITERBITKAN', 'Karbon', 'Kredit karbon diterbitkan',
     'Kredit karbon bulanan diterbitkan ke akaun pengendali.',
     '{pengendali-syarikat}', '{pentadbir-sistem,pegawai-bppp,pengendali-syarikat}', 'MAKLUMAN', NULL,
     'Kredit karbon diterbitkan: {unit} tCO2e', 'Penyata {no_penyata} ({bulan}) diterbitkan. Siri {siri}.', '{no_penyata} {bulan} {unit} {siri}',
     '/karbon/kredit/{id}', '/karbon/kredit/{id}', 310),
    ('KARBON_PINDAHAN_MASUK', 'Karbon', 'Kredit karbon diterima',
     'Pengendali lain atau APAD memindahkan kredit karbon ke akaun syarikat.',
     '{pengendali-syarikat}', '{pentadbir-sistem,pegawai-bppp,pengendali-syarikat}', 'MAKLUMAN', NULL,
     'Kredit karbon diterima: {unit} tCO2e', 'Daripada {daripada}. Rujukan {rujukan}. {catatan}', '{unit} {daripada} {rujukan} {catatan}',
     '/karbon/kredit', '/karbon/kredit', 320);

CREATE FUNCTION notifikasi.tr_karbon_penyata() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
    jenis text;
BEGIN
    IF NEW.status IS NOT DISTINCT FROM OLD.status THEN RETURN NEW; END IF;
    jenis := CASE NEW.status WHEN 'DISAHKAN' THEN 'KARBON_DISAHKAN' WHEN 'DITERBITKAN' THEN 'KARBON_DITERBITKAN' END;
    IF jenis IS NULL THEN RETURN NEW; END IF;
    PERFORM notifikasi.cipta(jenis, NEW.syarikat_id, NULL,
        jsonb_build_object('id', NEW.id, 'no_penyata', NEW.no_penyata, 'bulan', to_char(NEW.bulan, 'MM/YYYY'), 'unit', NEW.unit_kredit,
                           'siri', COALESCE(NEW.siri_mula || ' hingga ' || NEW.siri_akhir, '-'),
                           'nama_syarikat', (SELECT nama FROM teras.syarikat WHERE id = NEW.syarikat_id)),
        NULL, 'karbon.penyata:' || NEW.id || ':' || NEW.status, NULL, COALESCE(NEW.diterbitkan_oleh, NEW.disahkan_oleh, 'sistem'));
    RETURN NEW;
END
$$;
CREATE TRIGGER tr_notifikasi AFTER UPDATE OF status ON karbon.penyata FOR EACH ROW EXECUTE FUNCTION notifikasi.tr_karbon_penyata();

CREATE FUNCTION notifikasi.tr_karbon_transaksi() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF NEW.jenis <> 'PINDAH_MASUK' THEN RETURN NEW; END IF;
    PERFORM notifikasi.cipta('KARBON_PINDAHAN_MASUK', NEW.syarikat_id, NULL,
        jsonb_build_object('unit', NEW.unit, 'daripada', COALESCE((SELECT nama FROM teras.syarikat WHERE id = NEW.pihak_lawan), NEW.pihak_lawan, 'APAD'),
                           'rujukan', NEW.rujukan, 'catatan', COALESCE(NEW.catatan, '')),
        NULL, 'karbon.transaksi:' || NEW.id, NULL, NEW.oleh);
    RETURN NEW;
END
$$;
CREATE TRIGGER tr_notifikasi AFTER INSERT ON karbon.transaksi FOR EACH ROW EXECUTE FUNCTION notifikasi.tr_karbon_transaksi();
