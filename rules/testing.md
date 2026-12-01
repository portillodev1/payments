# Regras de teste

| Camada | Tipo | Onde | Profundidade |
|---|---|---|---|
| `*.Domain` | unit (xUnit, sem mocks) | `tests/<Módulo>.Domain.Tests` | Toda regra e transição, 1:1 com os critérios da spec |
| Fronteiras | arquitetura (NetArchTest) | `tests/ArchitectureTests` | Uma regra por invariante 🧪 de `rules/architecture.md` |
| Endpoints, outbox, consumers, fluxo ponta a ponta | integração (`WebApplicationFactory` + Testcontainers Postgres/Kafka) | `tests/IntegrationTests` | Caminho feliz + erros listados na spec |
| Entidades de config, DI, migrations | nenhum | — | Só gate de build |

1. O teste nasce do critério de aceite da spec, não da implementação.
2. Nunca apagar, pular (`Skip`) ou enfraquecer um teste para o gate passar.
3. Testes de integração esperam por resultado assíncrono com polling e timeout, nunca `Task.Delay` fixo.
4. O adquirente é substituído por um fake (`IAcquirerClient`) nos testes de integração.
5. Nome do teste descreve o comportamento em português: `Pagamento_recusado_nao_pode_ser_autorizado`.
