# Decisions (append only)

Format: ID, Status, Context, Decision, Rejected, Supersedes, Reopen if. Entries V-001 to V-008 carry Daniel's
answers given in the sr-drawing-pack coordinator chat (2026-11-25; that repo's ADR-056 and later hold the
drawing-tool side). Where an older sparkCAD plan (internal-apps-platform `docs/spark_cad_design/PLAN.md`)
disagrees, these entries win.

## V-001: This fork is the sparkCAD vault, on the workstation-core template (2026-11-25, Daniel, D4a)
- Status: Accepted
- Context: The vault work for the drawing tool lives here; agents must build the agreed plan, not a fallback.
- Decision: Agents work in this repo on branches and PRs under the workstation-core layout (AGENTS.md router,
  DECISIONS, SPEC, STATE). `docs/SPEC.md` is the plan; deviations need Daniel's answer recorded here first.
- Rejected: only Daniel's sparkCAD sessions touch the fork.
- Supersedes: none.
- Reopen if: none.

## V-002: Every made item has a drawing; maker files are controlled like drawings (2026-11-25, Daniel)
- Status: Accepted
- Context: Spark Robotic cuts DXF on CNC laser, plasma and router tables, runs .nc files, and prints from
  sliced G-code.
- Decision: Every item we make has a drawing by default (reference, and to check the part). "Maker files" are
  any files used to make a part: DXF, .nc, G-code, sliced files. Not every item needs every file; the user
  picks the outputs per item. Only drawings are editable. Maker files made by other software are paired with
  their item and rev and go through the same approval as drawings, because they make parts.
- Rejected: maker files outside the vault; every item forced to carry every file type.
- Supersedes: none.
- Reopen if: none.

## V-003: Assemblies link their parts: contains and where used (2026-11-25, Daniel)
- Status: Accepted
- Context: Users need every part inside an assembly, and every assembly a part is used in.
- Decision: The drawing tool's hand-over JSON carries the BOM items. Every custom part and sub-assembly in an
  assembly, and the custom parts inside those sub-assemblies, is its own vault item with its own drawing and
  maker files. Only "contains" is stored (`item_relations`); "where used" is the same relation read
  backwards. Both queries work one level deep or as the full tree.
- Rejected: storing both directions.
- Supersedes: none.
- Reopen if: none.

## V-004: Part numbers come from the vault counter and are written into Fusion first (2026-11-25, Daniel, D1a)
- Status: Accepted
- Context: The drawing's title block and the BOM must carry the vault's number from the start; Fusion is where
  the BOM is made.
- Decision: A Fusion add-in button ("Get part numbers") asks the vault for the next numbers, by kind, for every
  custom component with a blank part number, and writes them into the Fusion components. The drawing and BOM
  read them from Fusion. On upload the vault accepts only numbers it issued and refuses duplicates. With the
  vault unreachable no number is issued; the drawing stays DRAFT and cannot be uploaded.
- Rejected: engineers type numbers by a rule (duplicates found late); the vault numbers at upload (drawing
  would not match).
- Supersedes: open conflict M of the sparkCAD plan (numbering).
- Reopen if: none.

## V-005: Part number format (2026-11-25, Daniel, C8a)
- Status: Accepted
- Context: One standard across everything made in-house, plus bought and customer parts.
- Decision: `PRT-####` part, `SUB-####` sub-assembly, `ASY-####` assembly, `CBL-####` cable, `WIR-####` wire,
  `MFR-####` purchased, `CUS-####` customer part; the outside number (maker or customer) is kept in a searchable
  field. One counter per kind is acceptable only if the vault never reuses a number.
- Rejected: one plain counter for everything.
- Supersedes: EasyPDM's prefix-plus-count default for Spark items.
- Reopen if: none.

## V-006: The editable drawing file is stored with every drawing (2026-11-25, Daniel, C7a)
- Status: Accepted
- Context: A PDF cannot be edited; Daniel's main concern is reopening a drawing later.
- Decision: Each drawing upload carries the drawing tool's editable drawing file beside its PDF and DXF. Editing
  a vault drawing: check out (lock), open in the drawing tool's editor with Fusion on the model, edit, check in
  (new version). PDF and DXF are exports of that file.
- Rejected: regenerating the drawing from scratch each time.
- Supersedes: none.
- Reopen if: none.

## V-007: Maker files are paired two ways and bound by fingerprint plus stamp (2026-11-25, Daniel, C9a, C4a)
- Status: Accepted
- Context: Maker files must always match their item's rev and change together with it.
- Decision: A maker file enters in the drawing tool's "Save to vault" window or later with "Add maker file" on an
  item and rev in the vault; same rules both ways. Each drawing and maker file records the fingerprint (sha256)
  of the STEP it was made from. The vault stamps G-code and .nc files with a comment line (item number, rev,
  fingerprint) and DXF files with a text note, so a loose file can be traced. A file uploaded against an old
  rev is refused.
