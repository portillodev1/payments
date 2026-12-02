# Fase 2 — Confiabilidade Tasks

## Execution Protocol (MANDATORY -- do not skip)

Implement these tasks with the `tlc-spec-driven` skill: **activate it by name and follow its Execute flow and Critical Rules.** Do not search for skill files by filesystem path. The skill is the source of truth for the full flow (per-task cycle, sub-agent delegation, adequacy review, Verifier, discrimination sensor).

**If the skill cannot be activated, STOP and tell the user - do not proceed without it.**

Project glue: `AGENTS.md`, `rules/architecture.md`, `rules/testing.md`, `HARNESS.md`, `.specs/STATE.md`.
Commits: Conventional Commits, autor = dono do repositório, **sem `Co-Authored-By` nem atribuição a IA** (o hook `scripts/hooks/commit-msg` rejeita).

---

**Design**: `.specs/features/fase-2/design.md`
**Status**: Approved

---

## Test Coverage Matrix

> Generated from codebase, project guidelines, and spec - confirm before Execute. Guidelines found: `rules/testing.md`, `HARNESS.md`, matriz da fase 1.

| Code Layer | Required Test Type | Coverage Expectation | Location Pattern | Run Command |
| ---------- | ------------------ | -------------------- | ---------------- | ----------- |
| `*.Domain` | unit | Cada regra nova (`RequestStatusCheck`) e transição; 1:1 com os ACs | `tests/<Módulo>.Domain.Tests/*Tests.cs` | `scripts/verify.sh quick` |
| Fronteiras de módulo | arquitetura | Invariantes 🧪 continuam verdes | `tests/ArchitectureTests/*.cs` | `scripts/verify.sh quick` |
| Acquirer.Simulator (endpoint) | integração em memória (`WebApplicationFactory`) | AQI-02..06: feliz + cada erro | `tests/Acquirer.Simulator.Tests/*.cs` | `scripts/verify.sh quick` |
| Messaging (inbox, retry, DLQ, admin) | integração (Testcontainers) | INB-*, RTY-*, DLQ-*: feliz + cada falha listada | `tests/IntegrationTests/Messaging/*.cs` | `scripts/verify.sh full` |
| DbContext / migrations | integração (Testcontainers) | Tabelas/colunas/constraints novas | `tests/IntegrationTests/<Módulo>/*.cs` | `scripts/verify.sh full` |
| Endpoints, handlers, `AcquirerClient`, Redis | integração (Testcontainers / handler HTTP fake / simulador em memória) | Todas as rotas: feliz + cada erro listado | `tests/IntegrationTests/<Módulo>/*.cs` | `scripts/verify.sh full` |
| Provas ponta a ponta (DUP/CRS) | integração (Testcontainers) | Exatamente os cenários DUP-01, CRS-01, CRS-02 | `tests/IntegrationTests/Reliability/*.cs` | `scripts/verify.sh full` |
| Compose, docs, regras | none | build gate only | - | `scripts/verify.sh quick` |

## Gate Check Commands

> Generated from codebase - confirm before Execute.

| Gate Level | When to Use | Command |
| ---------- | ----------- | ------- |
| Quick | Tasks com testes de unidade/arquitetura/simulador ou sem testes | `scripts/verify.sh quick` |
| Full | Tasks com testes de integração | `scripts/verify.sh full` |
| Build | Fim de cada fase | `scripts/verify.sh full` |

---

## Execution Plan

As fases rodam em ordem: toda task depende implicitamente das fases anteriores. `Depends on` lista só dependências dentro da fase.

### Phase 1: Fundação

```
T1 → T2 → T3
```

### Phase 2: Mensageria confiável

```
T4 → T5 → T6 → T7 → T8
```

### Phase 3: Adquirente

```
T9 → T10 → T11 → T12
```

### Phase 4: Idempotência da API

```
T13 → T14
```

### Phase 5: Linha do tempo e presos

```
T15 → T16 → T17
```

### Phase 6: Provas e demo

```
T18 → T19 → T20 → T21 → T22
```

---

## Task Breakdown

### T1: Limpar o tasks.md da fase 1 ✅

