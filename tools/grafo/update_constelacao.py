"""Gera a página estática do grafo de um vault Obsidian.

Só as notas dentro de --publico saem com nome. As demais viram pontos sem nome, pasta ou tag:
o nome é descartado aqui, antes de o arquivo existir, e não escondido pela página.
O conteúdo das notas nunca é gravado.

Uso:
  python update_constelacao.py <vault> --publico "Pasta" --saida pagina.html [--revisao lista.md]

Com --completo, todas as notas, tags e áreas saem com nome. Essa versão é só para uso local:
o script se recusa a gravá-la em um arquivo que o git possa versionar.

Com --aprovados, só saem os nomes que estão nas listas dadas (uma página já publicada ou um
texto com um nome por linha). Os outros ficam como pontos sem nome e vão para --pendentes.

A data de alteração vem do git e só acompanha notas com nome. O primeiro commit não conta, porque é
a importação do vault; para o que não mudou desde então vale --datas, com `AAAA-MM-DD<tab>caminho`.
"""
import argparse
import hmac
import json
import re
import subprocess
import sys
from collections import Counter, defaultdict
from datetime import date
from pathlib import Path, PurePosixPath
from urllib.parse import unquote

FRONTMATTER = re.compile(r"\A---\r?\n(.*?)\r?\n---\s*(?:\n|\Z)", re.S)
CODE = re.compile(r"```.*?(?:```|\Z)|`[^`\n]*`|%%.*?%%", re.S)
WIKILINK = re.compile(r"\[\[([^\]|#^]+)")
MDLINK = re.compile(r"\]\(<?([^)>#]+\.md)[^)]*\)")
AREA_MIN = 10  # notas para uma pasta virar área
AREA_MAX = 8   # cores que ainda se distinguem
AREA = "Área: "
TAG = re.compile(r"(?:(?<=\s)|^)#([\w/-]*[^\W\d][\w/-]*)", re.M)


def list_notes(vault: Path) -> list[str]:
    """Notas do vault, respeitando o .gitignore e pulando pastas ocultas, como o Obsidian."""
    out = subprocess.run(
        ["git", "-C", str(vault), "ls-files", "-z", "-co", "--exclude-standard", "*.md"],
        check=True, capture_output=True).stdout.decode("utf-8")
    paths = {p for p in out.split("\0") if p and not any(s.startswith(".") for s in p.split("/"))}
    return sorted(p for p in paths if (vault / p).is_file())


def frontmatter_tags(front: str) -> set[str]:
    found, inside = set(), False
    for line in front.splitlines():
        head = re.match(r"tags?\s*:\s*(.*)$", line, re.I)
        if head:
            inside = True
            found.update(re.split(r"[,\s]+", head[1].strip().strip("[]")))
        elif inside and (item := re.match(r"\s*-\s+(.+)$", line)):
            found.add(item[1])
        else:
            inside = False
    clean = {t.strip().strip("\"'").lstrip("#").lower() for t in found}
    return {t for t in clean if t and not t.isdigit()}


def parse(text: str) -> tuple[set[str], set[str]]:
    match = FRONTMATTER.match(text)
    front = match[1] if match else ""
    body = CODE.sub(" ", text[match.end():] if match else text)
    links = {m.strip() for m in WIKILINK.findall(front + "\n" + body)}
    links |= {unquote(m.strip()) for m in MDLINK.findall(body) if "://" not in m}
    tags = frontmatter_tags(front) | {t.strip("/").lower() for t in TAG.findall(body)}
    return links, tags


def title(path: str) -> str:
    return PurePosixPath(path).name.removesuffix(".md").removesuffix(".excalidraw")


def area_label(folder: str) -> str:
    """Tira a numeração e o emoji: `Z2 - 💾 Tech` vira `Tech`, `1 - dotnet csharp` vira `dotnet csharp`."""
    return re.sub(r"^\w{1,3} - \W*", "", folder.rsplit("/", 1)[-1])


