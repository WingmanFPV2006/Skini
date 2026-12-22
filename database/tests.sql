-- Integration tests. Use a dedicated test database, never a production database.
-- All fixtures and temporary helpers are rolled back.
\set ON_ERROR_STOP on
\encoding UTF8
BEGIN;
SET LOCAL search_path = skini, pg_catalog;

CREATE FUNCTION pg_temp.assert_true(p_condition boolean, p_label text) RETURNS void
LANGUAGE plpgsql AS $$
BEGIN
    IF p_condition IS DISTINCT FROM true THEN
        RAISE EXCEPTION 'FAIL: %', p_label;
    END IF;
    RAISE NOTICE 'PASS: %', p_label;
END;
$$;

CREATE FUNCTION pg_temp.expect_error(p_sql text, p_state text, p_label text) RETURNS void
LANGUAGE plpgsql AS $$
BEGIN
    BEGIN
        EXECUTE p_sql;
        SET CONSTRAINTS ALL IMMEDIATE;
    EXCEPTION WHEN OTHERS THEN
        IF SQLSTATE = p_state THEN
            RAISE NOTICE 'PASS: %', p_label;
            RETURN;
        END IF;
        RAISE EXCEPTION 'FAIL: %, expected %, got %: %', p_label, p_state, SQLSTATE, SQLERRM;
    END;
    RAISE EXCEPTION 'FAIL: %, expected an error %', p_label, p_state;
END;
$$;

DO $$
DECLARE
    v_owner bigint;
    v_member bigint;
    v_text bigint;
    v_file bigint;
    v_expired bigint;
    v_link bigint;
    v_session bigint;
    v_hash bytea := decode(repeat('ab', 32), 'hex');
    v_key uuid := 'a5bb1648-2ba1-4ad5-a7df-4f0a9e74a934';
