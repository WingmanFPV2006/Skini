-- Reference queries, NOT a migration or a file to execute in its entirety.
-- :'name' / :name are psql parameter notation. In backend code, use bound
-- driver parameters instead of string interpolation. actor_id always comes
-- from a validated session, never from a request field.

-- 1. Resolve a session. Bind token_sha256_hex after hashing the cookie secret.
SELECT u.user_id, u.role, u.display_name
FROM skini.auth_session AS s
JOIN skini.app_user AS u ON u.user_id = s.user_id
WHERE s.token_hash = decode(:'token_sha256_hex', 'hex')
  AND s.revoked_at IS NULL AND s.expires_at > statement_timestamp()
  AND u.is_active;

-- 2. First feed page. Empty search/kind_filter means no restriction.
-- only_mine is a boolean. This uses literal substring search: % and _ are data.
SELECT e.entry_id, e.kind, e.title, e.body, e.created_at, e.expires_at,
       u.display_name, a.original_name, a.size_bytes
FROM skini.active_entry AS e
JOIN skini.app_user AS u ON u.user_id = e.owner_id
LEFT JOIN skini.attachment AS a ON a.entry_id = e.entry_id
WHERE (:'kind_filter' = '' OR e.kind = :'kind_filter')
  AND (NOT :'only_mine'::boolean OR e.owner_id = :'actor_id'::bigint)
  AND strpos(lower(concat_ws(' ', e.title, e.body, a.original_name)), lower(:'search')) > 0
ORDER BY e.created_at DESC, e.entry_id DESC
LIMIT 20;
-- For subsequent pages add, before ORDER BY:
-- AND (e.created_at, e.entry_id) < (:'cursor_time'::timestamptz, :'cursor_id'::bigint)

-- 3. A text/link entry and its event are committed together.
BEGIN;
WITH inserted AS (
    INSERT INTO skini.entry(owner_id, kind, title, body, expires_at)
    VALUES (:'actor_id'::bigint, :'kind', :'title', :'body',
            statement_timestamp() + interval '24 hours')
    RETURNING entry_id
)
INSERT INTO skini.audit_event(actor_id, subject_entry_id, event_code)
SELECT :'actor_id'::bigint, entry_id, 'entry_created' FROM inserted;
COMMIT;

-- 4. File publication, ONLY AFTER a complete disk file is in its final place.
-- Parameters size_bytes/sha256_hex come from the actual upload stream.
BEGIN;
WITH inserted AS (
    INSERT INTO skini.entry(owner_id, kind, title, expires_at)
    VALUES (:'actor_id'::bigint, 'file', :'title',
            statement_timestamp() + interval '24 hours')
    RETURNING entry_id
), attached AS (
    INSERT INTO skini.attachment(entry_id, storage_key, original_name, media_type, size_bytes, sha256)
    SELECT entry_id, :'storage_key'::uuid, :'original_name', :'media_type',
           :'size_bytes'::bigint, decode(:'sha256_hex', 'hex') FROM inserted
    RETURNING entry_id
)
INSERT INTO skini.audit_event(actor_id, subject_entry_id, event_code)
SELECT :'actor_id'::bigint, entry_id, 'entry_created' FROM attached;
COMMIT;

-- 5. Atomic authorized soft delete and audit. UPDATE locks the modified row.
-- If there is no returned row, backend resolves 403/404 via a separate lookup.
-- Repeating this statement cannot append a second successful deletion event.
BEGIN;
WITH removed AS (
    UPDATE skini.entry AS e
    SET deleted_at = statement_timestamp(),
        deletion_reason = CASE WHEN owner_id = :'actor_id'::bigint THEN 'owner' ELSE 'admin' END,
        deleted_by = :'actor_id'::bigint
    WHERE e.entry_id = :'entry_id'::bigint AND e.deleted_at IS NULL
      AND (e.expires_at IS NULL OR e.expires_at > statement_timestamp())
      AND EXISTS (SELECT 1 FROM skini.app_user AS u
          WHERE u.user_id = :'actor_id'::bigint AND u.is_active
            AND (u.role = 'admin' OR e.owner_id = u.user_id))
    RETURNING e.entry_id
)
INSERT INTO skini.audit_event(actor_id, subject_entry_id, event_code)
SELECT :'actor_id'::bigint, entry_id, 'entry_deleted' FROM removed;
COMMIT;

-- 6. Mark an expiry batch and record events. Run repeatedly until no rows remain.
BEGIN;
WITH batch AS (
    SELECT entry_id FROM skini.entry
    WHERE deleted_at IS NULL AND expires_at <= statement_timestamp()
    ORDER BY expires_at, entry_id
    LIMIT 50 FOR UPDATE SKIP LOCKED
), expired AS (
    UPDATE skini.entry AS e
    SET deleted_at = statement_timestamp(), deletion_reason = 'expired', deleted_by = NULL
    FROM batch WHERE e.entry_id = batch.entry_id
    RETURNING e.entry_id
)
INSERT INTO skini.audit_event(subject_entry_id, event_code)
SELECT entry_id, 'entry_expired' FROM expired;
COMMIT;

-- 7. Start a purge batch transaction. Keep these row locks while unlinking files.
BEGIN;
SELECT e.entry_id, a.storage_key
FROM skini.entry AS e
LEFT JOIN skini.attachment AS a ON a.entry_id = e.entry_id
WHERE e.deleted_at IS NOT NULL
ORDER BY e.deleted_at, e.entry_id
LIMIT 50 FOR UPDATE OF e SKIP LOCKED;
-- Backend safely unlinks each file; ENOENT counts as success.
-- For each successful item, execute a bound DELETE + event INSERT:
WITH purged AS (
    DELETE FROM skini.entry WHERE entry_id = :'entry_id'::bigint AND deleted_at IS NOT NULL
    RETURNING entry_id
)
INSERT INTO skini.audit_event(subject_entry_id, event_code)
SELECT entry_id, 'entry_purged' FROM purged;
COMMIT;

-- 8. Prevent a concurrent loss of the last admin. All role/activation changes
-- and the first-admin provisioning command must use this same transaction lock.
BEGIN;
SELECT pg_advisory_xact_lock(73031, 2);
SELECT count(*) AS active_admins FROM skini.app_user WHERE role = 'admin' AND is_active;
-- Backend checks the target and count, then updates or rejects the operation.
-- When deactivating/changing a password, revoke sessions in this transaction too.
-- UPDATE skini.auth_session SET revoked_at = statement_timestamp()
-- WHERE user_id = :'target_user_id'::bigint AND revoked_at IS NULL;
COMMIT;

-- Upload serialization is a session-level advisory lock, held on a dedicated
-- DB connection across streaming and publication. Always release in finally.
-- SELECT pg_try_advisory_lock(73031, 1); -- false -> HTTP 429
-- SELECT pg_advisory_unlock(73031, 1);
