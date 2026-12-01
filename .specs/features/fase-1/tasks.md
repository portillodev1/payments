# Fase 1 — Núcleo Tasks

## Execution Protocol (MANDATORY -- do not skip)

Implement these tasks with the `tlc-spec-driven` skill: **activate it by name and follow its Execute flow and Critical Rules.** Do not search for skill files by filesystem path. The skill is the source of truth for the full flow (per-task cycle, sub-agent delegation, adequacy review, Verifier, discrimination sensor).

**If the skill cannot be activated, STOP and tell the user - do not proceed without it.**

Project glue: `AGENTS.md`, `rules/architecture.md`, `rules/testing.md`, `HARNESS.md`, `.specs/STATE.md`.
Commits: Conventional Commits, autor = dono do repositório, **sem `Co-Authored-By` nem atribuição a IA** (o hook `scripts/hooks/commit-msg` rejeita).

---

**Design**: `.specs/features/fase-1/design.md`
**Status**: Approved

---

## Test Coverage Matrix

> Generated from codebase, project guidelines, and spec - confirm before Execute. Guidelines found: `rules/testing.md`, `HARNESS.md`.

| Code Layer | Required Test Type | Coverage Expectation | Location Pattern | Run Command |
| ---------- | ------------------ | -------------------- | ---------------- | ----------- |
| `*.Domain` | unit | Todas as regras e transições, 1:1 com DOM-xx; cada edge case listado | `tests/<Módulo>.Domain.Tests/*Tests.cs` | `scripts/verify.sh quick` |
| Fronteiras de módulo | arquitetura | Um teste por invariante 🧪 (já existentes) | `tests/ArchitectureTests/*.cs` | `scripts/verify.sh quick` |
| Acquirer.Simulator (endpoint) | integração em memória (`WebApplicationFactory`) | Cada token: ACQ-01..05 | `tests/Acquirer.Simulator.Tests/*.cs` | `scripts/verify.sh quick` |
| Messaging (outbox publisher, consumer) | integração (Testcontainers) | MSG-02..05: caminho feliz + falha | `tests/IntegrationTests/Messaging/*.cs` | `scripts/verify.sh full` |
| DbContext / migrations | integração (Testcontainers) | Schema e histórico corretos (PAY-07, PRC-05) | `tests/IntegrationTests/<Módulo>/*.cs` | `scripts/verify.sh full` |
| Endpoints, handlers de evento, `AcquirerClient` | integração (Testcontainers / handler HTTP fake) | Todas as rotas: feliz + cada erro listado | `tests/IntegrationTests/<Módulo>/*.cs` | `scripts/verify.sh full` |
| Contratos, opções, DI, docs | none | build gate only | - | `scripts/verify.sh quick` |

## Gate Check Commands

> Generated from codebase - confirm before Execute.

| Gate Level | When to Use | Command |
| ---------- | ----------- | ------- |
| Quick | Tasks com testes de unidade/arquitetura/simulador ou sem testes | `scripts/verify.sh quick` |
| Full | Tasks com testes de integração | `scripts/verify.sh full` |
| Build | Fim de cada fase | `scripts/verify.sh full` |

---

## Execution Plan

As fases rodam em ordem: toda task depende implicitamente das fases anteriores (ex.: T6 usa a outbox do T2, T9 usa o consumer do T4, T15 usa as fases 2 e 3). `Depends on` lista só dependências dentro da fase.

### Phase 1: Mensageria (F1-04)

```
T1 → T2 → T3 → T4
```

### Phase 2: Payments (F1-05, F1-06, F1-07, F1-10)

```
T5 → T6 → T7 → T8 → T9
```

### Phase 3: Adquirente e Processing (F1-08, F1-09)

```
T10 → T12
T11 → T13
T12 → T13
T13 → T14
```

### Phase 4: Ponta a ponta e demo (F1-11, F1-12)

```
T15 → T16
```

---

## Task Breakdown

### T1: Contrato de evento e eventos de integração ✅

**What**: `IIntegrationEvent` em `BuildingBlocks.Abstractions`; records `PaymentRequested`, `PaymentAuthorized`, `PaymentDeclined` e constantes de tópico nos `*.Contracts` (que passam a referenciar `BuildingBlocks.Abstractions`).
**Where**: `src/BuildingBlocks/BuildingBlocks.Abstractions/IIntegrationEvent.cs`
**Depends on**: None
**Reuses**: Formas do guia F1-04 §4a
**Requirement**: MSG-01

**Done when**:

