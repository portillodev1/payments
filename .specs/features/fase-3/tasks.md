# Fase 3 — Nuvem Tasks

## Execution Protocol (MANDATORY -- do not skip)

Implement these tasks with the `tlc-spec-driven` skill: **activate it by name and follow its Execute flow and Critical Rules.** Do not search for skill files by filesystem path. The skill is the source of truth for the full flow (per-task cycle, sub-agent delegation, adequacy review, Verifier, discrimination sensor).

**If the skill cannot be activated, STOP and tell the user - do not proceed without it.**

Project glue: `AGENTS.md`, `rules/architecture.md`, `rules/testing.md`, `HARNESS.md`, `.specs/STATE.md`.
Commits: Conventional Commits, autor = dono do repositório, **sem `Co-Authored-By` nem atribuição a IA** (o hook `scripts/hooks/commit-msg` rejeita).
**Nunca** commitar `appsettings*.json` com valores preenchidos (AD-009): valores locais só via `git stash apply`, fora do commit.
**Nenhum** `terraform apply`, `aws` com credencial real, push ou PR nesta execução.

---

**Design**: `.specs/features/fase-3/design.md`
**Status**: Approved

---

## Test Coverage Matrix

> Generated from codebase, project guidelines, and spec - confirm before Execute. Guidelines found: `rules/testing.md`, `HARNESS.md`, matriz da fase 2.

| Code Layer | Required Test Type | Coverage Expectation | Location Pattern | Run Command |
| ---------- | ------------------ | -------------------- | ---------------- | ----------- |
| Regras de repositório (appsettings) | arquitetura | CFG-01/02: cada sufixo de chave proibido + `ConnectionStrings:*`; mensagem com arquivo e chave | `tests/ArchitectureTests/*.cs` | `scripts/verify.sh quick` |
| Host (`migrate`), migrator, provisionador de tópicos | integração (Testcontainers; processo real para o Host) | MIG-01..05: feliz, idempotência, banco fora, Kafka fora, argumento inválido | `tests/IntegrationTests/Hosting/*.cs` | `scripts/verify.sh full` |
| Dockerfiles / imagens | sensor de imagem (`hadolint` + build + usuário + tamanho + smoke) | IMG-01..06, cada imagem | `scripts/verify.sh` (seção `infra`) | `scripts/verify.sh infra` |
| Terraform | `terraform test` com `mock_provider` + `fmt`/`validate`/`tflint` | Cada AC de ACC/TFB/TFD/TFC/MIG-06 com um `assert` próprio (lição L-004: um assert por caso listado) | `infra/terraform/<raiz>/tests/*.tftest.hcl` | `scripts/verify.sh infra` |
| Workflows GitHub | `actionlint` | CI-01..05, CD-01..08 conferidos na estrutura + lint | `.github/workflows/*.yml` | `scripts/verify.sh infra` |
| Scripts shell | `shellcheck` + caminho de uso inválido | OPS-05/06; caminhos AWS reais ficam para o dono | `scripts/*.sh` | `scripts/verify.sh infra` |
| ADR, docs, regras | none | build gate only | - | `scripts/verify.sh quick` |

## Gate Check Commands

> Generated from codebase - confirm before Execute.

| Gate Level | When to Use | Command |
| ---------- | ----------- | ------- |
| Quick | Tasks com testes de arquitetura ou só docs | `scripts/verify.sh quick` |
| Full | Tasks com testes de integração | `scripts/verify.sh full` |
| Infra | Tasks de Dockerfile, Terraform, workflow ou script | `scripts/verify.sh infra` |
| Build | Fim de cada fase | `scripts/verify.sh full && scripts/verify.sh infra` |

---

## Execution Plan

As fases rodam em ordem: toda task depende implicitamente das fases anteriores. `Depends on` lista só dependências dentro da fase.

### Phase 1: Aplicação pronta para container

```
T1 → T2 → T3 → T4
```

### Phase 2: Decisão e bootstrap da conta

```
T5 → T6 → T7
```

### Phase 3: Ambiente `env`

```
T8 → T9 → T10 → T11 → T12 → T13
```

### Phase 4: Pipeline, operação e documentação

```
T14 → T15 → T16 → T17 → T18
```

