import type { VaultKind } from "@/api/types"

// sparkCAD vault numbers for items made in the web app (docs/DECISIONS.md V-017, V-019 D10a).
// The kind has to fit the item type; the server refuses anything else.
export type MadeItemType = "part" | "assembly"

export const VAULT_KINDS: Record<MadeItemType, VaultKind[]> = {
  part: ["PRT", "CBL", "WIR"],
  assembly: ["SUB", "ASY"],
}

export const DEFAULT_VAULT_KIND: Record<MadeItemType, VaultKind> = {
  part: "PRT",
  assembly: "ASY",
}

// The "made here" kind (rodzaj) of each item type: only these get a vault number (V-012).
export const MADE_RODZAJ: Record<MadeItemType, string> = {
  part: "Wykonywana",
  assembly: "Wykonywane",
}

// Files that only ever belong to one kind. Everything else agreed so far (drawing PDF, DXF,
// STEP, the editable drawing file) can be a part or an assembly, so it keeps the type the user
// is on and takes that type's usual kind. A file type not listed here is still allowed; it just
// suggests nothing.
const ONE_KIND: Record<string, { itemType: MadeItemType; kind: VaultKind }> = {
  harness: { itemType: "part", kind: "CBL" },
  nc: { itemType: "part", kind: "PRT" },
  ngc: { itemType: "part", kind: "PRT" },
  tap: { itemType: "part", kind: "PRT" },
  gcode: { itemType: "part", kind: "PRT" },
  gco: { itemType: "part", kind: "PRT" },
  bgcode: { itemType: "part", kind: "PRT" },
  "3mf": { itemType: "part", kind: "PRT" },
}

const EITHER = new Set(["pdf", "dxf", "step", "stp"])

function extensionOf(fileName: string): string {
  const dot = fileName.lastIndexOf(".")
  return dot > 0 ? fileName.slice(dot + 1).toLowerCase() : ""
}

// The item type and kind a picked file suggests, or null when it says nothing.
export function kindFromFile(
  fileName: string,
  currentType: MadeItemType
): { itemType: MadeItemType; kind: VaultKind } | null {
  const ext = extensionOf(fileName)
  if (ONE_KIND[ext]) return ONE_KIND[ext]
  if (EITHER.has(ext)) return { itemType: currentType, kind: DEFAULT_VAULT_KIND[currentType] }
  return null
}

// The attachment role a picked file is stored with: a PDF is the drawing, a STEP the 3D view
// (V-013); the rest are plain attachments.
export function attachmentRoleFor(fileName: string): "pdf" | "step" | null {
  const ext = extensionOf(fileName)
  if (ext === "pdf") return "pdf"
  if (ext === "step" || ext === "stp") return "step"
  return null
}

// The file's name without its extension, as a starting name for the new item.
export function nameFromFile(fileName: string): string {
  const dot = fileName.lastIndexOf(".")
  return (dot > 0 ? fileName.slice(0, dot) : fileName).trim()
}
