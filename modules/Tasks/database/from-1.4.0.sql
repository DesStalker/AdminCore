-- The existing outbox already supports permission-selected events with NULL recipients.
SELECT id, kind, object_id, actor, recipients FROM ac_event_outbox LIMIT 0;