- Rejected: fingerprint in the JSON only; vault-only pairing.
- Supersedes: none.
- Reopen if: a machine controller rejects the stamp comment line.

## V-008: A new child rev flags the parent; release is blocked until children are complete (2026-11-25, Daniel, C5a, C6a)
- Status: Accepted
- Context: Assemblies must not release with missing or stale child documents.
- Decision: When a child gets a new rev or a new STEP fingerprint, its old drawing and maker files are marked
  stale and every parent is flagged "review needed"; parents are never re-revved automatically. An assembly
  cannot be released until every custom child, all the way down, has its drawing and needed maker files with
  matching fingerprints.
- Rejected: parent follows the latest child; warn-only release check.
- Supersedes: none.
- Reopen if: none.

## V-009: Revs follow the model (2026-11-25, from sr-drawing-pack ADR-011)
- Status: Proposed (Daniel to confirm, D5)
- Context: The drawing tool's rev rules (letters skip I, L, O, Q; AA after Z; drawing-only fixes add a decimal,
  C to C.01) differ from EasyPDM's plain A, B, C.
- Decision: pending D5.
- Rejected: none yet.
- Supersedes: none.
- Reopen if: Daniel answers D5.

## V-010: Rev format follows the drawing tool (2026-11-25, Daniel, D5a)
- Status: Accepted
- Context: Model and drawing revs must match; EasyPDM labels revs plain A, B, C.
- Decision: Rev letters skip I, L, O and Q and continue AA, AB after Z. A drawing-only change that does not affect
  fit, form or function adds a decimal (C to C.01, C.02); a model change bumps the letter and resets the decimal
  (sr-drawing-pack ADR-011). The vault labels revs this way.
- Rejected: EasyPDM's plain A, B, C.
- Supersedes: V-009 (proposed).
- Reopen if: none.

## V-011: Who may approve (2026-11-25, Daniel, D6a)
- Status: Accepted
- Context: Branch `spark/admin-only-release` lets only admins release; Daniel's rule is broader.
- Decision: Anyone who did not make the change may approve. System admins and app owners may approve their own.
- Rejected: admins only (`spark/admin-only-release`).
- Supersedes: open conflict L of the sparkCAD plan.
- Reopen if: none.

## V-012: Only controlled files live in the vault (2026-11-25, Daniel, D7)
- Status: Accepted
- Context: Bought (off-the-shelf) and customer parts are not made here, so their files cannot be controlled. The
  live Fusion models stay in the Fusion hub as "living" or "prototype" files.
- Decision: Vault items exist only for parts, sub-assemblies, assemblies, cables and wires we make. Bought and
  customer parts get no vault item and no drawing; they appear only as BOM rows of the assemblies that use them,
  with their maker or customer number. Fusion models are not stored in the vault.
- Rejected: vault items for bought or customer parts.
- Supersedes: the MFR and CUS kinds of V-005; open item P of the sparkCAD plan.
- Reopen if: none.

## V-013: The generated STEP is stored with the drawing, for viewing (2026-11-25, Daniel, D8)
- Status: Accepted
- Context: "Make drawing" exports a STEP from Fusion to draw the views from.
- Decision: That STEP is uploaded with the drawing and stored for viewing only (3D preview, reference). It is a
  snapshot, never the model of record: the live model stays in the Fusion hub (V-012), and every new export
  replaces the stored STEP of that rev's package. Its sha256 is the fingerprint of V-007.
- Rejected: no STEP in the vault.
- Supersedes: none.
- Reopen if: none.

## V-014: Upstream EasyPDM 0.10.1 merged once, on Daniel's say (2026-11-30, Daniel, F6a)
- Status: Accepted
- Context: The fork split from upstream at 74c2d43; upstream PR #4 (pawelcel/EasyPDM, 0.10.1) carries 202
  commits of fixes and features, and the gap grows the longer it waits.
- Decision: Upstream 0.10.1 is merged into the fork as a real merge (upstream history kept). The fork's vault
  part-number migration is renumbered `087_part_numbers.sql` because upstream took 060 and runs to 086. The
  hard-fork rule otherwise stands: later upstream changes come in only on Daniel's say, case by case.
- Rejected: staying on the 74c2d43 base; pulling upstream as a matter of routine.
- Supersedes: none.
- Reopen if: Daniel asks for another upstream merge.

