-- Run as skini_owner, after schema.sql. The backend is the authorization boundary.
GRANT USAGE ON SCHEMA skini TO skini_app;
GRANT SELECT, INSERT, UPDATE ON skini.app_user TO skini_app;
GRANT SELECT, INSERT, UPDATE, DELETE ON skini.auth_session TO skini_app;
GRANT SELECT, INSERT, UPDATE, DELETE ON skini.entry TO skini_app;
GRANT SELECT, INSERT, DELETE ON skini.attachment TO skini_app;
GRANT SELECT, INSERT, DELETE ON skini.audit_event TO skini_app;
GRANT SELECT ON skini.active_entry, skini.storage_usage TO skini_app;
GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA skini TO skini_app;
REVOKE EXECUTE ON ALL FUNCTIONS IN SCHEMA skini FROM PUBLIC;
GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA skini TO skini_app;
