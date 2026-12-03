# Fase 4 — Observabilidade Tasks

## Execution Protocol (MANDATORY -- do not skip)

Implement these tasks with the `tlc-spec-driven` skill: **activate it by name and follow its Execute flow and Critical Rules.** Do not search for skill files by filesystem path. The skill is the source of truth for the full flow (per-task cycle, sub-agent delegation, adequacy review, Verifier, discrimination sensor).

**If the skill cannot be activated, STOP and tell the user - do not proceed without it.**

Project glue: `AGENTS.md`, `rules/architecture.md`, `rules/testing.md`, `HARNESS.md`, `.specs/STATE.md`.
Commits: Conventional Commits, autor = dono do repositório, **sem `Co-Authored-By` nem atribuição a IA** (o hook `scripts/hooks/commit-msg` rejeita).
**Nunca** commitar `appsettings*.json` com valores preenchidos (AD-009).

**Modo de entrega (AD-010):** cada task = uma branch a partir da `main` atualizada + um PR (título = commit da task). A task só começa quando todas as dependências estão **mergeadas** na `main`; dependência aberta em PR = esperar a aprovação do dono. Tasks da mesma fase não dependem entre si e podem andar em paralelo. A task marca a si mesma como concluída no `tasks.md` e atualiza a rastreabilidade do `spec.md` no próprio PR. Nenhum `terraform apply` nem chamada real à AWS.

---

**Design**: `.specs/features/fase-4/design.md`
**Status**: Approved

---

## Test Coverage Matrix

> Generated from codebase, project guidelines, and spec - confirm before Execute. Guidelines found: `rules/testing.md`, `HARNESS.md`, matrizes das fases 2 e 3.

| Code Layer | Required Test Type | Coverage Expectation | Location Pattern | Run Command |
| ---------- | ------------------ | -------------------- | ---------------- | ----------- |
| Telemetria (setup, spans HTTP/DB, logs) | integração (`WebApplicationFactory` + exporters em memória) | OTL-*, LOG-*: cada AC com assert próprio, inclusive os de falha (collector fora, sem endpoint) | `tests/IntegrationTests/Observability/*.cs` | `scripts/verify.sh full` |
| Propagação pelo Kafka, outbox | integração (Testcontainers + exporter em memória) | PRP-01..06; PRP-06 com Simulator real em Kestrel | `tests/IntegrationTests/Observability/*.cs` | `scripts/verify.sh full` |
| Métricas de negócio | integração (`MeterListener`/exporter em memória) | MET-01..08: valor e tags de cada instrumento; replay e duplicata não contam | `tests/IntegrationTests/Observability/*.cs` | `scripts/verify.sh full` |
| Dashboard JSON | arquitetura (lê o JSON) | DSH-02..05: um assert por painel e variável | `tests/ArchitectureTests/*.cs` | `scripts/verify.sh quick` |
| Configs da stack, k6 | sensores do gate `infra` (validadores oficiais) | STK-05, LOAD-07 | `scripts/verify.sh` (seção `infra`) | `scripts/verify.sh infra` |
| Scripts shell | `shellcheck` + caminho de erro | STK-03 (erro), LOAD-05 | `scripts/*.sh` | `scripts/verify.sh infra` |
| Terraform | `terraform test` (mock) | CLD-02..04, CLD-06 com as duas variações da flag | `infra/terraform/env/tests/*.tftest.hcl` | `scripts/verify.sh infra` |
| ADR, docs, relatório k6 | none | build gate only | - | `scripts/verify.sh quick` |

## Gate Check Commands

> Generated from codebase - confirm before Execute.

| Gate Level | When to Use | Command |
| ---------- | ----------- | ------- |
| Quick | Tasks com testes de arquitetura ou só docs | `scripts/verify.sh quick` |
| Full | Tasks com testes de integração | `scripts/verify.sh full` |
| Infra | Tasks de stack, Terraform, scripts ou k6 | `scripts/verify.sh infra` |
| Build | Antes de abrir cada PR que mexe em código .NET e infra juntos | `scripts/verify.sh full && scripts/verify.sh infra` |

---

## Execution Plan

As fases rodam em ordem. Dentro de uma fase, as tasks são independentes e podem ir em paralelo, cada uma no seu PR. `Depends on` aponta para tasks de fases anteriores que precisam estar **mergeadas**.