## V-015: The internal apps platform is the vault's front door; the vault takes finished designs only (2026-11-30, Daniel)
- Status: Accepted
- Context: Upstream 0.10 adds people on projects, assembly assignees and a "My work" progress page.
- Decision: The internal apps platform (IAP) is the front door to the vault and already uses Google sign-in.
  The vault takes finished designs only, so upstream's people-assignment and "My work" features are not used by
  sparkCAD and nothing is built on them. Documents live in a separate IAP module, not in the vault.
- Rejected: tracking design work or documents in the vault.
- Supersedes: none.
- Reopen if: none.

## V-016: Upstream's "only admins can release" switch stays available, default off (2026-11-30, Daniel)
- Status: Accepted
- Context: Upstream adds a Settings switch (`system_state.release_admin_only`, migration 060) that lets only
  administrators release; Daniel has similar rules in IAP. Upstream also adds `catalogs_admin_only`.
- Decision: The switch is kept available and left at its default (off); Daniel may turn it on later in
  Settings. No migration or seed turns it on. V-011 still stands: anyone who did not make the change may
  approve, and admins may approve their own. `catalogs_admin_only` also stays at its default (off).
- Rejected: turning the switch on for sparkCAD now; removing the switch.
- Supersedes: none.
- Reopen if: Daniel turns the switch on, or asks for it to be on by default.

## V-017: The web app numbers items too; the kind is picked from the file (2026-11-30, Daniel, D9a)
- Status: Accepted
- Context: Items created in the vault's web app (not from Fusion) showed EasyPDM's old numbers.
- Decision: Creating a made item in the web app takes the next vault number (V-004, V-005). The kind is picked
  automatically from the uploaded file type and shown for the user to change, because one file type can mean
  either a part or an assembly (a DXF or a PDF). Every file type agreed so far (drawing PDF, DXF, STEP,
  editable drawing file, .nc, G-code, sliced files) stays allowed; keep the rule simple and flexible.
- Rejected: web-made items stay unnumbered until Fusion numbers them.
- Supersedes: none.
- Reopen if: D10 (must the kind match the item type) is answered.

## V-018: V-011 is its own approval check; the admin switch is an extra option (2026-11-30, coordinator, D13a)
- Status: Accepted
- Context: With upstream's "only admins can release" switch off, plain EasyPDM lets the author release their
  own change, which V-011 forbids.
- Decision: When V8 is built, V-011 is enforced as its own check that always applies (anyone who did not make
  the change approves; admins may approve their own). Upstream's admin switch (V-016) stays an extra option on
  top. Taken as the one real choice (it is what V-011 and V-016 already say).
- Rejected: deciding later.
- Supersedes: none.
- Reopen if: Daniel turns the admin switch on (V-016).