---

## Task Breakdown

### T1: Sensor de appsettings e Development sem valores ✅

**What**: Teste de arquitetura que falha com valor preenchido em chave de conexão/segredo de qualquer `appsettings*.json` versionado; esvaziar essas chaves no `src/Gateway.Host/appsettings.Development.json`; seção "Rodando localmente (valores via git stash)" no README; AD-009 no `STATE.md`.
**Where**: `tests/ArchitectureTests/AppSettingsTests.cs`
**Depends on**: None
**Reuses**: projeto `tests/ArchitectureTests`
**Requirement**: CFG-01, CFG-02, CFG-03

**Tools**:

- MCP: NONE
- Skill: NONE

**Done when**:

- [x] Um teste por regra: `ConnectionStrings:*` e cada sufixo (`BootstrapServers`, `ConnectionString`, `ApiKey`, `BaseUrl`, `Password`, `Secret`) testado com JSON em memória contendo valor → falha com `arquivo` + `Caminho:Da:Chave`
- [x] Um teste varre os arquivos versionados (`git ls-files`) e passa depois do esvaziamento
- [x] `Modules`, `Database:MigrateOnStartup`, `Logging` e `AllowedHosts` continuam no `Development.json`
- [x] README explica: criar o stash uma vez com os valores locais e `git stash apply` antes de `dotnet run`; `git checkout -- <arquivo>` antes de commitar
- [x] Gate check passes: `scripts/verify.sh quick`

**Tests**: arquitetura
**Gate**: quick

**Commit**: `chore(config): keep committed appsettings free of connection values`

---

### T2: Migrator por DbContext e provisionador de tópicos ✅

**What**: `IDatabaseMigrator` registrado por `AddMigrateOnStartup<T>`; `AddKafkaTopics` + `KafkaTopicProvisioner.EnsureTopicsAsync`; registro dos tópicos assinados + `FailureTopics.All` no ponto de registro dos workers e dos tópicos publicados em cada módulo.
**Where**: `src/BuildingBlocks/BuildingBlocks.Messaging/Topics/KafkaTopicProvisioner.cs`
**Depends on**: T1
**Reuses**: `MigrateOnStartup.cs:24`, `FailureTopics.All`, `MessagingServiceCollectionExtensions.cs:59`
**Requirement**: MIG-02, MIG-03

**Tools**:

- MCP: `context7` (Confluent.Kafka AdminClient)
- Skill: NONE

**Done when**:

- [x] Contra um Kafka **próprio do teste** (sem os tópicos do fixture): cria os 12 tópicos do compose com 3 partições e RF 1
- [x] Segunda chamada não altera nada e não lança
- [x] Tópico pré-existente com 1 partição fica com 1 partição (warning logado)
- [x] Bootstrap inacessível com `Kafka:AdminTimeout` curto → lança em menos de 15 s
- [x] A lista registrada com Payments + Processing é exatamente a do `kafka-init` do `docker-compose.yml`
- [x] Gate check passes: `scripts/verify.sh full`; test count anterior + novos, sem remoções

**Tests**: integração
**Gate**: full

**Commit**: `feat(messaging): provision kafka topics registered by modules`

---

### T3: Modo `migrate` do Host ✅

**What**: `Program` despacha `migrate` para `MigrateCommand.RunAsync` (migrations + tópicos, exit 0/1) e rejeita argumento desconhecido com exit 2; o builder recebe os args sem `migrate`.
**Where**: `src/Gateway.Host/MigrateCommand.cs`
**Depends on**: T2
**Reuses**: registro de módulos do `Program.cs`, `IDatabaseMigrator`, `KafkaTopicProvisioner`
**Requirement**: MIG-01, MIG-03, MIG-04, MIG-05

**Tools**:

- MCP: NONE
- Skill: NONE

**Done when**:

- [x] Teste roda o processo real (`dotnet <saída>/Gateway.Host.dll migrate`, config por variável de ambiente) contra Postgres e Kafka vazios: exit 0, tabelas dos schemas `payments` e `processing` existem, tópicos existem, saída sem `Now listening on`
- [x] Segunda execução: exit 0, nenhuma migration aplicada
- [x] Postgres inacessível → exit ≠ 0 com erro logado
- [x] Kafka inacessível → exit ≠ 0 com erro logado
- [x] Argumento `foo` → exit 2 e log com os modos aceitos; `--Chave=valor` sozinho não é rejeitado
- [x] Testes existentes de `WebApplicationFactory` seguem verdes
- [x] Gate check passes: `scripts/verify.sh full`

