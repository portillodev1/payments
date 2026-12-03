# STATE

## Decisions

| ID | Decisão | Motivo | Data |
|---|---|---|---|
| AD-001 | Monolito modular: `Gateway.Host` + `Acquirer.Simulator`; módulos só se falam por eventos de integração no Kafka | Fronteiras de microsserviço sem o custo operacional; permite extração na F6-07 | 2026-12-01 |
| AD-002 | `IIntegrationEvent` fica em `BuildingBlocks.Abstractions`, e `*.Contracts` referencia só esse projeto | O guia exige que os contratos implementem `IIntegrationEvent` e não dependam de Kafka/EF; `Messaging` traria Confluent.Kafka para todo consumidor de contrato | 2026-12-01 |
| AD-003 | Harness: `scripts/verify.sh quick` (build, format, domínio, arquitetura) e `full` (+ integração com Testcontainers) são os eval gates | Sensores computacionais baratos primeiro; integração só onde precisa de Docker | 2026-12-01 |
| AD-004 | Fase 1 em uma branch `feat/fase-1`, um commit por task, PR único no fim; commits sem atribuição a IA (substituída por AD-010) | Pedido do dono do projeto | 2026-12-01 |
| AD-005 | Falhas de consumo vão para tópicos por módulo (`<módulo>.retry.1..3`, `<módulo>.dlq`); o roteamento e o reprocess do admin republicam a mensagem existente direto no Kafka, fora da outbox (exceção à regra 7) | Destrava a partição sem perder mensagem; a inbox absorve duplicatas | 2026-12-01 |
| AD-006 | Idempotência da API: `payments.idempotency_keys` (Postgres) é a fonte da verdade; Redis só faz lock e cache, e a API funciona sem ele | Redis fora do ar não pode causar cobrança duplicada | 2026-12-01 |
| AD-007 | Fase 2 segue o modo do AD-004: branch `feat/fase-2`, um commit por task, PR único; commits sem atribuição a IA (substituída por AD-010) | Pedido do dono do projeto | 2026-12-01 |
| AD-008 | Kafka na AWS roda como um broker KRaft (`apache/kafka:4.4.0`) num serviço ECS Fargate ARM64, descoberto por Cloud Map, sem persistência; não usamos MSK. Ver `docs/adr/0001-kafka-na-aws.md` | ~US$ 19/mês ligado 24/7 contra ~US$ 300 (MSK provisionado) e ~US$ 587 (MSK Serverless); desliga com o ambiente | 2026-12-02 |
| AD-009 | `appsettings*.json` versionados sem valores: `ConnectionStrings:*` e chaves terminadas em `BootstrapServers`, `ConnectionString`, `ApiKey`, `BaseUrl`, `Password` ou `Secret` ficam `""`, garantido por teste no gate `quick`; valores locais via `git stash`; na nuvem, Secrets Manager e variáveis de ambiente | Regra do dono: configuração de ambiente nunca entra no histórico do git | 2026-12-02 |
| AD-010 | Uma branch e um PR por task (substitui o PR único por fase de AD-004/AD-007). Task que depende de outra ainda não mergeada espera a aprovação do dono; tasks independentes podem andar em paralelo, cada uma a partir da `main`. Commits sem atribuição a IA | PRs de fase (#3, #4) ficaram longos demais para revisar | 2026-12-03 |

## Handoff

- **Feature:** nenhuma em andamento. Fase 3 (nuvem) mergeada no PR #4 (`c8b5cc8`), tag `v0.3.0`; Verifier PASS (68/68)
- **Branch:** `main`
- **Próximo passo:** primeiro deploy pelo dono seguindo `docs/aws-setup.md`; depois, spec da fase 4 (observabilidade) já no modo de AD-010 (um PR por task)
- **PRs abertos:** #5 (ADR 0002, SonarQube Cloud, proposto)
- **Pendências menores (fase-3/validation.md):** o smoke do CD não tem sensor computacional (F8, aceito: só actionlint); `KafkaTopicProvisionerTests` falham se outros containers disputam a VM do Docker
- **Bloqueios:** nenhum