**What**: Remover `.specs/features/fase-1/tasks.md` (artefato efêmero, fase 1 aprovada e mergeada) e versionar spec/design da fase 2.
**Where**: `.specs/features/fase-1/tasks.md`
**Depends on**: None
**Reuses**: Política de limpeza do `AGENTS.md`
**Requirement**: — (housekeeping)

**Done when**:

- [x] Arquivo removido; `spec.md`, `design.md`, `validation.md` da fase 1 preservados
- [x] Gate check passes: `scripts/verify.sh quick`

**Tests**: none
**Gate**: quick
**Commit**: `chore(specs): remove phase 1 tasks and add phase 2 spec`

---

### T2: Redis e tópicos novos no compose ✅

**What**: Serviço `redis` (porta 6379, healthcheck `redis-cli ping`) e `kafka-init` criando `payments.payment-status-check-requested.v1`, `payments.retry.{1,2,3}`, `payments.dlq`, `processing.retry.{1,2,3}`, `processing.dlq`; `scripts/infra-up.sh` espera o Redis.
**Where**: `docker-compose.yml`
**Depends on**: T1
**Reuses**: padrão do `kafka-init` existente
**Requirement**: RTY-09 (compose)

**Done when**:

- [x] `docker compose config` válido
- [x] Com a infra de pé, `kafka-topics --list` mostra os 9 tópicos novos e `redis-cli ping` responde `PONG`
- [x] Gate check passes: `scripts/verify.sh quick`

**Tests**: none
**Gate**: quick
**Commit**: `chore(infra): add redis and retry/dlq topics to compose`

---

### T3: Redis e tópicos novos no fixture ✅

**What**: `IntegrationFixture` sobe `RedisContainer` e cria os mesmos tópicos do T2; `GatewayFactory` passa `Redis:ConnectionString`; pacote `Testcontainers.Redis` 4.17.0.
**Where**: `tests/IntegrationTests/Infrastructure/IntegrationFixture.cs`
**Depends on**: T2
**Reuses**: `CreateTopicAsync`
**Requirement**: RTY-09 (fixture)

**Done when**:

- [x] Suíte de integração da fase 1 continua verde com o fixture novo
- [x] Gate check passes: `scripts/verify.sh full`
- [x] Test count: ≥ 70 testes (nenhum removido)

**Tests**: integration
**Gate**: full
**Commit**: `test(integration): add redis container and phase 2 topics to fixture`

---

### T4: Inbox ✅

**What**: `InboxMessage`, `ConfigureInbox()`, `MessageProcessor<TDbContext>` (transação inbox + handler, duplicado pulado, `PoisonMessageException` sem `event-id`), `AddKafkaConsumer<TDbContext>(module, topics)`, migrations `AddInbox` nos dois módulos.
**Where**: `src/BuildingBlocks/BuildingBlocks.Messaging/Consumer/MessageProcessor.cs`
**Depends on**: None
**Reuses**: `ConfigureOutbox`, `IntegrationEventDispatcher`
**Requirement**: INB-01, INB-02, INB-03, INB-05

**Done when**:

- [x] Mesmo `event-id` publicado 2× → handler executa 1× e o offset avança (INB-02)
- [x] Handler que lança → nenhuma linha em `inbox_messages` nem efeito (INB-03)
- [x] Sucesso → linha na inbox com o `event-id` (INB-01), nos dois módulos (INB-05)
- [x] Gate check passes: `scripts/verify.sh full`

**Tests**: integration
**Gate**: full
**Commit**: `feat(messaging): add inbox for idempotent consumers`

---

### T5: Roteamento de falha para retry/DLQ ✅

**What**: `FailureRouter` + `RetryOptions`; o worker principal publica falhas em `<module>.retry.1` (ou na DLQ para `PoisonMessageException`), confirma o offset, e cai no `Seek` só se a publicação falhar; logs de roteamento.
**Where**: `src/BuildingBlocks/BuildingBlocks.Messaging/Consumer/FailureRouter.cs`
**Depends on**: T4
**Reuses**: `IProducer` singleton
**Requirement**: RTY-01, RTY-05, RTY-06, RTY-07, RTY-08, INB-04

**Done when**:

