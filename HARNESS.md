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
| `tests/ArchitectureTests/AppSettingsTests.cs` (`appsettings*.json` versionados sem valores de conexão/segredo, AD-009) | sensor | computacional | `verify.sh quick` | sim (arquivo + caminho da chave) |
| CI no GitHub Actions (`.github/workflows/ci.yml`: `full`, `infra` e pacotes vulneráveis) | sensor | computacional | todo PR e push na `main` | sim (check do PR) |
| Code review humano no PR | sensor | inferencial | PR | — |

### Fitness de arquitetura
| Controle | Direção | Execução | Onde roda | Sinal p/ LLM? |
|---|---|---|---|---|
| `rules/architecture.md` (13 invariantes) | guia | inferencial | antes da geração | — |
| `tests/ArchitectureTests` (NetArchTest, invariantes 🧪 1–4) | sensor | computacional | `verify.sh quick` | sim (regra + tipos que violam) |

### Infraestrutura (fase 3)
Tudo no gate `infra`, via imagens Docker com tag fixa (nada instalado na máquina). Falha com `FAIL [infra:<passo>]`.

| Controle | Direção | Execução | Onde roda | Sinal p/ LLM? |
|---|---|---|---|---|
| `terraform fmt -check`, `validate` e `terraform test` (`mock_provider`, um `assert` por critério) nas duas raízes | sensor | computacional | `verify.sh infra` | sim (raiz + assert) |
| `tflint` (`infra/terraform/.tflint.hcl`) | sensor | computacional | `verify.sh infra` | sim |
| `hadolint` nos Dockerfiles | sensor | computacional | `verify.sh infra` | sim (linha + regra) |
| Imagens: build, usuário não-root, ≤ 250 MB, smoke do Simulator e do Host (`/health` na rede do compose) | sensor | computacional | `verify.sh infra` | sim (imagem + log do container) |
| `shellcheck` em `scripts/*.sh` e `scripts/hooks/*` + `aws-env.sh` inválido → exit 2 sem chamar `aws` | sensor | computacional | `verify.sh infra` | sim (código SCnnnn) |
| `actionlint` nos workflows + grep que proíbe `AWS_ACCESS_KEY_ID`/`AWS_SECRET_ACCESS_KEY` | sensor | computacional | `verify.sh infra` | sim |
| `docs/aws-setup.md` e `docs/adr/` | guia | inferencial | antes de mexer na AWS | — |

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
- **Tarefa de infra (Terraform, Dockerfile, workflow, script):** `scripts/verify.sh infra`.
- **PR:** CI no GitHub Actions (`full` + `infra` + pacotes vulneráveis) e code review humano.
- **Push na `main`:** CD (`deploy.yml`) com smoke `GET /health` no ALB depois do deploy.
- **Contínuo:** fora do escopo da fase 1.

## 4. Loop de autocorreção
- Todo sensor sai com código ≠ 0 e uma linha `FAIL [sensor] o que fazer`, que realimenta a próxima iteração.
- **Eval gates expostos ao loop:**
  | Gate | Comando | Pré-requisito |
  |---|---|---|
  | `quick` | `scripts/verify.sh quick` | .NET SDK 10 |
  | `full` | `scripts/verify.sh full` | Docker (`colima start`) |
  | `infra` | `scripts/verify.sh infra` | Docker (`colima start`) |
- **Memória:** `.specs/STATE.md` (decisões `AD-NNN` + handoff) e `tasks.md` da feature.
- **Bootstrap:** `scripts/bootstrap.sh` (branch, commits, handoff, tasks pendentes, infra).
- **Separação de papéis:** quem implementa não valida a feature. Um Verifier novo roda no fim de cada feature.

## 5. Steering log
| Data | Problema recorrente | Controle criado/ajustado |
|---|---|---|
| 2026-12-01 | `IModule.cs` commitado com whitespace fora do padrão | `dotnet format --verify-no-changes` no gate `quick` |
| 2026-12-01 | Preferência do dono: commits nunca atribuídos a IA | Hook `commit-msg` + regra no `AGENTS.md` |
| 2026-12-02 | `appsettings.Development.json` commitado com connection string e chaves locais | Regra do dono (AD-009): `AppSettingsTests` no gate `quick`; valores locais via `git stash` (README) |
