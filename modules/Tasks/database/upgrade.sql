ALTER TABLE ticket_history DROP CONSTRAINT ticket_history_kind_check;
ALTER TABLE ticket_history ADD CONSTRAINT ticket_history_kind_check
    CHECK (kind IN ('created','status','assignee','comment','priority'));

CREATE INDEX tickets_active_references ON tickets USING gin (object_refs jsonb_path_ops)
    WHERE status IN ('new','in_progress');
