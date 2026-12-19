-- Phase 2 Q1 (milestone M6): Pengiraan Dana ISBSF/SBST (SF-DANA) and Mod Kenderaan Pelancongan (SF-PEL: BP/TPP).
--
-- SF-DANA turns the evaluated bus trips of Phase 1 (bas.perjalanan) into monthly fund claims: one claim per contract
-- per month, with a frozen copy of every trip line, KPI penalties, disputes and a verify / approve / pay workflow.
-- The proposal names the inputs (trip compliance, punctuality, penalties, passengers, farebox, BOP) but not the
-- formula: every rate, target and penalty below is a GUESS for APAD/BPPP to replace with the real SBST/ISBSF terms.
--
-- SF-PEL adds the tourism permit classes, the operator's MOTAC TOBTAB licence (STUB connector until APAD has access)
-- and notices from APAD to an operator about a vehicle.

CREATE SCHEMA IF NOT EXISTS dana;
CREATE SCHEMA IF NOT EXISTS pelancongan;

-- =============================================================================================
-- SF-DANA
-- =============================================================================================

-- A funding agreement between APAD and an operator for a set of routes. SBST is a gross-cost contract (APAD pays per
-- km, fares belong to the government); ISBSF is the interim support fund. GUESS: both paid per planned km of trips
-- that were run and compliant; tolak_tambang says whether the farebox the operator collected is netted off.
CREATE TABLE dana.kontrak (
    id                          integer     GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    no_kontrak                  text        NOT NULL UNIQUE CHECK (no_kontrak ~ '^[A-Za-z0-9/_.-]{2,64}$'),
    syarikat_id                 text        NOT NULL REFERENCES teras.syarikat (id),
    skim                        text        NOT NULL CHECK (skim IN ('SBST', 'ISBSF')),
    kadar_sen_per_km            integer     NOT NULL CHECK (kadar_sen_per_km BETWEEN 1 AND 100000),
    sasaran_tepat_masa_peratus  smallint    NOT NULL DEFAULT 90 CHECK (sasaran_tepat_masa_peratus BETWEEN 0 AND 100),
    sasaran_patuh_peratus       smallint    NOT NULL DEFAULT 95 CHECK (sasaran_patuh_peratus BETWEEN 0 AND 100),
    tolak_tambang               boolean     NOT NULL,
    had_bulanan_sen             bigint      CHECK (had_bulanan_sen > 0),
    sah_dari                    date        NOT NULL,
    sah_hingga                  date,
    aktif                       boolean     NOT NULL DEFAULT true,
    dicipta_oleh                text        NOT NULL,
    dicipta_pada                timestamptz NOT NULL DEFAULT now(),
    dikemas_kini_pada           timestamptz NOT NULL DEFAULT now(),
    CHECK (sah_hingga IS NULL OR sah_hingga >= sah_dari)
);
CREATE INDEX ix_kontrak_syarikat ON dana.kontrak (syarikat_id);

CREATE TABLE dana.kontrak_laluan (
    kontrak_id  integer NOT NULL REFERENCES dana.kontrak (id) ON DELETE CASCADE,
    laluan_id   integer NOT NULL REFERENCES bas.laluan (id),
    PRIMARY KEY (kontrak_id, laluan_id)
);
CREATE INDEX ix_kontrak_laluan_laluan ON dana.kontrak_laluan (laluan_id);