**Tests**: integração
**Gate**: full

**Commit**: `feat(host): add migrate mode for one-off schema and topic setup`

---

### T4: Dockerfiles e seção de imagens do gate `infra` ✅

**What**: Dockerfiles multi-stage do Host e do Simulator, `.dockerignore`, e `scripts/verify.sh infra` com: checagem do Docker (mesma mensagem do `full`), `hadolint`, build das duas imagens, usuário ≠ root, tamanho ≤ 250 MB, smoke do Simulator (`POST /authorizations` `tok_approved` → 200) e do Host na rede do compose (`GET /health` → 200).
**Where**: `src/Gateway.Host/Dockerfile`
**Depends on**: T3
**Reuses**: `scripts/verify.sh` (`step`/`fail`), `docker-compose.yml`
**Requirement**: IMG-01, IMG-02, IMG-03, IMG-04, IMG-05, IMG-06, GATE-01, GATE-02, GATE-03

**Tools**:

- MCP: NONE
- Skill: NONE

**Done when**:

- [x] `scripts/verify.sh infra` passa; cada passo falha com `FAIL [infra:<passo>]` (conferido plantando `USER root` e removendo depois)
- [x] Imagens: `sdk:10.0.402` no build, `aspnet:10.0.15-noble-chiseled` no runtime
- [x] `.dockerignore` exclui `bin/`, `obj/`, `.git/`, `.specs/`, `tests/`
- [x] Containers do smoke são removidos no fim (trap), mesmo em falha
- [x] Gate check passes: `scripts/verify.sh infra` e `scripts/verify.sh quick`

**Tests**: sensor de imagem
**Gate**: infra

**Commit**: `build(docker): add multi-stage images and infra gate image checks`

---

### T5: ADR do Kafka na AWS ✅

**What**: `docs/adr/0001-kafka-na-aws.md` comparando MSK Serverless, MSK provisionado e Kafka no ECS com custo mensal (fonte + data), decisão e consequências (efêmero, sem HA, IPv4 público); AD-008 no `STATE.md`.
**Where**: `docs/adr/0001-kafka-na-aws.md`
**Depends on**: None
**Reuses**: decisões da spec
**Requirement**: ADR-01, ADR-02

**Tools**:

- MCP: NONE
- Skill: NONE (WebSearch para os preços)

**Done when**:

- [x] Cada preço citado tem URL da página oficial de preços e data da consulta
- [x] AD-008 aponta para o ADR
- [x] Gate check passes: `scripts/verify.sh quick`

**Tests**: none
**Gate**: quick

**Commit**: `docs(adr): record kafka on ecs decision`

---

### T6: Bootstrap — state, ECR e budget ✅

**What**: Raiz `infra/terraform/bootstrap` com bucket de state (versionado, SSE, sem acesso público), ECR `gateway-host` e `acquirer-simulator` (imutável, scan on push, lifecycle 10), budget com 4 avisos e validação de e-mail; testes; passos Terraform no gate `infra` (`fmt -check`, `init -backend=false`, `validate`, `test`, `tflint`) para cada raiz em `infra/terraform/*`.
**Where**: `infra/terraform/bootstrap/tests/bootstrap.tftest.hcl`
**Depends on**: T5
**Reuses**: formato do gate de T4
**Requirement**: ACC-01, ACC-02, ACC-04, TFB-01, TFB-03, TFB-04, GATE-01

**Tools**:

- MCP: `context7` (provider AWS 6.x)
- Skill: NONE

**Done when**:

- [x] Um `run`/`assert` por AC listado (limite 30, cada um dos 4 avisos com tipo e limiar, e-mail inválido → `expect_failures`)
- [x] `aws_caller_identity` sobrescrito com `override_data` no teste
- [x] `.terraform.lock.hcl` versionado; `.terraform/` no `.gitignore`
- [x] Gate check passes: `scripts/verify.sh infra`