def find_areas(notes: list[str], first: tuple[str, ...], neutral: set[str]) -> list[str]:
    """Pastas que ganham cor: subpastas da raiz com notas suficientes ou, sem nenhuma, a própria raiz.

    Uma pasta pública mais funda, como a de um projeto, é sempre uma área, com qualquer número de notas.
    """
    own = {f.rstrip("/") for f in first if f.count("/") >= 3 and any(p.startswith(f) for p in notes)}
    rest = [p for p in notes if not p.startswith(tuple(f + "/" for f in own))]
    sub = Counter("/".join(p.split("/")[:2]) for p in rest if p.count("/") >= 2)
    root = Counter(p.split("/")[0] for p in rest if "/" in p)
    found = {f: n for f, n in sub.items() if n >= AREA_MIN}
    for folder, n in root.items():
        if n >= AREA_MIN and not any(f.startswith(folder + "/") for f in found):
            found[folder] = n
    biggest = sorted(own) + sorted((f for f in found if f not in neutral), key=lambda f: -found[f])[:AREA_MAX - len(own)]
    # As áreas públicas vêm primeiro, para terem a mesma cor nas duas versões.
    return sorted(biggest, key=lambda f: (not (f + "/").startswith(first), f in own, f))


def published_names(page: str) -> set[str]:
    """Nomes de notas, tags e áreas que uma página já gerada mostra."""
    data, _ = json.JSONDecoder().raw_decode(page.split("window.DADOS = ", 1)[1])
    return {n["n"] for n in data["nodes"] if "n" in n} | {AREA + a for a in data["areas"] if a}


def read_approved(path: Path) -> set[str]:
    text = path.read_text(encoding="utf-8")
    return published_names(text) if path.suffix == ".html" else {line for line in text.splitlines() if line}


def stable_order(vault: Path, keys: list[str]) -> list[str]:
    """Ordem embaralhada, mas igual a cada execução. A semente é o primeiro commit do vault, que é privado."""
    seed = subprocess.run(["git", "-C", str(vault), "rev-list", "--max-parents=0", "HEAD"],
                          check=True, capture_output=True).stdout
    return sorted(keys, key=lambda k: hmac.new(seed, k.encode(), "sha256").digest())


def read_dates(path: Path) -> dict[str, str]:
    rows = (line.split("\t", 1) for line in path.read_text(encoding="utf-8").splitlines() if "\t" in line)
    return {name: date.fromisoformat(day).isoformat() for day, name in rows}


def change_dates(vault: Path, notes: list[str], before: dict[str, str]) -> dict[str, str]:
    """Última alteração de cada nota, do commit mais novo ao mais antigo. Mover sem editar não conta."""
    def git(*args: str) -> str:
        return subprocess.run(["git", "-C", str(vault), *args], check=True, capture_output=True).stdout.decode("utf-8")

    found, now = {}, {p: p for p in notes}  # now: nome em cada ponto da história -> nome atual
    # As que mudaram no disco e ainda não têm commit usam a data do arquivo
    for item in git("ls-files", "-z", "-mo", "--exclude-standard", "*.md").split("\0"):
        if item in now:
            found[item] = date.fromtimestamp((vault / item).stat().st_mtime).isoformat()
    # -M100% só compara os hashes, então funciona em um clone sem o conteúdo antigo (blob:none)
    log = git("log", "--format=%x01%as %P", "--name-status", "-z", "-M100%", "--diff-filter=AMR")
    for commit in log.split("\x01")[1:]:
        head, *fields = [f.strip("\n") for f in commit.split("\0")]
        day, *parents = head.split()
        fields = iter(f for f in fields if f)
        for status in fields:
            path = next(fields)
            if status.startswith("R"):
                new = next(fields)
                if new in now:
                    now[path] = now.pop(new)
            elif parents and path in now:
                found.setdefault(now[path], day)
    for path, day in before.items():
        if path in now:
            found.setdefault(now[path], day)
    return found


