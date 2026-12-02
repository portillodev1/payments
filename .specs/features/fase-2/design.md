# Fase 2 — Confiabilidade Design

**Spec**: `.specs/features/fase-2/spec.md`
**Status**: Approved

---

## Architecture Overview

A fase 2 mexe em três lugares. O `BuildingBlocks.Messaging` ganha a inbox, os retry topics, a DLQ e o admin. Isso
chega aos dois módulos sem código duplicado. O Payments ganha a idempotência da API (Postgres + Redis), a linha do
tempo e a varredura de presos. O Processing e o simulador ganham idempotência e resiliência HTTP.

```mermaid
graph TD
    L[Lojista] -->|POST /payments + Idempotency-Key| API[Payments API]
    API -->|lock + cache| R[(Redis)]
    API -->|payment + idempotency_keys + payment_events + outbox| PG[(Postgres payments)]
    PG --> OB[OutboxPublisher] --> K[[payments.payment-requested.v1]]
    K --> W[KafkaConsumerWorker processing]
    W -->|tx: inbox + handler| PR[PaymentRequestedHandler]
    PR -->|Idempotency-Key = PaymentId, retry/timeout/breaker| SIM[Acquirer.Simulator]
    W -->|falha| R1[[processing.retry.1]] --> RW[RetryWorker] -->|falha| R2[[.retry.2]] --> R3[[.retry.3]] -->|falha| DLQ[[processing.dlq]]
    DLQ --> DS[DeadLetterStore] --> DT[(processing.dead_letters)]
    ADM[/admin/processing/dead-letters/] --> DT
    ADM -->|reprocess| R1
    SC[StuckPaymentScanner] -->|PaymentStatusCheckRequested via outbox| K2[[payments.payment-status-check-requested.v1]] --> W
```

**Alternativas avaliadas para retry** (as três entregam o mesmo escopo):

| Abordagem | Prós | Contras | Escolha |
|---|---|---|---|
| **Retry topics por módulo + `not-before`** | Partição destravada, backoff longo sem segurar o consumer principal, padrão de mercado | Mais tópicos; ordem por pagamento quebra durante o retry | ✅ |
| Retry em memória (Polly) no consumer | Simples | Segura a partição durante o backoff; perde o estado num restart | ❌ |
| Tabela de retry no Postgres + job | Consulta SQL fácil | Foge do Kafka; dobra o mecanismo de DLQ | ❌ |

---

## Code Reuse Analysis

### Existing Components to Leverage

| Component | Location | How to Use |
| --------- | -------- | ---------- |
| `KafkaConsumerWorker` | `src/BuildingBlocks/BuildingBlocks.Messaging/Consumer/KafkaConsumerWorker.cs` | Vira o consumer genérico de um tópico/nível; o `catch` passa a rotear para retry/DLQ |
| `IntegrationEventDispatcher` | `.../Consumer/IntegrationEventDispatcher.cs` | Mantido; o processador de mensagem chama o dispatcher dentro da transação da inbox |
| `OutboxMessage` + `ConfigureOutbox` | `.../Outbox/OutboxMessage.cs`, `BuildingBlocks.Persistence/OutboxModelBuilderExtensions.cs` | Mesmo padrão para `InboxMessage`/`ConfigureInbox` e `DeadLetter`/`ConfigureDeadLetters` |
| `OutboxPublisher` headers `event-id`/`event-type` | `.../Outbox/OutboxPublisher.cs` | Fonte do `event-id` usado pela inbox |
| `IProducer<string,string>` singleton | `MessagingServiceCollectionExtensions.AddKafkaMessaging` | Reusado para publicar em retry/DLQ e no reprocess |
| `MapDomainExceptionTo422` | `src/Modules/Payments/Payments.Module/PaymentsEndpoints.cs` | Mantido; 422 de payload divergente usa `ProblemDetails` igual |
| `AcquirerClient` (ACL) | `src/Modules/Processing/Processing.Infrastructure/Acquirer/AcquirerClient.cs` | Ganha header de idempotência e `GetAuthorizationAsync` |
| `IntegrationFixture`, `GatewayFactory`, `Poll` | `tests/IntegrationTests/Infrastructure/` | Ganham Redis e os tópicos novos |

