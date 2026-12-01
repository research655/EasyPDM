-- sparkCAD V2 package upload (docs/SPEC.md V2; docs/DECISIONS.md V-003, V-006, V-012, V-013).
-- The drawing tool's package (hand-over JSON plus files by role) is stored on one made item:
--   items.step_sha256         the fingerprint of the STEP the package was made from (V-007)
--   item_attachments.package_role / made_from
--                             the role of a package file and the fingerprint it was made from;
--                             NULL on every attachment that did not come from a package
--   item_relations.from_package
--                             true on a "contains" link written by a package, so a new package
--                             replaces those links without touching links made by hand
--   item_bom_rows             what the hand-over lists under an item that is not a "contains"
--                             link: bought and customer parts (V-012), and made children whose
--                             part number has no vault item yet (listed, never invented)
-- db/schema.sql carries the same statements for a fresh install, and MigrationRunner runs this
-- file once more there, so every statement must also succeed on a second run.

BEGIN;

ALTER TABLE items ADD COLUMN IF NOT EXISTS step_sha256 TEXT;

ALTER TABLE item_attachments ADD COLUMN IF NOT EXISTS package_role TEXT;
ALTER TABLE item_attachments ADD COLUMN IF NOT EXISTS made_from TEXT;
ALTER TABLE item_attachments DROP CONSTRAINT IF EXISTS item_attachments_package_role_check;
ALTER TABLE item_attachments ADD CONSTRAINT item_attachments_package_role_check CHECK (
    package_role IS NULL OR package_role IN (
        'handover', 'step', 'step_ap242', 'bom_json', 'drawing_pdf', 'drawing_dxf',
        'drawing_source', 'glb', 'parts_list', 'nc', 'gcode')
);

ALTER TABLE item_relations ADD COLUMN IF NOT EXISTS from_package BOOLEAN NOT NULL DEFAULT false;

CREATE TABLE IF NOT EXISTS item_bom_rows (
    id          UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    item_id     UUID NOT NULL REFERENCES items(id) ON DELETE CASCADE,
    position    INTEGER NOT NULL,
    part_number TEXT NOT NULL DEFAULT '',
    quantity    INTEGER NOT NULL CHECK (quantity >= 1),
    source      TEXT NOT NULL CHECK (source IN ('made', 'bought', 'customer')),
    description TEXT NOT NULL DEFAULT ''
);

CREATE INDEX IF NOT EXISTS item_bom_rows_item_idx ON item_bom_rows (item_id, position);

GRANT SELECT, INSERT, UPDATE, DELETE ON item_bom_rows TO CURRENT_USER;

COMMIT;
