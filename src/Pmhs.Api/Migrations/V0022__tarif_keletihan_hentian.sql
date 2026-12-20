-- V0022: module enhancements from the audit.
--   1. Taxi tariff versions: each category/state keeps every tariff with its effective date, so a trip is priced by
--      the tariff in force on the trip date and a new rate can be entered before it starts.
--   2. Driver-level fatigue: driving time per driver across every vehicle they were assigned to (daily total and
--      non-stop driving across a vehicle swap), on top of the per-vehicle check in the telematics engine.
--   3. Optional BPPP approval of bus stops that operators create through GTFS import.

-- ---------------------------------------------------------------------------------------------
-- 1. Taxi tariff versions
-- ---------------------------------------------------------------------------------------------
DROP INDEX IF EXISTS teksi.ux_tarif_kategori_negeri;
CREATE UNIQUE INDEX ux_tarif_kategori_negeri_sah ON teksi.tarif (kategori_permit, COALESCE(negeri_kod, ''), sah_dari);
ALTER TABLE teksi.tarif ADD COLUMN catatan text CHECK (length(catatan) <= 500);

-- The tariff that applies to a category in a state on a date: a state tariff beats the national one, then the latest
-- version that has started.
CREATE FUNCTION teksi.tarif_pada(p_kategori text, p_negeri text, p_tarikh date) RETURNS SETOF teksi.tarif
LANGUAGE sql STABLE AS $$
    SELECT * FROM teksi.tarif
    WHERE kategori_permit = p_kategori AND (negeri_kod IS NULL OR negeri_kod = p_negeri) AND sah_dari <= p_tarikh
    ORDER BY negeri_kod NULLS LAST, sah_dari DESC
    LIMIT 1
$$;

-- One row per category and state: the version in force today (Malaysia date).
CREATE VIEW teksi.tarif_semasa AS
    SELECT DISTINCT ON (kategori_permit, COALESCE(negeri_kod, '')) *
    FROM teksi.tarif
    WHERE sah_dari <= (now() AT TIME ZONE 'Asia/Kuala_Lumpur')::date
    ORDER BY kategori_permit, COALESCE(negeri_kod, ''), sah_dari DESC;

-- Which version priced each taxi trip (kept when the tariff is later replaced).
ALTER TABLE teksi.perjalanan ADD COLUMN tarif_id integer REFERENCES teksi.tarif (id) ON DELETE SET NULL;

INSERT INTO tadbir.parameter (kunci, nilai, minimum, maksimum, unit, keterangan, skala, pilihan) VALUES
    ('tek.kunci_tarif_lalu', 1, 0, 1, '',
     'Tarif yang sudah berkuat kuasa tidak boleh diubah atau dipadam; masukkan versi baharu dengan tarikh sah yang baharu. GUESS: dikunci supaya sejarah tambang kekal.',
     0, '{"0": "Boleh diubah", "1": "Dikunci"}')
ON CONFLICT (kunci) DO NOTHING;

-- ---------------------------------------------------------------------------------------------
-- 2. Driver-level fatigue
-- ---------------------------------------------------------------------------------------------
INSERT INTO tadbir.parameter (kunci, nilai, minimum, maksimum, unit, keterangan, skala, pilihan) VALUES
    ('keletihan.semak_pemandu', 1, 0, 1, '',
     'Semak masa memandu setiap pemandu merentas semua kenderaan yang ditugaskan kepadanya (penugasan pemandu).', 0,
     '{"0": "Tidak", "1": "Ya"}'),
    ('keletihan.had_memandu_harian_minit', 600, 60, 1440, 'minit',
     'Amaran apabila jumlah masa memandu seorang pemandu dalam 24 jam terakhir melebihi nilai ini. GUESS: 10 jam; APAD perlu sahkan had sebenar.', 0, NULL),
    ('keletihan.selang_semakan_pemandu_saat', 300, 60, 3600, 'saat',
     'Kekerapan semakan masa memandu setiap pemandu.', 0, NULL)
ON CONFLICT (kunci) DO NOTHING;

INSERT INTO tadbir.senarai_kod (kategori, kod, nama, susunan) VALUES
    ('jenis_amaran', 'KELETIHAN_HARIAN',  'Had masa memandu harian dilepasi', 101),
    ('jenis_amaran', 'KELETIHAN_PEMANDU', 'Memandu berterusan merentas kenderaan', 102)
ON CONFLICT (kategori, kod) DO NOTHING;

-- ---------------------------------------------------------------------------------------------
-- 3. BPPP approval of stops created by GTFS import
-- ---------------------------------------------------------------------------------------------
ALTER TABLE bas.hentian
    ADD COLUMN status_semakan  text NOT NULL DEFAULT 'LULUS' CHECK (status_semakan IN ('LULUS', 'MENUNGGU', 'DITOLAK')),
    ADD COLUMN dicadang_oleh   text REFERENCES teras.syarikat (id),
    ADD COLUMN disemak_oleh    text,
    ADD COLUMN disemak_pada    timestamptz,
    ADD COLUMN catatan_semakan text CHECK (length(catatan_semakan) <= 500),
    -- A stop waiting for (or refused) approval is not shown to the public (journey planner, stop search, GTFS export).
    ADD CONSTRAINT ck_hentian_semakan_aktif CHECK (status_semakan = 'LULUS' OR NOT aktif);
CREATE INDEX ix_hentian_menunggu ON bas.hentian (dicipta_pada) WHERE status_semakan = 'MENUNGGU';

INSERT INTO tadbir.parameter (kunci, nilai, minimum, maksimum, unit, keterangan, skala, pilihan) VALUES
    ('bas.hentian_import_perlu_kelulusan', 0, 0, 1, '',
     'Hentian baharu yang dicipta oleh pengendali melalui import GTFS menunggu kelulusan Pegawai BPPP sebelum dipaparkan kepada orang awam. GUESS: tidak aktif sehingga APAD membuat keputusan.',
     0, '{"0": "Terus aktif", "1": "Perlu kelulusan BPPP"}')
ON CONFLICT (kunci) DO NOTHING;
