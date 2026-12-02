# STATE

## Decisions

| ID | Decisão | Motivo | Data |
|---|---|---|---|
| AD-001 | Monolito modular: `Gateway.Host` + `Acquirer.Simulator`; módulos só se falam por eventos de integração no Kafka | Fronteiras de microsserviço sem o custo operacional; permite extração na F6-07 | 2026-12-01 |
| AD-002 | `IIntegrationEvent` fica em `BuildingBlocks.Abstractions`, e `*.Contracts` referencia só esse projeto | O guia exige que os contratos implementem `IIntegrationEvent` e não dependam de Kafka/EF; `Messaging` traria Confluent.Kafka para todo consumidor de contrato | 2026-12-01 |
| AD-003 | Harness: `scripts/verify.sh quick` (build, format, domínio, arquitetura) e `full` (+ integração com Testcontainers) são os eval gates | Sensores computacionais baratos primeiro; integração só onde precisa de Docker | 2026-12-01 |
| AD-004 | Fase 1 em uma branch `feat/fase-1`, um commit por task, PR único no fim; commits sem atribuição a IA | Pedido do dono do projeto | 2026-12-01 |
| AD-005 | Falhas de consumo vão para tópicos por módulo (`<módulo>.retry.1..3`, `<módulo>.dlq`); o roteamento e o reprocess do admin republicam a mensagem existente direto no Kafka, fora da outbox (exceção à regra 7) | Destrava a partição sem perder mensagem; a inbox absorve duplicatas | 2026-12-01 |
| AD-006 | Idempotência da API: `payments.idempotency_keys` (Postgres) é a fonte da verdade; Redis só faz lock e cache, e a API funciona sem ele | Redis fora do ar não pode causar cobrança duplicada | 2026-12-01 |
| AD-007 | Fase 2 segue o modo do AD-004: branch `feat/fase-2`, um commit por task, PR único; commits sem atribuição a IA | Pedido do dono do projeto | 2026-12-01 |

## Handoff

- **Feature:** fase-2 (confiabilidade) — spec, design e tasks aprovados; execução em 3 lotes (T1–T8, T9–T14, T15–T22)
- **Branch:** `feat/fase-2` (a partir da `main` em `ecd4223`, tag `v0.1.0`)
- **Próximo passo:** lote 1 (T1–T8)
- **Bloqueios:** nenhum