### Integration Points

| System | Integration Method |
| ------ | ------------------ |
| Kafka | Tópicos novos criados por `kafka-init` e pelo fixture: `payments.payment-status-check-requested.v1`, `payments.retry.{1,2,3}`, `payments.dlq`, `processing.retry.{1,2,3}`, `processing.dlq` |
| Postgres | Migrations novas por módulo: `inbox_messages`, `dead_letters` (ambos), `idempotency_keys`, `payment_events`, `payments.last_status_check_at` (Payments), constraint de `payment_attempts` (Processing) |
| Redis | `StackExchange.Redis` no `Payments.Infrastructure`; `Redis:ConnectionString` (padrão `localhost:6379`) |
| Host | `app.UseAdminApiKey()` antes de mapear endpoints; `Admin:ApiKey` vem de user-secrets/env (vazia no `appsettings.json`, valor de dev no `appsettings.Development.json`) |

---

## Components

### Inbox + processador de mensagem (BuildingBlocks.Messaging)

- **Purpose**: Executar o handler e gravar o `event-id` na mesma transação; pular duplicados.
- **Location**: `src/BuildingBlocks/BuildingBlocks.Messaging/Inbox/InboxMessage.cs`, `.../Consumer/MessageProcessor.cs`
- **Interfaces**:
  - `InboxMessage { Guid Id; string EventType; DateTimeOffset ProcessedAt }`
  - `MessageProcessor<TDbContext>.ProcessAsync(ConsumeResult msg, IServiceProvider scoped, CancellationToken)` → `ProcessOutcome { Processed, Duplicate, Ignored }`. Lança `PoisonMessageException` se faltar `event-id` válido.
  - Fluxo: `BeginTransactionAsync` → se `Inbox.Find(eventId)` existe → `Duplicate` → senão `dispatcher.DispatchAsync` → `Add(InboxMessage)` → `SaveChangesAsync` → `Commit`. Os handlers continuam chamando `SaveChangesAsync`; dentro da transação explícita isso não confirma nada sozinho.
- **Dependencies**: o DbContext do módulo, resolvido no escopo. É a mesma instância que `IPaymentsDbContext`/`IProcessingDbContext`, porque eles são registrados como alias do DbContext.
- **Reuses**: padrão de `OutboxMessage`; `ConfigureInbox()` em `BuildingBlocks.Persistence` igual ao `ConfigureOutbox()`.

### Roteamento de falha e retry workers

- **Purpose**: Tirar a mensagem que falhou da partição e reentregá-la mais tarde, até a DLQ.
- **Location**: `.../Consumer/KafkaConsumerWorker.cs` (modificado), `.../Consumer/FailureRouter.cs`, `.../Consumer/RetryOptions.cs`
- **Interfaces**:
  - `AddKafkaConsumer<TDbContext>(string module, params string[] topics)` substitui `AddKafkaConsumer(groupId, topics)`. Ela registra:
    1. o worker principal (grupo `<module>`, tópicos originais);
    2. três retry workers (grupo `<module>.retry`, um por `<module>.retry.N`);
    3. o `DeadLetterStoreWorker` (grupo `<module>.dlq-store`, tópico `<module>.dlq`).
  - `FailureRouter.RouteAsync(ConsumeResult msg, int level, Exception error)`: `level` 0 = tópico original, N = `retry.N`. Para `level < 3`, publica em `retry.{level+1}`; com `level == 3` ou `PoisonMessageException`, publica na `dlq`. Copia key, value, `event-id` e `event-type`. Põe `original-topic`, `attempt`, `error` (máx. 1000 caracteres), `not-before` (unix ms, para retry) e `failed-at` + `dead-letter-id` (GUID novo, para a DLQ). `original-topic` é preservado se já existir.
  - Retry worker: lê a mensagem; se `not-before > agora`, faz `Task.Delay(not-before − agora, timeProvider)`. Num mesmo nível o atraso é constante, então a mensagem da frente é sempre a mais antiga. Depois processa via `MessageProcessor`.
  - Offset: só é confirmado depois de `Processed`/`Duplicate`/`Ignored` ou de um `RouteAsync` bem-sucedido. Se o `RouteAsync` falhar, faz `Seek` + 2 s (RTY-05).
  - `RetryOptions { TimeSpan[] Delays = [5s, 30s, 120s] }`, seção `Messaging:Retry`.