- [x] Records públicos e imutáveis com os campos da design (Data Models)
- [x] `Topics` com os três nomes do `docker-compose.yml`
- [x] Testes de arquitetura continuam verdes (Contracts só dependem de Abstractions)
- [x] Gate check passes: `scripts/verify.sh quick`

**Tests**: none
**Gate**: quick
**Commit**: `feat(messaging): add integration event contract and phase 1 events`

---

### T2: Outbox (entidade e mapeamento) ✅

**What**: `OutboxMessage` + `OutboxMessage.From(evt, topic, key)` em `BuildingBlocks.Messaging` e `ModelBuilder.ConfigureOutbox()` em `BuildingBlocks.Persistence`; pacotes EF Core/Npgsql/naming conventions no CPM.
**Where**: `src/BuildingBlocks/BuildingBlocks.Messaging/Outbox/`
**Depends on**: T1
**Reuses**: Guia F1-04 §4b
**Requirement**: MSG-01

**Done when**:

- [x] `From` serializa o evento em JSON camelCase e usa `EventId` como `Id` e `typeof(T).Name` como `Type`
- [x] `ConfigureOutbox` mapeia a tabela `outbox_messages` com payload `jsonb` e índice de não processados
- [x] Gate check passes: `scripts/verify.sh quick`

**Tests**: none
**Gate**: quick
**Commit**: `feat(messaging): add outbox message and ef mapping`

---

### T3: OutboxPublisher e producer Kafka ✅

**What**: `AddKafkaMessaging` (producer `Acks.All`, idempotente), `OutboxPublisher<TDbContext>` e `AddOutboxPublisher<TDbContext>(schema)`; fixture de integração com Postgres + Kafka (Testcontainers) e DbContext de teste.
**Where**: `src/BuildingBlocks/BuildingBlocks.Messaging/Outbox/OutboxPublisher.cs`
**Depends on**: T2
**Reuses**: Guia F1-04 §4c
**Requirement**: MSG-02, MSG-03

**Done when**:

- [x] Linha não processada aparece no tópico com chave, valor e headers `event-id`/`event-type` corretos e fica com `processed_at` preenchido (MSG-02)
- [x] Com o Kafka inacessível, a linha continua com `processed_at` nulo (MSG-03)
- [x] Gate check passes: `scripts/verify.sh full`
- [x] Test count: 2 novos testes de integração passam

**Tests**: integration
**Gate**: full
**Commit**: `feat(messaging): publish outbox messages to kafka`

---

### T4: Consumer Kafka e dispatcher ✅

**What**: `KafkaConsumerWorker`, `IIntegrationEventHandler<T>`, dispatcher por `event-type`, `AddKafkaConsumer(groupId, topics)` e `AddIntegrationEventHandler<TEvent,THandler>()`; chamada `AddKafkaMessaging` reativada no Host.
**Where**: `src/BuildingBlocks/BuildingBlocks.Messaging/Consumer/KafkaConsumerWorker.cs`
**Depends on**: T3
**Reuses**: Guia F1-04 §4d
**Requirement**: MSG-04, MSG-05

**Done when**:

- [x] Mensagem publicada chega desserializada ao handler de teste e o offset é confirmado depois (MSG-04)
- [x] Handler que falha na primeira vez recebe a mesma mensagem de novo e o offset só avança depois do sucesso (MSG-05)
- [x] Gate check passes: `scripts/verify.sh full`
- [x] Test count: 2 novos testes de integração passam

**Tests**: integration
**Gate**: full
**Commit**: `feat(messaging): add kafka consumer with manual commit and dispatcher`

---

### T5: Agregado Payment ✅

**What**: `Payment`, `PaymentStatus`, `DomainException`, `InvalidPaymentTransitionException` e testes unitários.
**Where**: `src/Modules/Payments/Payments.Domain/Payment.cs`
**Depends on**: None
**Reuses**: Guia F1-05
**Requirement**: DOM-01..DOM-09

**Done when**:

- [x] Um teste por critério DOM-01..09, com os valores definidos na spec
- [x] Gate check passes: `scripts/verify.sh quick`
- [x] Test count: ≥ 9 testes de domínio (o placeholder `UnitTest1` sai)

**Tests**: unit
**Gate**: quick
**Commit**: `feat(payments): add payment aggregate with state machine`

---

### T6: Persistência do Payments ✅

