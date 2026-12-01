-- sparkCAD V1 part numbers (docs/SPEC.md, docs/DECISIONS.md V-004, V-005, V-012).
-- The vault issues PRT/SUB/ASY/CBL/WIR-#### numbers, one counter per kind, and never issues or
-- accepts one twice. These rules live in the database itself so every path that creates an
-- item (web create today, package upload in V2) is held to them without repeating them.

BEGIN;

-- One counter per kind. last_number is the highest number already handed out; it only grows,
-- and the CHECK keeps it inside four digits, so a fifth digit can never be issued.
CREATE TABLE IF NOT EXISTS part_number_counters (
    kind        TEXT PRIMARY KEY CHECK (kind IN ('PRT', 'SUB', 'ASY', 'CBL', 'WIR')),
    last_number INTEGER NOT NULL DEFAULT 0 CHECK (last_number BETWEEN 0 AND 9999)
);

INSERT INTO part_number_counters (kind) VALUES ('PRT'), ('SUB'), ('ASY'), ('CBL'), ('WIR')
ON CONFLICT (kind) DO NOTHING;

GRANT SELECT, UPDATE ON part_number_counters TO CURRENT_USER;

-- Every number the vault has issued, with who reserved it and when. Rows are never deleted:
-- the row is what makes a number "issued". reserved_by_name keeps the name readable after the
-- user account is gone. used_at is set once, when an item takes the number, and never cleared,
-- so deleting that item does not free the number.
CREATE TABLE IF NOT EXISTS part_numbers (
    part_number      TEXT PRIMARY KEY,
    kind             TEXT NOT NULL REFERENCES part_number_counters(kind),
    number           INTEGER NOT NULL CHECK (number BETWEEN 1 AND 9999),
    reserved_by      UUID REFERENCES users(id) ON DELETE SET NULL,
    reserved_by_name TEXT NOT NULL,
    reserved_at      TIMESTAMPTZ NOT NULL DEFAULT now(),
    used_at          TIMESTAMPTZ,
    UNIQUE (kind, number),
    CHECK (part_number = kind || '-' || lpad(number::text, 4, '0'))
);

GRANT SELECT, INSERT, UPDATE ON part_numbers TO CURRENT_USER;

-- The item's vault number. The foreign key refuses a number the vault did not issue, the
-- unique constraint refuses a second live item with it, and the trigger below refuses a number
-- that was ever used before (also by an item since deleted).
ALTER TABLE items ADD COLUMN IF NOT EXISTS part_number TEXT
    CONSTRAINT items_part_number_issued REFERENCES part_numbers(part_number);
-- db/schema.sql already carries all of this for a fresh install, and MigrationRunner runs this
-- file once more there, so every statement here must also succeed on a second run.
ALTER TABLE items DROP CONSTRAINT IF EXISTS items_part_number_unique;
ALTER TABLE items ADD CONSTRAINT items_part_number_unique UNIQUE (part_number);
ALTER TABLE items DROP CONSTRAINT IF EXISTS items_part_number_made_item;
ALTER TABLE items ADD CONSTRAINT items_part_number_made_item
    CHECK (part_number IS NULL OR item_type IN ('part', 'assembly'));

CREATE OR REPLACE FUNCTION claim_part_number() RETURNS trigger AS $$
BEGIN
    IF NEW.part_number IS NULL THEN
        RETURN NEW;
    END IF;
    IF TG_OP = 'UPDATE' AND NEW.part_number IS NOT DISTINCT FROM OLD.part_number THEN
        RETURN NEW;
    END IF;

    UPDATE part_numbers SET used_at = now()
    WHERE part_number = NEW.part_number AND used_at IS NULL;

    IF NOT FOUND THEN
        IF EXISTS (SELECT 1 FROM part_numbers WHERE part_number = NEW.part_number) THEN
            RAISE EXCEPTION 'Part number % is already used.', NEW.part_number
                USING ERRCODE = 'unique_violation', CONSTRAINT = 'items_part_number_used';
        ELSE
            RAISE EXCEPTION 'Part number % was not issued by the vault.', NEW.part_number
                USING ERRCODE = 'foreign_key_violation', CONSTRAINT = 'items_part_number_issued';
        END IF;
    END IF;

    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

DROP TRIGGER IF EXISTS items_claim_part_number ON items;
CREATE TRIGGER items_claim_part_number
    BEFORE INSERT OR UPDATE OF part_number ON items
    FOR EACH ROW EXECUTE FUNCTION claim_part_number();

COMMIT;