- **Reuses**: `IProducer` singleton; `IntegrationEventDispatcher`.

### Dead letters + admin

- **Purpose**: Persistir mensagens mortas por módulo, listar e reprocessar.
- **Location**: `.../DeadLetters/DeadLetter.cs`, `.../DeadLetters/DeadLetterStoreWorker.cs`, `.../DeadLetters/DeadLetterAdminEndpoints.cs`, `.../DeadLetters/AdminApiKeyMiddleware.cs`
- **Interfaces**:
  - `DeadLetter { Guid Id (= dead-letter-id); string OriginalTopic; string Key; Guid? EventId; string? EventType; string Payload; string Error; int Attempts; DateTimeOffset FailedAt; DeadLetterStatus Status (Pending|Reprocessed); DateTimeOffset? ReprocessedAt }`
  - Store worker: insere se o `Id` não existir (idempotente), depois confirma o offset.
  - `MapDeadLetterAdmin<TDbContext>(this IEndpointRouteBuilder, string module)` mapeia `GET /admin/{module}/dead-letters` e `POST /admin/{module}/dead-letters/{id:guid}/reprocess`. Cada módulo chama no seu `MapEndpoints`. Módulo desabilitado ou inexistente não tem rota, então dá 404 (DLQ-08).
  - Reprocess: publica em `<module>.retry.1` com `attempt=0` e `not-before=agora`. Só depois do ack, marca `Reprocessed`. Se o mark falhar depois do produce, a inbox absorve o duplicado.
  - `UseAdminApiKey()`: middleware para paths `/admin`. Compara `X-Admin-Key` com `Admin:ApiKey` via `CryptographicOperations.FixedTimeEquals`. Chave vazia/ausente na config → 401 sempre.
- **Dependencies**: `BuildingBlocks.Messaging` ganha `<FrameworkReference Include="Microsoft.AspNetCore.App" />`; a regra 2 só restringe `Domain`.

### Idempotência da API (Payments)

- **Purpose**: Garantir 1 pagamento por (`merchantId`, chave) e replay fiel.
- **Location**: `src/Modules/Payments/Payments.Application/Idempotency/` (`IdempotencyRecord.cs`, `RequestHash.cs`, `IIdempotencyLock.cs`, `IIdempotencyCache.cs`), `Payments.Application/Create/CreatePaymentHandler.cs` (modificado), `Payments.Infrastructure/Redis/RedisIdempotencyStore.cs`
- **Interfaces**:
  - `IdempotencyRecord { string MerchantId; string Key; string RequestHash; Guid PaymentId; int StatusCode; string ResponseBody; string Location; DateTimeOffset CreatedAt }` com PK (`merchant_id`, `key`).
  - `RequestHash.Compute(CreatePaymentRequest)`: SHA-256 hex do JSON de `(MerchantId, AmountInCents, Currency, CardToken)`, nessa ordem fixa.
  - `IIdempotencyLock.TryAcquireAsync(merchantId, key)` → `LockLease` (`Acquired`, `Busy` ou `Unavailable`), `IAsyncDisposable`, liberação por Lua `if get==token then del`.
  - `IIdempotencyCache.GetAsync/SetAsync(merchantId, key, IdempotentResponse, TTL 24h)`. Erros do Redis são engolidos com warning (LCK-05).
  - `CreatePaymentHandler.Handle(request, idempotencyKey, ct)` → `IdempotentResponse { int StatusCode; CreatePaymentResponse Body; string Location; bool Replayed }`. Lança `IdempotencyConflictException` (→ 409 + `Retry-After: 1`) e `IdempotencyPayloadMismatchException : DomainException` (→ 422).
  - Fluxo: hash → lock (`Busy` → 409) → cache → `idempotency_keys` → cria payment + outbox + `payment_events` + record num `SaveChanges`. Se der unique violation (`23505`) na PK → recarrega o record → replay/422 → `SetAsync` no cache.
  - Endpoint: filtro valida o header (`^[A-Za-z0-9_.:-]{1,64}$`) → 400 `ProblemDetails`. Em replay, põe `Idempotent-Replayed: true`.