def is_ignored(path: Path) -> bool:
    """Falso só quando o arquivo está em um repositório git que não o ignora."""
    path.parent.mkdir(parents=True, exist_ok=True)
    run = subprocess.run(["git", "-C", str(path.resolve().parent), "check-ignore", "-q", path.name], capture_output=True)
    return run.returncode != 1


def main() -> None:
    sys.stdout.reconfigure(encoding="utf-8")
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("vault", type=Path)
    ap.add_argument("--publico", action="append", required=True, help="pasta cujas notas saem com nome")
    ap.add_argument("--ocultar", action="append", default=[], help="nota de uma pasta pública que deve ficar sem nome")
    ap.add_argument("--sem-cor", action="append", default=[], help="pasta que não vira área, como um arquivo morto")
    ap.add_argument("--completo", action="store_true", help="tudo com nome; só para uso local")
    ap.add_argument("--saida", type=Path, required=True)
    ap.add_argument("--revisao", type=Path, help="lista local dos nomes que ficariam visíveis")
    ap.add_argument("--aprovados", action="append", type=Path, help="página publicada ou lista de nomes liberados")
    ap.add_argument("--datas", type=Path, help="datas de alteração anteriores ao primeiro commit")
    ap.add_argument("--pendentes", type=Path, help="onde gravar os nomes que aguardam aprovação")
    args = ap.parse_args()

    if args.completo and not is_ignored(args.saida):
        raise SystemExit("A versão completa tem nomes privados. Grave em uma pasta ignorada pelo git.")

    notes = list_notes(args.vault)
    prefixes = tuple(p.strip("/") + "/" for p in args.publico)
    unknown = [o for o in args.ocultar if o not in {title(p) for p in notes}]
    if unknown:
        raise SystemExit(f"--ocultar não encontrou: {unknown}")
    public = {p for p in notes if p.startswith(prefixes) and title(p) not in args.ocultar}
    if not public:
        raise SystemExit("Nenhuma nota nas pastas públicas; confira --publico.")
    if args.completo:
        public = set(notes)
    areas = find_areas(notes, prefixes, {f.strip("/") for f in args.sem_cor})

    def area_of(path: str) -> int:
        # Uma área pode ficar dentro de outra; vale a pasta mais específica
        inside = [i for i, f in enumerate(areas) if path.startswith(f + "/")]
        return max(inside, key=lambda i: len(areas[i]), default=-1)

    by_path = {p.removesuffix(".md").lower(): p for p in notes}
    by_name = defaultdict(list)
    for p in notes:
        by_name[PurePosixPath(p).name.removesuffix(".md").lower()].append(p)

    def resolve(target: str, source: str) -> str | None:
        key = target.strip("/").removesuffix(".md").lower()
        relative = str(PurePosixPath(source).parent / key).lower()
        if hit := by_path.get(key) or by_path.get(relative):
            return hit
        same = by_name.get(key.rsplit("/", 1)[-1], [])
        same = [p for p in same if p.removesuffix(".md").lower().endswith(key)]
        return min(same, key=lambda p: (p.count("/"), p)) if same else None

    edges, tagged = set(), defaultdict(set)
    for path in notes:
        links, tags = parse((args.vault / path).read_text(encoding="utf-8", errors="replace"))
        for target in links:
            if (hit := resolve(target, path)) and hit != path:
                edges.add(tuple(sorted((path, hit))))
        for tag in tags:
            tagged[tag].add(path)

    # Uma tag só sai com nome se nenhuma nota privada a usa.
    public_tags = {t for t, users in tagged.items() if users <= public}
    edges |= {(p, "#" + t) for t, users in tagged.items() for p in users}

    # Sem aprovação, o nome novo espera e a nota ou tag aparece como as privadas.
    named_areas = {area_of(p): AREA + area_label(areas[area_of(p)]) for p in public if area_of(p) >= 0}
    wanted = {title(p) for p in public} | {"#" + t for t in public_tags} | set(named_areas.values())
    pending = set()
    if args.aprovados and not args.completo:
        pending = wanted - set().union(*map(read_approved, args.aprovados))
        public = {p for p in public if title(p) not in pending}
        public_tags = {t for t in public_tags if "#" + t not in pending}
    shown = {i for i, name in named_areas.items() if name not in pending}
    if args.pendentes:
        args.pendentes.write_text("".join(n + "\n" for n in sorted(pending)), encoding="utf-8", newline="\n")

    # A ordem é embaralhada para a posição na lista não sugerir nome nem pasta.
    keys = stable_order(args.vault, notes + ["#" + t for t in tagged])
    index = {k: i for i, k in enumerate(keys)}

    dates = change_dates(args.vault, notes, read_dates(args.datas) if args.datas else {})

    def node(key: str) -> dict:
        if key.startswith("#") and key[1:] in tagged:
            return {"g": "t", "n": key} if key[1:] in public_tags else {"g": "t"}
        if key not in public:
            return {"g": "n"}
        dated = {"d": dates[key]} if key in dates else {}
        return {"g": "n", "n": title(key), "a": area_of(key) if area_of(key) in shown else -1} | dated

    data = {"full": args.completo, "areas": [area_label(f) if i in shown else None for i, f in enumerate(areas)],
            "nodes": [node(k) for k in keys], "links": sorted(sorted((index[a], index[b])) for a, b in edges)}
    while data["areas"] and data["areas"][-1] is None:
        data["areas"].pop()

    allowed = {title(p) for p in public} | {"#" + t for t in public_tags}
    leaked = {n["n"] for n in data["nodes"] if "n" in n} - allowed
    if leaked or any("d" in n and "n" not in n for n in data["nodes"]):
        raise SystemExit(f"{len(leaked)} nomes não autorizados ou data em nota sem nome; nada foi gravado.")

    payload = json.dumps(data, ensure_ascii=False, separators=(",", ":")).replace("<", "\\u003c")
    template = (Path(__file__).parent / "modelo.html").read_text(encoding="utf-8")
    if template.count("/*DADOS*/null") != 1:
        raise SystemExit("modelo.html precisa ter exatamente um /*DADOS*/null.")
    args.saida.parent.mkdir(parents=True, exist_ok=True)
    args.saida.write_text(template.replace("/*DADOS*/null", payload), encoding="utf-8", newline="\n")

    if args.revisao:
        shared = {t for t in tagged if t not in public_tags}
        reasons = defaultdict(list)
        for a, b in edges:
            for one, other in ((a, b), (b, a)):
                if one in public and other in by_path.values() and other not in public:
                    reasons[one].append("liga a nota privada")
        lines = ["# Nomes que ficariam públicos", "", f"{len(public)} notas e {len(public_tags)} tags.", ""]
        folders = defaultdict(list)
        for p in public:
            folders[str(PurePosixPath(p).parent)].append(p)
        for folder in sorted(folders):
            lines += [f"## {folder}", ""]
            for p in sorted(folders[folder]):
                why = "; ".join(f"{r} ({n}x)" if n > 1 else r for r, n in Counter(reasons[p]).items())
                lines.append(f"- {title(p)}" + (f" — *{why}*" if why else ""))
            lines.append("")
        lines += ["## Áreas com nome", "", ", ".join(a for a in data["areas"] if a), ""]
        lines += ["## Tags com nome", "", ", ".join(f"`#{t}`" for t in sorted(public_tags)) or "Nenhuma.", ""]
        lines += ["## Tags que ficam sem nome", "", ", ".join(f"`#{t}`" for t in sorted(shared)) or "Nenhuma.", ""]
        args.revisao.write_text("\n".join(lines), encoding="utf-8", newline="\n")

    print(f"{len(notes)} notas ({len(public)} com nome), {len(tagged)} tags ({len(public_tags)} com nome), {len(edges)} ligações")
    if pending:
        print(f"{len(pending)} nomes aguardam aprovação")
    print(f"{sum('d' in n for n in data['nodes'])} notas com data de alteração")
    print("Áreas:", ", ".join(a for a in data["areas"] if a))


if __name__ == "__main__":
    main()
