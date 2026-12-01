# Research: plugging the sparkCAD vault into the Internal Apps Platform (IAP)

Research notes, not decisions. `docs/DECISIONS.md` and `docs/SPEC.md` still bind; every conflict below is a
question for Daniel (section 4). Written 2026-11-30, read-only on the IAP.

## 0. Sources and what was not verified

| Source | What was read |
|---|---|
| IAP `Dan_SparkCAD-Module` | local ref at `30819a3` (2026-11-10): `docs/spark_cad_design/*`, `apps/spark_cad/**`, `apps/spark_cad_files/**`, `infra/supabase/migrations/0170_scad_drawings.sql`, `0171_scad_sheet_rev.sql` |
| IAP `main` | `a80192a` (2026-11-23): `AGENTS.md`, `docs/DEPLOY.md`, `docs/FLAGS_CAD_AND_LEGACY.md`, migrations `0018_per_app_roles.sql`, `0031_spark_pdm.sql`, `0057_retire_the_global_admin_tier.sql`, `0177_mrp_bom_readiness.sql`, `infra/nginx/spark-apps-le.conf` |
| This fork, `main` | `0b3f787`: `docs/DECISIONS.md` (V-001..V-013), `docs/SPEC.md`, `TECHNICAL.md`, `db/schema.sql`, `db/migrations/029_item_number_prefix.sql`, `060_part_numbers.sql`, `EasyPDM.Api/ItemNumbering.cs`, `RevisionLabeling.cs`, `Endpoints/AuthEndpoints.cs`, `ItemEndpoints.cs`, `SettingsEndpoints.cs` |
| Upstream EasyPDM 0.10.1 | head of open PR #4 (`pawelcel/EasyPDM` `b91a27e`): `TECHNICAL.md`, `EasyPDM.Api/ReleasePolicy.cs`, `Endpoints/DeviceLoginEndpoints.cs`, `db/migrations/060_release_admin_only.sql`, `071_macro_tokens.sql` |

Not verified:
- Whether `Dan_SparkCAD-Module` moved after 2026-11-10. A fresh fetch failed from this session (repository not
  found), so the local ref was used.
- A research655 copy of the IAP or a separate sparkCAD repo. This session cannot list research655 repos or
  attach a second repo named `internal-apps-platform`.
- Which IAP number scheme Daniel means by "the simpler part-number scheme planned". Section 2 lists every
  scheme found in the IAP.
- Google sign-in config. `infra/supabase/docker-compose.yml` has the Google lines commented out, but
  `docs/DEPLOY.md` says people sign in with their personal `@sparkrobotic.com` Google login, so it is set
  somewhere not in git (not verified where).

## 1. What the IAP sparkCAD module already has

The current direction (`docs/spark_cad_design/PLAN.md`, "the only tracker"): EasyPDM is the vault; the IAP
`spark_cad` app becomes a view-and-print page for assemblers; nothing merges to `dev` until Daniel says the
module is verified.

