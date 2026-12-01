# STATE (max 30 lines, overwrite only)
Repo: easypdm
Branch: spark_research/v2-package-upload-8f32
Last_Verified_SHA: see PR head
Updated: 2026-12-01 -- Cursor (Internal Apps worker, V2 package upload)

## Current Goal
- Objective: V2 package upload: POST /api/packages takes the hand-over JSON v2 plus files by role (step_ap242, several per role); made children become contains links; bought and customer parts stay BOM rows; unknown made numbers are listed, never invented.
- Spec_Ref: docs/SPEC.md#milestones-and-done-criteria (V2)

## Active Blocker
- Status: NONE
- Detail: none

## Next Single Step
- [NEXT] Merge when every CI check is green; then V3 (maker files, harness role) is the next milestone, not started.

## Pointers
- Branch_States: generated (state_manager.py branches)
- Backlog: BACKLOG.md
- Latest_ADR: V-019
- Question_Counter: D13
