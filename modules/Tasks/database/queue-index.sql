CREATE INDEX IF NOT EXISTS tickets_status_priority_id ON tickets(status, priority, id DESC);