### Phase 1: Fundações independentes (paralelo)

```
T1 | T5 | T7 | T8 | T10
```

### Phase 2: Sobre as fundações (paralelo, cada uma espera o merge da sua dependência)

```
T2 | T3 | T4 | T6 | T9 | T11
```

### Phase 3: Fechamento

```
T12
```

---

## Task Breakdown

### T1: Telemetria base no Host e no Simulator

**What**: Projeto `BuildingBlocks.Observability` com `AddGatewayTelemetry`; nomes de fonte/meters em `BuildingBlocks.Abstractions`; ligado no Host e no Simulator; exporters em memória na infraestrutura de testes.
**Where**: `src/BuildingBlocks/BuildingBlocks.Observability/TelemetryExtensions.cs`
**Depends on**: None
**Reuses**: `GatewayFactory`, `CapturingLoggerProvider`
**Requirement**: OTL-01, OTL-02, OTL-03, OTL-04, OTL-05, OTL-06, OTL-07, OTL-08, LOG-01, LOG-03, LOG-04

**Tools**:

- MCP: `context7` (OpenTelemetry .NET, Npgsql.OpenTelemetry)
- Skill: NONE

**Done when**:

- [ ] Pacotes fixados no `Directory.Packages.props` (`OpenTelemetry.*` 1.21.0, `Npgsql.OpenTelemetry` 10.0.4)
- [ ] Testes: span `SERVER` com rota/método/status; `/health` sem span; span `CLIENT` do `AcquirerClient` (com handler real via Kestrel ou instrumentação comprovada); span de banco filho do `SERVER`; métricas `http.server.request.duration` e runtime presentes; `service.name` dos dois serviços e `deployment.environment.name` de config; endpoint inacessível não muda status da resposta; sem endpoint o host sobe sem exporter; log JSON com `TraceId`/`SpanId` iguais ao span; log exportado quando há exporter
- [ ] Arquitetura: `BuildingBlocks.Observability` sem referência a módulos
- [ ] Gate check passes: `scripts/verify.sh full`

**Tests**: integração
**Gate**: full

**Commit**: `feat(observability): add opentelemetry tracing, metrics and logs`

---

### T2: Contexto do trace pela outbox e pelo Kafka

**What**: Colunas `trace_parent`/`trace_state` na outbox (migration nos dois módulos), captura em `OutboxMessage.From`, span `PRODUCER` + header no publisher, span `CONSUMER` no `MessageProcessor`.
**Where**: `src/BuildingBlocks/BuildingBlocks.Messaging/Tracing/MessagingTracing.cs`
**Depends on**: T1
**Reuses**: `OutboxMessage`, `OutboxPublisher`, `MessageProcessor`, `FailureRouter` (copia headers)
**Requirement**: PRP-01, PRP-02, PRP-03, PRP-04, PRP-05, PRP-06

**Tools**:

- MCP: `context7`
- Skill: NONE

**Done when**:

- [ ] Testes: linha da outbox com `traceparent` do span ativo e `null` sem span; header Kafka `traceparent` do span `PRODUCER`; span `CONSUMER` filho com os 3 atributos; retry mantém o `TraceId`; header ausente e inválido → trace novo sem erro; PRP-06 ponta a ponta com Simulator real em Kestrel afirmando o `TraceId` comum e cada relação pai-filho listada
- [ ] Migrations geradas pelo `dotnet ef` nos dois módulos
- [ ] Gate check passes: `scripts/verify.sh full`

**Tests**: integração
**Gate**: full

**Commit**: `feat(messaging): propagate trace context through outbox and kafka`

---

### T3: Métricas de negócio

**What**: `PaymentMetrics` (criados, concluídos, duração), `MessagingMetrics` (retry, DLQ) e `DeadLetterGaugeWorker` (pendentes).
**Where**: `src/Modules/Payments/Payments.Application/Metrics/PaymentMetrics.cs`
**Depends on**: T1
**Reuses**: `CreatePaymentHandler`, handlers de resultado, `FailureRouter`, `dead_letters`
**Requirement**: MET-01, MET-02, MET-03, MET-04, MET-05, MET-06, MET-07, MET-08

**Tools**:

- MCP: NONE
- Skill: NONE

**Done when**:

