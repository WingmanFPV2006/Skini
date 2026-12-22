-- Run as the test cluster administrator, after bootstrap.psql, in a TEST database.
\set ON_ERROR_STOP on
BEGIN;
SET LOCAL ROLE skini_app;
SET LOCAL search_path = skini, pg_catalog;
DO $$
DECLARE
    v_user bigint;
    v_entry bigint;
    v_file bigint;
    v_actor bigint;
BEGIN
    INSERT INTO app_user(login, display_name, password_hash)
    VALUES ('permission_test', 'Permission test', repeat('test-only-', 8))
    RETURNING user_id INTO v_user;
    INSERT INTO auth_session(user_id,token_hash,expires_at)
    VALUES(v_user,decode(repeat('ba',32),'hex'),statement_timestamp()+interval '1 day');
    INSERT INTO entry(owner_id,kind,body) VALUES(v_user,'text','Permission test')
    RETURNING entry_id INTO v_entry;
    INSERT INTO entry(owner_id,kind) VALUES(v_user,'file') RETURNING entry_id INTO v_file;
    INSERT INTO attachment(entry_id,storage_key,original_name,size_bytes,sha256)
    VALUES(v_file,'95328ae4-b58e-44d9-a2d9-f79a405af81e','test.txt',0,decode(repeat('aa',32),'hex'));
    INSERT INTO audit_event(actor_id,event_code) VALUES(v_user,'login_success');
    SET CONSTRAINTS ALL IMMEDIATE;
    IF NOT EXISTS(SELECT 1 FROM active_entry WHERE entry_id=v_file) THEN
        RAISE EXCEPTION 'Runtime role cannot see a valid file entry';
    END IF;
    RAISE NOTICE 'PASS: runtime user/session/entry/file/audit writes and deferred triggers';
    PERFORM tracked_file_bytes FROM storage_usage;
    RAISE NOTICE 'PASS: runtime views and storage usage';

    BEGIN
        CREATE TABLE skini.forbidden_table(id integer);
        RAISE EXCEPTION 'Runtime role unexpectedly has DDL rights';
    EXCEPTION WHEN insufficient_privilege THEN
        RAISE NOTICE 'PASS: runtime cannot create schema objects';
    END;
    BEGIN
        DELETE FROM app_user WHERE user_id=v_user;
        RAISE EXCEPTION 'Runtime role unexpectedly can delete accounts';
    EXCEPTION WHEN insufficient_privilege THEN
        RAISE NOTICE 'PASS: runtime cannot physically delete accounts';
    END;
    BEGIN
        UPDATE attachment SET original_name='changed' WHERE entry_id=v_file;
        RAISE EXCEPTION 'Runtime role unexpectedly can edit file metadata';
    EXCEPTION WHEN insufficient_privilege THEN
        RAISE NOTICE 'PASS: runtime cannot edit file metadata';
    END;
    BEGIN
        UPDATE audit_event SET details='{}';
        RAISE EXCEPTION 'Runtime role unexpectedly can edit audit records';
    EXCEPTION WHEN insufficient_privilege THEN
        RAISE NOTICE 'PASS: runtime cannot edit existing audit records';
    END;
    UPDATE entry SET deleted_at=statement_timestamp(),deletion_reason='owner',deleted_by=v_user
    WHERE entry_id=v_file;
    DELETE FROM entry WHERE entry_id=v_file;
    SET CONSTRAINTS ALL IMMEDIATE;
    RAISE NOTICE 'PASS: runtime soft deletion and purge cascade';
END;
$$;
ROLLBACK;