- **Reuses**: `CreatePaymentHandler`, `MapDomainExceptionTo422`.

### Linha do tempo e presos (Payments)

- **Location**: `Payments.Application/Timeline/PaymentEvent.cs`, `Payments.Application/StuckCheck/StuckPaymentScanner.cs`, `Payments.Contracts/PaymentStatusCheckRequested.cs`
- **Interfaces**:
  - `PaymentEvent { Guid Id; Guid PaymentId; string Type; DateTimeOffset OccurredAt; string? Data (jsonb) }`, índice (`payment_id`, `occurred_at`).
  - Os handlers de resultado comparam `Status` antes e depois de `Authorize`/`Decline` e só gravam `PaymentEvent` se mudou (EVT-04).
  - `GET /payments/{id}/events` → `[{ type, occurredAt, data }]`.
  - `Payment.LastStatusCheckAt` + `Payment.RequestStatusCheck(now)`, que lança `InvalidPaymentTransitionException` se não estiver `Pending`.
  - `StuckPaymentScanner : BackgroundService` usa `PeriodicTimer` via `TimeProvider` e `StuckCheckOptions { Interval=30s, Threshold=60s, BatchSize=100 }` em `Payments:StuckCheck`. Cada volta, numa transação: seleciona (STK-01), marca, grava `PaymentStatusCheckRequested` na outbox + `PaymentEvent`. Também expõe `RunOnceAsync()` para testes.

### Adquirente (Processing + Simulator)

- **Location**: `Processing.Infrastructure/Acquirer/AcquirerClient.cs`, `.../AcquirerResilienceOptions.cs`, `.../AcquirerClientExtensions.cs`, `Processing.Application/PaymentStatusCheckRequestedHandler.cs`, `src/Acquirer.Simulator/Program.cs` (+ `AuthorizationStore.cs`)
- **Interfaces**:
  - `IAcquirerClient.GetAuthorizationAsync(Guid paymentId, ct)` → `AcquirerResult?`, com `null` em 404.
  - `AddResilienceHandler("acquirer")` na ordem total timeout → retry (`MaxRetryAttempts`, `BackoffType.Exponential`, `UseJitter`, `Delay`) → circuit breaker → attempt timeout. `HttpClient.Timeout = Infinite`. As opções vêm de `Acquirer:Resilience`.
  - Simulador: `AuthorizationStore` com `ConcurrentDictionary<string, StoredAuthorization>` e um `SemaphoreSlim` por chave para serializar chamadas concorrentes da mesma chave. O contador do `tok_flaky` fica por chave. `GET /authorizations/{paymentId}` lê o store pela chave = `paymentId`.
  - `PaymentStatusCheckRequestedHandler`: `GetAuthorizationAsync`. Com resultado, grava `PaymentAuthorized`/`PaymentDeclined` na outbox e salva. Com `null`, loga warning.

---

## Data Models

```sql
-- em payments e processing
inbox_messages(id uuid pk, event_type varchar(200), processed_at timestamptz)
dead_letters(id uuid pk, original_topic varchar(200), key varchar(200), event_id uuid null, event_type varchar(200) null,
             payload text, error text, attempts int, failed_at timestamptz, status varchar(20), reprocessed_at timestamptz null)
-- payments
idempotency_keys(merchant_id varchar(100), key varchar(64), request_hash char(64), payment_id uuid, status_code int,
                 response_body jsonb, location varchar(200), created_at timestamptz, pk(merchant_id, key))
payment_events(id uuid pk, payment_id uuid, type varchar(100), occurred_at timestamptz, data jsonb null)
payments.last_status_check_at timestamptz null
-- processing (FIX-01)
payment_attempts.completed_at NOT NULL; check status in ('Approved','Declined')
```

---

## Error Handling Strategy

