# STATE (max 30 lines, overwrite only)
Repo: easypdm
Branch: main
Last_Verified_SHA: fe54169
Updated: 2026-12-18 -- Claude (state-fresh CI check added)

## Current Goal
- Objective: Parts bin for IAP sparkCAD (V-022): its tests become the IAP checklist and pieces are ported where they
  help; no second service. Archive the fork once nothing more is taken from it. The state-fresh CI check fails a
  code PR that leaves this STATE.md unchanged (label no-state-change skips it).
- Spec_Ref: docs/DECISIONS.md V-022; docs/SPEC.md (reference)

## Active Blocker
- Status: NONE
- Detail: none

## Next Single Step
- [NEXT] When IAP sparkCAD builds the counter or package upload (V1, V2), copy the matching EasyPDM.Api.Tests cases
  into its SQL and unit test checklist.

## Pointers
- Branch_States: generated (state_manager.py branches)
- Backlog: BACKLOG.md
- Latest_ADR: V-023
- Kept_Branches: none (spark/admin-only-release: Daniel said delete, F7a; tap Delete on GitHub)
- Question_Counter: Q6