- [ ] Testes: criação conta 1 com `currency`; replay idempotente não conta; `authorized` e `declined` contados separadamente; duração registrada com `status`; resultado repetido (inbox) não conta; retry por `module`/`level` com valores distintos por nível (lição L-003); DLQ por `module`; gauge igual ao número de `Pending`; nenhuma tag fora da lista permitida
- [ ] Gate check passes: `scripts/verify.sh full`

**Tests**: integração
**Gate**: full

**Commit**: `feat(observability): add payment and messaging business metrics`

---

### T4: `PaymentId` nos logs e logs sem segredo

**What**: Escopo `PaymentId` nos endpoints e handlers; teste de vazamento de token, connection string e admin key.
**Where**: `tests/IntegrationTests/Observability/PaymentLogTests.cs`
**Depends on**: T1
**Reuses**: `CapturingLoggerProvider`, endpoints e handlers existentes
**Requirement**: LOG-02, LOG-05

**Tools**:

- MCP: NONE
- Skill: NONE

**Done when**:

- [ ] Testes: logs de `POST /payments`, `GET /payments/{id}` e do handler de resultado carregam `PaymentId`; varredura dos logs de um fluxo completo sem `cardToken`, connection string nem admin key
- [ ] Gate check passes: `scripts/verify.sh full`

**Tests**: integração
**Gate**: full

**Commit**: `feat(observability): add payment id to log scopes`

---

### T5: Stack local de observabilidade

**What**: Serviços no profile `observability` do compose, configs em `observability/`, datasources provisionados com correlação, `scripts/observability-up.sh` e validação das configs no gate `infra`.
**Where**: `observability/otel-collector.yaml`
**Depends on**: None
**Reuses**: `docker-compose.yml`, `scripts/verify.sh`
**Requirement**: STK-01, STK-02, STK-03, STK-04, STK-05, STK-06, STK-07

**Tools**:

- MCP: `context7` (Collector, Tempo 3.1, Loki 3.7, Grafana provisioning)
- Skill: NONE

**Done when**:

- [ ] Imagens nas versões do design
- [ ] Gate `infra`: `otelcol validate`, `promtool check config`, Loki `-verify-config`, Tempo `-config.verify` (ou equivalente da 3.1), `docker compose --profile observability config`; cada um falha com `FAIL [infra:<passo>]` (provar com config quebrada)
- [ ] `observability-up.sh` espera prontidão e sai ≠ 0 se algo não subir no tempo limite; shellcheck limpo
- [ ] Retenção 72 h em Prometheus, Tempo e Loki
- [ ] `scripts/verify.sh full` continua sem subir o profile
- [ ] Gate check passes: `scripts/verify.sh infra`

**Tests**: sensores do gate `infra`
**Gate**: infra

**Commit**: `feat(observability): add local otel collector, prometheus, tempo, loki and grafana`

---

### T6: Dashboard "Gateway — Visão geral"

**What**: `gateway-overview.json` + provider de dashboards do Grafana + teste de arquitetura do JSON.
**Where**: `observability/grafana/dashboards/gateway-overview.json`
**Depends on**: T5
**Reuses**: datasources de T5 (UIDs `prometheus`, `tempo`, `loki`)
**Requirement**: DSH-01, DSH-02, DSH-03, DSH-04, DSH-05

**Tools**:

- MCP: NONE
- Skill: `dataviz` (cores e formas dos painéis)

**Done when**:

- [ ] Teste: um assert por painel de DSH-02 (título + métrica na query), variáveis `environment` e `service` usadas em todas as queries, datasources por variável
- [ ] Gate check passes: `scripts/verify.sh quick`

**Tests**: arquitetura
**Gate**: quick

**Commit**: `feat(observability): add gateway overview dashboard as code`

---

### T7: ADR da observabilidade na AWS

**What**: `docs/adr/0003-observabilidade-na-aws.md` com custos e fontes datadas; `AD-011` no `STATE.md`.
**Where**: `docs/adr/0003-observabilidade-na-aws.md`
**Depends on**: None
**Reuses**: formato do ADR 0001
**Requirement**: CLD-01

**Tools**:

- MCP: NONE
- Skill: NONE (WebSearch para preços e cotas)

**Done when**:

- [ ] Cada preço/cota com URL oficial e data
- [ ] Gate check passes: `scripts/verify.sh quick`

