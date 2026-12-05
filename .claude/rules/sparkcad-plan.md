# sparkCAD plan is binding (always on)

- Not reference only (V-021, 2026-12-04): this fork's code is part of sparkCAD again; how it joins the IAP is open
  (P1), so build nothing new here that assumes an answer. This fork is Spark Robotic's sparkCAD vault. Build what `docs/SPEC.md` and `docs/DECISIONS.md` say, exactly.
- Do not swap in another design, an upstream EasyPDM behaviour, or an older sparkCAD plan when the SPEC says
  otherwise. Where the SPEC is silent or a step cannot be done as written, stop and ask Daniel with a question ID;
  record his answer as an ADR before building on it.
- An item that conflicts with the SPEC is a question for Daniel, never a silent choice.
