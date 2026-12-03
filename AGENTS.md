# AGENTS.md

Gateway de pagamentos orientado a eventos (.NET 10, Kafka, PostgreSQL). Monolito modular: um
executável (`Gateway.Host`) com módulos isolados que só se falam por eventos no Kafka, mais o
`Acquirer.Simulator` como sistema externo.

## Comece aqui
1. `scripts/bootstrap.sh` — branch, estado, próximo passo e infra, sem reler o repo.
2. `.specs/STATE.md` — decisões (`AD-NNN`) e handoff da sessão anterior.
3. Feature em andamento: `.specs/features/<feature>/` (spec, design, tasks).

## Mapa
| Caminho | O que é |
|---|---|
| `src/Gateway.Host` | Host: só registra módulos (`IModule`) e infraestrutura transversal |
| `src/Acquirer.Simulator` | Adquirente falso (outra app, porta 5100) |
| `src/BuildingBlocks/*` | Infra compartilhada sem regra de negócio (IModule, eventos, outbox, Kafka, EF) |
| `src/Modules/<M>/<M>.{Contracts,Domain,Application,Infrastructure,Module}` | Um módulo |
| `tests/*` | Domínio (unit), arquitetura e integração (Testcontainers) |
| `infra/terraform/{bootstrap,env}` | AWS: `bootstrap` (state, ECR, OIDC, budget; aplicada uma vez pelo dono) e `env` (ambiente `demo`, aplicada pelo CD) |
| `.github/workflows` | `ci.yml` (gates `full` + `infra` em todo PR) e `deploy.yml` (CD por OIDC na `main`) |
| `docs/` | Para humanos: `aws-setup.md` (conta e primeiro deploy) e `adr/` |
| `HARNESS.md` | Guias, sensores e eval gates deste repo |

Plano do produto (fora do repo): `~/career-ops/projects/gateway-de-pagamentos/` (`ROADMAP.md`, `docs/TASKS.md`, `docs/fase-N.md`).

## Regras (carregue só a que a tarefa toca)
- Fronteiras de módulo, outbox, Kafka, banco: `rules/architecture.md`
- Testes e definição de pronto: `rules/testing.md`

## Comandos
| Objetivo | Comando |
|---|---|
| Subir Postgres + Kafka + tópicos | `scripts/infra-up.sh` |
| Gate rápido (build, format, unit, arquitetura) | `scripts/verify.sh quick` |
| Gate completo (+ integração, exige Docker) | `scripts/verify.sh full` |
| Gate de infra (Terraform, imagens, workflows, scripts; exige Docker) | `scripts/verify.sh infra` |
| Ligar/desligar o ambiente AWS (só o dono, com credencial) | `scripts/aws-env.sh up\|down\|status` |
| Corrigir formatação | `dotnet format Gateway.slnx` |
| Nova migration | `dotnet ef migrations add <Nome> --context <Ctx> --project <Infra> --startup-project src/Gateway.Host --output-dir Persistence/Migrations` |

## Pronto quando
Uma tarefa só termina quando `scripts/verify.sh` (nível do gate da tarefa) sai com código 0.
O agente não declara "pronto" por inspeção: o sensor decide.

## Git
- Conventional Commits (`feat(payments): ...`), um commit por tarefa.
- Uma branch e um PR por task (AD-010). Task que depende de outra ainda não mergeada espera a aprovação do dono;
  tasks independentes podem andar em paralelo, cada uma a partir da `main`.
- **Nunca** colocar o Claude como autor nem adicionar `Co-Authored-By` ou qualquer atribuição a IA.
  O hook `scripts/hooks/commit-msg` rejeita (instale com `scripts/install-hooks.sh`).
- Push, PR e merge só com pedido explícito.
