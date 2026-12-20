-- V0023: PostgreSQL row-level security as a second line behind the API's company filter (security review item 4).
-- Requests from an operator (role pengendali-syarikat) use connections that carry the startup setting
-- pmhs.syarikat_id = the operator's company. On those connections the tables below only show, accept and change rows
-- of that company, even if an endpoint forgot its own WHERE syarikat_id filter. Officers, the public, providers,
-- background jobs and migrations use connections without the setting and see everything as before.
--
-- Left out on purpose (operators legitimately see other companies' rows there, or the table is shared):
--   pemandu.pemandu (operators search the national driver database by IC to hire), pemandu.aduan / carian /
--   penilaian_syarikat, notifikasi.notifikasi (role-wide rows with no company), karbon.transaksi (transfers
--   between two companies), ehailing.platform / log_terima (written by platform clients), ehailing.pendaftaran
--   (a platform sees which other platforms a driver is on), and
--   telematik.kedudukan (TimescaleDB hypertable: the API filter and the vehicle table guard it). teras.kenderaan and
--   ehailing.evp have their own policies at the end (shared e-hailing cars).

-- PostgreSQL never applies RLS to superusers or roles with BYPASSRLS, and the docker image's POSTGRES_USER is a
-- superuser. Operator connections therefore also switch to the role pmhs_pengendali (startup option role=...),
-- which has table privileges but no bypass. Where the database user may not create roles (managed PostgreSQL),
-- create it once by hand: CREATE ROLE pmhs_pengendali NOLOGIN NOBYPASSRLS; GRANT pmhs_pengendali TO <api user>;
DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'pmhs_pengendali') THEN
        CREATE ROLE pmhs_pengendali NOLOGIN NOBYPASSRLS;
    END IF;
    EXECUTE format('GRANT pmhs_pengendali TO %I', current_user);
EXCEPTION WHEN insufficient_privilege THEN
    RAISE NOTICE 'Cannot create role pmhs_pengendali (%); create it by hand, see V0023.', SQLERRM;
END
$$;

-- Table privileges for pmhs_pengendali on every PMHS schema. Called after each migration run, so tables added by
-- later migrations are covered too.
CREATE FUNCTION teras.beri_capaian_pengendali() RETURNS void LANGUAGE plpgsql AS $$
DECLARE
    s text;
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'pmhs_pengendali') THEN RETURN; END IF;
    FOR s IN SELECT n.nspname FROM pg_namespace n
             WHERE n.nspowner = (SELECT oid FROM pg_roles WHERE rolname = current_user) OR n.nspname = 'public'
    LOOP
        IF s LIKE 'pg\_%' OR s LIKE '\_timescaledb%' OR s IN ('information_schema', 'timescaledb_information', 'timescaledb_experimental') THEN
            CONTINUE;
        END IF;
        BEGIN
            EXECUTE format('GRANT USAGE ON SCHEMA %I TO pmhs_pengendali', s);
            EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA %I TO pmhs_pengendali', s);
            EXECUTE format('GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA %I TO pmhs_pengendali', s);
        EXCEPTION WHEN insufficient_privilege THEN
            RAISE NOTICE 'Skipped grants on schema %: %', s, SQLERRM;
        END;
    END LOOP;
END
$$;

CREATE FUNCTION teras.syarikat_sesi() RETURNS text LANGUAGE sql STABLE PARALLEL SAFE AS $$
    SELECT nullif(current_setting('pmhs.syarikat_id', true), '')
$$;
COMMENT ON FUNCTION teras.syarikat_sesi() IS
    'Company of the operator this connection serves (startup option pmhs.syarikat_id); NULL = not limited.';

DO $$
DECLARE
    j text;
BEGIN
    FOREACH j IN ARRAY ARRAY[
        'telematik.amaran', 'telematik.rakaman_hentaman',
        'bas.laluan', 'bas.perjalanan', 'barangan.penghantaran',
        'teksi.perjalanan', 'teksi.notifikasi',
        'pemandu.penugasan', 'pemandu.bil',
        'dana.kontrak', 'dana.tuntutan',
        'pelancongan.lesen_tobtab', 'pelancongan.notifikasi',
        'karbon.harian', 'karbon.penyata',
        'apl.sos', 'apl.semakan_harian', 'apl.mesej']
    LOOP
        IF to_regclass(j) IS NULL THEN CONTINUE; END IF;
        EXECUTE format('ALTER TABLE %s ENABLE ROW LEVEL SECURITY', j);
        -- FORCE: the API connects as the table owner, which RLS would otherwise skip.
        EXECUTE format('ALTER TABLE %s FORCE ROW LEVEL SECURITY', j);
        EXECUTE format('CREATE POLICY pengasingan_syarikat ON %s '
            'USING (teras.syarikat_sesi() IS NULL OR syarikat_id = teras.syarikat_sesi()) '
            'WITH CHECK (teras.syarikat_sesi() IS NULL OR syarikat_id = teras.syarikat_sesi())', j);
    END LOOP;
END
$$;

-- Vehicles and eVP: an e-hailing car can be on several platforms while teras.kenderaan / ehailing.evp keep the first
-- platform's company, so a platform also sees (but cannot change) the cars registered to it in ehailing.pendaftaran.
DO $$
DECLARE
    j text;
BEGIN
    FOREACH j IN ARRAY ARRAY['teras.kenderaan', 'ehailing.evp']
    LOOP
        EXECUTE format('ALTER TABLE %s ENABLE ROW LEVEL SECURITY', j);
        EXECUTE format('ALTER TABLE %s FORCE ROW LEVEL SECURITY', j);
        EXECUTE format('CREATE POLICY pengasingan_syarikat_baca ON %s FOR SELECT '
            'USING (teras.syarikat_sesi() IS NULL OR syarikat_id = teras.syarikat_sesi() '
            'OR EXISTS (SELECT 1 FROM ehailing.pendaftaran p WHERE p.no_pendaftaran = %s.no_pendaftaran '
            'AND p.syarikat_id = teras.syarikat_sesi()))', j, j);
        EXECUTE format('CREATE POLICY pengasingan_syarikat_tulis ON %s FOR INSERT '
            'WITH CHECK (teras.syarikat_sesi() IS NULL OR syarikat_id = teras.syarikat_sesi())', j);
        EXECUTE format('CREATE POLICY pengasingan_syarikat_ubah ON %s FOR UPDATE '
            'USING (teras.syarikat_sesi() IS NULL OR syarikat_id = teras.syarikat_sesi()) '
            'WITH CHECK (teras.syarikat_sesi() IS NULL OR syarikat_id = teras.syarikat_sesi())', j);
        EXECUTE format('CREATE POLICY pengasingan_syarikat_padam ON %s FOR DELETE '
            'USING (teras.syarikat_sesi() IS NULL OR syarikat_id = teras.syarikat_sesi())', j);
    END LOOP;
END
$$;
