import { useMemo, useState } from "react"

import {
  Command,
  CommandDialog,
  CommandEmpty,
  CommandGroup,
  CommandInput,
  CommandItem,
  CommandList,
  CommandShortcut,
} from "@/components/ui/command"
import { InputGroupAddon } from "@/components/ui/input-group"
import { Kbd } from "@/components/ui/kbd"
import { completion, search } from "./graph.js"
import { Dot, useTint } from "./Rows"

type Props = { open: boolean; onOpenChange: (open: boolean) => void; onPick: (target: object) => void }

export function SearchBar({ open, onOpenChange, onPick }: Props) {
  return (
    <CommandDialog
      open={open}
      onOpenChange={onOpenChange}
      title="Buscar na constelação"
      description="Digite um termo ou uma tag e escolha uma sugestão."
      className="top-[12vh] sm:max-w-xl"
    >
      <Suggestions onPick={onPick} />
    </CommandDialog>
  )
}

// Montado só com a barra aberta: cada abertura começa vazia
function Suggestions({ onPick }: Pick<Props, "onPick">) {
  const tint = useTint()
  const [text, setText] = useState("")
  const [active, setActive] = useState("")
  const groups = useMemo(() => search(text), [text])
  const rows = groups.flatMap((g) => g.rows)
  const current = rows.find((r) => r.key === active) ?? rows[0]
  const rest = current ? completion(text, current.label) : ""

  function type(value: string) {
    setText(value)
    setActive(search(value)[0]?.rows[0]?.key ?? "")
  }

  return (
    <Command shouldFilter={false} loop value={current?.key ?? ""} onValueChange={setActive}>
      <CommandInput
        value={text}
        onValueChange={type}
        completion={rest}
        placeholder="Digite um termo ou #tag"
        aria-label="Buscar nota, tag ou área"
        onKeyDown={(e) => {
          const end = e.currentTarget.selectionStart === text.length
          if ((e.key === "Tab" && !e.shiftKey) || (e.key === "ArrowRight" && end && rest)) {
            e.preventDefault()
            if (current && text.trim()) type(current.label)
          }
        }}
      >
        {rest && (
          <InputGroupAddon align="inline-end">
            <Kbd>Tab</Kbd>
          </InputGroupAddon>
        )}
      </CommandInput>
      <CommandList className="max-h-[min(24rem,50vh)]">
        <CommandEmpty>
          Nada encontrado. A busca cobre os títulos, as tags e as áreas.
        </CommandEmpty>
        {groups.map((g) => (
          <CommandGroup key={g.kind} heading={g.kind}>
            {g.rows.map((r) => (
              <CommandItem key={r.key} value={r.key} onSelect={() => onPick(r.target)}>
                <Dot color={tint(r)} ring={r.ring} />
                <span className="truncate">{r.label}</span>
                <CommandShortcut className="shrink-0 tracking-normal tabular-nums">
                  {r.value > 0 && (g.kind === "Notas" ? `${r.value} ${r.value === 1 ? "ligação" : "ligações"}` : `${r.value} ${r.value === 1 ? "nota" : "notas"}`)}
                </CommandShortcut>
              </CommandItem>
            ))}
          </CommandGroup>
        ))}
      </CommandList>
      <div className="flex flex-wrap items-center gap-x-4 gap-y-1 border-t px-3 py-2 text-xs text-muted-foreground max-sm:hidden">
        <span className="flex items-center gap-1.5"><Kbd>↑</Kbd><Kbd>↓</Kbd> escolher</span>
        <span className="flex items-center gap-1.5"><Kbd>Tab</Kbd> completar</span>
        <span className="flex items-center gap-1.5"><Kbd>Enter</Kbd> abrir</span>
        <span className="flex items-center gap-1.5"><Kbd>Esc</Kbd> fechar</span>
      </div>
    </Command>
  )
}
