CREATE TABLE tickets (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    description text NOT NULL CHECK (char_length(description) BETWEEN 1 AND 8000),
    priority text NOT NULL CHECK (priority IN ('low','normal','high')),
    status text NOT NULL DEFAULT 'new' CHECK (status IN ('new','in_progress','completed')),
    author_login text NOT NULL,
    author_name text,
    author_profile jsonb NOT NULL,
    object_refs jsonb NOT NULL DEFAULT '[]'::jsonb CHECK (jsonb_typeof(object_refs) = 'array'),
    assignee text,
    revision bigint NOT NULL DEFAULT 1,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX tickets_author_id ON tickets(author_login, id DESC);
CREATE INDEX tickets_status_priority_id ON tickets(status, priority, id DESC);
CREATE TABLE ticket_history (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    ticket_id bigint NOT NULL REFERENCES tickets(id),
    kind text NOT NULL CHECK (kind IN ('created','status','assignee','comment','priority')),
    actor_login text NOT NULL,
    actor_name text,
    before_value text,
    after_value text,
    at timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ticket_history_ticket_id ON ticket_history(ticket_id, id);

CREATE INDEX tickets_active_references ON tickets USING gin (object_refs jsonb_path_ops)
    WHERE status IN ('new','in_progress');