| Piece | What exists | Path |
|---|---|---|
| App | `spark_cad`, route `/spark_cad/`, one screen (`VaultScreen`) behind `RequireAuth`; app key `spark_cad`. Parked "slice 1", never run or deployed | `apps/spark_cad/src/app/router.tsx`, `apps/spark_cad/AGENTS.md` |
| File service | `spark_cad_files`, route `/spark_cad_files/`, `127.0.0.1:8096`, own disk root `SCAD_VAULT_ROOT`; paths `drawings/<item>/<upload>.pdf`, `steps/<item>/<upload>.step`; checks the caller's Supabase JWT, then `scad_my_access` | `apps/spark_cad_files/AGENTS.md`, `src/auth.ts` |
| Tables | `scad_items` (`kind`, `seq`, `vault_id`, `fusion_part_number`, `description`, `hidden`) and `scad_uploads` (`rev_text`, `drawing_path`, `step_path`, `ready`) | `0171_scad_sheet_rev.sql` |
| Older tables (dropped by 0171) | `scad_releases` with states `draft`, `awaiting_approval`, `released`, `rejected`, `obsolete` and a vault-assigned rev | `0170_scad_drawings.sql` |
| Item kinds | `PRT`, `SUB`, `ASY`, `CBL`, `WIR` (database check) | `0170`, `0171`, `apps/spark_cad/src/features/vault/data/rules.ts` |
| Numbers | `KIND-####`, one counter per kind, 0001-9999, never reused; Fusion part number kept as a searchable field | same |
| Revs | slice 1: typed from the sheet, up to 16 characters, the vault never changes it. 0170 (dropped): A..Z skipping I, L, O, assigned at approval | `0171`, `0170` (`scad__next_rev`) |
| Statuses | slice 1 has none (only "ready" and "hidden"); newest ready upload is shown | `0171` |
| Files | one drawing PDF per upload plus optional STEP; old uploads kept as history | `0171` |
| Roles | per-app level on `app_memberships` for `spark_cad`: `guest` = View (newest drawing), `member` and `appadmin` = Upload (add, replace, hide). `superadmin` is admin of every app | `apps/spark_cad/src/features/vault/presentation/levels.ts`, `use-scad-role.ts`, `0018_per_app_roles.sql`, `0057_...sql` |
| Plan stages | 1 run EasyPDM tests; 2 approvals patch; 3 EasyPDM on a PC, manual Fusion PDF upload; 4 replace slice 1 with search/open/print/download of vault files; 5 Fusion add-in; 6 staging after Rob or Aljaz says yes | `PLAN.md` |
| EasyPDM work logged | branch `spark/admin-only-release` (`55b1e6b`): only an admin can set Released (128 tests passed); EasyPDM ran locally at port 5000 | `PLAN.md` log |
| Open conflicts L, M, N, P, Q | approval rule, numbering, PDF stamp, bought/customer parts, slice-1-first proposal | `PLAN.md` |

The documents module is separate: SparkPDM (`apps/spark_pdm`, `apps/spark_pdm_files`) stores documents only,
never CAD (`docs/FLAGS_CAD_AND_LEGACY.md`, root `AGENTS.md`).

## 2. Part-number schemes side by side

### Every scheme found

| Scheme | Rule | Where |
|---|---|---|
| (a1) IAP sparkCAD, slice 1 / old Decision 5 | `KIND-####`, kinds PRT/SUB/ASY/CBL/WIR, one counter per kind, rev not in the ID, label `ID . Rev B . release date` | IAP `0170`/`0171`, old `docs/spark_cad_design/DECISIONS.md` (`2cef499`) |
| (a2) IAP sparkCAD, PLAN 2026-11-09 | "v1 keeps EasyPDM's prefix plus count. Do not force `KIND-####` in v1." Proposal M adds MFR and CUS | IAP `PLAN.md` |
| (a3) IAP SparkPDM documents | `PRI-SEC-###` (two 3-letter codes + 3 digits, counter per pair, max 999), e.g. `SPK-SOP-001` | IAP `0031_spark_pdm.sql` |
| (a4) IAP Electrical Inventory parts | our number = the maker's part number; on a clash `<MPN>-<MAKER>`, then `-2`..`-99` | IAP `0177_mrp_bom_readiness.sql` (`mrp__new_part_number`) |
| (b) EasyPDM upstream | ONE global counter shared by every item; a 1-4 letter prefix per kind set by an admin (default none); zero-padding set by an admin (default none); optional name in brackets; all frozen at creation. Prefix kinds: Manufactured, Purchased, Standard, Client part, plus `Zlozenie` (made assembly) | `TECHNICAL.md` "item_number", `db/migrations/029_item_number_prefix.sql`, `ItemNumbering.cs`, `SettingsEndpoints.cs` |
| (c) Vault V-005 as built in V1 | `PRT/SUB/ASY/CBL/WIR-####`, one counter per kind, stops at 9999; reserved through `POST /api/part-numbers/reserve`; bought and customer parts get none (V-012); upstream number kept beside it | `docs/DECISIONS.md` V-004, V-005, V-012; `db/migrations/060_part_numbers.sql`; `TECHNICAL.md` "sparkCAD part numbers (V1)" |

Note: (b) is not "a counter per type". The counter is shared; only the letter in front changes.

### Examples (same five items made in this order)

EasyPDM column assumes an admin set prefix `P` for made parts, `A` for made assemblies and 4 digits; with the
defaults the numbers are plain `1`, `2`, `3`, `4`.

