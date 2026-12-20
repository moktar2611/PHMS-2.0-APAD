# Sandaran dan pemulihan (backup and disaster recovery)

Targets proposed in the module audit, to be agreed with APAD and PDSA: **RPO under 15 minutes, RTO under 4 hours**.
Every value marked GUESS below lives in a config file, not in code.

## What is backed up

| Data | How | Where |
|------|-----|-------|
| PMHS database (all schemas, TimescaleDB chunks) | pgBackRest: weekly full, daily differential, continuous WAL archive (`archive_timeout = 60 s`) | Object storage, AES-256 encrypted (`deploy/sandaran/pgbackrest-produksi.conf`, GUESS bucket/endpoint) |
| Keycloak database | Same method, its own stanza (`keycloak`) | Same repository |
| Base map PMTiles, GTFS uploads | Rebuildable from source (`scripts/bina_peta_asas.py`, GTFS feed URLs) | Not backed up |
| Secrets | OpenBao has its own snapshot procedure | Outside PMHS |

A streaming standby in a second zone (PostgreSQL replication) brings the data-loss window close to zero and is what
makes a 4-hour RTO comfortable. Pentadbiran > Status sistem shows WAL archiving (from `pg_stat_archiver`),
replication lag (from `pg_stat_replication`) and the last backup and restore drill (from `tadbir.log_sandaran`).

## Schedule

```
0 1 * * 0     scripts/sandaran/sandaran.sh penuh      # Sunday 01:00, full
0 1 * * 1-6   scripts/sandaran/sandaran.sh berbeza    # other days, differential
0 3 1 * *     scripts/sandaran/uji_pulih.sh           # monthly restore drill
```

Each run writes a row to `tadbir.log_sandaran`, which Pentadbiran > Status sistem shows. Run the scripts as
Kubernetes CronJobs so a failed backup also raises the cluster's standard failed-job alert (kube-state-metrics
`kube_job_failed`); WAL archive failures show on the Status page (`Arkib WAL gagal`).

## Restore drill (monthly)

`scripts/sandaran/uji_pulih.sh` restores the latest backup plus WAL into a scratch directory, starts a throwaway
PostgreSQL on it, counts the PMHS tables, checks the latest migration and the newest audit row, and removes it again.
The measured restore time is the effective RTO for the database step; the age of the newest row is the effective RPO.
Production is never touched.

## Real recovery

1. **Declare** the incident (see the incident procedure), stop writes: scale the API `web` and `pengambilan`
   deployments to 0 (`kubectl scale deploy -l app.kubernetes.io/name=pmhs --replicas=0`). Telematics providers keep
   retrying (REST) or buffer (MQTT QoS 1), so fixes sent during the outage arrive later and duplicates are dropped by the
   unique key on `(no_pendaftaran, masa)`.
2. **Standby available?** Promote it (`pg_ctl promote` or the operator's failover), point `ConnectionStrings__Pmhs` at it,
   scale the API back up. Done; rebuild a new standby afterwards.
3. **No standby:** restore on a new server:
   ```
   pgbackrest --stanza=pmhs --delta restore                                  # latest
   pgbackrest --stanza=pmhs --delta --type=time --target="2026-12-20 10:15:00+08" restore   # point in time
   ```
   Start PostgreSQL, wait for recovery to finish, run `dotnet Pmhs.Api.dll --migrasi-sahaja` (no-op if the schema is
   current), then scale the API back up: `kerja` role first (1 replica), then `pengambilan`, then `web`.
4. **Check**: Pentadbiran > Status sistem (all green, jobs running), live map shows fresh positions, the newest
   `tadbir.log_audit` row is from before the incident at most 15 minutes earlier.
5. **Record** the incident and the measured RTO/RPO in `tadbir.log_sandaran` (`jenis = 'PEMULIHAN'`) and the
   post-incident report.

## Trying it locally

```
docker compose -f docker-compose.yml -f deploy/sandaran/compose.sandaran.yml up -d postgres
PMHS_SANDARAN_DOCKER=1 scripts/sandaran/sandaran.sh penuh
PMHS_SANDARAN_DOCKER=1 PMHS_PG_PENGGUNA=pmhs scripts/sandaran/uji_pulih.sh
```

The override turns on WAL archiving to a local pgBackRest repository inside the container (`pgbackrest-dev.conf`).
