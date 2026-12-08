# sparkCAD plan is binding (always on)

- Parts bin for IAP sparkCAD (V-022, 2026-12-08, supersedes V-021's open P1): the IAP sparkCAD vault is the one
  vault; this fork is not run as a service. Its tests and code are reused in the IAP where they help. Build no new
  vault feature here; follow `docs/SPEC.md` and `docs/DECISIONS.md` as the reference for what the IAP rebuilds.
- Do not swap in another design, an upstream EasyPDM behaviour, or an older sparkCAD plan when the SPEC says
  otherwise. Where the SPEC is silent or a step cannot be done as written, stop and ask Daniel with a question ID;
  record his answer as an ADR before building on it.
- An item that conflicts with the SPEC is a question for Daniel, never a silent choice.