| Item | (a1) IAP slice 1 | (b) EasyPDM upstream | (c) Vault V-005 / V1 |
|---|---|---|---|
| Part "Bracket" | `PRT-0001` | `P0001(Bracket)` | `PRT-0001` |
| Sub-assembly "Gearbox" | `SUB-0001` | `A0002(Gearbox)` (no sub-assembly kind) | `SUB-0001` |
| Assembly "Robot cell" | `ASY-0001` | `A0003(Robot cell)` | `ASY-0001` |
| Cable "Motor cable" | `CBL-0001` | `P0004(Motor cable)` (a cable is just a made part) | `CBL-0001` |
| Bracket, second rev | `PRT-0001`, rev text typed from the sheet, e.g. `B` | `P0001(Bracket)`, rev `B`; file `P0001(Bracket).B.pdf`; letters A..Z then AA, none skipped | `PRT-0001` rev `B`; a drawing-only fix is `B.01`; skips I, L, O, Q; AA after Z (V-010) |

### One-line pros and cons

| Scheme | Pro | Con |
|---|---|---|
| (a1) IAP `KIND-####` | Tells you the type at a glance; already in the IAP code | Its own counter in Supabase: would issue a second `PRT-0001` beside the vault's |
| (a2)/(b) EasyPDM prefix + global count | Zero work; one counter can never collide | No SUB/CBL/WIR; numbers jump between types; prefix is by source (made/bought), not by type |
| (a3) SparkPDM `SPK-SOP-001` | Familiar to staff from SOPs | Made for documents; 999 per pair is too few for parts |
| (a4) maker's number | Nothing to invent for bought parts | Only fits bought parts; V-012 keeps those out of the vault |
| (c) V-005 / V1 | Daniel's decision; built and tested; Fusion add-in reserves numbers first | Web app still shows the upstream number, not `PRT-####` (`BACKLOG.md` 2026-11-30) |

## 3. How the vault plugs into the IAP

### Facts that shape the options

- IAP sign-in: Supabase Auth with Google; global `profiles.role` = `superadmin` / `member` / `guest`; per-app
  level in `app_memberships` = `appadmin` / `member` / `guest`, no row = no access (`0018`, `0057`).
- Vault sign-in (fork, EasyPDM 0.7.2): own username + password, session cookie `pdm_session`; roles `admin`
  and `user` only, no read-only role (`db/schema.sql` `users.role`, `AuthEndpoints.cs`). No OIDC or header
  login.
- Upstream 0.10.1 adds: macro tokens for CAD programs (`071_macro_tokens.sql`), "device login" so a program
  signs in by approval in the browser (`DeviceLoginEndpoints.cs`), and the "only administrators can set
  released" switch `system_state.release_admin_only`, off by default, enforced by the API
  (`ReleasePolicy.cs`, `060_release_admin_only.sql`). These reach this fork only through the upstream merge.
- The IAP already uses nginx `auth_request` to let a Supabase function approve a request before nginx serves a
  file (`infra/nginx/spark-apps-le.conf`, SOP media). The same pattern could front the vault.
- `docs/SPEC.md` "Interfaces": the add-in authenticates with "the vault's existing login".
- IAP `PLAN.md`: "The IAP page uses one service login. Assemblers do not get EasyPDM accounts."

### Options

| | A. Two logins, IAP reads the vault (link + service login) | B. IAP signs in, vault trusts it (trusted header) | C. Vault does its own Google login (OIDC) |
|---|---|---|---|
| How | Engineers use the vault's own login (and device login from Fusion after 0.10.1). The IAP `spark_cad` page reads released files from the vault API with one service account and shows them to assemblers | nginx checks the IAP's Supabase session and the `spark_cad` level with `auth_request`, then passes the user's email and level to the vault in a header; the vault creates or updates the user and trusts only that proxy | The vault adds a "Sign in with Google" button; roles still come from somewhere |
| Vault change | None for sign-in; a read-only service account | Patch the vault's login middleware; vault port must be reachable only from nginx | Bigger login patch; a role sync still needed |
| IAP change | Stage 4 of IAP `PLAN.md` (view page) | nginx location + small auth function (IAP maintainers own `infra/`) | A link only |
| Single Google sign-in | No (engineers have a second password) | Yes | Yes, but roles live in two places |
| Fits SPEC today | Yes | No: SPEC says "existing login" | No |

Recommendation: **A now, B later.** A needs no SPEC change, matches the IAP plan, and works with the Fusion
add-in. Move to B when Daniel wants one Google sign-in for engineers (question E6).