- [x] Falha → mensagem em `retry.1` com key/payload/`event-id`/`event-type` iguais e headers `original-topic`, `attempt=1`, `error`, `not-before` (RTY-01, RTY-08)
- [x] Mensagem seguinte da partição é processada sem esperar (RTY-06)
- [x] Sem `event-id` → DLQ sem chamar handler (INB-04)
- [x] Producer falhando → offset não confirmado, mensagem reprocessada (RTY-05)
- [x] Testes de `Seek` da fase 1 ajustados ao novo comportamento, sem perder cobertura
- [x] Gate check passes: `scripts/verify.sh full`

**Tests**: integration
**Gate**: full
**Commit**: `feat(messaging): route failed messages to retry topics`

---

### T6: Retry workers com backoff ✅

**What**: Um worker por `<module>.retry.N` (grupo `<module>.retry`), espera até `not-before`, processa via `MessageProcessor`, roteia para `retry.N+1` ou DLQ (`attempt=4`, `failed-at`, `dead-letter-id`).
**Where**: `src/BuildingBlocks/BuildingBlocks.Messaging/Consumer/RetryWorker.cs`
**Depends on**: T5
**Reuses**: `FailureRouter`, `MessageProcessor`
**Requirement**: RTY-02, RTY-03, RTY-04

**Done when**:

- [x] Handler sempre falhando + `Delays` curtos → passa por retry.1, .2, .3 e chega à DLQ com `attempt=4` (RTY-02, RTY-03)
- [x] Handler que falha 1× e depois passa → processado a partir de `retry.1`
- [x] Mensagem não é processada antes do `not-before` (RTY-04, com `FakeTimeProvider` ou atraso medido)
- [x] Opções rejeitam atraso ≥ 300 s
- [x] Gate check passes: `scripts/verify.sh full`

**Tests**: integration
**Gate**: full
**Commit**: `feat(messaging): add retry workers with backoff`

---

### T7: Persistência das dead letters ✅

**What**: `DeadLetter`, `ConfigureDeadLetters()`, `DeadLetterStoreWorker` (grupo `<module>.dlq-store`, insert idempotente por `dead-letter-id`), migrations `AddDeadLetters` nos dois módulos.
**Where**: `src/BuildingBlocks/BuildingBlocks.Messaging/DeadLetters/DeadLetterStoreWorker.cs`
**Depends on**: T6
**Reuses**: `ConfigureOutbox` como modelo
**Requirement**: DLQ-03

**Done when**:

- [x] Mensagem na `<module>.dlq` → 1 linha `Pending` com todos os campos da spec
- [x] Mesma mensagem da DLQ entregue 2× → continua 1 linha
- [x] Gate check passes: `scripts/verify.sh full`

**Tests**: integration
**Gate**: full
**Commit**: `feat(messaging): persist dead letters per module`

---

### T8: Admin de DLQ ✅

**What**: `UseAdminApiKey()` (middleware `/admin`, `FixedTimeEquals`), `MapDeadLetterAdmin<TDbContext>(module)` com `GET` e `POST .../reprocess`, chamado pelos dois módulos; `Admin:ApiKey` em `appsettings.Development.json`.
**Where**: `src/BuildingBlocks/BuildingBlocks.Messaging/DeadLetters/DeadLetterAdminEndpoints.cs`
**Depends on**: T7
**Reuses**: `IProducer`, `MapDomainExceptionTo422` como estilo de `ProblemDetails`
**Requirement**: DLQ-01, DLQ-02, DLQ-04, DLQ-05, DLQ-06, DLQ-07, DLQ-08

**Done when**:

- [x] Sem/errada `X-Admin-Key` → 401; sem `Admin:ApiKey` configurada → 401 (DLQ-01, DLQ-02)
- [x] `GET` lista ordem decrescente, máx. 100 (DLQ-04)
- [x] `reprocess` publica em `retry.1` com `attempt=0`, marca `Reprocessed`, 202 (DLQ-05); handler corrigido leva ao efeito esperado
- [x] 404 id inexistente, 409 já reprocessado, 404 módulo desconhecido (DLQ-06..08)
- [x] Gate check passes: `scripts/verify.sh full`

**Tests**: integration
**Gate**: full
**Commit**: `feat(messaging): add dead letter admin endpoints`

---

### T9: Simulador idempotente ✅

