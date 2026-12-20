-- V0020: driver IC numbers (no. KP) encrypted at rest (Akta 709; module audit 2026-12-20).
--
-- The key is NOT in the database: the API passes it on each connection as the session setting pmhs.kunci_kp (from
-- Kripto:KunciKp, OpenBao in production), so a database dump, backup or stolen disk holds only ciphertext.
--   no_kp_sulit   pgcrypto pgp_sym_encrypt (AES-256), for showing the number to officers who may see it;
--   no_kp_indeks  HMAC-SHA256 of the number with a key derived from the same secret, for exact lookups and uniqueness.
-- Code keeps writing "no_kp": a trigger encrypts it and clears the plain column, which a CHECK keeps empty.
-- Rotating the key: decrypt with the old key and re-encrypt with the new one in one maintenance session
-- (see docs/operasi.md). Row versions from before this migration stay on disk until VACUUM FULL pemandu.pemandu.

CREATE EXTENSION IF NOT EXISTS pgcrypto;

CREATE FUNCTION pemandu.kp_kunci() RETURNS text LANGUAGE plpgsql STABLE AS $$
DECLARE
    k text := current_setting('pmhs.kunci_kp', true);
BEGIN
    IF k IS NULL OR length(k) < 32 THEN
        RAISE EXCEPTION 'Kunci penyulitan no. KP tidak ditetapkan pada sambungan ini (Kripto:KunciKp, sekurang-kurangnya 32 aksara)'
            USING ERRCODE = '28000';
    END IF;
    RETURN k;
END $$;

CREATE FUNCTION pemandu.kp_indeks(kp text) RETURNS bytea LANGUAGE sql STABLE AS $$
    SELECT CASE WHEN kp IS NULL THEN NULL ELSE hmac(kp, 'indeks:' || pemandu.kp_kunci(), 'sha256') END
$$;

CREATE FUNCTION pemandu.kp_sulit(kp text) RETURNS bytea LANGUAGE sql VOLATILE AS $$
    SELECT CASE WHEN kp IS NULL THEN NULL ELSE pgp_sym_encrypt(kp, pemandu.kp_kunci(), 'cipher-algo=aes256, s2k-mode=1') END
$$;

CREATE FUNCTION pemandu.kp_buka(sulit bytea) RETURNS text LANGUAGE sql STABLE AS $$
    SELECT CASE WHEN sulit IS NULL THEN NULL ELSE pgp_sym_decrypt(sulit, pemandu.kp_kunci()) END
$$;

ALTER TABLE pemandu.pemandu
    ADD COLUMN no_kp_sulit  bytea,
    ADD COLUMN no_kp_indeks bytea,
    ALTER COLUMN no_kp DROP NOT NULL,
    DROP CONSTRAINT IF EXISTS pemandu_no_kp_check;

CREATE FUNCTION pemandu.sulitkan_no_kp() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF NEW.no_kp IS NOT NULL THEN
        IF NEW.no_kp !~ '^[0-9]{12}$' THEN
            RAISE EXCEPTION 'No. KP mesti 12 digit' USING ERRCODE = '23514';
        END IF;
        NEW.no_kp_sulit := pemandu.kp_sulit(NEW.no_kp);
        NEW.no_kp_indeks := pemandu.kp_indeks(NEW.no_kp);
        NEW.no_kp := NULL;
    END IF;
    RETURN NEW;
END $$;

CREATE TRIGGER tr_sulitkan_no_kp BEFORE INSERT OR UPDATE OF no_kp ON pemandu.pemandu
    FOR EACH ROW EXECUTE FUNCTION pemandu.sulitkan_no_kp();

-- Existing rows (needs the key on the migration connection when there are any).
UPDATE pemandu.pemandu SET no_kp = no_kp WHERE no_kp IS NOT NULL;

ALTER TABLE pemandu.pemandu
    DROP CONSTRAINT IF EXISTS pemandu_no_kp_key,
    ALTER COLUMN no_kp_sulit SET NOT NULL,
    ALTER COLUMN no_kp_indeks SET NOT NULL,
    ADD CONSTRAINT pemandu_no_kp_indeks_key UNIQUE (no_kp_indeks),
    ADD CONSTRAINT pemandu_no_kp_kosong CHECK (no_kp IS NULL);

COMMENT ON COLUMN pemandu.pemandu.no_kp IS 'Always NULL: write the IC here and the trigger stores no_kp_sulit / no_kp_indeks.';