### Role mapping (for A and B)

| IAP level on `spark_cad` | Vault (fork) | Notes |
|---|---|---|
| no row | nothing | cannot see the page |
| `guest` (View) | no vault account; sees released files through the IAP page | the vault has no read-only role |
| `member` (Upload) | `user` | can upload and send for review |
| `appadmin`, or `profiles.role = superadmin` | `admin` | can release (approve) and manage users |

"Only admins release": the upstream switch does exactly this once merged; it conflicts with V-011 (E2).

### Who owns what

| Thing | Owner | Source |
|---|---|---|
| Part numbers | vault | V-004 |
| Items, BOM, contains / where used | vault | V-003, SPEC V6 |
| Drawings, STEP, editable drawing, maker files | vault (`StorageRoot`, can be the NAS) | V-002, V-006, V-013 |
| Approvals, revs, PDF stamp | vault | V-010, V-011, SPEC V8; IAP `PLAN.md` (Daniel 2026-11-09) |
| People, Google sign-in, app access | IAP | `0018`, `0057`, `docs/DEPLOY.md` |
| SOPs and other documents | IAP SparkPDM | `docs/FLAGS_CAD_AND_LEGACY.md` |
| Assembler view / print | IAP `spark_cad` page, reading the vault | IAP `PLAN.md` stage 4 |
| Live Fusion models | Fusion hub, not the vault | V-012 |

## 4. Conflicts: IAP sparkCAD plan vs vault DECISIONS (questions for Daniel)

IDs continue from `Question_Counter` D11. Recommendation marked (rec).

- **E1. Numbering.** IAP `PLAN.md` says keep EasyPDM's prefix plus count in v1; V-004/V-005 chose
  `KIND-####`, and V1 built it. a) vault V-005 wins; the IAP plan's conflict M is closed (rec: built, tested,
  and V-004 already says it supersedes M). b) go back to EasyPDM's prefix plus count.
- **E2. Who may release.** IAP patch `55b1e6b` and the upstream 0.10.1 switch: admins only. V-011: anyone who
  did not make the change; admins and app owners may approve their own. a) keep V-011 as written.
  b) admins only, using the upstream switch; a new ADR replaces V-011 (rec: Daniel likes the switch, it is
  built upstream, and an author who is not an admin still cannot release their own work).
- **E3. Two counters.** IAP slice 1 (`0170`/`0171`) has its own `KIND-####` counter in Supabase. a) slice 1
  tables are never deployed; the IAP page only reads the vault (rec: matches IAP `PLAN.md` stage 4; avoids two
  `PRT-0001`s). b) keep them as a cache of vault data.
- **E4. Rev letters.** IAP `PLAN.md` 2026-11-09: A, B, C, no skipped letters; IAP `0170`: skips I, L, O.
  V-010: skips I, L, O, Q, AA after Z, decimals for drawing-only fixes. a) V-010 wins everywhere (rec: the
  drawing tool already uses it). b) EasyPDM's plain letters.
- **E5. Old files.** IAP `PLAN.md`: a new PDF or STEP deletes the old one, and Daniel accepted dropping old
  drawing PDFs (upstream does this for `pdf` and `step`). V-006, V-007, V-013 tie files to an item and rev.
  a) keep each released rev's files; only an unreleased re-export replaces (rec: maker files bound to a rev
  need the matching drawing). b) keep only the newest files.
- **E6. Sign-in.** SPEC: the vault's existing login. IAP: Google. a) option A now (rec). b) option B (trusted
  header) now; SPEC "Interfaces" changes. c) option C (vault Google login).
- **E7. Cable files.** IAP old Decisions 7 and 12: cable PDFs from harness.design, with the `.harness` file and
  its SHA-256 stored on each release. The vault has a `CBL` kind but no `harness` file role. a) add a
  `harness` maker-file role in V3 ("more by config") (rec). b) cables carry only the PDF.
- **E8. What the vault takes.** IAP old Decision 12 takes Fusion models; IAP open item P (bought and customer
  parts) is open. V-012: no Fusion models and no bought or customer items. a) V-012 wins; the IAP plan should
  point to it (rec: already decided). b) reopen V-012.

Side note for the upstream merge (not a question): upstream uses migration number `060` for
`release_admin_only`; this fork already has `060_part_numbers.sql`.