**Tests**: none
**Gate**: quick

**Commit**: `docs(adr): record grafana cloud for aws observability`

---

### T8: Terraform — export para o Grafana Cloud

**What**: Variáveis `grafana_cloud_enabled`/`grafana_cloud_otlp_endpoint`, segredo condicional, env/secrets OTLP no Host e no Simulator, `OTEL_RESOURCE_ATTRIBUTES` sempre.
**Where**: `infra/terraform/env/observability.tf`
**Depends on**: None
**Reuses**: `host.tf`, `simulator.tf`, `secrets.tf`, policy da execution role
**Requirement**: CLD-02, CLD-03, CLD-04, CLD-06

**Tools**:

- MCP: `context7` (provider AWS 6.x)
- Skill: NONE

**Done when**:

- [ ] `terraform test`: com `false`, nenhuma `OTEL_EXPORTER_OTLP_*`, nenhum segredo nem permissão; com `true`, endpoint em `environment`, headers em `secrets`, `GetSecretValue` só nesse ARN; `true` sem endpoint `https://` → `expect_failures`; `deployment.environment.name=demo` nos dois casos
- [ ] Gate check passes: `scripts/verify.sh infra`

**Tests**: terraform test
**Gate**: infra

**Commit**: `feat(infra): export telemetry to grafana cloud behind a flag`

---

### T9: Guia do Grafana Cloud

**What**: Seção "Grafana Cloud" no `docs/aws-setup.md`.
**Where**: `docs/aws-setup.md`
**Depends on**: T7, T8
**Reuses**: ADR 0003, variáveis de T8
**Requirement**: CLD-05

**Tools**:

- MCP: NONE
- Skill: NONE

**Done when**:

- [ ] Passos copiáveis (stack, token, `put-secret-value`, flag, import do dashboard) e cotas com fonte e data
- [ ] Gate check passes: `scripts/verify.sh quick`

**Tests**: none
**Gate**: quick

**Commit**: `docs(aws): add grafana cloud setup guide`

---

### T10: Script de carga k6

**What**: `load/k6/payments.js` (`steady`, `duplicates`), `scripts/load-test.sh`, `load/results/` no `.gitignore`, `k6 inspect` e teste do caminho sem servidor no gate `infra`.
**Where**: `load/k6/payments.js`
**Depends on**: None
**Reuses**: contrato do `POST /payments` (`requests.http`)
**Requirement**: LOAD-01, LOAD-02, LOAD-03, LOAD-04, LOAD-05, LOAD-07

**Tools**:

- MCP: `context7` (k6 2.x scenarios/thresholds)
- Skill: NONE

**Done when**:

- [ ] `k6 inspect` no gate; `load-test.sh` com URL sem servidor → exit 2 (testado no gate); shellcheck limpo
- [ ] Execução curta manual contra o compose local (anotada no PR) com thresholds passando
- [ ] Gate check passes: `scripts/verify.sh infra`

**Tests**: sensores do gate `infra`
**Gate**: infra

**Commit**: `feat(load): add k6 load and duplicate scenarios`

---

### T11: Relatório de carga local

**What**: Rodar os dois cenários com parâmetros registrados e publicar `docs/metrics/k6-local-<data>.md`.
**Where**: `docs/metrics/k6-local-2026-12.md`
**Depends on**: T10
**Reuses**: `scripts/load-test.sh`
**Requirement**: LOAD-06

**Tools**:

- MCP: NONE
- Skill: NONE

**Done when**:

- [ ] Hardware, versões, parâmetros, p50/p95/p99, req/s sustentados e taxa de duplicidade de uma execução real
- [ ] Gate check passes: `scripts/verify.sh quick`

**Tests**: none
**Gate**: quick

**Commit**: `docs(metrics): record local k6 results`

---

### T12: README e harness da observabilidade

**What**: Seção "Observabilidade" no README (subir, URLs, seguir um pagamento, dashboard); `AGENTS.md`/`HARNESS.md` com scripts e sensores novos; handoff no `STATE.md`.
**Where**: `README.md`
**Depends on**: T2, T3, T4, T6, T9, T11
**Reuses**: estrutura atual dos docs
**Requirement**: DOC-01, DOC-02

**Tools**:

- MCP: NONE
- Skill: NONE

**Done when**:

