---
tags: [projeto, rag]
---
# Segundo Cérebro com RAG

Projeto para expor o vault do Obsidian para agentes via MCP, hospedado no Railway.

## Arquitetura
O serviço em .NET 10 indexa as notas no Postgres com pgvector e faz busca híbrida.
Relacionado: [[Railway]] e [[Hábitos de Sono|sono]].

## Próximos passos
- Configurar o webhook do GitHub #todo
