namespace KanbanTasker.DataAccess.SharedState;

/// <summary>Provider-owned infrastructure DDL, deliberately outside the cross-provider EF model.</summary>
public static class PostgresSharedStateSchemaV1
{
    public const string Install = """
        CREATE SCHEMA shared_state;
        CREATE TABLE shared_state."SharedRateLimitPartitions" (
            environment varchar(64) NOT NULL CHECK (environment ~ '^[A-Za-z0-9_-]{1,64}$'),
            deployment varchar(64) NOT NULL CHECK (deployment ~ '^[A-Za-z0-9_-]{1,64}$'),
            policy varchar(64) NOT NULL CHECK (policy ~ '^[a-z0-9_-]{1,64}$'),
            shard integer NOT NULL CHECK (shard BETWEEN 0 AND 63),
            format integer NOT NULL CHECK (format = 1), fingerprint varchar(128) NOT NULL,
            ready_at timestamptz NOT NULL, clock_at timestamptz NOT NULL, server_started_at timestamptz NOT NULL,
            capacity integer NOT NULL CHECK (capacity BETWEEN 1 AND 16384),
            recovery_ms bigint NOT NULL CHECK (recovery_ms BETWEEN 1 AND 86400000),
            occupied integer NOT NULL CHECK (occupied BETWEEN 0 AND 16384), damaged boolean NOT NULL,
            CHECK (occupied<=capacity),
            PRIMARY KEY (environment, deployment, policy, shard)
        );
        CREATE TABLE shared_state."SharedRateLimitCounters" (
            environment varchar(64) NOT NULL, deployment varchar(64) NOT NULL,
            policy varchar(64) NOT NULL, shard integer NOT NULL,
            digest varchar(64) NOT NULL CHECK (digest ~ '^[a-f0-9]{64}$'),
            count integer NOT NULL CHECK (count > 0), expires_at timestamptz NOT NULL,
            PRIMARY KEY (environment, deployment, policy, shard, digest),
            FOREIGN KEY (environment, deployment, policy, shard) REFERENCES
                shared_state."SharedRateLimitPartitions" ON DELETE CASCADE
        );
        CREATE INDEX "IX_SharedRateLimitCounters_Expiry" ON shared_state."SharedRateLimitCounters" (environment,deployment,expires_at);
        CREATE TABLE shared_state."BillingReadCacheEntries" (
            environment varchar(64) NOT NULL CHECK (environment ~ '^[A-Za-z0-9_-]{1,64}$'),
            deployment varchar(64) NOT NULL CHECK (deployment ~ '^[A-Za-z0-9_-]{1,64}$'),
            digest varchar(64) NOT NULL CHECK (digest ~ '^[a-f0-9]{64}$'),
            payload bytea, expires_at timestamptz, owner uuid, lease_at timestamptz, refresh boolean,
            PRIMARY KEY (environment, deployment, digest),
            CHECK ((payload IS NOT NULL AND octet_length(payload) BETWEEN 1 AND 1048576
                    AND expires_at IS NOT NULL AND owner IS NULL AND lease_at IS NULL AND refresh IS NULL)
                OR (payload IS NULL AND expires_at IS NULL AND owner IS NOT NULL
                    AND owner <> '00000000-0000-0000-0000-000000000000'::uuid AND lease_at IS NOT NULL AND refresh IS NOT NULL))
        );
        CREATE INDEX "IX_BillingReadCacheEntries_Expiry" ON shared_state."BillingReadCacheEntries" (environment,deployment,(coalesce(expires_at, lease_at)));
        CREATE TABLE shared_state."IdentityTokenCacheEntries" (
            environment varchar(64) NOT NULL CHECK (environment ~ '^[A-Za-z0-9_-]{1,64}$'),
            deployment varchar(64) NOT NULL CHECK (deployment ~ '^[A-Za-z0-9_-]{1,64}$'),
            digest varchar(64) NOT NULL CHECK (digest ~ '^[a-f0-9]{64}$'),
            payload bytea NOT NULL CHECK (octet_length(payload) BETWEEN 0 AND 4194304),
            expires_at timestamptz, absolute_at timestamptz, sliding_ms bigint CHECK (sliding_ms > 0),
            PRIMARY KEY (environment, deployment, digest),
            CHECK (absolute_at IS NULL OR expires_at <= absolute_at),
            CHECK (expires_at IS NOT NULL OR (absolute_at IS NULL AND sliding_ms IS NULL))
        );
        CREATE INDEX "IX_IdentityTokenCacheEntries_Expiry" ON shared_state."IdentityTokenCacheEntries" (environment,deployment,expires_at);

        CREATE FUNCTION shared_state.rate_acquire(p_environment text, p_deployment text, p_policy text,
            p_shard integer, p_digest text, p_limit integer, p_window bigint, p_capacity integer,
            p_recovery bigint, p_prepare boolean) RETURNS TABLE(outcome integer, retry_ms bigint)
        LANGUAGE plpgsql AS $function$
        DECLARE marker shared_state."SharedRateLimitPartitions"%ROWTYPE;
            entry shared_state."SharedRateLimitCounters"%ROWTYPE;
            stamp timestamptz; created integer; fingerprint text; actual bigint; reclaimed integer;
        BEGIN
            fingerprint := p_limit || ':' || p_window || ':' || p_capacity || ':' || p_recovery;
            INSERT INTO shared_state."SharedRateLimitPartitions" VALUES
                (p_environment, p_deployment, p_policy, p_shard, 1, fingerprint,
                clock_timestamp() + p_recovery * interval '1 millisecond', clock_timestamp(), pg_postmaster_start_time(),
                p_capacity,p_recovery,0,false)
                ON CONFLICT DO NOTHING;
            GET DIAGNOSTICS created = ROW_COUNT;
            SELECT * INTO STRICT marker FROM shared_state."SharedRateLimitPartitions"
                WHERE environment=p_environment AND deployment=p_deployment AND policy=p_policy AND shard=p_shard FOR UPDATE;
            stamp := clock_timestamp();

            IF marker.format <> 1 OR marker.fingerprint <> fingerprint
                OR marker.capacity<>p_capacity OR marker.recovery_ms<>p_recovery THEN
                RETURN QUERY SELECT 2, p_recovery;
                RETURN;
            END IF;

            IF marker.server_started_at IS DISTINCT FROM pg_postmaster_start_time() THEN
                UPDATE shared_state."SharedRateLimitPartitions" SET server_started_at=pg_postmaster_start_time(),
                    ready_at=greatest(ready_at,stamp+p_recovery*interval '1 millisecond')
                    WHERE environment=p_environment AND deployment=p_deployment AND policy=p_policy AND shard=p_shard;
                RETURN QUERY SELECT 2,p_recovery;
                RETURN;
            END IF;

            IF stamp < marker.clock_at THEN
                RETURN QUERY SELECT 2, greatest(1::bigint, ceil(extract(epoch FROM marker.clock_at-stamp)*1000)::bigint);
                RETURN;
            END IF;

            UPDATE shared_state."SharedRateLimitPartitions" SET clock_at=stamp
                WHERE environment=p_environment AND deployment=p_deployment AND policy=p_policy AND shard=p_shard;
            IF created=1 OR stamp < marker.ready_at THEN
                RETURN QUERY SELECT 2, greatest(1::bigint, ceil(extract(epoch FROM marker.ready_at-stamp)*1000)::bigint);
                RETURN;
            END IF;

            IF marker.damaged THEN
                -- Cooldown is at least every supported policy window. Never discard a still-live row to reconcile damage.
                DELETE FROM shared_state."SharedRateLimitCounters" WHERE ctid IN
                    (SELECT ctid FROM shared_state."SharedRateLimitCounters" WHERE environment=p_environment
                        AND deployment=p_deployment AND policy=p_policy AND shard=p_shard AND expires_at<=stamp LIMIT p_capacity+1);
                IF EXISTS (SELECT 1 FROM shared_state."SharedRateLimitCounters" WHERE environment=p_environment
                    AND deployment=p_deployment AND policy=p_policy AND shard=p_shard) THEN
                    RETURN QUERY SELECT 2,p_recovery;
                    RETURN;
                END IF;
                UPDATE shared_state."SharedRateLimitPartitions" SET occupied=0,damaged=false
                    WHERE environment=p_environment AND deployment=p_deployment AND policy=p_policy AND shard=p_shard;
                marker.occupied:=0;
            END IF;

            SELECT count(*) INTO actual FROM (SELECT 1 FROM shared_state."SharedRateLimitCounters"
                WHERE environment=p_environment AND deployment=p_deployment AND policy=p_policy AND shard=p_shard LIMIT p_capacity+1) AS bounded;
            IF actual<>marker.occupied OR actual>p_capacity THEN
                UPDATE shared_state."SharedRateLimitPartitions" SET damaged=true,
                    ready_at=greatest(ready_at,stamp+p_recovery*interval '1 millisecond')
                    WHERE environment=p_environment AND deployment=p_deployment AND policy=p_policy AND shard=p_shard;
                RETURN QUERY SELECT 2,p_recovery;
                RETURN;
            END IF;

            DELETE FROM shared_state."SharedRateLimitCounters" WHERE ctid IN
                (SELECT ctid FROM shared_state."SharedRateLimitCounters" WHERE environment=p_environment
                    AND deployment=p_deployment AND policy=p_policy AND shard=p_shard AND expires_at<=stamp LIMIT 16);
            GET DIAGNOSTICS reclaimed=ROW_COUNT;
            UPDATE shared_state."SharedRateLimitPartitions" SET occupied=occupied-reclaimed
                WHERE environment=p_environment AND deployment=p_deployment AND policy=p_policy AND shard=p_shard;
            marker.occupied:=marker.occupied-reclaimed;

            IF p_prepare THEN
                RETURN QUERY SELECT 0, 0::bigint;
                RETURN;
            END IF;

            SELECT * INTO entry FROM shared_state."SharedRateLimitCounters" WHERE environment=p_environment
                AND deployment=p_deployment AND policy=p_policy AND shard=p_shard AND digest=p_digest;
            IF FOUND AND entry.expires_at>stamp AND entry.count>=p_limit THEN
                RETURN QUERY SELECT 1, greatest(1::bigint, ceil(extract(epoch FROM entry.expires_at-stamp)*1000)::bigint);
                RETURN;
            END IF;
            IF entry.digest IS NULL AND marker.occupied>=p_capacity THEN
                RETURN QUERY SELECT 2, 1000::bigint;
                RETURN;
            END IF;

            INSERT INTO shared_state."SharedRateLimitCounters" VALUES (p_environment,p_deployment,p_policy,p_shard,p_digest,1,
                stamp+p_window*interval '1 millisecond') ON CONFLICT (environment,deployment,policy,shard,digest)
                DO UPDATE SET count=CASE WHEN "SharedRateLimitCounters".expires_at>stamp THEN "SharedRateLimitCounters".count+1 ELSE 1 END,
                    expires_at=CASE WHEN "SharedRateLimitCounters".expires_at>stamp THEN "SharedRateLimitCounters".expires_at ELSE EXCLUDED.expires_at END;
            IF entry.digest IS NULL THEN
                UPDATE shared_state."SharedRateLimitPartitions" SET occupied=occupied+1
                    WHERE environment=p_environment AND deployment=p_deployment AND policy=p_policy AND shard=p_shard;
            END IF;

            RETURN QUERY SELECT 0, 0::bigint;
        END;
        $function$;

        CREATE FUNCTION shared_state.rate_cleanup(p_environment text,p_deployment text,p_batch integer)
            RETURNS integer LANGUAGE plpgsql AS $function$
        DECLARE marker shared_state."SharedRateLimitPartitions"%ROWTYPE; stamp timestamptz; actual bigint; removed integer;
        BEGIN
            SELECT partition.* INTO marker FROM shared_state."SharedRateLimitPartitions" AS partition
                WHERE partition.environment=p_environment AND partition.deployment=p_deployment AND NOT partition.damaged
                    AND EXISTS (SELECT 1 FROM shared_state."SharedRateLimitCounters" AS counter
                        WHERE counter.environment=partition.environment AND counter.deployment=partition.deployment
                            AND counter.policy=partition.policy AND counter.shard=partition.shard AND counter.expires_at<=clock_timestamp())
                ORDER BY partition.policy,partition.shard FOR UPDATE OF partition SKIP LOCKED LIMIT 1;
            IF NOT FOUND THEN RETURN 0; END IF;

            stamp:=clock_timestamp();
            IF stamp<marker.clock_at THEN RETURN 0; END IF;

            SELECT count(*) INTO actual FROM (SELECT 1 FROM shared_state."SharedRateLimitCounters"
                WHERE environment=p_environment AND deployment=p_deployment AND policy=marker.policy AND shard=marker.shard
                    LIMIT marker.capacity+1) AS bounded;
            IF actual<>marker.occupied OR actual>marker.capacity THEN
                UPDATE shared_state."SharedRateLimitPartitions" SET damaged=true,
                    ready_at=greatest(ready_at,stamp+marker.recovery_ms*interval '1 millisecond')
                    WHERE environment=p_environment AND deployment=p_deployment AND policy=marker.policy AND shard=marker.shard;
                RETURN 0;
            END IF;

            DELETE FROM shared_state."SharedRateLimitCounters" WHERE ctid IN
                (SELECT ctid FROM shared_state."SharedRateLimitCounters" WHERE environment=p_environment
                    AND deployment=p_deployment AND policy=marker.policy AND shard=marker.shard AND expires_at<=stamp
                    LIMIT least(greatest(p_batch,1),500) FOR UPDATE SKIP LOCKED);
            GET DIAGNOSTICS removed=ROW_COUNT;
            UPDATE shared_state."SharedRateLimitPartitions" SET occupied=occupied-removed,clock_at=stamp
                WHERE environment=p_environment AND deployment=p_deployment AND policy=marker.policy AND shard=marker.shard;

            RETURN removed;
        END;
        $function$;

        CREATE FUNCTION shared_state.billing_read(p_environment text, p_deployment text, p_digest text,
            p_owner uuid, p_lease bigint, p_force boolean, p_maximum integer) RETURNS TABLE(state integer, value bytea)
        LANGUAGE plpgsql AS $function$
        DECLARE entry shared_state."BillingReadCacheEntries"%ROWTYPE; stamp timestamptz; created integer;
        BEGIN
            INSERT INTO shared_state."BillingReadCacheEntries" VALUES
                (p_environment,p_deployment,p_digest,NULL,NULL,p_owner,clock_timestamp()+p_lease*interval '1 millisecond',p_force)
                ON CONFLICT DO NOTHING;
            GET DIAGNOSTICS created=ROW_COUNT;
            SELECT * INTO STRICT entry FROM shared_state."BillingReadCacheEntries"
                WHERE environment=p_environment AND deployment=p_deployment AND digest=p_digest FOR UPDATE;
            stamp:=clock_timestamp();
            IF created=1 THEN RETURN QUERY SELECT 2,NULL::bytea; RETURN; END IF;
            IF p_force THEN
                IF entry.lease_at>stamp AND entry.refresh THEN RETURN QUERY SELECT 0,NULL::bytea; RETURN; END IF;
            ELSE
                IF entry.expires_at>stamp THEN
                    IF octet_length(entry.payload)>p_maximum THEN RAISE EXCEPTION 'Invalid shared payload'; END IF;
                    RETURN QUERY SELECT 1,entry.payload; RETURN;
                END IF;
                IF entry.lease_at>stamp THEN RETURN QUERY SELECT 0,NULL::bytea; RETURN; END IF;
            END IF;
            UPDATE shared_state."BillingReadCacheEntries" SET payload=NULL,expires_at=NULL,owner=p_owner,
                lease_at=stamp+p_lease*interval '1 millisecond',refresh=p_force
                WHERE environment=p_environment AND deployment=p_deployment AND digest=p_digest;
            RETURN QUERY SELECT 2,NULL::bytea;
        END;
        $function$;

        CREATE FUNCTION shared_state.billing_publish(p_environment text,p_deployment text,p_digest text,p_owner uuid,
            p_payload bytea,p_ttl bigint) RETURNS boolean LANGUAGE plpgsql AS $function$
        DECLARE entry shared_state."BillingReadCacheEntries"%ROWTYPE;
        BEGIN
            SELECT * INTO entry FROM shared_state."BillingReadCacheEntries" WHERE environment=p_environment
                AND deployment=p_deployment AND digest=p_digest FOR UPDATE;
            IF NOT FOUND OR entry.owner IS DISTINCT FROM p_owner OR entry.lease_at<=clock_timestamp() THEN RETURN false; END IF;
            UPDATE shared_state."BillingReadCacheEntries" SET payload=p_payload,
                expires_at=clock_timestamp()+p_ttl*interval '1 millisecond',owner=NULL,lease_at=NULL,refresh=NULL
                WHERE environment=p_environment AND deployment=p_deployment AND digest=p_digest;
            RETURN true;
        END;
        $function$;

        CREATE FUNCTION shared_state.billing_abandon(p_environment text,p_deployment text,p_digest text,p_owner uuid)
            RETURNS boolean LANGUAGE plpgsql AS $function$
        DECLARE entry shared_state."BillingReadCacheEntries"%ROWTYPE;
        BEGIN
            SELECT * INTO entry FROM shared_state."BillingReadCacheEntries" WHERE environment=p_environment
                AND deployment=p_deployment AND digest=p_digest FOR UPDATE;
            IF NOT FOUND OR entry.owner IS DISTINCT FROM p_owner OR entry.lease_at<=clock_timestamp() THEN RETURN false; END IF;
            DELETE FROM shared_state."BillingReadCacheEntries" WHERE environment=p_environment AND deployment=p_deployment AND digest=p_digest;
            RETURN true;
        END;
        $function$;

        CREATE FUNCTION shared_state.identity_read(p_environment text,p_deployment text,p_digest text) RETURNS bytea
            LANGUAGE plpgsql AS $function$
        DECLARE entry shared_state."IdentityTokenCacheEntries"%ROWTYPE; stamp timestamptz;
        BEGIN
            SELECT * INTO entry FROM shared_state."IdentityTokenCacheEntries" WHERE environment=p_environment
                AND deployment=p_deployment AND digest=p_digest FOR UPDATE;
            stamp:=clock_timestamp();
            IF NOT FOUND OR entry.expires_at<=stamp THEN RETURN NULL; END IF;
            IF entry.sliding_ms IS NOT NULL THEN
                UPDATE shared_state."IdentityTokenCacheEntries" SET expires_at=least(entry.absolute_at,stamp+entry.sliding_ms*interval '1 millisecond')
                    WHERE environment=p_environment AND deployment=p_deployment AND digest=p_digest;
            END IF;
            RETURN entry.payload;
        END;
        $function$;

        INSERT INTO "WorkerSchedules" ("Name","WorkflowVersion","Status","OccurrenceId","AttemptToken","LeaseExpiresAt","NextRunAt")
            VALUES ('SharedStateRetention',1,'idle','00000000-0000-0000-0000-000000000000',
                '00000000-0000-0000-0000-000000000000','2000-01-01T00:00:00Z','2000-01-01T00:00:00Z');
        """;

    public const string Remove = """
        DELETE FROM "WorkerSchedules" WHERE "Name"='SharedStateRetention';
        DROP FUNCTION shared_state.identity_read(text,text,text);
        DROP FUNCTION shared_state.rate_cleanup(text,text,integer);
        DROP FUNCTION shared_state.billing_abandon(text,text,text,uuid);
        DROP FUNCTION shared_state.billing_publish(text,text,text,uuid,bytea,bigint);
        DROP FUNCTION shared_state.billing_read(text,text,text,uuid,bigint,boolean,integer);
        DROP FUNCTION shared_state.rate_acquire(text,text,text,integer,text,integer,bigint,integer,bigint,boolean);
        DROP TABLE shared_state."IdentityTokenCacheEntries";
        DROP TABLE shared_state."BillingReadCacheEntries";
        DROP TABLE shared_state."SharedRateLimitCounters";
        DROP TABLE shared_state."SharedRateLimitPartitions";
        DROP SCHEMA shared_state;
        """;
}