| Error Scenario | Handling | User Impact |
| -------------- | -------- | ----------- |
| `Idempotency-Key` ausente/inválida | Filtro do endpoint | 400 `ProblemDetails` |
| Mesma chave, payload diferente | `IdempotencyPayloadMismatchException` → 422 | 422 `ProblemDetails` |
| Mesma chave em andamento | Lock `Busy` → 409 | 409 + `Retry-After: 1` |
| Redis fora | Lock `Unavailable`, cache ignorado, warning | Nenhum; Postgres garante |
| Corrida de PK em `idempotency_keys` | Catch `23505` → replay | Replay normal |
| Handler falha | Retry topics → DLQ | Pagamento atrasa; visível no admin |
| Mensagem sem `event-id` | DLQ direto | Visível no admin |
| Falha ao publicar no retry/DLQ | `Seek` + 2 s | Partição espera o Kafka voltar |
| Adquirente 5xx/timeout | Polly retry; depois exceção → retry topic | Pagamento segue `Pending` até recuperar |
| Circuit aberto | Falha imediata → retry topic | Idem |
| Reconsulta 404 | Warning, sem evento | Segue `Pending` |

---

## Risks & Concerns

| Concern | Location (file:line) | Impact | Mitigation |
| ------- | -------------------- | ------ | ---------- |
| Furo conhecido: crash entre aprovação e `SaveChanges` chama o adquirente de novo | `src/Modules/Processing/Processing.Application/PaymentRequestedHandler.cs:22` | Segunda cobrança | AQI-01/02 (adquirente idempotente) + CRS-02 prova |
| `Seek` infinito trava a partição | `src/BuildingBlocks/BuildingBlocks.Messaging/Consumer/KafkaConsumerWorker.cs:71` | Uma mensagem envenenada para o módulo | Substituído por retry topics; `Seek` fica só para falha de publicação |
| `Task.Delay` no retry worker segura o consumer além de `max.poll.interval.ms` (300 s) | novo `RetryWorker` | Rebalance em loop se o atraso > 300 s | Atrasos máximos de 120 s; `MaxPollIntervalMs` explícito de 300 s; validar `Delays` < 300 s nas opções |
| Admin protegido só por chave estática | novo `AdminApiKeyMiddleware` | Vazamento da chave dá acesso ao reprocess | Comparação em tempo constante; chave fora do git; auth real em fase futura |
| `KafkaConsumerWorker` sem teste do caminho de falha além do seek | `tests/IntegrationTests/Messaging/KafkaConsumerTests.cs` | Regressão silenciosa | Testes RTY-01..08 substituem os de `Seek` |
| Testes da fase 1 fazem `POST /payments` sem header | `tests/IntegrationTests/Payments/CreatePaymentTests.cs` | Quebram com IDM-02 | T13 atualiza todos com um helper que gera a chave |
| Reprocess e roteamento publicam fora da outbox | novo `FailureRouter` | Exceção à regra 7 | Republicam mensagem que já existe; a inbox absorve duplicata; AD-005 + regra 7 atualizada |

---

## Tech Decisions

| Decision | Choice | Rationale |
| -------- | ------ | --------- |
| Pacote de resiliência | `Microsoft.Extensions.Http.Resilience` 10.11.1 | Mesma linha de versão do `TimeProvider.Testing` 10.11.1 já usado; 11.x mira .NET 11 |
| Cliente Redis | `StackExchange.Redis` 3.4.35, `AbortOnConnectFail=false`, `ConnectTimeout`/`SyncTimeout` 1 s | Não derruba o startup com Redis fora (LCK-05) |
| Testcontainers Redis | `Testcontainers.Redis` 4.17.0, imagem `redis:7.4` (pinar a tag exata conferida no `docker pull`) | Mesma versão dos outros Testcontainers |
| Grupo dos retry workers | `<module>.retry` (separado do principal) | Rebalance do retry não pausa o consumo principal |
| Onde mora o admin | `BuildingBlocks.Messaging` + `MapDeadLetterAdmin<TDbContext>` chamado pelo módulo | Um código para os dois módulos; tabela no schema do módulo |
