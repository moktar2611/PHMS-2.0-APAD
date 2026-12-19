-- PostGIS for geospatial data, TimescaleDB for time-series telematics.
CREATE EXTENSION IF NOT EXISTS postgis;
CREATE EXTENSION IF NOT EXISTS timescaledb;

CREATE SCHEMA IF NOT EXISTS telematik;

-- One row per GPS fix received from a telematics provider.
CREATE TABLE telematik.kedudukan (
    masa            timestamptz            NOT NULL,
    no_pendaftaran  text                   NOT NULL,
    syarikat_id     text                   NOT NULL,
    lokasi          geography(Point, 4326) NOT NULL,
    kelajuan_kmj    real,
    arah_darjah     real,
    sumber          text                   NOT NULL,
    diterima_pada   timestamptz            NOT NULL DEFAULT now()
);

-- Hypertable partitioned by day. Uses only the Apache-2.0 part of TimescaleDB.
SELECT create_hypertable('telematik.kedudukan', by_range('masa', INTERVAL '1 day'));

CREATE INDEX ix_kedudukan_kenderaan_masa ON telematik.kedudukan (no_pendaftaran, masa DESC);
CREATE INDEX ix_kedudukan_syarikat_masa  ON telematik.kedudukan (syarikat_id, masa DESC);
CREATE INDEX ix_kedudukan_lokasi         ON telematik.kedudukan USING gist (lokasi);