**Tests**: terraform test
**Gate**: infra

**Commit**: `feat(infra): add terraform bootstrap with state, ecr and budget`

---

### T7: Bootstrap — OIDC e papel de deploy ✅

**What**: OIDC provider do GitHub e papel `gateway-deploy` com trust restrito (TFB-05) e policy por serviço sem `*`/`*` (TFB-06), IAM limitado a roles com path `/gateway/`; outputs `deploy_role_arn`, `state_bucket`, `ecr_repository_urls`.
**Where**: `infra/terraform/bootstrap/github_oidc.tf`
**Depends on**: T6
**Reuses**: raiz de T6
**Requirement**: TFB-05, TFB-06

**Tools**:

- MCP: `context7`
- Skill: NONE

**Done when**:

- [x] Asserts: `aud` = `sts.amazonaws.com`; `sub` aceita exatamente os 2 valores da spec; nenhum statement com `Action` `*` e `Resource` `*`; sem anexo de `AdministratorAccess`
- [x] Gate check passes: `scripts/verify.sh infra`

**Tests**: terraform test
**Gate**: infra

**Commit**: `feat(infra): add github oidc deploy role`

---

### T8: Env — backend e rede ✅

**What**: Raiz `infra/terraform/env` com backend S3 parcial (`use_lockfile = true`), VPC, 2 subnets públicas + 2 privadas em AZs distintas, IGW, rotas e security groups de todos os componentes.
**Where**: `infra/terraform/env/network.tf`
**Depends on**: None
**Reuses**: padrão de teste de T6
**Requirement**: TFB-02, TFB-07, TFB-08, TFB-09

**Tools**:

- MCP: `context7`
- Skill: NONE

**Done when**:

- [x] Asserts: 2 públicas + 2 privadas, AZs distintas; nenhum `aws_nat_gateway`; tabela das privadas sem rota `0.0.0.0/0`; backend com `use_lockfile`
- [x] Gate check passes: `scripts/verify.sh infra`

**Tests**: terraform test
**Gate**: infra

**Commit**: `feat(infra): add env network without nat`

---

### T9: Env — RDS e segredos ✅

**What**: RDS PostgreSQL 17 `db.t4g.micro`, 20 GB gp3, criptografado, privado; `random_password`; segredos `connection-string` e `admin-api-key` no Secrets Manager.
**Where**: `infra/terraform/env/rds.tf`
**Depends on**: T8
**Reuses**: SGs de T8
**Requirement**: TFD-01, TFD-02

**Tools**:

- MCP: `context7` (Npgsql: confirmar `SSL Mode=Require` sem validação de certificado)
- Skill: NONE

**Done when**:

- [x] Asserts: engine/versão/classe/storage/criptografia; `publicly_accessible = false`; SG do RDS aceita 5432 só dos SGs do Host e do migrate
- [x] Gate check passes: `scripts/verify.sh infra`

**Tests**: terraform test
**Gate**: infra

**Commit**: `feat(infra): add rds postgres and secrets`

---

### T10: Env — Cloud Map, Kafka e Redis ✅

**What**: Namespace `gateway.local`, cluster ECS, serviços Fargate ARM64 de Kafka (KRaft, listener anunciado pelo DNS) e Redis, log groups com retenção 7.
**Where**: `infra/terraform/env/kafka.tf`
**Depends on**: T9
**Reuses**: versões do `docker-compose.yml`
**Requirement**: TFD-03, TFD-04, TFD-05, TFD-06, TFC-07

**Tools**:

- MCP: `context7`
- Skill: NONE

**Done when**:

- [x] Asserts: imagens `apache/kafka:4.4.0` e `redis:7.4.8`; registro `kafka`/`redis` no Cloud Map; `KAFKA_ADVERTISED_LISTENERS` com `kafka.gateway.local:9092`; SGs só dos SGs consumidores; log groups com 7 dias
- [x] Gate check passes: `scripts/verify.sh infra`

**Tests**: terraform test
**Gate**: infra

**Commit**: `feat(infra): add kafka and redis services on ecs`

---

### T11: Env — Simulator e roles das tasks ✅

