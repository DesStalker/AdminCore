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