**What**: `AuthorizationStore` por `Idempotency-Key`, replay com `Idempotent-Replayed: true`, 503 não guardado, `tok_flaky` (`Simulator:FlakyFailures`, padrão 2), `GET /authorizations/{paymentId}`.
**Where**: `src/Acquirer.Simulator/Program.cs`
**Depends on**: None
**Reuses**: endpoint da fase 1
**Requirement**: AQI-02, AQI-03, AQI-04, AQI-05, AQI-06

**Done when**:

- [x] Um teste por AQI-02..06 com os valores da spec
- [x] Testes ACQ da fase 1 continuam verdes
- [x] Gate check passes: `scripts/verify.sh quick`

**Tests**: integration
**Gate**: quick
**Commit**: `feat(simulator): add idempotent authorizations and flaky token`

---

### T10: AcquirerClient com chave e consulta ✅

**What**: Header `Idempotency-Key: <PaymentId>` no `POST`; `GetAuthorizationAsync` (200 → resultado, 404 → `null`); `FakeAcquirerClient` atualizado.
**Where**: `src/Modules/Processing/Processing.Infrastructure/Acquirer/AcquirerClient.cs`
**Depends on**: T9
**Reuses**: `AuthorizationResponse` existente
**Requirement**: AQI-01

**Done when**:

- [x] Teste confere o header com o `PaymentId` (AQI-01)
- [x] `GetAuthorizationAsync` testado para 200 approved, 200 declined e 404
- [x] Gate check passes: `scripts/verify.sh full`

**Tests**: integration
**Gate**: full
**Commit**: `feat(processing): send idempotency key and query authorizations`

---

### T11: Resiliência HTTP ✅

**What**: `AcquirerResilienceOptions` (`Acquirer:Resilience`) e `AddResilienceHandler` (total timeout → retry com jitter → circuit breaker → attempt timeout); pacote `Microsoft.Extensions.Http.Resilience` 10.11.1.
**Where**: `src/Modules/Processing/Processing.Infrastructure/Acquirer/AcquirerClientExtensions.cs`
**Depends on**: T10
**Reuses**: `AddHttpClient` existente
**Requirement**: RSL-01, RSL-02, RSL-03, RSL-04, RSL-05, RSL-06

**Done when**:

- [x] `tok_flaky` contra o simulador em memória → aprovação na mesma chamada, 3 requisições (RSL-01)
- [x] `tok_slow` com atraso > timeout por tentativa → retenta e lança no fim (RSL-02, RSL-03; fecha a pendência PRC-04 da fase 1)
- [x] 400 não é retentado (RSL-04); circuit aberto falha sem requisição (RSL-05)
- [x] Opções lidas da configuração (RSL-06)
- [x] Gate check passes: `scripts/verify.sh full`

**Tests**: integration
**Gate**: full
**Commit**: `feat(processing): add resilience pipeline to acquirer client`

---

### T12: completed_at obrigatório ✅

**What**: Migration no Processing: `completed_at NOT NULL` e check `status in ('Approved','Declined')`; configuração EF alinhada.
**Where**: `src/Modules/Processing/Processing.Infrastructure/Persistence/PaymentAttemptConfiguration.cs`
**Depends on**: T11
**Reuses**: migration `Initial`
**Requirement**: FIX-01

**Done when**:

- [x] Teste de persistência: insert com `completed_at` nulo ou status `Started` falha no banco
- [x] Gate check passes: `scripts/verify.sh full`

**Tests**: integration
**Gate**: full
**Commit**: `fix(processing): require completed_at on persisted attempts`

---

### T13: Idempotência no Postgres ✅

**What**: `IdempotencyRecord` + tabela `idempotency_keys`, `RequestHash`, filtro do header, `CreatePaymentHandler` com replay/422 e tratamento de `23505`; todos os testes da fase 1 que fazem `POST /payments` passam a mandar a chave via helper.
**Where**: `src/Modules/Payments/Payments.Application/Create/CreatePaymentHandler.cs`
**Depends on**: None
**Reuses**: `MapDomainExceptionTo422`
**Requirement**: IDM-01, IDM-02, IDM-03, IDM-04, IDM-05, IDM-06, IDM-07, IDM-08

**Done when**:

- [x] Um teste por IDM-01..08 com os valores da spec
- [x] Testes da fase 1 verdes com o header
- [x] Gate check passes: `scripts/verify.sh full`

