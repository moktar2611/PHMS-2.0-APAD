-- Phase 1 Q1 (milestone M2): Modul Pentadbiran (SF-ADM) and Dashboard Pemantauan (SF-DASH).
-- Table and column names follow the Malay convention of V0001. The official 56-field data
-- dictionary from APAD is still pending, so these tables carry only what the dashboard and
-- admin screens need today.

CREATE SCHEMA IF NOT EXISTS teras;   -- master data: syarikat pengendali, kenderaan
CREATE SCHEMA IF NOT EXISTS tadbir;  -- administration: parameters, audit trail

-- Licensed operators. id is the value stored in Keycloak's syarikat_id attribute and in telematics data.
CREATE TABLE teras.syarikat (
    id                  text        PRIMARY KEY CHECK (id ~ '^[A-Z0-9-]{2,32}$'),
    nama                text        NOT NULL CHECK (length(nama) BETWEEN 2 AND 200),
    no_lesen            text,
    aktif               boolean     NOT NULL DEFAULT true,
    dicipta_pada        timestamptz NOT NULL DEFAULT now(),
    dikemas_kini_pada   timestamptz NOT NULL DEFAULT now()
);

-- Vehicle modes from the proposal's module list. GUESS: codes and default limits to be confirmed with APAD.
CREATE TABLE teras.mod_kenderaan (
    kod                 text     PRIMARY KEY,
    nama                text     NOT NULL,
    had_laju_lalai_kmj  smallint NOT NULL CHECK (had_laju_lalai_kmj BETWEEN 20 AND 200)
);

INSERT INTO teras.mod_kenderaan (kod, nama, had_laju_lalai_kmj) VALUES
    ('BAS_EKSPRES',   'Bas ekspres',            90),
    ('BAS_HENTI',     'Bas berhenti-henti',     70),
    ('BAS_PERSIARAN', 'Bas persiaran',          90),
    ('BAS_KILANG',    'Bas kilang / sekolah',   70),
    ('BARANGAN',      'Kenderaan barangan',     80),
    ('TEKSI',         'Teksi',                  110),
    ('KERETA_SEWA',   'Kereta sewa',            110),
    ('E_HAILING',     'E-hailing',              110);

CREATE TABLE teras.kenderaan (
    no_pendaftaran      text        PRIMARY KEY CHECK (no_pendaftaran ~ '^[A-Z0-9]{2,15}$'),
    syarikat_id         text        NOT NULL REFERENCES teras.syarikat (id),
    mod_kod             text        NOT NULL REFERENCES teras.mod_kenderaan (kod),
    -- NULL means "use the mode's default limit".
    had_laju_kmj        smallint    CHECK (had_laju_kmj BETWEEN 20 AND 200),
    aktif               boolean     NOT NULL DEFAULT true,
    dicipta_pada        timestamptz NOT NULL DEFAULT now(),
    dikemas_kini_pada   timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_kenderaan_syarikat ON teras.kenderaan (syarikat_id);

-- System parameters that administrators can change without a deployment.
-- Each is an integer with an allowed range, so a typo cannot switch a rule off.
CREATE TABLE tadbir.parameter (
    kunci               text        PRIMARY KEY,
    nilai               integer     NOT NULL,
    minimum             integer     NOT NULL,
    maksimum            integer     NOT NULL,
    unit                text        NOT NULL,
    keterangan          text        NOT NULL,
    dikemas_kini_pada   timestamptz NOT NULL DEFAULT now(),
    dikemas_kini_oleh   text        NOT NULL DEFAULT 'sistem',
    CHECK (nilai BETWEEN minimum AND maksimum)
);

-- GUESS: all starting values; APAD/BPPP to confirm.
INSERT INTO tadbir.parameter (kunci, nilai, minimum, maksimum, unit, keterangan) VALUES
    ('papan_pemuka.minit_aktif',          15, 1, 1440, 'minit',
     'Kenderaan tanpa isyarat GPS lebih lama daripada ini dipaparkan sebagai "Tiada isyarat".'),
    ('papan_pemuka.laju_bergerak_kmj',     5, 1, 30,   'km/j',
     'Kelajuan minimum untuk kenderaan dikira "Bergerak".'),
    ('amaran.had_laju_tanpa_daftar_kmj',  90, 20, 200, 'km/j',
     'Had laju bagi kenderaan yang belum didaftarkan dalam Modul Pentadbiran.'),
    ('amaran.tempoh_senyap_laju_minit',    5, 0, 120,  'minit',
     'Selepas amaran laju berlebihan, amaran baharu bagi kenderaan yang sama ditahan selama tempoh ini.');

-- Append-only audit trail for every change made through PMHS (KRISA/DKICT requirement in the proposal).
CREATE TABLE tadbir.log_audit (
    id          bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    masa        timestamptz NOT NULL DEFAULT now(),
    pelaku      text        NOT NULL,
    tindakan    text        NOT NULL,
    sasaran     text,
    butiran     jsonb,
    alamat_ip   text
);
CREATE INDEX ix_log_audit_masa ON tadbir.log_audit (masa DESC);
CREATE INDEX ix_log_audit_pelaku ON tadbir.log_audit (pelaku, masa DESC);

CREATE FUNCTION tadbir.tolak_ubah_log_audit() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'tadbir.log_audit hanya boleh ditambah (append-only)';
END;
$$;

CREATE TRIGGER tr_log_audit_tanpa_ubah
    BEFORE UPDATE OR DELETE ON tadbir.log_audit
    FOR EACH ROW EXECUTE FUNCTION tadbir.tolak_ubah_log_audit();
CREATE TRIGGER tr_log_audit_tanpa_truncate
    BEFORE TRUNCATE ON tadbir.log_audit
    FOR EACH STATEMENT EXECUTE FUNCTION tadbir.tolak_ubah_log_audit();

-- Alerts raised from telematics data (first rule: overspeed). Shown on the dashboard until acknowledged.
CREATE TABLE telematik.amaran (
    id              bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    masa            timestamptz NOT NULL,
    no_pendaftaran  text        NOT NULL,
    syarikat_id     text        NOT NULL,
    jenis           text        NOT NULL,
    tahap           text        NOT NULL CHECK (tahap IN ('RENDAH', 'SEDERHANA', 'TINGGI', 'KRITIKAL')),
    mesej           text        NOT NULL,
    lokasi          geography(Point, 4326),
    nilai           real,
    had             real,
    dicipta_pada    timestamptz NOT NULL DEFAULT now(),
    diakui_pada     timestamptz,
    diakui_oleh     text,
    CHECK ((diakui_pada IS NULL) = (diakui_oleh IS NULL))
);
CREATE INDEX ix_amaran_syarikat_masa ON telematik.amaran (syarikat_id, masa DESC);
CREATE INDEX ix_amaran_kenderaan_jenis_masa ON telematik.amaran (no_pendaftaran, jenis, masa DESC);
CREATE INDEX ix_amaran_belum_diakui ON telematik.amaran (masa DESC) WHERE diakui_pada IS NULL;
