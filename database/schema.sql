-- Skini: initial PostgreSQL schema. Run once in an empty application database.
-- Files are stored on disk; PostgreSQL stores metadata only.
BEGIN;

CREATE SCHEMA skini;
REVOKE ALL ON SCHEMA skini FROM PUBLIC;
SET LOCAL search_path = skini, pg_catalog;

CREATE TABLE app_user (
    user_id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    login varchar(32) NOT NULL UNIQUE,
    display_name varchar(80) NOT NULL,
    password_hash varchar(512) NOT NULL,
    role varchar(10) NOT NULL DEFAULT 'member',
    is_active boolean NOT NULL DEFAULT true,
    created_at timestamptz NOT NULL DEFAULT statement_timestamp(),
    CONSTRAINT app_user_login_format CHECK (login ~ '^[a-z0-9][a-z0-9_.-]{2,31}$'),
    CONSTRAINT app_user_display_name CHECK (length(btrim(display_name)) > 0),
    CONSTRAINT app_user_password_hash CHECK (length(btrim(password_hash)) >= 20),
    CONSTRAINT app_user_role CHECK (role IN ('member', 'admin'))
);

CREATE TABLE auth_session (
    session_id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    user_id bigint NOT NULL REFERENCES app_user(user_id) ON DELETE RESTRICT,
    token_hash bytea NOT NULL UNIQUE,
    device_label varchar(120),
    created_at timestamptz NOT NULL DEFAULT statement_timestamp(),
    expires_at timestamptz NOT NULL,
    revoked_at timestamptz,
    CONSTRAINT auth_session_token_hash CHECK (octet_length(token_hash) = 32),
    CONSTRAINT auth_session_expiry CHECK (expires_at > created_at),
    CONSTRAINT auth_session_revocation CHECK (revoked_at IS NULL OR revoked_at >= created_at)
);

CREATE TABLE entry (
    entry_id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    owner_id bigint NOT NULL REFERENCES app_user(user_id) ON DELETE RESTRICT,
    kind varchar(4) NOT NULL,
    title varchar(120) NOT NULL DEFAULT '',
    body text,
    created_at timestamptz NOT NULL DEFAULT statement_timestamp(),
    expires_at timestamptz,
    deleted_at timestamptz,
    deletion_reason varchar(7),
    deleted_by bigint REFERENCES app_user(user_id) ON DELETE RESTRICT,
    CONSTRAINT entry_kind CHECK (kind IN ('text', 'link', 'file')),
    CONSTRAINT entry_payload CHECK (
        (kind = 'text' AND body IS NOT NULL
            AND length(btrim(body)) > 0 AND octet_length(body) <= 65536)
        OR (kind = 'link' AND body IS NOT NULL
            AND length(body) <= 4096 AND body ~ '^https?://[^[:space:]]+$')
        OR (kind = 'file' AND body IS NULL)
    ),
    CONSTRAINT entry_expiry CHECK (expires_at IS NULL OR expires_at > created_at),
    CONSTRAINT entry_deletion_time CHECK (deleted_at IS NULL OR deleted_at >= created_at),
    CONSTRAINT entry_deletion_state CHECK (
        (deleted_at IS NULL AND deletion_reason IS NULL AND deleted_by IS NULL)
        OR (deleted_at IS NOT NULL AND deletion_reason IS NOT NULL AND (
            (deletion_reason = 'expired' AND deleted_by IS NULL
                AND expires_at IS NOT NULL AND deleted_at >= expires_at)
            OR (deletion_reason = 'owner' AND deleted_by IS NOT NULL AND deleted_by = owner_id)
            OR (deletion_reason = 'admin' AND deleted_by IS NOT NULL)
        ))
    )
);

CREATE TABLE attachment (
    entry_id bigint PRIMARY KEY REFERENCES entry(entry_id) ON DELETE CASCADE,
    storage_key uuid NOT NULL UNIQUE,
    original_name varchar(255) NOT NULL,
    media_type varchar(127) NOT NULL DEFAULT 'application/octet-stream',
    size_bytes bigint NOT NULL,
    sha256 bytea NOT NULL,
    CONSTRAINT attachment_original_name CHECK (length(btrim(original_name)) > 0),
    CONSTRAINT attachment_media_type CHECK (length(btrim(media_type)) > 0),
    CONSTRAINT attachment_size CHECK (size_bytes BETWEEN 0 AND 104857600),
    CONSTRAINT attachment_sha256 CHECK (octet_length(sha256) = 32)
);

CREATE TABLE audit_event (
    event_id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    actor_id bigint REFERENCES app_user(user_id) ON DELETE RESTRICT,
    -- Historical reference, deliberately not an FK: entries are physically purged.
    subject_entry_id bigint,
    event_code varchar(32) NOT NULL,
    occurred_at timestamptz NOT NULL DEFAULT statement_timestamp(),
    details jsonb NOT NULL DEFAULT '{}'::jsonb,
    CONSTRAINT audit_event_subject CHECK (subject_entry_id IS NULL OR subject_entry_id > 0),
    CONSTRAINT audit_event_code CHECK (event_code IN (
        'login_success', 'login_failure', 'logout', 'sessions_revoked',
        'user_created', 'user_changed', 'user_deactivated', 'password_changed',
        'entry_created', 'entry_deleted', 'entry_expired', 'entry_purged',
        'cleanup_failed', 'upload_failed', 'backup_completed', 'backup_failed',
        'restore_completed'
    )),
    CONSTRAINT audit_event_details CHECK (
        jsonb_typeof(details) = 'object' AND octet_length(details::text) <= 8192
    )
);

