# Segundo cérebro

RAG sobre um vault do Obsidian, hospedado no Railway e acessível por agentes via **MCP** (Streamable HTTP) e **REST**.
.NET 10 (LTS) · ASP.NET Core · Postgres + pgvector · SDK oficial MCP C#.

## Arquitetura

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/arquitetura-dark.svg">
  <img alt="O vault Obsidian vai por git push ao GitHub; o rag-server no Railway busca o repositório, indexa no Postgres com pgvector e atende os agentes por MCP." src="docs/arquitetura-light.svg">
</picture>

As bolinhas marcam os conceitos de AI Engineer usados em cada componente. A versão interativa, com os fluxos e a descrição de cada peça, está em **https://alexssantos.github.io/segundo-cerebro/** (fonte em [`site/`](site/index.html)).

As notas também aparecem como uma **[constelação 3D](https://alexssantos.github.io/segundo-cerebro/constelacao/)**, gerada por [`tools/grafo`](tools/grafo/update_constelacao.py) a partir dos links e tags do vault. Só as notas das pastas escolhidas saem com nome; o conteúdo nunca é gravado, e a página não acessa o servidor nem o banco. Para atualizar:
```powershell
python tools/grafo/update_constelacao.py <vault> --publico "<pasta>" --saida site/constelacao/index.html --revisao previa-grafo/nomes-visiveis.md
```
Revise a lista de nomes antes de publicar.

Para atualizar sozinha a cada push do vault, um workflow no repositório do vault roda o mesmo script com `--aprovados`, que recebe a página já publicada. Nome que ainda não está nela sai como ponto sem nome e vai para `--pendentes`; [`aprovar_nomes.py`](tools/grafo/aprovar_nomes.py) mantém essa lista em uma issue do repositório privado, e só o que for marcado lá é publicado.

`--publico` pode ser repetido. Cada pasta com 10 notas ou mais vira uma área com cor própria (`--sem-cor "<pasta>"` deixa uma de fora); uma pasta pública mais funda, como a de um projeto, vira área com qualquer número de notas. Com `--completo`, todas as notas saem com nome: é só para uso local, e o script se recusa a gravar essa versão em um arquivo que o git possa versionar.

O tamanho do ponto acompanha os links: na nota, com outras notas; na tag, com as notas que a usam. A distância vem das ligações e da área, não do conteúdo: ligação dentro da mesma área puxa mais que entre áreas, e todos os pontos se repelem.

As cores "Atividade" vão do vermelho (alterada há pouco) ao azul (parada há mais de 6 meses). A data vem do git, e só acompanha notas com nome. O primeiro commit do vault não conta, por ser a importação; `--datas <arquivo>` informa as datas anteriores a ele, uma por linha, no formato `AAAA-MM-DD<tab>caminho`.

A interface usa React, [Motion](https://motion.dev) e [shadcn/ui](https://ui.shadcn.com) e fica em [`tools/grafo/ui`](tools/grafo/ui). O `modelo.html` é o resultado do build; depois de mudar a interface, gere-o de novo:
```powershell
npm --prefix tools/grafo/ui ci && npm --prefix tools/grafo/ui run build
```

## Como funciona

- **Fonte da verdade:** o repositório Git do vault. O serviço mantém um clone em `/data/vault` (volume).
- **Gatilhos de sync:** webhook `push` do GitHub, inicialização do serviço, timer de reserva (`Vault__SyncIntervalMinutes`, padrão 720, ou 12 horas) e `POST /admin/reindex`.
  Pedidos simultâneos se fundem num único sync até o HEAD mais recente.
- **Sync incremental:** `git diff --name-status` entre o último sha indexado e o HEAD. Só os chunks com hash novo vão para a API de embeddings.
  O `last_sha` só é gravado depois de tudo dar certo, então uma falha é refeita pelo próximo gatilho.
  Sem `last_sha`, ou depois de um force-push, faz um reindex completo, ainda reaproveitando embeddings por hash.
- **Indexação:** frontmatter, `#tags`, `[[wikilinks]]` (com backlinks resolvidos) e divisão por headings (~500 tokens por chunk).
  Cada chunk recebe o prefixo título, caminho, seção e tags antes de virar embedding.
- **Excalidraw:** de arquivos `*.excalidraw.md` só a seção "Text Elements" é indexada. O JSON comprimido do desenho é descartado.
- **Exclusões:** pastas ocultas (`.obsidian`, `.trash`), os prefixos em `Vault__Exclude__N` (padrão `private/`) e notas com `rag: false` no frontmatter.
- **Busca:** híbrida (vetor HNSW + full-text `portuguese`), combinada por Reciprocal Rank Fusion, com filtros por tag, pasta e data.

## Tools MCP

| Tool | Uso |
|---|---|
| `search_notes(query, limit?, mode?, tags?, folder?, since?)` | Busca híbrida, semântica ou por palavras-chave |
| `get_note(path)` | Nota completa, com tags, data, links e backlinks |
| `get_note_links(path)` | Links de saída (resolvidos) e backlinks, para navegar pelo grafo |
| `list_notes(folder?, tag?, limit?)` | Listagem |
| `recent_notes(limit?)` | Notas modificadas recentemente |
| `list_tags()` | Tags com contagem |

Todas são somente leitura. A mesma API existe em REST: `/api/search`, `/api/note?path=`, `/api/links?path=`, `/api/notes`, `/api/recent`, `/api/tags`.
O OpenAPI fica em `/openapi/v1.json`.

## Deploy no Railway

1. **Repositório do vault** (privado): no Obsidian, instale o **obsidian-git** e ative auto commit e push (ex.: 5 min) e *pull on startup*.
   Exemplo de `.gitignore` no vault: `.obsidian/workspace*`, `.obsidian/cache`, `.trash/`.
2. **Repositório deste projeto** no GitHub. É separado do vault.
3. **Projeto no Railway:**
   - O **Postgres oficial** do Railway, que já inclui pgvector. O serviço roda `CREATE EXTENSION vector` na inicialização.
   - Um serviço chamado `rag-server`, sem repositório conectado: quem publica é o GitHub Actions (veja [CI/CD](#cicd)). Nas configurações do serviço:
     Dockerfile `Dockerfile`, healthcheck `/health` (timeout 120 s), restart *On Failure* e **1 réplica**.
     Serviços novos do Railway não leem mais `railway.json`, então essas opções ficam no próprio serviço.
   - Um **volume** montado em `/data` nesse serviço.
   - Um domínio público (*Generate Domain*, porta 8080).
4. **Variáveis do serviço:**

   | Variável | Exemplo / observação |
   |---|---|
   | `DATABASE_URL` | `${{Postgres.DATABASE_URL}}` (referência; usa a rede privada) |
   | `Vault__RepoUrl` | `https://github.com/<usuario>/<vault>.git` |
   | `Vault__Branch` | `main` |
   | `Vault__GitToken` | Token *fine-grained* só deste repositório, **Contents: Read-only** |
   | `Vault__Exclude__0` | `private/` (adicione `__1`, `__2`...). Ex.: `Archive/`, `Templates/` |
   | `Embeddings__BaseUrl` | `https://api.openai.com/v1` ou `https://api.voyageai.com/v1` |
   | `Embeddings__ApiKey` | Chave do provedor |
   | `Embeddings__Model` | `text-embedding-3-small` (1536) ou `voyage-3.5` (1024) |
   | `Embeddings__Dimensions` | Tem que bater com o modelo |
   | `Embeddings__InputTypeDocument` / `Embeddings__InputTypeQuery` | Só para o Voyage: `document` / `query` |
   | `Security__AdminToken` | `${{ secret(48) }}`: o Railway gera o valor; protege `/admin/*` |
   | `Security__WebhookSecret` | `${{ secret(48) }}`: copie o valor gerado para o webhook do GitHub |

5. **Webhook no GitHub** (repositório do vault → Settings → Webhooks):
   - Payload URL: `https://<app>.up.railway.app/hooks/github`
   - Content type: `application/json`
   - Secret: o mesmo valor de `Security__WebhookSecret`
   - Eventos: *Just the push event*

6. **Criar um token para cada agente:**
   ```powershell
   curl.exe -X POST https://<app>.up.railway.app/admin/tokens -H "Authorization: Bearer <ADMIN_TOKEN>" -H "Content-Type: application/json" -d '{\"name\":\"claude-code\"}'
   ```
   O token aparece uma única vez. Para listar: `GET /admin/tokens`. Para revogar: `DELETE /admin/tokens/{id}`. Status do sync: `GET /admin/status`.

## CI/CD

| Evento | O que acontece |
|---|---|
| Pull request para `main` | Testes unitários e build da imagem Docker ([`ci.yml`](.github/workflows/ci.yml)) |
| Merge na `main` que muda o servidor | Os mesmos testes, depois deploy no Railway e espera pelo healthcheck ([`deploy.yml`](.github/workflows/deploy.yml)) |
| Merge na `main` que muda `site/` | Publicação da página ([`pages.yml`](.github/workflows/pages.yml)) |

Se um teste falhar, nada é publicado. Se a versão nova não ficar saudável, o Railway mantém a anterior no ar.
Para voltar atrás, reverta o commit na `main`, ou use *Rollback* no painel do Railway.

**Configuração, uma vez só:** no Railway, em *Project Settings → Tokens*, crie um token para o ambiente `production`.
No GitHub, salve o valor como o segredo `RAILWAY_TOKEN` do ambiente `production` (*Settings → Environments*).
Esse ambiente só aceita deploys da `main`, então pull requests não têm acesso ao token.
## Conectar agentes

**Claude Code (local):**
```powershell
claude mcp add --transport http obsidian https://<app>.up.railway.app/mcp --header "Authorization: Bearer orag_..."
```

**Claude Code remoto (nuvem):** no ambiente da nuvem, libere o domínio do Railway no acesso de rede e guarde o token como variável de ambiente ou secret.
No `.mcp.json` do repositório, referencie a variável e nunca o valor do token:
```json
{ "mcpServers": { "obsidian": { "type": "http", "url": "https://<app>.up.railway.app/mcp",
  "headers": { "Authorization": "Bearer ${OBSIDIAN_RAG_TOKEN}" } } } }
```
A sessão remota também pode clonar o repositório do vault e editar notas. O push dispara o webhook e o índice se atualiza.
Lembre que as exclusões do RAG **não** se aplicam a quem clona o repositório.

**Conector no claude.ai / Claude Desktop:** os conectores remotos usam OAuth, e este MVP só aceita tokens bearer. O OAuth está na fase 2.

## Trocar de vault ou de provedor (ex.: sair do `fake`)

O reaproveitamento de embeddings é por hash do texto, então vetores de outro modelo seriam reutilizados.
Ao trocar de provedor ou de modelo, mesmo com a mesma dimensão, zere o índice no console do Postgres do Railway antes do redeploy:
```sql
TRUNCATE notes CASCADE; UPDATE sync_state SET last_sha = NULL;
```

## Trocar de modelo de embeddings

A dimensão fica gravada na coluna `vector(N)`. Para trocar de modelo:
1. Rode `DROP TABLE chunks; UPDATE sync_state SET last_sha = NULL;`.
2. Ajuste as variáveis e faça o redeploy. O próximo sync reindexa tudo.

## Rodar localmente

Requer Docker com Compose. O compose usa embeddings falsos (bag-of-words), então não precisa de chave de API.
```powershell
git -C sample-vault init -b main; git -C sample-vault add -A; git -C sample-vault commit -m vault
docker compose up --build
```
Depois disso:
- Crie um token com `Authorization: Bearer local-admin-token`.
- Busque em `http://localhost:8080/api/search?q=sono`.
- Ou conecte o MCP em `http://localhost:8080/mcp`.

Para os testes unitários: `dotnet test`.

## Próximas fases

- OAuth 2.1 para conectores do claude.ai.
- Tool `append_to_inbox`, que faz commit em `Inbox/` com um token de escrita.
- Rerank (Voyage/Cohere).
- Expansão da busca pelo grafo de links.
- Extração de texto de PDFs e anexos.