**What**: Execution role (ECR, logs, `GetSecretValue` só nos 2 ARNs) e task role; serviço do Simulator em `simulator.gateway.local:8080`, sem entrada pública.
**Where**: `infra/terraform/env/simulator.tf`
**Depends on**: T10
**Reuses**: cluster e namespace de T10
**Requirement**: TFC-05, TFC-07, TFC-08

**Tools**:

- MCP: `context7`
- Skill: NONE

**Done when**:

- [x] Asserts: policy da execution role com `secretsmanager:GetSecretValue` só nos ARNs dos 2 segredos; SG do Simulator aceita 8080 só do SG do Host; log group 7 dias
- [x] Gate check passes: `scripts/verify.sh infra`

**Tests**: terraform test
**Gate**: infra

**Commit**: `feat(infra): add simulator service and task roles`

---

### T12: Env — Host e ALB ✅

**What**: Task definition e serviço do Host (imagem `<ecr>/gateway-host:${var.image_tag}`, `secrets` para connection string e admin key, `Database__MigrateOnStartup=false`, módulos), ALB público :80 com health check `/health`, output `alb_url`.
**Where**: `infra/terraform/env/host.tf`
**Depends on**: T11
**Reuses**: roles de T11, segredos de T9
**Requirement**: TFC-01, TFC-02, TFC-03, TFC-04, TFC-06, TFC-09

**Tools**:

- MCP: `context7`
- Skill: NONE

**Done when**:

- [x] Asserts: listener 80 → target 8080 com health `/health`; SG do ALB só de `allowed_cidrs` (testar com valor não padrão); `ConnectionStrings__Gateway` e `Admin__ApiKey` em `secrets` e ausentes de `environment`; `Database__MigrateOnStartup=false`; `Modules__Enabled__0/1`; imagem com a tag da variável
- [x] Gate check passes: `scripts/verify.sh infra`

**Tests**: terraform test
**Gate**: infra

**Commit**: `feat(infra): add host service behind public alb`

---

### T13: Env — task de migrate e outputs operacionais ✅

**What**: Task definition `gateway-migrate` (imagem do Host, comando `migrate`, mesmos segredos) e outputs para os scripts (`cluster_name`, `migrate_task_definition`, `task_subnet_ids`, `migrate_security_group_id`, `db_instance_id`, `service_names`).
**Where**: `infra/terraform/env/migrate.tf`
**Depends on**: T12
**Reuses**: task definition do Host
**Requirement**: MIG-06

**Tools**:

- MCP: NONE
- Skill: NONE

**Done when**:

- [x] Asserts: família `gateway-migrate`, `command = ["migrate"]`, mesma imagem do Host; outputs presentes
- [x] Gate check passes: `scripts/verify.sh infra`

**Tests**: terraform test
**Gate**: infra

**Commit**: `feat(infra): add one-off migrate task definition`

---

### T14: Scripts de operação ✅

**What**: `scripts/aws-migrate.sh` (run-task + wait + exit code) e `scripts/aws-env.sh up|down|status`; `shellcheck` de `scripts/*.sh` no gate `infra` + teste do uso inválido (exit 2, sem chamar `aws`).
**Where**: `scripts/aws-env.sh`
**Depends on**: None
**Reuses**: outputs de T13
**Requirement**: OPS-01, OPS-02, OPS-03, OPS-04, OPS-05, OPS-06, GATE-01

**Tools**:

- MCP: NONE
- Skill: NONE

**Done when**:

- [x] `shellcheck` limpo em todos os scripts (inclusive os existentes; corrigir o que aparecer)
- [x] `aws-env.sh foo` e `aws-env.sh` sem argumento → uso + exit 2, testado no gate
- [x] `down`/`up` idempotentes por construção (`update-service` com valor absoluto; `stop-db-instance`/`start-db-instance` ignoram estado já atingido)
- [x] Gate check passes: `scripts/verify.sh infra`

**Tests**: shellcheck + uso inválido
**Gate**: infra

**Commit**: `feat(ops): add scripts to start, stop and migrate the aws env`

---

### T15: Workflow de CI ✅

**What**: `.github/workflows/ci.yml` com `verify` (full + pacotes vulneráveis) e `infra`; `actionlint` no gate `infra`.
**Where**: `.github/workflows/ci.yml`
**Depends on**: T14
**Reuses**: `scripts/verify.sh`
**Requirement**: CI-01, CI-02, CI-03, CI-04, CI-05, GATE-01