**Tests**: integration
**Gate**: full
**Commit**: `feat(payments): require idempotency key on payment creation`

---

### T14: Lock e cache no Redis ✅

**What**: `IIdempotencyLock`/`IIdempotencyCache` + `RedisIdempotencyStore` (`SET NX PX 10000`, liberação por Lua, cache 24 h), 409 + `Retry-After: 1`, fallback com Redis fora; pacote `StackExchange.Redis` 3.4.35.
**Where**: `src/Modules/Payments/Payments.Infrastructure/Redis/RedisIdempotencyStore.cs`
**Depends on**: T13
**Reuses**: fluxo do T13
**Requirement**: LCK-01, LCK-02, LCK-03, LCK-04, LCK-05, LCK-06

**Done when**:

- [x] Lock ocupado → 409 com `Retry-After: 1` (LCK-02); lock de outro token não é liberado (LCK-03)
- [x] Após 202, chave `idem:resp:*` com TTL ≈ 24 h (LCK-04); com o cache apagado, replay vem do Postgres (LCK-06)
- [x] Factory com Redis inalcançável → replay e 1 pagamento (LCK-05)
- [x] Gate check passes: `scripts/verify.sh full`

**Tests**: integration
**Gate**: full
**Commit**: `feat(payments): add redis lock and response cache for idempotency`

---

### T15: Linha do tempo ✅

**What**: `PaymentEvent` + tabela `payment_events`; gravação na criação e nos handlers de resultado só quando o status muda; `GET /payments/{id}/events`.
**Where**: `src/Modules/Payments/Payments.Module/PaymentsEndpoints.cs`
**Depends on**: None
**Reuses**: handlers de resultado da fase 1
**Requirement**: EVT-01, EVT-02, EVT-03, EVT-04

**Done when**:

- [x] `tok_approved` → `[PaymentRequested, PaymentAuthorized]` com `acquirerTransactionId` (EVT-01, EVT-03)
- [x] `tok_declined` → entrada com `reason`; id inexistente → 404 (EVT-02)
- [x] `PaymentAuthorized` repetido com outro `event-id` → sem entrada nova (EVT-04)
- [x] Gate check passes: `scripts/verify.sh full`

**Tests**: integration
**Gate**: full
**Commit**: `feat(payments): add payment timeline endpoint`

---

### T16: Varredura de pagamentos presos ✅

**What**: `Payment.LastStatusCheckAt` + `RequestStatusCheck(now)`, contrato `PaymentStatusCheckRequested`, `StuckCheckOptions`, `StuckPaymentScanner` (outbox + `PaymentEvent`), migration.
**Where**: `src/Modules/Payments/Payments.Application/StuckCheck/StuckPaymentScanner.cs`
**Depends on**: T15
**Reuses**: `CreatePaymentHandler` (outbox), `TimeProvider`
**Requirement**: STK-01, STK-02, STK-05, STK-06

**Done when**:

- [x] Teste unitário de `RequestStatusCheck` (Pending ok; outro status lança)
- [x] `RunOnceAsync` seleciona só `Pending` além do `Threshold` e não repete antes do `Threshold` (STK-01, STK-05)
- [x] Outbox recebe `PaymentStatusCheckRequested` com key = `PaymentId` + entrada na linha do tempo (STK-02)
- [x] Opções lidas de `Payments:StuckCheck` (STK-06)
- [x] Gate check passes: `scripts/verify.sh full`

**Tests**: integration
**Gate**: full
**Commit**: `feat(payments): request status check for stuck payments`

---

### T17: Reconsulta no Processing ✅

**What**: `PaymentStatusCheckRequestedHandler` registrado no consumer do Processing (com inbox); publica o resultado guardado ou loga warning em 404.
**Where**: `src/Modules/Processing/Processing.Application/PaymentStatusCheckRequestedHandler.cs`
**Depends on**: T16
**Reuses**: `GetAuthorizationAsync` (T10), outbox
**Requirement**: STK-03, STK-04

**Done when**:

- [x] Pagamento `Pending` com resultado no adquirente → vira `Authorized` via reconsulta (STK-03, teste ponta a ponta com `Threshold` curto)
- [x] 404 → nenhum evento publicado (STK-04)
- [x] Gate check passes: `scripts/verify.sh full`

