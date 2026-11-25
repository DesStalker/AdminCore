-- Client-only update; verify the existing ticket schema on the staging database.
SELECT id, revision, printer FROM tickets LIMIT 0;
SELECT ticket_id, kind FROM ticket_history LIMIT 0;
