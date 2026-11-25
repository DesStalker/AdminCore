CREATE TABLE printers (
    id text PRIMARY KEY,
    name text NOT NULL,
    location text NOT NULL DEFAULT '',
    source text NOT NULL CHECK (source IN ('ipp','simulator')),
    administrative_state text NOT NULL DEFAULT 'in_service'
      CHECK (administrative_state IN ('in_service','planned_downtime','unplanned_downtime','in_repair')),
    reason text NOT NULL DEFAULT '',
    expected_return_at timestamptz,
    observed_at timestamptz,
    received_at timestamptz,
    outcome text CHECK (outcome IN ('observed','unreachable','poll_error')),
    last_success_at timestamptz,
    last_success jsonb
);

CREATE TABLE state_history (
    event_id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    printer_id text NOT NULL REFERENCES printers(id),
    state text NOT NULL, reason text NOT NULL, expected_return_at timestamptz,
    actor text NOT NULL, changed_at timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX state_history_printer ON state_history(printer_id, event_id DESC);
