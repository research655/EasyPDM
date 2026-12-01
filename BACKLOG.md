# BACKLOG (append-only queue; newest at the bottom)
- 2026-11-25 (V0): `TECHNICAL.md` and `README.md` describe upstream EasyPDM; they stay as design reference. Note sparkCAD changes there as each milestone lands.
- 2026-11-25 (V0): Fusion add-in for EasyPDM does not exist yet (macros exist for SolidWorks, FreeCAD, Inventor); the add-in itself is built in sr-drawing-pack, this repo only gives it API calls (V1, V2).
- 2026-11-30 (V1): the web app neither shows nor sets the vault part number (`partNumber`); V1 is API only. V-005 replaces EasyPDM's prefix-plus-count number for Spark items, so the tree and item panel should show `PRT-####` instead (see D9 in the V1 report).
- 2026-11-30 (upstream 0.10.1): part-number scheme: Daniel has a simpler scheme planned in IAP; V-005 (PRT/SUB/ASY/CBL/WIR-####) stays until he picks after seeing examples (research worker).
