-- sparkCAD: a part number's kind matches the item type (docs/DECISIONS.md V-019, D10a).
-- PRT, CBL and WIR go on parts; SUB and ASY on assemblies. A CHECK on items holds every writer
-- to it (web create, the Fusion add-in, V2 package upload), and it is checked after the
-- items_claim_part_number trigger, so a refused row also undoes that trigger's used_at stamp:
-- the number stays free.
-- db/schema.sql carries the same constraint for a fresh install, and MigrationRunner runs this
-- file once more there, so it must also succeed on a second run.

BEGIN;

ALTER TABLE items DROP CONSTRAINT IF EXISTS items_part_number_kind;
ALTER TABLE items ADD CONSTRAINT items_part_number_kind CHECK (
    part_number IS NULL
    OR (item_type = 'part' AND left(part_number, 3) IN ('PRT', 'CBL', 'WIR'))
    OR (item_type = 'assembly' AND left(part_number, 3) IN ('SUB', 'ASY'))
);

COMMIT;
