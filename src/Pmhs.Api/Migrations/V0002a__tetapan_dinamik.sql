-- Shared mechanism for admin-editable settings and code lists, so guessed rules can be changed
-- from the Modul Pentadbiran without a deployment. Later modules reuse it:
--   * numeric/choice rules  -> a row in tadbir.parameter (and their group in tadbir.kumpulan_parameter)
--   * display lists / codes -> a category in tadbir.kategori_kod plus rows in tadbir.senarai_kod
-- Named V0002a so it runs after V0002 and before V0003 (DbUp applies scripts in name order).

-- ---------- Parameters: groups, decimals and choices ----------
-- nilai stays an integer so every existing reader keeps working. A decimal setting stores
-- nilai x 10^skala (RM 1.25 with skala 2 is stored as 125). A choice setting lists its allowed
-- integer values with labels in pilihan, e.g. {"0": "Tidak", "1": "Ya"}.
ALTER TABLE tadbir.parameter
    ADD COLUMN skala    smallint NOT NULL DEFAULT 0 CHECK (skala BETWEEN 0 AND 4),
    ADD COLUMN pilihan  jsonb CHECK (pilihan IS NULL OR jsonb_typeof(pilihan) = 'object'),
    ADD COLUMN kumpulan text GENERATED ALWAYS AS (split_part(kunci, '.', 1)) STORED;

-- Display names for parameter groups (the part of the key before the first dot).
CREATE TABLE tadbir.kumpulan_parameter (
    kod     text     PRIMARY KEY,
    nama    text     NOT NULL,
    susunan smallint NOT NULL DEFAULT 100
);

INSERT INTO tadbir.kumpulan_parameter (kod, nama, susunan) VALUES
    ('papan_pemuka', 'Papan pemuka', 10),
    ('amaran',       'Amaran',       20);

-- GUESS: starting values, editable in Parameter sistem.
INSERT INTO tadbir.parameter (kunci, nilai, minimum, maksimum, unit, keterangan) VALUES
    ('papan_pemuka.selang_muat_semula_saat', 30, 10, 600, 'saat',
     'Kekerapan papan pemuka, peta dan senarai amaran dikemas kini secara automatik.'),
    ('amaran.laju_kritikal_lebih_kmj',       30, 5, 100, 'km/j',
     'Amaran laju berlebihan dinaikkan ke tahap Kritikal apabila kelajuan melebihi had sebanyak nilai ini.');

-- ---------- Vehicle modes become editable ----------
ALTER TABLE teras.mod_kenderaan
    ADD COLUMN aktif   boolean  NOT NULL DEFAULT true,
    ADD COLUMN susunan smallint NOT NULL DEFAULT 100,
    ADD CONSTRAINT ck_mod_kenderaan_kod CHECK (kod ~ '^[A-Z0-9_]{2,32}$');

-- ---------- Code lists ----------
-- A category is created by the module that uses it (its code depends on the codes).
-- boleh_tambah: whether administrators may add codes. False when the codes are produced by
-- program logic (e.g. alert types), where only labels, order and the active flag are editable.
CREATE TABLE tadbir.kategori_kod (
    kod          text    PRIMARY KEY CHECK (kod ~ '^[a-z0-9_]{2,64}$'),
    nama         text    NOT NULL,
    keterangan   text,
    boleh_tambah boolean NOT NULL DEFAULT false
);

CREATE TABLE tadbir.senarai_kod (
    kategori          text        NOT NULL REFERENCES tadbir.kategori_kod (kod),
    kod               text        NOT NULL CHECK (kod ~ '^[A-Z0-9_-]{1,64}$'),
    nama              text        NOT NULL CHECK (length(nama) BETWEEN 1 AND 200),
    keterangan        text,
    susunan           smallint    NOT NULL DEFAULT 100,
    aktif             boolean     NOT NULL DEFAULT true,
    dikemas_kini_pada timestamptz NOT NULL DEFAULT now(),
    dikemas_kini_oleh text        NOT NULL DEFAULT 'sistem',
    PRIMARY KEY (kategori, kod)
);

INSERT INTO tadbir.kategori_kod (kod, nama, keterangan, boleh_tambah) VALUES
    ('jenis_amaran', 'Jenis amaran', 'Label jenis amaran yang dijana oleh sistem.', false),
    ('tahap_amaran', 'Tahap amaran', 'Label tahap keterukan amaran.', false);

INSERT INTO tadbir.senarai_kod (kategori, kod, nama, susunan) VALUES
    ('jenis_amaran', 'LAJU_BERLEBIHAN', 'Laju berlebihan', 10),
    ('tahap_amaran', 'RENDAH',    'Rendah',    10),
    ('tahap_amaran', 'SEDERHANA', 'Sederhana', 20),
    ('tahap_amaran', 'TINGGI',    'Tinggi',    30),
    ('tahap_amaran', 'KRITIKAL',  'Kritikal',  40);
