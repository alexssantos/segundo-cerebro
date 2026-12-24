import { useCallback, useEffect, useRef, useState, type ReactNode } from "react"
import { ArrowUpRightIcon, ChevronUpIcon, InfoIcon, LocateFixedIcon, MaximizeIcon, MinimizeIcon, PanelLeftIcon, Rotate3dIcon, SearchIcon, SlidersHorizontalIcon, XIcon } from "lucide-react"

import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { Card, CardAction, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card"
import { Drawer, DrawerContent, DrawerDescription, DrawerHeader, DrawerTitle } from "@/components/ui/drawer"
import { Kbd, KbdGroup } from "@/components/ui/kbd"
import { Popover, PopoverContent, PopoverDescription, PopoverTrigger } from "@/components/ui/popover"
import { ScrollArea } from "@/components/ui/scroll-area"
import { Separator } from "@/components/ui/separator"
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs"
import { Toggle } from "@/components/ui/toggle"
import { ToggleGroup, ToggleGroupItem } from "@/components/ui/toggle-group"
import { Tooltip, TooltipContent, TooltipProvider, TooltipTrigger } from "@/components/ui/tooltip"
import { areaRows, blank, dated, full, HEAT, heatBlocks, known, noteBlocks, notes, summary, tagBlocks, view } from "./graph.js"
import { cn } from "cn"
import { Blocks, Dot, HeatContext, Rows } from "./Rows"
import * as scene from "./scene.js"
import { SearchBar } from "./SearchBar"

type Target = { node?: number; area?: number; group?: string }

const mac = /Mac|iPhone|iPad/.test(navigator.platform)
const about = full
  ? `${notes.length} notas, todas com nome. Versão completa: só para uso local, não publique.`
  : `${notes.length} notas de um vault Obsidian. As ${known.length} públicas têm nome; as outras são só pontos de luz.`

function useWide() {
  const query = "(min-width: 1024px)"
  const [wide, setWide] = useState(() => matchMedia(query).matches)
  useEffect(() => {
    const media = matchMedia(query)
    const update = () => setWide(media.matches)
    media.addEventListener("change", update)
    return () => media.removeEventListener("change", update)
  }, [])
  return wide
}

// O iPhone não deixa uma página ocupar a tela inteira; lá o botão não aparece
const canFill = document.fullscreenEnabled
function useFullscreen() {
  const [on, setOn] = useState(() => !!document.fullscreenElement)
  useEffect(() => {
    const update = () => setOn(!!document.fullscreenElement)
    document.addEventListener("fullscreenchange", update)
    return () => document.removeEventListener("fullscreenchange", update)
  }, [])
  const toggle = () => { (document.fullscreenElement ? document.exitFullscreen() : document.documentElement.requestFullscreen()).catch(() => {}) }
  return [on, toggle] as const
}

function Hint({ text, className, children }: { text: string; className?: string; children: ReactNode }) {
  return (
    <Tooltip>
      <TooltipTrigger asChild><span className={cn("inline-flex", className)}>{children}</span></TooltipTrigger>
      <TooltipContent side="bottom">{text}</TooltipContent>
    </Tooltip>
  )
}

function Insights({ onOpen }: { onOpen: (target: object) => void }) {
  return (
    <Tabs defaultValue="areas" className="min-h-0 flex-1 gap-3">
      <div className="px-4">
        <TabsList className="w-full">
          <TabsTrigger value="areas">Áreas</TabsTrigger>
          <TabsTrigger value="notes">Notas</TabsTrigger>
          <TabsTrigger value="tags">Assuntos</TabsTrigger>
          {dated && <TabsTrigger value="heat">Atividade</TabsTrigger>}
        </TabsList>
      </div>
      <ScrollArea className="flex min-h-0 flex-1 flex-col [&>[data-slot=scroll-area-viewport]]:min-h-0">
        <div className="px-2 pb-4">
          <TabsContent value="areas" className="flex flex-col gap-3">
            <Rows rows={areaRows} onOpen={onOpen} />
            {blank > 0 && <p className="px-2 text-xs text-muted-foreground">Mais {blank} notas privadas, sem nome nem área.</p>}
            <Separator />
            <section className="flex flex-col gap-2 px-2">
              <h3 className="text-sm font-medium">Em resumo</h3>
              {summary.map((s) => <p key={s} className="text-sm text-muted-foreground">{s}</p>)}
            </section>
          </TabsContent>
          <TabsContent value="notes"><Blocks blocks={noteBlocks} onOpen={onOpen} /></TabsContent>
          <TabsContent value="tags"><Blocks blocks={tagBlocks} onOpen={onOpen} /></TabsContent>
          {dated && <TabsContent value="heat"><Blocks blocks={heatBlocks} onOpen={onOpen} /></TabsContent>}
        </div>
      </ScrollArea>
    </Tabs>
  )
}

export default function App() {
  const wide = useWide()
  const canvas = useRef<HTMLCanvasElement>(null)
  const toolbar = useRef<HTMLDivElement>(null)
  const [target, setTarget] = useState<Target | null>(null)
  const [panel, setPanel] = useState(wide)
  const [menu, setMenu] = useState(true)
  const [filled, fill] = useFullscreen()
  const [searching, setSearching] = useState(false)
  const [plane, setPlane] = useState(false)
  const [spin, setSpin] = useState(scene.startsTurning)
  const [heat, setHeat] = useState(false)
  const detail = target && view(target)

  const open = useCallback((t: Target, go = true) => {
    scene.aim(t, go)
    setTarget(t)
    setSearching(false)
    if (t.group?.startsWith("h")) setHeat(true)
    if (!matchMedia("(min-width: 1024px)").matches) setPanel(false)
  }, [])
  const close = useCallback(() => { scene.release(); setTarget(null) }, [])

  useEffect(() => scene.mount(canvas.current, (i: number) => (i < 0 ? close() : open({ node: i }, false))), [])
  useEffect(() => { setPanel(wide) }, [wide])
  useEffect(() => scene.setHeat(heat), [heat])
  useEffect(() => {
    const covered = !wide && (panel || !!target)
    const place = () => {
      // 28 px a mais no topo para o nome da área; embaixo fica a legenda
      const top = toolbar.current!.getBoundingClientRect().bottom + 28
      if (wide) scene.setCenter((panel ? 168 : 0) - (target ? 168 : 0), 0, { side: 384, top, bottom: 56, lift: 0 })
      else scene.setCenter(0, innerHeight * (covered ? 0.13 : -0.05), { side: 40, top, bottom: 88, lift: covered ? innerHeight * 0.18 : 0 })
    }
    place()
    const watch = new ResizeObserver(place)
    watch.observe(toolbar.current!)
    watch.observe(document.documentElement)
    return () => watch.disconnect()
  }, [wide, panel, target])
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      const typing = (e.target as HTMLElement).closest?.("input, textarea")
      if (((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "k") || (e.key === "/" && !typing)) {
        e.preventDefault()
        setSearching((v) => (e.key === "/" ? true : !v))
      } else if (e.key === "Escape" && !e.defaultPrevented) close()
    }
    addEventListener("keydown", onKey)
    return () => removeEventListener("keydown", onKey)
  }, [close])

  const reset = () => { scene.home(); setTarget(null) }

  return (
    <HeatContext value={heat}>
    <TooltipProvider delayDuration={300}>
      <canvas
        ref={canvas}
        tabIndex={0}
        role="application"
        aria-label="Constelação das notas. Setas giram, mais e menos aproximam, Esc limpa a seleção. Use a busca e o painel para explorar."
        className="fixed inset-0 size-full cursor-grab touch-none outline-none focus-visible:ring-2 focus-visible:ring-ring focus-visible:ring-inset [&.drag]:cursor-grabbing [&.hot]:cursor-pointer"
      />

      <div className="pointer-events-none fixed inset-0 flex flex-col gap-3 p-3 lg:flex-row lg:justify-between lg:p-4">
        <Card className="gap-3 py-3 max-lg:bg-transparent max-lg:py-0 max-lg:ring-0 lg:pointer-events-auto lg:w-80 lg:shrink-0 lg:max-h-full lg:self-start lg:bg-card/90 lg:py-4 lg:backdrop-blur-md">
          <CardHeader className="max-lg:px-1">
            <CardTitle className="flex min-h-7 items-center gap-1">
              <h1>Constelação do segundo cérebro</h1>
              <Popover>
                <PopoverTrigger asChild>
                  <Button variant="ghost" size="icon-sm" aria-label="Sobre esta página" className="pointer-events-auto relative text-muted-foreground max-lg:after:absolute max-lg:after:-inset-2"><InfoIcon /></Button>
                </PopoverTrigger>
                <PopoverContent collisionPadding={12}><PopoverDescription>{about}</PopoverDescription></PopoverContent>
              </Popover>
            </CardTitle>
            {!full && (
              <Button asChild variant="link" size="sm" className="pointer-events-auto w-fit px-0 has-[>svg]:px-0">
                <a href="../">Ver a arquitetura <ArrowUpRightIcon /></a>
              </Button>
            )}
          </CardHeader>
          {wide && panel && <Insights onOpen={open} />}
        </Card>

        <div className="flex flex-col gap-3 lg:min-h-0 lg:items-end">
          <div ref={toolbar} role="toolbar" aria-label="Controles do gráfico" className={cn("pointer-events-auto flex flex-wrap items-center gap-1 rounded-xl border bg-card/90 p-1 backdrop-blur-md", menu ? "max-lg:self-start max-sm:self-stretch" : "max-lg:absolute max-lg:top-3 max-lg:right-3")}>
            {menu && <>
            <Button variant="outline" onClick={() => setSearching(true)} className="w-60 justify-start sm:max-xl:w-36 lg:max-xl:w-auto font-normal text-muted-foreground max-sm:-order-2 max-sm:h-10 max-sm:w-auto max-sm:flex-1">
              <SearchIcon /> <span>Buscar<span className="sm:max-xl:hidden"> nota ou tag</span></span>
              <KbdGroup className="ml-auto max-sm:hidden lg:max-xl:hidden"><Kbd>{mac ? "⌘" : "Ctrl"}</Kbd><Kbd>K</Kbd></KbdGroup>
            </Button>
            <Toggle pressed={panel} onPressedChange={(v) => { setPanel(v); if (v && !wide) close() }} className="max-sm:h-10">
              <PanelLeftIcon /> Destaques
            </Toggle>
            <Separator orientation="vertical" className="mx-1 h-5! self-center!" />
            <ToggleGroup type="single" spacing={1} aria-label="Visualização" value={plane ? "2d" : "3d"} onValueChange={(v) => { if (!v) return; scene.setPlane(v === "2d"); setPlane(v === "2d"); setTarget(null) }}>
              <ToggleGroupItem value="3d" className="max-sm:h-10">3D</ToggleGroupItem>
              <ToggleGroupItem value="2d" className="max-sm:h-10">Plano</ToggleGroupItem>
            </ToggleGroup>
            {dated && (
              <>
                <Separator orientation="vertical" className="mx-1 h-5! self-center!" />
                <ToggleGroup type="single" spacing={1} aria-label="Cores" value={heat ? "heat" : "area"} onValueChange={(v) => { if (v) setHeat(v === "heat") }}>
                  <ToggleGroupItem value="area" className="max-sm:h-10">Áreas</ToggleGroupItem>
                  <ToggleGroupItem value="heat" className="max-sm:h-10">Atividade</ToggleGroupItem>
                </ToggleGroup>
              </>
            )}
            <Separator orientation="vertical" className="mx-1 h-5! self-center!" />
            <Hint text={spin ? "Parar de girar" : "Girar"}>
              <Toggle aria-label="Girar" disabled={plane} pressed={spin && !plane} onPressedChange={(v) => { setSpin(v); scene.setSpin(v) }} className="max-sm:size-10">
                <Rotate3dIcon />
              </Toggle>
            </Hint>
            <Hint text="Ver tudo">
              <Button variant="ghost" size="icon" aria-label="Ver tudo" onClick={reset} className="max-sm:size-10"><LocateFixedIcon /></Button>
            </Hint>
            {canFill && (
              <Hint text={filled ? "Sair da tela cheia" : "Tela cheia"}>
                <Button variant="ghost" size="icon" aria-label={filled ? "Sair da tela cheia" : "Tela cheia"} onClick={fill} className="max-sm:size-10">{filled ? <MinimizeIcon /> : <MaximizeIcon />}</Button>
              </Hint>
            )}
            <i aria-hidden className="-order-1 basis-full sm:hidden" />
            </>}
            {/* O mesmo botão recolhe e expande, para o foco do teclado não se perder */}
            <Hint text={menu ? "Recolher menu" : "Expandir menu"} className={menu ? "max-sm:-order-2" : undefined}>
              <Button variant="ghost" size="icon" aria-label={menu ? "Recolher menu" : "Expandir menu"} aria-expanded={menu} onClick={() => setMenu(!menu)} className="aria-expanded:bg-transparent max-lg:size-10 dark:hover:bg-muted/50">{menu ? <ChevronUpIcon /> : <SlidersHorizontalIcon />}</Button>
            </Hint>
          </div>

          {wide && detail && (
            <Card className="pointer-events-auto min-h-0 w-80 gap-3 bg-card/90 backdrop-blur-md" aria-live="polite">
              <CardHeader>
                <CardTitle className="wrap-anywhere">{detail.title}</CardTitle>
                <CardDescription>{detail.text}</CardDescription>
                <CardAction>
                  <Button variant="ghost" size="icon-sm" aria-label="Fechar" onClick={close}><XIcon /></Button>
                </CardAction>
                <Badge variant="outline" className="mt-1 gap-1.5"><Dot color={(heat && detail.heat) || detail.color} ring={detail.ring} />{detail.badge}</Badge>
              </CardHeader>
              <Separator />
              <CardContent className="flex min-h-0 flex-col px-2">
                <ScrollArea className="flex min-h-0 flex-col [&>[data-slot=scroll-area-viewport]]:min-h-0" key={detail.title}>
                  <Blocks blocks={detail.blocks} onOpen={open} />
                </ScrollArea>
              </CardContent>
            </Card>
          )}
        </div>
      </div>

      <div className={cn("pointer-events-none fixed right-4 bottom-4 flex flex-wrap justify-end gap-x-4 gap-y-1 text-xs text-muted-foreground max-lg:left-4", panel && "lg:left-92", detail && "lg:right-92")}>
        {heat && HEAT.map((h) => <span key={h.n} className="flex items-center gap-1.5"><Dot color={h.c} /> {h.n}</span>)}
        {!heat && <span className="flex items-center gap-1.5"><Dot color="#eef1f8" /> Nota</span>}
        <span className="flex items-center gap-1.5"><Dot color="#eef1f8" ring /> Tag</span>
        {!full && <span className="flex items-center gap-1.5"><Dot color="#8b91a6" /> Sem nome</span>}
      </div>

      {!wide && (
        <Drawer modal={false} open={panel || !!detail} onOpenChange={(v) => { if (!v) { setPanel(false); close() } }}>
          <DrawerContent className="h-[46dvh]!" onInteractOutside={(e) => e.preventDefault()}>
            <DrawerHeader className="pb-3 text-left!">
              <DrawerTitle className="flex items-center gap-2">
                {detail && <Dot color={(heat && detail.heat) || detail.color} ring={detail.ring} />}{detail ? detail.title : "Destaques"}
              </DrawerTitle>
              <DrawerDescription>{detail ? detail.text : "Toque em uma linha para ver no gráfico."}</DrawerDescription>
            </DrawerHeader>
            {detail ? (
              <ScrollArea className="min-h-0 flex-1" key={detail.title}>
                <div className="px-2 pb-4"><Blocks blocks={detail.blocks} onOpen={open} /></div>
              </ScrollArea>
            ) : <Insights onOpen={open} />}
          </DrawerContent>
        </Drawer>
      )}

      <SearchBar open={searching} onOpenChange={setSearching} onPick={open} />
    </TooltipProvider>
    </HeatContext>
  )
}