**What**: `IPaymentsDbContext`, `PaymentsDbContext` (schema `payments`, snake_case, outbox), configuração de `Payment`, migration `Initial`, registro no `PaymentsModule` e migração no startup quando `Database:MigrateOnStartup=true`.
**Where**: `src/Modules/Payments/Payments.Infrastructure/Persistence/`
**Depends on**: T5
**Reuses**: `ConfigureOutbox` (T2), guia F1-06
**Requirement**: PAY-07, MSG-01

**Done when**:

- [x] Com o Host subindo nos testes, existem `payments.payments`, `payments.outbox_messages` e `payments.__EFMigrationsHistory`
- [x] Gate check passes: `scripts/verify.sh full`
- [x] Test count: 1 novo teste de integração

**Tests**: integration
**Gate**: full
**Commit**: `feat(payments): add payments db context and initial migration`

---

### T7: `POST /payments` ✅

**What**: `CreatePaymentHandler` (pagamento + outbox na mesma transação), `CreatePaymentRequest` com validação, endpoint e mapeamento `DomainException → 422`.
**Where**: `src/Modules/Payments/Payments.Module/PaymentsEndpoints.cs`
**Depends on**: T6
**Reuses**: Guia F1-07
**Requirement**: PAY-01, PAY-02, PAY-03, PAY-04, MSG-01

**Done when**:

- [x] Corpo válido → `202`, `Location` e corpo `{id, status:"Pending"}` (PAY-01)
- [x] Pagamento `Pending` e linha de outbox com tópico, chave e payload esperados (PAY-02)
- [x] Cada campo inválido → `400` com o campo no `errors`, nada gravado (PAY-03)
- [x] Moeda `USD` → `422`, nada gravado (PAY-04)
- [x] Gate check passes: `scripts/verify.sh full`

**Tests**: integration
**Gate**: full
**Commit**: `feat(payments): add create payment endpoint`

---

### T8: `GET /payments/{id}` ✅

**What**: `PaymentResponse` e endpoint de consulta.
**Where**: `src/Modules/Payments/Payments.Module/PaymentsEndpoints.cs`
**Depends on**: T7
**Reuses**: Guia F1-07
**Requirement**: PAY-05, PAY-06

**Done when**:

- [x] Id existente → `200` com todos os campos da PAY-05
- [x] Id inexistente → `404`
- [x] Gate check passes: `scripts/verify.sh full`

**Tests**: integration
**Gate**: full
**Commit**: `feat(payments): add get payment endpoint`

---

### T9: Payments consome o resultado ✅

**What**: `PaymentAuthorizedHandler`, `PaymentDeclinedHandler` e consumer `payments` nos tópicos de resultado.
**Where**: `src/Modules/Payments/Payments.Application/Results/`
**Depends on**: T8
**Reuses**: Guia F1-10
**Requirement**: RES-01, RES-02, RES-03

**Done when**:

- [x] `PaymentAuthorized` publicado no Kafka deixa o pagamento `Authorized` com o `acquirerTransactionId` (RES-01)
- [x] `PaymentDeclined` deixa `Declined` com o `declineReason` (RES-02)
- [x] O mesmo evento duas vezes mantém o status (RES-03)
- [x] Gate check passes: `scripts/verify.sh full`

**Tests**: integration
**Gate**: full
**Commit**: `feat(payments): apply authorization results from kafka`

---

### T10: Acquirer.Simulator ✅
**What**: `POST /authorizations` com os cinco comportamentos, `Simulator:SlowDelay`, porta 5100 e projeto `tests/Acquirer.Simulator.Tests`.
**Where**: `src/Acquirer.Simulator/Program.cs`
**Depends on**: None
**Reuses**: Guia F1-08
**Requirement**: ACQ-01..ACQ-05

**Done when**:

- [x] Um teste por token com status HTTP e corpo da spec
- [x] Gate check passes: `scripts/verify.sh quick`
- [x] Test count: 5 novos testes

**Tests**: integration
**Gate**: quick
**Commit**: `feat(simulator): add acquirer authorization endpoint`

---

### T11: Agregado PaymentAttempt ✅
**What**: `PaymentAttempt` (`Start`, `Approve`, `Decline`) e projeto `tests/Processing.Domain.Tests`.
**Where**: `src/Modules/Processing/Processing.Domain/PaymentAttempt.cs`
**Depends on**: None
**Reuses**: Padrão do `Payment` (T5)
**Requirement**: PRC-02, PRC-03

**Done when**:

- [x] Tentativa aprovada guarda `AcquirerTransactionId`; recusada guarda `DeclineReason`; ambas preenchem `CompletedAt`
- [x] Gate check passes: `scripts/verify.sh quick`