-- Monthly claim. The figures are the result of the last calculation; dana.tuntutan_perjalanan holds the lines.
-- Status flow: DRAF -> DIHANTAR (operator) -> DISAHKAN (BPPP verifies) -> DILULUSKAN (a second officer) -> DIBAYAR.
-- DIKEMBALIKAN = sent back to the operator to correct and resubmit.
CREATE TABLE dana.tuntutan (
    id                              bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    no_tuntutan                     text        NOT NULL UNIQUE,
    kontrak_id                      integer     NOT NULL REFERENCES dana.kontrak (id),
    syarikat_id                     text        NOT NULL REFERENCES teras.syarikat (id),
    skim                            text        NOT NULL,
    bulan                           date        NOT NULL CHECK (extract(day FROM bulan) = 1),
    status                          text        NOT NULL DEFAULT 'DRAF'
                                                CHECK (status IN ('DRAF', 'DIHANTAR', 'DISAHKAN', 'DILULUSKAN', 'DIBAYAR', 'DIKEMBALIKAN')),
    kadar_sen_per_km                integer     NOT NULL,
    perjalanan_dirancang            integer     NOT NULL DEFAULT 0,
    perjalanan_dijalankan           integer     NOT NULL DEFAULT 0,
    perjalanan_tidak_dijalankan     integer     NOT NULL DEFAULT 0,
    perjalanan_dibatalkan           integer     NOT NULL DEFAULT 0,
    perjalanan_layak                integer     NOT NULL DEFAULT 0,
    perjalanan_tepat_masa           integer     NOT NULL DEFAULT 0,
    perjalanan_patuh                integer     NOT NULL DEFAULT 0,
    peratus_tepat_masa              numeric(5,1),
    peratus_patuh                   numeric(5,1),
    km_layak                        numeric(12,2) NOT NULL DEFAULT 0,
    km_sebenar                      numeric(12,2) NOT NULL DEFAULT 0,
    penumpang                       bigint      NOT NULL DEFAULT 0,
    kutipan_tambang_sen             bigint      NOT NULL DEFAULT 0,
    amaun_asas_sen                  bigint      NOT NULL DEFAULT 0,
    penalti_tepat_masa_sen          bigint      NOT NULL DEFAULT 0,
    penalti_patuh_sen               bigint      NOT NULL DEFAULT 0,
    penalti_tidak_dijalankan_sen    bigint      NOT NULL DEFAULT 0,
    potongan_tambang_sen            bigint      NOT NULL DEFAULT 0,
    potongan_had_sen                bigint      NOT NULL DEFAULT 0,
    amaun_layak_sen                 bigint      NOT NULL DEFAULT 0,
    parameter                       jsonb       NOT NULL DEFAULT '{}',   -- contract terms and penalty settings used
    dikira_pada                     timestamptz,
    catatan                         text,                                -- last reason for sending back
    dihantar_oleh                   text,
    dihantar_pada                   timestamptz,
    disahkan_oleh                   text,
    disahkan_pada                   timestamptz,
    diluluskan_oleh                 text,
    diluluskan_pada                 timestamptz,
    rujukan_bayaran                 text,
    dibayar_pada                    timestamptz,
    dicipta_oleh                    text        NOT NULL,
    dicipta_pada                    timestamptz NOT NULL DEFAULT now(),
    dikemas_kini_pada               timestamptz NOT NULL DEFAULT now(),
    UNIQUE (kontrak_id, bulan)
);
CREATE INDEX ix_tuntutan_syarikat_bulan ON dana.tuntutan (syarikat_id, bulan DESC);
CREATE INDEX ix_tuntutan_status ON dana.tuntutan (status);

-- Frozen copy of each trip in the claim. Rebuilt from bas.perjalanan while the claim is a draft (or sent back);
-- after submission it changes only when APAD accepts a dispute (diterima_pertikaian).
CREATE TABLE dana.tuntutan_perjalanan (
    tuntutan_id             bigint      NOT NULL REFERENCES dana.tuntutan (id) ON DELETE CASCADE,
    perjalanan_id           bigint      NOT NULL REFERENCES bas.perjalanan (id),
    tarikh                  date        NOT NULL,
    laluan_id               integer     NOT NULL REFERENCES bas.laluan (id),
    rancang_bertolak        timestamptz NOT NULL,
    status                  text        NOT NULL,
    tepat_masa              boolean,
    patuh                   boolean,
    km_rancang              numeric(9,2) NOT NULL DEFAULT 0,
    km_sebenar              numeric(9,2) NOT NULL DEFAULT 0,
    penumpang               integer     NOT NULL DEFAULT 0,
    kutipan_tambang_sen     bigint      NOT NULL DEFAULT 0,
    diterima_pertikaian     boolean     NOT NULL DEFAULT false,
    layak                   boolean     NOT NULL,
    sebab                   text        NOT NULL,   -- LAYAK, TIDAK_PATUH, TIDAK_DIJALANKAN, DIBATALKAN, BELUM_DINILAI, PERTIKAIAN_DITERIMA
    km_layak                numeric(9,2) NOT NULL DEFAULT 0,
    PRIMARY KEY (tuntutan_id, perjalanan_id)
);
CREATE INDEX ix_tuntutan_perjalanan_perjalanan ON dana.tuntutan_perjalanan (perjalanan_id);

-- Operator disputes a trip line (e.g. the bus ran but the telematics feed dropped) or the claim as a whole.
CREATE TABLE dana.pertikaian (
    id                  bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    tuntutan_id         bigint      NOT NULL REFERENCES dana.tuntutan (id) ON DELETE CASCADE,
    perjalanan_id       bigint,
    sebab               text        NOT NULL CHECK (length(sebab) BETWEEN 10 AND 1000),
    status              text        NOT NULL DEFAULT 'TERBUKA' CHECK (status IN ('TERBUKA', 'DITERIMA', 'DITOLAK')),
    keputusan           text        CHECK (length(keputusan) <= 1000),
    dibuka_oleh         text        NOT NULL,
    dibuka_pada         timestamptz NOT NULL DEFAULT now(),
    diputuskan_oleh     text,
    diputuskan_pada     timestamptz,
    FOREIGN KEY (tuntutan_id, perjalanan_id) REFERENCES dana.tuntutan_perjalanan (tuntutan_id, perjalanan_id) ON DELETE CASCADE,
    CHECK ((status = 'TERBUKA') = (diputuskan_pada IS NULL))
);
CREATE UNIQUE INDEX ux_pertikaian_terbuka ON dana.pertikaian (tuntutan_id, COALESCE(perjalanan_id, 0)) WHERE status = 'TERBUKA';

