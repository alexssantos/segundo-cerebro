"""Lê e atualiza a issue do repositório do vault em que os nomes novos da constelação são aprovados.

Uso, dentro do GitHub Actions do vault (precisa do gh e de GH_TOKEN):
  python aprovar_nomes.py ler aprovados.txt       grava os nomes marcados na issue
  python aprovar_nomes.py gravar pendentes.txt    põe na issue os nomes que ainda esperam

A issue fica no repositório privado: os nomes só saem dele depois de marcados.
"""
import json
import re
import subprocess
import sys
from pathlib import Path

LABEL = "constelacao"
TITLE = "Constelação: nomes novos para aprovar"
ALL = "**Aprovar todos**"
ITEM = re.compile(r"^- \[([ xX])\] (.+?)\s*$", re.M)
INTRO = """Estas notas, tags ou áreas são novas nas pastas públicas do vault. Marque as que podem aparecer com nome na \
página pública; em cerca de um minuto elas são publicadas.

As que você não marcar continuam na constelação como pontos sem nome.
"""


def line_of(name: str) -> str:
    return f"`{name}`"


def ticked(body: str) -> tuple[set[str], bool]:
    """Linhas marcadas e se "Aprovar todos" está marcado."""
    marked = {text for mark, text in ITEM.findall(body) if mark in "xX"}
    return marked - {ALL}, ALL in marked


def approved(body: str) -> list[str]:
    marked, everything = ticked(body)
    lines = {text for _, text in ITEM.findall(body)} - {ALL} if everything else marked
    return sorted(text[1:-1] for text in lines if len(text) > 2 and text[0] == text[-1] == "`")


def render(names: list[str], old_body: str) -> str:
    marked, _ = ticked(old_body)
    rows = [f"- [{'x' if line_of(n) in marked else ' '}] {line_of(n)}" for n in names]
    return "\n".join([INTRO, f"- [ ] {ALL}", *rows, ""])


def gh(*args: str, body: str | None = None) -> str:
    return subprocess.run(["gh", *args], check=True, capture_output=True, encoding="utf-8", input=body).stdout


def find_issue() -> dict | None:
    found = json.loads(gh("issue", "list", "--label", LABEL, "--state", "all", "--limit", "20", "--json", "number,title,body,state"))
    return next((i for i in found if i["title"] == TITLE), None)


def write_issue(names: list[str]) -> None:
    issue = find_issue()
    if not issue:
        if names:
            gh("label", "create", LABEL, "--color", "9887ef", "--description", "Nomes da constelação pública", "--force")
            gh("issue", "create", "--title", TITLE, "--label", LABEL, "--body-file", "-", body=render(names, ""))
        return
    number, before = str(issue["number"]), {text for _, text in ITEM.findall(issue["body"])}
    if not names:
        if issue["state"] == "OPEN":
            gh("issue", "edit", number, "--body-file", "-", body="Nenhum nome esperando aprovação.\n")
            gh("issue", "close", number)
        return
    fresh = [n for n in names if line_of(n) not in before]
    if issue["state"] == "CLOSED":
        if not fresh:
            return  # fechada por você: só volta quando houver nome novo
        gh("issue", "reopen", number)
    gh("issue", "edit", number, "--body-file", "-", body=render(names, issue["body"]))
    if fresh:  # editar a issue não avisa ninguém; um comentário avisa
        gh("issue", "comment", number, "--body-file", "-", body="Novos na lista: " + ", ".join(map(line_of, fresh)) + "\n")


def main() -> None:
    action, path = sys.argv[1], Path(sys.argv[2])
    if action == "ler":
        issue = find_issue()
        names = approved(issue["body"]) if issue and issue["state"] == "OPEN" else []
        path.write_text("".join(n + "\n" for n in names), encoding="utf-8", newline="\n")
        print(f"{len(names)} nomes aprovados na issue")
    elif action == "gravar":
        names = [line for line in path.read_text(encoding="utf-8").splitlines() if line]
        write_issue(names)
        print(f"{len(names)} nomes esperando aprovação")
    else:
        raise SystemExit("Use ler ou gravar.")


if __name__ == "__main__":
    main()