**Tests**: unit
**Gate**: quick
**Commit**: `feat(processing): add payment attempt aggregate`

---

### T12: AcquirerClient ✅
**What**: `IAcquirerClient`/`AcquirerResult` na Application e `AcquirerClient` (ACL, timeout 5 s) na Infrastructure.
**Where**: `src/Modules/Processing/Processing.Infrastructure/Acquirer/AcquirerClient.cs`
**Depends on**: T10
**Reuses**: Contrato JSON do Simulator (T10)
**Requirement**: PRC-01, PRC-04

**Done when**:

- [x] `approved` → resultado aprovado com `transactionId`; `declined` → recusado com `reason`; corpo enviado tem `paymentId`, `amountInCents`, `cardToken`
- [x] `503` → exceção (PRC-04)
- [x] Gate check passes: `scripts/verify.sh full`

**Tests**: integration
**Gate**: full
**Commit**: `feat(processing): add acquirer http client`

---

### T13: Persistência do Processing ✅
**What**: `IProcessingDbContext`, `ProcessingDbContext` (schema `processing`), configuração de `PaymentAttempt`, migration `Initial` e registro no `ProcessingModule`.
**Where**: `src/Modules/Processing/Processing.Infrastructure/Persistence/`
**Depends on**: T11, T12
**Reuses**: `ConfigureOutbox` (T2), padrão do T6
**Requirement**: PRC-05

**Done when**:

- [x] Existem `processing.payment_attempts`, `processing.outbox_messages` e `processing.__EFMigrationsHistory`
- [x] Gate check passes: `scripts/verify.sh full`

**Tests**: integration
**Gate**: full
**Commit**: `feat(processing): add processing db context and initial migration`

---

### T14: PaymentRequestedHandler ✅
**What**: Handler que chama o adquirente e grava tentativa + evento de resultado na outbox; consumer `processing`.
**Where**: `src/Modules/Processing/Processing.Application/PaymentRequestedHandler.cs`
**Depends on**: T13
**Reuses**: Guia F1-09
**Requirement**: PRC-01, PRC-02, PRC-03, PRC-04

**Done when**:

- [x] Aprovado → tentativa `Approved` + `PaymentAuthorized` no tópico certo com chave = `paymentId` (PRC-02)
- [x] Recusado → tentativa `Declined` + `PaymentDeclined` com o `reason` (PRC-03)
- [x] Fake chamado com `paymentId`, valor e token do evento (PRC-01)
- [x] Fake que lança → nada gravado (PRC-04)
- [x] Gate check passes: `scripts/verify.sh full`

**Tests**: integration
**Gate**: full
**Commit**: `feat(processing): authorize requested payments with the acquirer`

---

### T15: Teste ponta a ponta ✅
**What**: Testes E2E: `POST` → polling do `GET` até `Authorized`/`Declined` em ≤ 15 s, com os dois módulos ligados e adquirente fake.
**Where**: `tests/IntegrationTests/EndToEnd/PaymentFlowTests.cs`
**Depends on**: None
**Reuses**: Fixture de integração (T3)
**Requirement**: E2E-01, E2E-02

**Done when**:

- [x] `tok_approved` → `Authorized` (E2E-01)
- [x] `tok_declined` → `Declined` com `insufficient_funds` (E2E-02)
- [x] Gate check passes: `scripts/verify.sh full`

**Tests**: integration
**Gate**: full
**Commit**: `test(e2e): cover payment flow from api to kafka and back`

---

### T16: Demo da fase ✅
**What**: `requests.http` com os quatro cenários e seção "Como rodar" no README; execução manual com infra, Simulator e Host reais.
**Where**: `requests.http`
**Depends on**: T15
**Reuses**: `scripts/infra-up.sh`
**Requirement**: DEMO-01, DEMO-02

**Done when**:

- [x] Os quatro cenários existem e o aprovado chega a `Authorized` na execução manual
- [x] README explica subir infra, Simulator, Host, OpenAPI e Kafka UI
- [x] Gate check passes: `scripts/verify.sh full`

**Tests**: none
**Gate**: full
**Commit**: `docs: add phase 1 demo requests and how to run`

---

## Phase Execution Map

```
Phase 1 → Phase 2 → Phase 3 → Phase 4

Phase 1:  T1 → T2 → T3 → T4
Phase 2:  T5 → T6 → T7 → T8 → T9
Phase 3:  T10 → T12 → T13 → T14
Phase 3b: T11 → T13
Phase 4:  T15 → T16
```
