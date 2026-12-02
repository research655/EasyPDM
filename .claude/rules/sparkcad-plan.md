# sparkCAD plan is binding (always on)

- Reference only since V-020 (2026-12-02): the vault is built in IAP SparkCAD; build nothing new here without
  Daniel's word. Earlier text: this fork is Spark Robotic's sparkCAD vault. Build what `docs/SPEC.md` and `docs/DECISIONS.md` say, exactly.
- Do not swap in another design, an upstream EasyPDM behaviour, or an older sparkCAD plan when the SPEC says
  otherwise. Where the SPEC is silent or a step cannot be done as written, stop and ask Daniel with a question ID;
  record his answer as an ADR before building on it.
- An item that conflicts with the SPEC is a question for Daniel, never a silent choice.