**Tools**:

- MCP: NONE
- Skill: NONE

**Done when**:

- [x] `actionlint` limpo; actions por SHA (tabela do design); `permissions: contents: read`; `concurrency` cancela só em PR
- [x] Passo de vulneráveis falha com saída contendo pacote vulnerável (`grep` no resultado, porque o comando sai com 0)
- [x] Gate check passes: `scripts/verify.sh infra`

**Tests**: actionlint
**Gate**: infra

**Commit**: `ci: run verify gates and vulnerability scan on every pr`

---

### T16: Workflow de CD ✅

**What**: `.github/workflows/deploy.yml` (`workflow_call`) + job `deploy` no CI: OIDC, build/push ARM64 com tag SHA, `terraform apply`, `scripts/aws-migrate.sh`, `services-stable`, smoke `/health` com 5 tentativas/10 s.
**Where**: `.github/workflows/deploy.yml`
**Depends on**: T15
**Reuses**: `scripts/aws-migrate.sh`, outputs do `env`
**Requirement**: CD-01, CD-02, CD-03, CD-04, CD-05, CD-06, CD-07, CD-08

**Tools**:

- MCP: NONE
- Skill: NONE

**Done when**:

- [x] `actionlint` limpo; nenhum `secrets.AWS_ACCESS_KEY_ID`/`AWS_SECRET_ACCESS_KEY` no repo (grep no gate)
- [x] `if` do job `deploy` exige push na `main` e `vars.AWS_DEPLOY_ROLE_ARN != ''`
- [x] `concurrency: deploy-demo`, `cancel-in-progress: false`; `environment: demo`; `id-token: write`
- [x] Gate check passes: `scripts/verify.sh infra`

**Tests**: actionlint
**Gate**: infra

**Commit**: `ci: deploy to ecs via oidc after green ci on main`

---

### T17: Guia da conta AWS ✅

**What**: `docs/aws-setup.md`: MFA no root, admin com MFA, budget, aplicar o bootstrap, configurar `AWS_DEPLOY_ROLE_ARN`, `TF_STATE_BUCKET`, `ECR_REGISTRY` e environment `demo` no GitHub, primeiro deploy, custos e liga/desliga.
**Where**: `docs/aws-setup.md`
**Depends on**: T16
**Reuses**: outputs do bootstrap
**Requirement**: ACC-03

**Tools**:

- MCP: NONE
- Skill: NONE

**Done when**:

- [x] Passos na ordem do ACC-03; cada comando copiável; nenhum valor de conta real
- [x] Gate check passes: `scripts/verify.sh quick`

**Tests**: none
**Gate**: quick

**Commit**: `docs(aws): add account setup and first deploy guide`

---

### T18: Harness e README da fase ✅

**What**: `AGENTS.md` (mapa com `infra/`, comando `verify.sh infra`), `HARNESS.md` (sensores novos + steering log do appsettings), `README.md` (arquitetura na AWS e link para o guia), handoff no `STATE.md`.
**Where**: `HARNESS.md`
**Depends on**: T17
**Reuses**: estrutura existente dos docs
**Requirement**: GATE-04

**Tools**:

- MCP: NONE
- Skill: NONE

**Done when**:

- [x] `AGENTS.md` continua com menos de 100 linhas
- [x] Gate check passes: `scripts/verify.sh full && scripts/verify.sh infra`

**Tests**: none
**Gate**: quick

**Commit**: `docs: document cloud harness and deploy flow`

---

## Phase Execution Map

```
Phase 1 → Phase 2 → Phase 3 → Phase 4

Phase 1:  T1 → T2 → T3 → T4
Phase 2:  T5 → T6 → T7
Phase 3:  T8 → T9 → T10 → T11 → T12 → T13
Phase 4:  T14 → T15 → T16 → T17 → T18
```

Lotes para sub-agents (~7 tasks, fases inteiras): **Lote 1** = Fases 1+2 (T1–T7), **Lote 2** = Fase 3 (T8–T13), **Lote 3** = Fase 4 (T14–T18).

---

## Task Granularity Check