BEGIN
    INSERT INTO app_user(login, display_name, password_hash, role)
    VALUES ('test_owner', 'Test owner', repeat('test-only-', 8), 'admin') RETURNING user_id INTO v_owner;
    INSERT INTO app_user(login, display_name, password_hash)
    VALUES ('test_member', 'Test member', repeat('test-only-', 8)) RETURNING user_id INTO v_member;

    INSERT INTO entry(owner_id, kind, body) VALUES (v_owner, 'text', 'Hello from phone')
        RETURNING entry_id INTO v_text;
    INSERT INTO entry(owner_id, kind, body) VALUES (v_member, 'link', 'https://example.org/a?b=1')
        RETURNING entry_id INTO v_link;
    INSERT INTO entry(owner_id, kind, title) VALUES (v_owner, 'file', 'Lecture')
        RETURNING entry_id INTO v_file;
    INSERT INTO attachment(entry_id, storage_key, original_name, size_bytes, sha256)
    VALUES (v_file, v_key, 'lecture.pdf', 1024, v_hash);
    INSERT INTO entry(owner_id, kind, body, created_at, expires_at)
    VALUES (v_owner, 'text', 'Expired', statement_timestamp() - interval '2 hours',
        statement_timestamp() - interval '1 hour') RETURNING entry_id INTO v_expired;
    INSERT INTO auth_session(user_id, token_hash, expires_at)
    VALUES (v_owner, v_hash, statement_timestamp() + interval '30 days')
        RETURNING session_id INTO v_session;
    SET CONSTRAINTS ALL IMMEDIATE;
    SET CONSTRAINTS ALL DEFERRED;

    PERFORM pg_temp.assert_true((SELECT role = 'member' FROM app_user WHERE user_id = v_member), 'default member role');
    PERFORM pg_temp.assert_true((SELECT count(*) = 3 FROM active_entry WHERE owner_id IN (v_owner, v_member)), 'expired entry hidden before cleanup');
    PERFORM pg_temp.assert_true((SELECT EXISTS(SELECT 1 FROM active_entry WHERE entry_id = v_file)), 'file entry with metadata accepted');
    PERFORM pg_temp.assert_true((SELECT tracked_file_bytes >= 1024 FROM storage_usage), 'storage usage accounts for files');

    PERFORM pg_temp.expect_error($q$INSERT INTO app_user(login,display_name,password_hash)
        VALUES ('test_owner','Duplicate',repeat('x',30))$q$, '23505', 'duplicate login');
    PERFORM pg_temp.expect_error($q$INSERT INTO app_user(login,display_name,password_hash)
        VALUES ('UPPERCASE','Bad',repeat('x',30))$q$, '23514', 'noncanonical login');
    PERFORM pg_temp.expect_error($q$INSERT INTO app_user(login,display_name,password_hash,role)
        VALUES ('test_badrole','Bad',repeat('x',30),'root')$q$, '23514', 'unknown role');
    PERFORM pg_temp.expect_error($q$INSERT INTO entry(owner_id,kind,body) VALUES (-1,'text','x')$q$,
        '23503', 'unknown owner');
    PERFORM pg_temp.expect_error(format('INSERT INTO entry(owner_id,kind,body) VALUES (%s,''text'',NULL)',v_owner),
        '23514', 'NULL text cannot pass CHECK');
    PERFORM pg_temp.expect_error(format('INSERT INTO entry(owner_id,kind,body) VALUES (%s,''text'',''  '')',v_owner),
        '23514', 'empty text');
    PERFORM pg_temp.expect_error(format('INSERT INTO entry(owner_id,kind,body) VALUES (%s,''text'',repeat(''x'',65537))',v_owner),
        '23514', 'text exceeds 64 KiB');
    PERFORM pg_temp.expect_error(format('INSERT INTO entry(owner_id,kind,body) VALUES (%s,''link'',''javascript:alert(1)'')',v_owner),
        '23514', 'unsafe link scheme');
    PERFORM pg_temp.expect_error(format('INSERT INTO entry(owner_id,kind,body) VALUES (%s,''file'',''bad payload'')',v_owner),
        '23514', 'file cannot contain text payload');
    PERFORM pg_temp.expect_error(format('INSERT INTO entry(owner_id,kind,body,expires_at) VALUES (%s,''text'',''x'',statement_timestamp())',v_owner),
        '23514', 'invalid expiration');
    PERFORM pg_temp.expect_error(format('INSERT INTO entry(owner_id,kind) VALUES (%s,''file'')',v_owner),
        '23514', 'file requires attachment at commit');
    PERFORM pg_temp.expect_error(format('INSERT INTO attachment(entry_id,storage_key,original_name,size_bytes,sha256) VALUES (%s,''1ca66ed3-92ef-49a6-87f2-87f708841bfd'',''bad.txt'',1,decode(repeat(''aa'',32),''hex''))',v_text),
        '23514', 'text cannot have attachment');
    PERFORM pg_temp.expect_error(format('UPDATE entry SET kind=''text'',body=''changed'' WHERE entry_id=%s',v_file),
        '23514', 'entry kind is immutable');
    PERFORM pg_temp.expect_error(format('UPDATE entry SET owner_id=%s WHERE entry_id=%s',v_member,v_text),
        '23514', 'entry owner is immutable');
    PERFORM pg_temp.expect_error(format('UPDATE entry SET body=''changed'' WHERE entry_id=%s',v_text),
        '23514', 'entry content is immutable');
    PERFORM pg_temp.expect_error(format('UPDATE attachment SET size_bytes=104857601 WHERE entry_id=%s',v_file),
        '23514', 'file exceeds 100 MiB');
    PERFORM pg_temp.expect_error(format('UPDATE attachment SET size_bytes=-1 WHERE entry_id=%s',v_file),
        '23514', 'negative file size');
    PERFORM pg_temp.expect_error(format('DELETE FROM attachment WHERE entry_id=%s',v_file),
        '23514', 'attachment cannot be deleted without its entry');
    PERFORM pg_temp.expect_error(format('UPDATE attachment SET entry_id=%s WHERE entry_id=%s',v_text,v_file),
        '23514', 'attachment cannot move to a text entry');
    PERFORM pg_temp.expect_error(format('UPDATE entry SET deleted_at=statement_timestamp() WHERE entry_id=%s',v_text),
        '23514', 'incomplete deletion state');
    PERFORM pg_temp.expect_error(format('UPDATE entry SET deleted_at=statement_timestamp(),deletion_reason=''owner'',deleted_by=%s WHERE entry_id=%s',v_member,v_text),
        '23514', 'owner deletion identifies actual owner');
    PERFORM pg_temp.expect_error(format('UPDATE entry SET deleted_at=statement_timestamp(),deletion_reason=''expired'' WHERE entry_id=%s',v_text),
        '23514', 'cannot expire a permanent entry');
    PERFORM pg_temp.expect_error(format('INSERT INTO auth_session(user_id,token_hash,expires_at) VALUES (%s,decode(''aa'',''hex''),statement_timestamp()+interval ''1 day'')',v_owner),
        '23514', 'short token hash');
    PERFORM pg_temp.expect_error(format('INSERT INTO auth_session(user_id,token_hash,expires_at) VALUES (%s,decode(repeat(''ab'',32),''hex''),statement_timestamp()+interval ''1 day'')',v_owner),
        '23505', 'duplicate session token hash');
    PERFORM pg_temp.expect_error(format('INSERT INTO auth_session(user_id,token_hash,expires_at) VALUES (%s,decode(repeat(''bc'',32),''hex''),statement_timestamp()-interval ''1 day'')',v_owner),
        '23514', 'invalid session expiry');
    PERFORM pg_temp.expect_error($q$INSERT INTO audit_event(event_code,details) VALUES ('login_failure','[]')$q$,
        '23514', 'audit details must be an object');

    UPDATE auth_session SET revoked_at=statement_timestamp() WHERE session_id=v_session;
    PERFORM pg_temp.assert_true((SELECT revoked_at IS NOT NULL FROM auth_session WHERE session_id=v_session), 'session revocation stored');
    UPDATE entry SET deleted_at=statement_timestamp(), deletion_reason='owner', deleted_by=v_owner WHERE entry_id=v_text;
    PERFORM pg_temp.assert_true(NOT EXISTS(SELECT 1 FROM active_entry WHERE entry_id=v_text), 'manual deletion hides entry');
    PERFORM pg_temp.expect_error(format('UPDATE entry SET deleted_at=NULL,deletion_reason=NULL,deleted_by=NULL WHERE entry_id=%s',v_text),
        '23514', 'deleted entry cannot be restored');
    UPDATE entry SET deleted_at=statement_timestamp(), deletion_reason='expired' WHERE entry_id=v_expired;
    UPDATE entry SET deleted_at=statement_timestamp(), deletion_reason='admin', deleted_by=v_owner WHERE entry_id=v_file;
    INSERT INTO audit_event(actor_id,subject_entry_id,event_code) VALUES(v_owner,v_file,'entry_purged');
    DELETE FROM entry WHERE entry_id=v_file; -- Worker must unlink disk file before this statement.
    SET CONSTRAINTS ALL IMMEDIATE;
    PERFORM pg_temp.assert_true(NOT EXISTS(SELECT 1 FROM attachment WHERE entry_id=v_file), 'purge cascades to metadata');
    PERFORM pg_temp.assert_true(EXISTS(SELECT 1 FROM audit_event WHERE subject_entry_id=v_file), 'audit history survives entry purge');
    PERFORM pg_temp.expect_error(format('DELETE FROM app_user WHERE user_id=%s',v_owner), '23503', 'referenced users cannot be removed');
    RAISE NOTICE 'All database integration checks passed. Fixtures will be rolled back.';
END;
$$;
ROLLBACK;