-- Status history shown on the claim page (the audit trail keeps the full record too).
CREATE TABLE dana.log_status (
    id              bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    tuntutan_id     bigint      NOT NULL REFERENCES dana.tuntutan (id) ON DELETE CASCADE,
    masa            timestamptz NOT NULL DEFAULT now(),
    daripada        text,
    kepada          text        NOT NULL,
    oleh            text        NOT NULL,
    catatan         text
);
CREATE INDEX ix_log_status_tuntutan ON dana.log_status (tuntutan_id, masa);

-- GUESS: every value; the SBST/ISBSF agreements define the real penalties. bp = basis point (1/100 of 1%).
INSERT INTO tadbir.parameter (kunci, nilai, minimum, maksimum, unit, keterangan) VALUES
    ('dana.penalti_tepat_masa_bp',          50, 0, 1000, 'bp/mata',
     'Potongan daripada amaun asas bagi setiap mata peratus ketepatan masa di bawah sasaran kontrak (50 bp = 0.5%).'),
    ('dana.penalti_patuh_bp',               50, 0, 1000, 'bp/mata',
     'Potongan daripada amaun asas bagi setiap mata peratus pematuhan perjalanan di bawah sasaran kontrak.'),
    ('dana.penalti_kpi_maks_peratus',       10, 0, 100,  '%',
     'Had jumlah penalti KPI (ketepatan masa + pematuhan) sebagai peratus amaun asas.'),
    ('dana.penalti_tidak_dijalankan_sen', 5000, 0, 1000000, 'sen',
     'Penalti bagi setiap perjalanan BOP yang tidak dijalankan tanpa pembatalan yang sah.');

-- =============================================================================================
-- SF-PEL
-- =============================================================================================

-- BP = bas persiaran, TPP = teksi / kereta sewa pelancongan (proposal SF-PEL). GUESS: one new mode for TPP with the
-- taxi speed limit; APAD to confirm the licence classes.
INSERT INTO teras.mod_kenderaan (kod, nama, had_laju_lalai_kmj) VALUES
    ('KERETA_PELANCONGAN', 'Teksi / kereta sewa pelancongan', 110);

ALTER TABLE teras.kategori_permit DROP CONSTRAINT kategori_permit_kumpulan_check;
ALTER TABLE teras.kategori_permit ADD CONSTRAINT kategori_permit_kumpulan_check CHECK (kumpulan IN ('BAS', 'BARANGAN', 'PELANCONGAN'));

INSERT INTO teras.kategori_permit (kod, nama, kumpulan, mod_kod) VALUES
    ('BP',  'Bas persiaran (pelancongan)',          'PELANCONGAN', 'BAS_PERSIARAN'),
    ('TPP', 'Teksi / kereta sewa pelancongan',      'PELANCONGAN', 'KERETA_PELANCONGAN');

-- The operator's tour operating business licence from MOTAC (Akta Industri Pelancongan 1992, TOBTAB). Status comes
-- from the MOTAC connector (a STUB today) and is refreshed on demand and daily.
CREATE TABLE pelancongan.lesen_tobtab (
    syarikat_id         text        PRIMARY KEY REFERENCES teras.syarikat (id),
    no_lesen            text        NOT NULL CHECK (no_lesen ~ '^[A-Za-z0-9/ .-]{3,32}$'),
    status              text        NOT NULL DEFAULT 'BELUM_DISEMAK'
                                    CHECK (status IN ('BELUM_DISEMAK', 'SAH', 'TAMAT', 'DIGANTUNG', 'TIADA_REKOD')),
    nama_pemegang       text,
    tarikh_luput        date,
    disemak_pada        timestamptz,
    dikemas_kini_oleh   text        NOT NULL,
    dikemas_kini_pada   timestamptz NOT NULL DEFAULT now()
);

-- Notice from APAD about a vehicle ("Hantar Notifikasi" on the proposal's SF-PEL screen): to the operator (seen in the
-- portal, acknowledged there) or to MOTAC through the connector.
CREATE TABLE pelancongan.notifikasi (
    id                  bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    no_pendaftaran      text        NOT NULL REFERENCES teras.kenderaan (no_pendaftaran),
    syarikat_id         text        NOT NULL REFERENCES teras.syarikat (id),
    sasaran             text        NOT NULL CHECK (sasaran IN ('PENGENDALI', 'MOTAC')),
    mesej               text        NOT NULL CHECK (length(mesej) BETWEEN 5 AND 1000),
    amaran_id           bigint      REFERENCES telematik.amaran (id),
    rujukan_luar        text,
    dihantar_oleh       text        NOT NULL,
    dihantar_pada       timestamptz NOT NULL DEFAULT now(),
    diakui_oleh         text,
    diakui_pada         timestamptz,
    CHECK ((diakui_pada IS NULL) = (diakui_oleh IS NULL))
);
CREATE INDEX ix_notifikasi_syarikat ON pelancongan.notifikasi (syarikat_id, dihantar_pada DESC);

-- GUESS: TOBTAB status older than this is refreshed by the daily job.
INSERT INTO tadbir.parameter (kunci, nilai, minimum, maksimum, unit, keterangan) VALUES
    ('pel.semak_tobtab_jam',                24, 1, 720, 'jam',
     'Status lesen TOBTAB yang lebih lama daripada tempoh ini disemak semula dengan MOTAC secara automatik.');
