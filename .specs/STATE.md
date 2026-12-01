# STATE

## Decisions

| ID | Decisão | Motivo | Data |
|---|---|---|---|
| AD-001 | Monolito modular: `Gateway.Host` + `Acquirer.Simulator`; módulos só se falam por eventos de integração no Kafka | Fronteiras de microsserviço sem o custo operacional; permite extração na F6-07 | 2026-12-01 |
| AD-002 | `IIntegrationEvent` fica em `BuildingBlocks.Abstractions`, e `*.Contracts` referencia só esse projeto | O guia exige que os contratos implementem `IIntegrationEvent` e não dependam de Kafka/EF; `Messaging` traria Confluent.Kafka para todo consumidor de contrato | 2026-12-01 |
| AD-003 | Harness: `scripts/verify.sh quick` (build, format, domínio, arquitetura) e `full` (+ integração com Testcontainers) são os eval gates | Sensores computacionais baratos primeiro; integração só onde precisa de Docker | 2026-12-01 |
| AD-004 | Fase 1 em uma branch `feat/fase-1`, um commit por task, PR único no fim; commits sem atribuição a IA | Pedido do dono do projeto | 2026-12-01 |

## Handoff

- **Feature:** fase-1 (núcleo) — concluída; Verifier PASS (38/38 requisitos, 10/10 mutantes mortos)
- **Branch:** `feat/fase-1`, PR aberto para review
- **Próximo passo:** code review do PR; depois do merge, tag `v0.1.0` na `main` e limpeza do `tasks.md`
- **Pendências menores (validation.md):** `processing.payment_attempts.completed_at` nullable; PRC-04 sem teste de timeout real nem de outros 5xx
- **Bloqueios:** nenhum
