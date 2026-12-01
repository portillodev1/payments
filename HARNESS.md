# HARNESS.md — Manifesto de Harness

> Manifesto vivo do harness deste repositório. Atualize ao adicionar ou alterar um controle ou ao aplicar uma decisão de steering.

## 1. Harnessability
- **Linguagem/tipagem:** C# com `Nullable` e `TreatWarningsAsErrors` (`Directory.Build.props`). O compilador é o primeiro sensor.
- **Fronteiras de módulo:** claras. Um projeto por camada e por módulo; a fronteira é verificada por teste de arquitetura.
- **Frameworks fortes:** ASP.NET Core Minimal APIs, EF Core + Npgsql, Confluent.Kafka, xUnit, Testcontainers.
- **Situação:** greenfield (fase 1). O harness entra antes do código de negócio.

## 2. Controles por categoria

### Manutenibilidade
| Controle | Direção | Execução | Onde roda | Sinal p/ LLM? |
|---|---|---|---|---|
| `AGENTS.md` (índice) + `rules/*.md` | guia | inferencial | antes da geração | — |
| Compilador com `TreatWarningsAsErrors` + nullable | sensor | computacional | `verify.sh` | sim (arquivo:linha) |
| `dotnet format --verify-no-changes` | sensor | computacional | `verify.sh` | sim (arquivo:linha + comando de correção) |
| Hook `commit-msg` (Conventional Commits, sem atribuição a IA) | sensor | computacional | commit | sim |
| Code review humano no PR | sensor | inferencial | PR | — |

### Fitness de arquitetura
| Controle | Direção | Execução | Onde roda | Sinal p/ LLM? |
|---|---|---|---|---|
| `rules/architecture.md` (13 invariantes) | guia | inferencial | antes da geração | — |
| `tests/ArchitectureTests` (NetArchTest, invariantes 🧪 1–4) | sensor | computacional | `verify.sh quick` | sim (regra + tipos que violam) |

### Comportamento
| Controle | Direção | Execução | Onde roda | Sinal p/ LLM? |
|---|---|---|---|---|
| Spec da feature (`.specs/features/*/spec.md`, critérios EARS) | guia | inferencial | antes da geração | — |
| Testes de domínio (`tests/*.Domain.Tests`) | sensor | computacional | `verify.sh quick` | sim |
| Testes de integração ponta a ponta (Testcontainers Postgres + Kafka) | sensor | computacional | `verify.sh full` | sim |
| Verifier independente + sensor de discriminação (mutantes) | sensor | inferencial + computacional | fim da feature | sim (`validation.md`) |

## 3. Posicionamento no ciclo de vida ("keep quality left")
- **Durante a tarefa:** `scripts/verify.sh quick` (segundos, sem Docker).
- **Fim de tarefa com integração / fim de fase:** `scripts/verify.sh full`.
- **Commit:** hook `commit-msg` (`scripts/install-hooks.sh`).
- **PR:** code review humano. CI no GitHub Actions entra na F3-08.
- **Contínuo:** fora do escopo da fase 1.

## 4. Loop de autocorreção
- Todo sensor sai com código ≠ 0 e uma linha `FAIL [sensor] o que fazer`, que realimenta a próxima iteração.
- **Eval gates expostos ao loop:**
  | Gate | Comando | Pré-requisito |
  |---|---|---|
  | `quick` | `scripts/verify.sh quick` | .NET SDK 10 |
  | `full` | `scripts/verify.sh full` | Docker (`colima start`) |
- **Memória:** `.specs/STATE.md` (decisões `AD-NNN` + handoff) e `tasks.md` da feature.
- **Bootstrap:** `scripts/bootstrap.sh` (branch, commits, handoff, tasks pendentes, infra).
- **Separação de papéis:** quem implementa não valida a feature. Um Verifier novo roda no fim de cada feature.

## 5. Steering log
| Data | Problema recorrente | Controle criado/ajustado |
|---|---|---|
| 2026-12-01 | `IModule.cs` commitado com whitespace fora do padrão | `dotnet format --verify-no-changes` no gate `quick` |
| 2026-12-01 | Preferência do dono: commits nunca atribuídos a IA | Hook `commit-msg` + regra no `AGENTS.md` |
