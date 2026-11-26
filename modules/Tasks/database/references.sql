CREATE INDEX IF NOT EXISTS tickets_status_priority_id ON tickets(status, priority, id DESC);

ALTER TABLE tickets ADD COLUMN object_refs jsonb NOT NULL DEFAULT '[]'::jsonb
    CHECK (jsonb_typeof(object_refs) = 'array');

-- The RC.1 data already contains an authoritative display snapshot. Migrate it
-- locally so even a disabled or removed provider keeps its historical label.
UPDATE tickets
SET object_refs = jsonb_build_array(jsonb_build_object(
    'moduleId', 'printers', 'entityType', 'printer', 'entityId', printer->>'id',
    'displayName', coalesce(nullif(printer->>'name',''), printer->>'id'),
    'subtitle', nullif(printer->>'location',''), 'typeName', 'Принтер'
))
WHERE printer IS NOT NULL AND printer <> 'null'::jsonb;