**Tests**: integration
**Gate**: full
**Commit**: `feat(processing): answer payment status checks from acquirer`

---

### T18: Prova de duplicidade ✅

**What**: 20 `POST /payments` concorrentes com a mesma chave e payload.
**Where**: `tests/IntegrationTests/Reliability/DuplicateRequestTests.cs`
**Depends on**: None
**Reuses**: `GatewayFactory`, Redis do fixture
**Requirement**: DUP-01

**Done when**:

- [x] 1 pagamento, 1 `PaymentRequested` na outbox, respostas só 202 (mesmo id) ou 409, ≥ 1 × 202
- [x] Gate check passes: `scripts/verify.sh full`

**Tests**: integration
**Gate**: full
**Commit**: `test(reliability): prove zero duplicates under concurrent requests`

---

### T19: Provas de crash ✅

**What**: CRS-01 (producer decorator que falha depois do primeiro `ProduceAsync` → outbox republica) e CRS-02 (interceptor que derruba o primeiro `SaveChanges` do Processing depois da aprovação, com o simulador real em memória).
**Where**: `tests/IntegrationTests/Reliability/CrashRecoveryTests.cs`
**Depends on**: T18
**Reuses**: simulador em memória do T11
**Requirement**: CRS-01, CRS-02

**Done when**:

- [x] CRS-01: 1 tentativa e 1 transição do pagamento após a republicação
- [x] CRS-02: 1 tentativa com o mesmo `transactionId` da primeira aprovação
- [x] Ganchos de falha só no projeto de testes
- [x] Gate check passes: `scripts/verify.sh full`

**Tests**: integration
**Gate**: full
**Commit**: `test(reliability): prove no duplication after crashes`

---

### T20: requests.http ✅

**What**: `Idempotency-Key` em todo `POST /payments`, exemplos de replay, payload divergente, `tok_flaky`, linha do tempo e admin de DLQ.
**Where**: `requests.http`
**Depends on**: T19
**Reuses**: `requests.http` da fase 1
**Requirement**: DEMO-01

**Done when**:

- [x] Com a infra local, o cenário `tok_flaky` chega a `Authorized` (smoke manual)
- [x] Gate check passes: `scripts/verify.sh quick`

**Tests**: none
**Gate**: quick
**Commit**: `docs: update demo requests for phase 2`

---

### T21: README ✅

**What**: Redis no ambiente local, `Idempotency-Key`, retry topics/DLQ, `X-Admin-Key`.
**Where**: `README.md`
**Depends on**: T20
**Reuses**: seção "Como rodar"
**Requirement**: DEMO-02

**Done when**:

- [x] Seções novas presentes e coerentes com o compose
- [x] Gate check passes: `scripts/verify.sh quick`

**Tests**: none
**Gate**: quick
**Commit**: `docs: document phase 2 reliability features`

---

### T22: Regras de arquitetura ✅

**What**: Regra 7 (exceção: roteamento/reprocess republicam mensagem existente), regra 9 (tópicos de retry/DLQ), regra 10 (retry topics; `Seek` só se a publicação falhar), regra 13 (`tok_flaky`).
**Where**: `rules/architecture.md`
**Depends on**: T21
**Reuses**: —
**Requirement**: DEMO-03

**Done when**:

- [x] Regras 7, 9, 10 e 13 atualizadas
- [x] Gate check passes: `scripts/verify.sh full`

**Tests**: none
**Gate**: full
**Commit**: `docs(rules): update architecture rules for phase 2`

---

## Phase Execution Map

```
Phase 1 → Phase 2 → Phase 3 → Phase 4 → Phase 5 → Phase 6

Phase 1:  T1 → T2 → T3
Phase 2:  T4 → T5 → T6 → T7 → T8
Phase 3:  T9 → T10 → T11 → T12
Phase 4:  T13 → T14
Phase 5:  T15 → T16 → T17
Phase 6:  T18 → T19 → T20 → T21 → T22
```

**Lotes (~7 tasks, fases inteiras):** Lote 1 = fases 1–2 (T1–T8), Lote 2 = fases 3–4 (T9–T14), Lote 3 = fases 5–6 (T15–T22).