| Task | Scope | Status |
| ---- | ----- | ------ |
| T1 | 1 teste + esvaziar 1 arquivo + seção do README | ⚠️ Coeso (o sensor só passa com o arquivo limpo) |
| T2 | 1 provisionador + 1 interface de migrator + registros | ⚠️ Coeso (mesmo comando consome os dois) |
| T3 | 1 comando do Host | ✅ |
| T4 | 2 Dockerfiles + seção do gate | ⚠️ Coeso (sem o gate as imagens não têm teste) |
| T5 | 1 ADR | ✅ |
| T6 | 1 raiz Terraform (3 recursos) + passos do gate | ⚠️ Coeso (primeira raiz precisa do sensor) |
| T7 | 1 papel IAM | ✅ |
| T8–T13 | 1 área do `env` cada | ✅ |
| T14 | 2 scripts irmãos + shellcheck | ⚠️ Coeso (`up` chama o migrate) |
| T15 | 1 workflow | ✅ |
| T16 | 1 workflow reutilizável + job chamador | ✅ |
| T17 | 1 doc | ✅ |
| T18 | docs do harness | ✅ |

## Diagram-Definition Cross-Check

| Task | Depends On (task body) | Diagram Shows | Status |
| ---- | ---------------------- | ------------- | ------ |
| T1 | None | início da Fase 1 | ✅ |
| T2 | T1 | T1 → T2 | ✅ |
| T3 | T2 | T2 → T3 | ✅ |
| T4 | T3 | T3 → T4 | ✅ |
| T5 | None | início da Fase 2 | ✅ |
| T6 | T5 | T5 → T6 | ✅ |
| T7 | T6 | T6 → T7 | ✅ |
| T8 | None | início da Fase 3 | ✅ |
| T9 | T8 | T8 → T9 | ✅ |
| T10 | T9 | T9 → T10 | ✅ |
| T11 | T10 | T10 → T11 | ✅ |
| T12 | T11 | T11 → T12 | ✅ |
| T13 | T12 | T12 → T13 | ✅ |
| T14 | None | início da Fase 4 | ✅ |
| T15 | T14 | T14 → T15 | ✅ |
| T16 | T15 | T15 → T16 | ✅ |
| T17 | T16 | T16 → T17 | ✅ |
| T18 | T17 | T17 → T18 | ✅ |

## Test Co-location Validation

| Task | Code Layer Created/Modified | Matrix Requires | Task Says | Status |
| ---- | --------------------------- | --------------- | --------- | ------ |
| T1 | Regras de repositório | arquitetura | arquitetura | ✅ |
| T2 | Provisionador/migrator | integração | integração | ✅ |
| T3 | Host `migrate` | integração | integração | ✅ |
| T4 | Dockerfiles | sensor de imagem | sensor de imagem | ✅ |
| T5 | ADR | none | none | ✅ |
| T6–T13 | Terraform | terraform test | terraform test | ✅ |
| T14 | Scripts | shellcheck + uso | shellcheck + uso inválido | ✅ |
| T15–T16 | Workflows | actionlint | actionlint | ✅ |
| T17–T18 | Docs | none | none | ✅ |

## Requirement Mapping

| Requirement | Task |
| ----------- | ---- |
| CFG-01..03 | T1 |
| MIG-02, MIG-03 | T2, T3 |
| MIG-01, MIG-04, MIG-05 | T3 |
| IMG-01..06, GATE-02, GATE-03 | T4 |
| GATE-01 | T4, T6, T14, T15 |
| ADR-01, ADR-02 | T5 |
| ACC-01, ACC-02, ACC-04, TFB-01, TFB-03, TFB-04 | T6 |
| TFB-05, TFB-06 | T7 |
| TFB-02, TFB-07..09 | T8 |
| TFD-01, TFD-02 | T9 |
| TFD-03..06 | T10 |
| TFC-07 | T10, T11 |
| TFC-05, TFC-08 | T11 |
| TFC-01..04, TFC-06, TFC-09 | T12 |
| MIG-06 | T13 |
| OPS-01..06 | T14 |
| CI-01..05 | T15 |
| CD-01..08 | T16 |
| ACC-03 | T17 |
| GATE-04 | T18 |
