import { createContext, useContext, type CSSProperties } from "react"

import { Item, ItemActions, ItemContent, ItemMedia, ItemTitle } from "@/components/ui/item"
import { Progress } from "@/components/ui/progress"
import { cn } from "cn"

export type Row = { key: string; label: string; value?: number | string; color: string; heat?: string; ring?: boolean; share?: number; target: object }
export type Block = { title: string; note?: string; rows: Row[] }

// Com as cores por atividade ligadas, os painéis acompanham o gráfico
export const HeatContext = createContext(false)
export function useTint() {
  const heat = useContext(HeatContext)
  return (item: { color: string; heat?: string }) => (heat && item.heat) || item.color
}

export function Dot({ color, ring }: { color: string; ring?: boolean }) {
  return (
    <span
      aria-hidden
      className={cn("size-2.5 shrink-0 rounded-full border-2 border-(--c)", !ring && "bg-(--c)")}
      style={{ "--c": color } as CSSProperties}
    />
  )
}

export function Rows({ rows, onOpen }: { rows: Row[]; onOpen: (target: object) => void }) {
  const tint = useTint()
  return (
    <ul className="flex flex-col">
      {rows.map((r) => (
        <li key={r.key}>
          <Item asChild size="xs" className="cursor-pointer flex-nowrap px-2 py-1.5 text-left hover:bg-muted">
            <button type="button" onClick={() => onOpen(r.target)}>
              <ItemMedia><Dot color={tint(r)} ring={r.ring} /></ItemMedia>
              <ItemContent className="min-w-0 gap-1.5!">
                <ItemTitle className="line-clamp-2 font-normal">{r.label}</ItemTitle>
                {r.share !== undefined && (
                  <Progress
                    aria-hidden
                    value={r.share}
                    className="[&>[data-slot=progress-indicator]]:bg-(--c)"
                    style={{ "--c": tint(r) } as CSSProperties}
                  />
                )}
              </ItemContent>
              {r.value !== undefined && (
                <ItemActions className="text-muted-foreground tabular-nums">{r.value}</ItemActions>
              )}
            </button>
          </Item>
        </li>
      ))}
    </ul>
  )
}

export function Blocks({ blocks, onOpen }: { blocks: Block[]; onOpen: (target: object) => void }) {
  return (
    <div className="flex flex-col gap-5">
      {blocks.map((b) => (
        <section key={b.title} className="flex flex-col gap-1.5">
          <header className="px-2">
            <h3 className="text-sm font-medium">{b.title}</h3>
            {b.note && <p className="text-xs text-muted-foreground">{b.note}</p>}
          </header>
          <Rows rows={b.rows} onOpen={onOpen} />
        </section>
      ))}
    </div>
  )
}