- [ ] Roteiro "seguir um pagamento" executado de verdade com a stack local
- [ ] `AGENTS.md` < 100 linhas
- [ ] Gate check passes: `scripts/verify.sh full && scripts/verify.sh infra`

**Tests**: none
**Gate**: quick

**Commit**: `docs: document observability stack and load tests`

---

## Phase Execution Map

```
Phase 1 → Phase 2 → Phase 3

Phase 1:  T1 | T5 | T7 | T8 | T10            (paralelo, 5 PRs)
Phase 2:  T2, T3, T4 ← T1 | T6 ← T5 | T9 ← T7+T8 | T11 ← T10   (paralelo, cada uma após o merge da dependência)
Phase 3:  T12 ← fases 1 e 2
```

Depois do PR da T12: Verifier independente da fase inteira; correções viram PRs próprios.

---

## Task Granularity Check

| Task | Scope | Status |
| ---- | ----- | ------ |
| T1 | 1 projeto de setup + ligação nos 2 `Program.cs` + infra de teste | ⚠️ Coeso (sem a ligação o setup não tem teste) |
| T2 | Propagação (1 helper usado em 3 pontos) + migration | ⚠️ Coeso (um fluxo só) |
| T3 | 2 classes de métricas + 1 worker | ⚠️ Coeso (mesma história) |
| T4 | Escopos de log + teste | ✅ |
| T5 | Configs da stack + script + gate | ⚠️ Coeso (configs só têm teste no gate) |
| T6 | 1 dashboard + teste | ✅ |
| T7 | 1 ADR | ✅ |
| T8 | 1 área do Terraform | ✅ |
| T9 | 1 seção de doc | ✅ |
| T10 | 1 script k6 + wrapper + gate | ⚠️ Coeso |
| T11 | 1 relatório | ✅ |
| T12 | docs do harness | ✅ |

## Diagram-Definition Cross-Check

| Task | Depends On (task body) | Diagram Shows | Status |
| ---- | ---------------------- | ------------- | ------ |
| T1 | None | Fase 1, sem aresta | ✅ |
| T5 | None | Fase 1, sem aresta | ✅ |
| T7 | None | Fase 1, sem aresta | ✅ |
| T8 | None | Fase 1, sem aresta | ✅ |
| T10 | None | Fase 1, sem aresta | ✅ |
| T2 | T1 | Fase 2, T2 ← T1 (fase anterior) | ✅ |
| T3 | T1 | Fase 2, T3 ← T1 | ✅ |
| T4 | T1 | Fase 2, T4 ← T1 | ✅ |
| T6 | T5 | Fase 2, T6 ← T5 | ✅ |
| T9 | T7, T8 | Fase 2, T9 ← T7+T8 | ✅ |
| T11 | T10 | Fase 2, T11 ← T10 | ✅ |
| T12 | T2, T3, T4, T6, T9, T11 | Fase 3 ← fase 2 | ✅ |

## Test Co-location Validation

| Task | Code Layer Created/Modified | Matrix Requires | Task Says | Status |
| ---- | --------------------------- | --------------- | --------- | ------ |
| T1 | Telemetria | integração | integração | ✅ |
| T2 | Propagação/outbox | integração | integração | ✅ |
| T3 | Métricas | integração | integração | ✅ |
| T4 | Logs | integração | integração | ✅ |
| T5 | Configs da stack + script | sensores `infra` | sensores do gate `infra` | ✅ |
| T6 | Dashboard JSON | arquitetura | arquitetura | ✅ |
| T7, T9, T11, T12 | Docs | none | none | ✅ |
| T8 | Terraform | terraform test | terraform test | ✅ |
| T10 | k6 + script | sensores `infra` | sensores do gate `infra` | ✅ |

## Requirement Mapping

| Requirement | Task |
| ----------- | ---- |
| OTL-01..08, LOG-01, LOG-03, LOG-04 | T1 |
| PRP-01..06 | T2 |
| MET-01..08 | T3 |
| LOG-02, LOG-05 | T4 |
| STK-01..07 | T5 |
| DSH-01..05 | T6 |
| CLD-01 | T7 |
| CLD-02..04, CLD-06 | T8 |
| CLD-05 | T9 |
| LOAD-01..05, LOAD-07 | T10 |
| LOAD-06 | T11 |
| DOC-01, DOC-02 | T12 |