CREATE INDEX auth_session_user_idx ON auth_session(user_id);
CREATE INDEX auth_session_expiry_idx ON auth_session(expires_at);
CREATE INDEX entry_feed_idx ON entry(created_at DESC, entry_id DESC)
    WHERE deleted_at IS NULL;
CREATE INDEX entry_owner_idx ON entry(owner_id);
CREATE INDEX entry_deleted_by_idx ON entry(deleted_by) WHERE deleted_by IS NOT NULL;
CREATE INDEX entry_expiry_idx ON entry(expires_at, entry_id)
    WHERE deleted_at IS NULL AND expires_at IS NOT NULL;
CREATE INDEX entry_cleanup_idx ON entry(deleted_at, entry_id) WHERE deleted_at IS NOT NULL;
CREATE INDEX audit_event_time_idx ON audit_event(occurred_at DESC, event_id DESC);
CREATE INDEX audit_event_actor_idx ON audit_event(actor_id) WHERE actor_id IS NOT NULL;

-- Content is immutable in version 1. Only the transition to deleted is allowed.
CREATE FUNCTION guard_entry_update() RETURNS trigger
LANGUAGE plpgsql SET search_path = pg_catalog, skini AS $$
BEGIN
    IF (NEW.entry_id, NEW.owner_id, NEW.kind, NEW.title, NEW.body,
        NEW.created_at, NEW.expires_at) IS DISTINCT FROM
       (OLD.entry_id, OLD.owner_id, OLD.kind, OLD.title, OLD.body,
        OLD.created_at, OLD.expires_at) THEN
        RAISE EXCEPTION 'Entry content and identity are immutable'
            USING ERRCODE = '23514';
    END IF;
    IF OLD.deleted_at IS NOT NULL AND NEW IS DISTINCT FROM OLD THEN
        RAISE EXCEPTION 'A deleted entry cannot be changed or restored'
            USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END;
$$;

CREATE TRIGGER entry_guard_update BEFORE UPDATE ON entry
FOR EACH ROW EXECUTE FUNCTION guard_entry_update();

-- CHECK cannot inspect another table. These deferred triggers enforce:
-- file entry <=> exactly one attachment; text/link entry <=> no attachment.
CREATE FUNCTION assert_entry_attachment(p_entry_id bigint) RETURNS void
LANGUAGE plpgsql SET search_path = pg_catalog, skini AS $$
DECLARE
    v_kind varchar(4);
    v_has_attachment boolean;
BEGIN
    SELECT kind INTO v_kind FROM skini.entry WHERE entry_id = p_entry_id;
    IF NOT FOUND THEN
        RETURN; -- Parent deletion has already cascaded to its attachment.
    END IF;
    SELECT EXISTS (SELECT 1 FROM skini.attachment WHERE entry_id = p_entry_id)
        INTO v_has_attachment;
    IF (v_kind = 'file') <> v_has_attachment THEN
        RAISE EXCEPTION 'Entry % has an invalid attachment for kind %', p_entry_id, v_kind
            USING ERRCODE = '23514';
    END IF;
END;
$$;

CREATE FUNCTION check_entry_attachment() RETURNS trigger
LANGUAGE plpgsql SET search_path = pg_catalog, skini AS $$
BEGIN
    IF TG_OP <> 'INSERT' THEN
        PERFORM skini.assert_entry_attachment(OLD.entry_id);
    END IF;
    IF TG_OP <> 'DELETE' THEN
        PERFORM skini.assert_entry_attachment(NEW.entry_id);
    END IF;
    RETURN NULL;
END;
$$;

CREATE CONSTRAINT TRIGGER entry_attachment_required
AFTER INSERT OR UPDATE ON entry DEFERRABLE INITIALLY DEFERRED
FOR EACH ROW EXECUTE FUNCTION check_entry_attachment();

CREATE CONSTRAINT TRIGGER attachment_entry_kind
AFTER INSERT OR UPDATE OR DELETE ON attachment DEFERRABLE INITIALLY DEFERRED
FOR EACH ROW EXECUTE FUNCTION check_entry_attachment();

-- Expiration affects reads immediately, even if the cleanup worker is stopped.
CREATE VIEW active_entry AS
SELECT * FROM entry
WHERE deleted_at IS NULL AND (expires_at IS NULL OR expires_at > statement_timestamp());

CREATE VIEW storage_usage AS
SELECT count(*) AS file_count, coalesce(sum(size_bytes), 0) AS tracked_file_bytes
FROM attachment;

COMMENT ON TABLE app_user IS 'Local accounts; deactivate instead of deleting';
COMMENT ON TABLE auth_session IS 'Device sessions; SHA-256 token hashes, never raw tokens';
COMMENT ON TABLE entry IS 'Shared feed; expired/deleted entries must not be served';
COMMENT ON TABLE attachment IS 'One disk file per file entry; no binary payload in PostgreSQL';
COMMENT ON TABLE audit_event IS 'Diagnostic events without passwords, tokens or entry contents';
COMMENT ON COLUMN attachment.storage_key IS 'Opaque application-generated UUID; resolve below UPLOAD_ROOT';
COMMENT ON VIEW active_entry IS 'Visibility filter only; application authentication is still required';
COMMENT ON VIEW storage_usage IS 'Includes soft-deleted files awaiting purge; excludes temp/orphan files';

COMMIT;
