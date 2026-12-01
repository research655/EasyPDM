import { useRef } from "react"
import { Upload } from "lucide-react"

import type { VaultKind } from "@/api/types"
import { Button } from "@/components/ui/button"
import { Hint } from "@/components/ui/hint"
import { Label } from "@/components/ui/label"
import { VAULT_KINDS, type MadeItemType } from "@/features/items/vault-kind"
import { useLanguage } from "@/i18n/use-language"

// The sparkCAD vault number of a made item being created (docs/DECISIONS.md V-017): an
// optional file that suggests the kind and is attached once the item exists, and the kind
// itself, which the user can always change within what the item type takes (V-019 D10a).
export function VaultNumberField({
  itemType,
  kind,
  onKindChange,
  file,
  onFileChange,
  suggested,
  allowFile = true,
}: {
  itemType: MadeItemType
  kind: VaultKind
  onKindChange: (kind: VaultKind) => void
  file: File | null
  onFileChange: (file: File | null) => void
  // What the picked file said: a kind, nothing (null), or no file picked yet (undefined).
  suggested: VaultKind | null | undefined
  // Off when a CAD add-on sends the files itself (a create ticket).
  allowFile?: boolean
}) {
  const { t } = useLanguage()
  const inputRef = useRef<HTMLInputElement>(null)

  return (
    <div className="flex flex-col gap-2">
      {allowFile && (
        <>
          <Label htmlFor="node-vault-file">{t("vault.fileOptional")}</Label>
          <input
            ref={inputRef}
            id="node-vault-file"
            type="file"
            className="hidden"
            onChange={(e) => onFileChange(e.target.files?.[0] ?? null)}
          />
          <div className="flex items-center gap-2">
            <Button type="button" size="sm" variant="outline" onClick={() => inputRef.current?.click()}>
              <Upload className="size-3.5" /> {t("addNode.chooseFile")}
            </Button>
            <span className="truncate text-sm text-muted-foreground">
              {file ? file.name : t("addNode.noFileChosen")}
            </span>
          </div>
          {file && suggested !== undefined && (
            <Hint>
              {suggested ? t("vault.fileSuggested", { kind: suggested }) : t("vault.fileNoSuggestion")}
            </Hint>
          )}
        </>
      )}

      <Label>{t("vault.numberLabel")}</Label>
      <div className="flex flex-wrap gap-1.5">
        {VAULT_KINDS[itemType].map((k) => (
          <Button
            key={k}
            type="button"
            size="sm"
            variant={kind === k ? "default" : "outline"}
            onClick={() => onKindChange(k)}
          >
            {t(`vault.kind.${k}`)}
          </Button>
        ))}
      </div>
      <Hint>{t("vault.numberHint", { kind })}</Hint>
    </div>
  )
}
