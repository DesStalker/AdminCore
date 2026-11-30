CREATE TABLE ac_event_outbox (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    kind text NOT NULL,
    object_id text NOT NULL,
    actor text NOT NULL,
    recipients text[],
    occurred_at timestamptz NOT NULL DEFAULT now(),
    attempts int NOT NULL DEFAULT 0,
    next_attempt timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ac_event_outbox_due ON ac_event_outbox(next_attempt, occurred_at);

CREATE TABLE assignment_policy (
    singleton boolean PRIMARY KEY DEFAULT true CHECK (singleton),
    mode text NOT NULL DEFAULT 'manual',
    assignee text,
    revision bigint NOT NULL DEFAULT 1,
    CHECK ((mode='manual' AND assignee IS NULL) OR (mode='fixed' AND assignee IS NOT NULL))
);
INSERT INTO assignment_policy DEFAULT VALUES;
ALTER TABLE ticket_history DROP CONSTRAINT ticket_history_kind_check;
ALTER TABLE ticket_history ADD CONSTRAINT ticket_history_kind_check
    CHECK (kind IN ('created','status','assignee','auto_assignee','comment','priority'));