## V-019: Answers of 2026-12-01 (Daniel: G6a, G7, D10a, G1a, G2a, G3a, G4a, G5a)
- Status: Accepted
- Context: Questions from docs/RESEARCH-IAP.md and the coordinator chat.
- Decision:
  - G6a: this fork is the sparkCAD vault (V-001 stands). The IAP sparkCAD notes that call EasyPDM "only a
    reference" are the side to update; that change is made in the IAP repo by Daniel's sparkCAD session.
  - G7: the repo stays public for now; Daniel plans to move it into the Spark Robotic IAP repo, which is
    private.
  - D10a: a number's kind must match the item type (PRT, CBL, WIR for parts; SUB, ASY for assemblies); a
    mismatch is refused.
  - G1a: V-005 stays (PRT / SUB / ASY / CBL / WIR-####).
  - G2a: the vault is the only number counter; the IAP draft's own counter is never used; IAP pages read the
    vault.
  - G3a: keep every released rev's files; revisit if storage size becomes a concern.
  - G4a: sign-in option A now (engineers keep a vault login; shop staff read released files through an IAP
    page with a shared service account), option B (one Google sign-in through IAP) later.
  - G5a: cables get a `.harness` file role. G-code, .nc, DXF and sliced files are maker-file roles already
    (V-002, V-007, SPEC V3); `.harness` and the drawing tool's AP242 STEP copy (`step_ap242`) are added the
    same way.
- Rejected: EasyPDM as reference only; EasyPDM's one shared counter; keeping only the newest files; option B now.
- Supersedes: open questions D10, G1 to G6 of 2026-11-30.
- Reopen if: storage size becomes a concern (G3); the repo moves into the IAP (G7).

## V-020: The vault is built in the IAP SparkCAD module; this fork is reference only (2026-12-02, Daniel, N3a)
- Status: Accepted. Recorded here by the project coordinator thread (reconcile of 2026-12-02 pushes).
- Context: V-019 G6a (2026-12-01) kept this fork as the vault. On 2026-12-02 Daniel answered N3a in the Spark
  Robotic project chat: the vault is built INTO the internal apps platform's SparkCAD module, reusing the SparkPDM
  workflow; EasyPDM is a reference only. The IAP side already carries the V1-V8 build list over as behaviours to
  rebuild in TypeScript (internal-apps-platform branch `Dan_SparkCAD-Module`, `docs/spark_cad_design/PLAN.md`,
  "Vault build list carried over from the EasyPDM fork", commit 4fa535e). Newer answers win (Daniel, 2026-12-01).
- Decision:
  - No new vault milestones are built in this repo. SPEC V1-V8, V-001 to V-019 and the V2 package-upload code stay as
    the design reference the IAP build copies behaviour from (not code). The add-in keeps the same hand-over contract
    (sr-drawing-pack `docs/engine/handover-schema.md`).
  - The urgent 3D-printed / laser-cut parts item (BACKLOG 2026-12-02, H1) is built in IAP SparkCAD, on top of
    SparkCAD pass 1 (IAP PR #168, already on `dev`), not here.
  - Maker files follow sr-drawing-pack ADR-087: CO2 laser, fiber deck and engraver = DXF; router = `.nc` / `.gcode`;
    tube laser = STEP; 3D print = STEP + sliced file / gcode (no STL). `.nc` is not a laser file.
- Rejected: V-019 G6a (this fork as the vault).
- Supersedes: V-019 G6a; V-001 where it names this fork as the vault. The rest of V-019 (G1a, G2a, G3a, G5a, D10a)
  carries over to the IAP build as behaviour.
- Reopen if: Daniel moves the vault back here.

## V-021: This fork is not reference only (2026-12-04, Daniel)
- Status: Accepted
- Context: V-020 (2026-12-02, N3a, recorded by another thread) made this fork a design reference only, with the
  vault rebuilt in IAP SparkCAD. On 2026-12-04 Daniel said: "Easy pdm is not reference only." Earlier (2026-12-01,
  V-019 G7) he said he plans to move this repo into the Spark Robotic IAP repo.
- Decision: V-020's "reference only" is withdrawn. This fork's code is part of the sparkCAD system again. How it
  joins the IAP (its own service behind the IAP front door, moved into the IAP repo, or another way) is open:
  question P1 in the SR Drawing Pack project chat. Until P1 is answered, no new vault code is built here or in IAP
  SparkCAD that assumes either answer.
- Rejected: reference only (V-020).
- Supersedes: V-020's "reference only" and "no new vault milestones here" lines; the rest of V-020 (maker-file
  types per sr-drawing-pack ADR-087, the urgent printed/laser item living in IAP SparkCAD) stands until P1.
- Reopen if: Daniel answers P1.

## V-022: The IAP sparkCAD vault stays the one vault; this fork's tests and code are reused where they help (2026-12-08, Daniel, S6a)
- Status: Accepted
- Context: V-021 (2026-12-04) withdrew "reference only" and left open how this fork joins the IAP (P1 in the SR Drawing
  Pack project chat; merge plan in sr-drawing-pack `docs/RESEARCH.md`, 2026-12-04). Since then the IAP built the
  sparkCAD workflow, approvals and part types on staging (migrations 0204 to 0207). Daniel answered S6 on 2026-12-08.
- Decision: the IAP sparkCAD vault is the one vault, with one part-number counter (J2a). This fork is not run as a
  second service. Its code is used where it helps: the `EasyPDM.Api.Tests` cases become the checklist for the IAP's
  SQL and unit tests, and pieces are ported to the IAP stack (TypeScript, Supabase) as needed. The fork is archived
  once nothing more is taken from it.
- Rejected: this fork as its own service behind the IAP front door (S6b); its code moved into the IAP repo as a
  reference folder (S6c).
- Supersedes: V-021's open question (P1) and its "nothing new is built until P1" hold. Matches sr-drawing-pack
  ADR-102.
- Reopen if: none.

## V-023: Spark-Robotic owns every shipping repo at release (2026-12-08, Daniel)
- Status: Accepted (rule)
- Context: Daniel, 2026-12-08: "each will have to be spark robotic owned repos when it's time." This fork lives under
  research655 and is to be archived once nothing more is taken from it (V-022).
- Decision: if any part of this fork is still kept or shipped at the SparkCAD release gate, it is transferred to the
  Spark-Robotic GitHub organization first. If nothing from it ships, it is archived as V-022 says. Matches
  sr-drawing-pack ADR-106.
- Rejected: shipping from a repo under a personal account.
- Reopen if: none.
