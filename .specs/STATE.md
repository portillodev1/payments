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
| AD-008 | Kafka na AWS roda como um broker KRaft (`apache/kafka:4.4.0`) num serviço ECS Fargate ARM64, descoberto por Cloud Map, sem persistência; não usamos MSK. Ver `docs/adr/0001-kafka-na-aws.md` | ~US$ 19/mês ligado 24/7 contra ~US$ 300 (MSK provisionado) e ~US$ 587 (MSK Serverless); desliga com o ambiente | 2026-12-02 |
| AD-009 | `appsettings*.json` versionados sem valores: `ConnectionStrings:*` e chaves terminadas em `BootstrapServers`, `ConnectionString`, `ApiKey`, `BaseUrl`, `Password` ou `Secret` ficam `""`, garantido por teste no gate `quick`; valores locais via `git stash`; na nuvem, Secrets Manager e variáveis de ambiente | Regra do dono: configuração de ambiente nunca entra no histórico do git | 2026-12-02 |

## Handoff

- **Feature:** fase-2 (confiabilidade) — concluída; T1–T22 + 3 fixes de teste; Verifier PASS na iteração 1 (65/65 requisitos, 179 testes, 15/17 mutantes mortos, M15 aceito)
- **Branch:** `feat/fase-2` (a partir da `main` em `ecd4223`, tag `v0.1.0`)
- **Próximo passo:** push + PR; depois do merge, tag `v0.2.0` na `main` e limpeza do `tasks.md`
- **Pendências menores (validation.md):** teste INB-05 poderia afirmar zero dead letters (mataria M15); os 3 níveis de retry dividem o grupo `<módulo>.retry` (rebalance pode esperar até 120 s); varredura de presos sem lock de linha
- **Bloqueios:** nenhum
