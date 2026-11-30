CREATE TABLE inbox_settings (
    username text PRIMARY KEY,
    windows_mode text NOT NULL DEFAULT 'personal-critical'
        CHECK (windows_mode IN ('all','personal-critical','personal','critical','off'))
);
CREATE TABLE inbox_categories (
    username text NOT NULL, source text NOT NULL, kind text NOT NULL, enabled boolean NOT NULL,
    PRIMARY KEY (username, source, kind)
);
CREATE TABLE inbox_messages (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(), recipient text NOT NULL, seq bigint NOT NULL,
    source text NOT NULL, installation uuid NOT NULL, event_id uuid NOT NULL, kind text NOT NULL,
    object_id text NOT NULL, actor text NOT NULL, title text NOT NULL, personal boolean NOT NULL,
    importance text NOT NULL, occurred_at timestamptz NOT NULL, read_at timestamptz,
    UNIQUE (recipient, installation, event_id), UNIQUE (recipient, seq)
);
