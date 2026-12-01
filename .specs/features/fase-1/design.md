# Fase 1 — Núcleo Design

**Spec**: `.specs/features/fase-1/spec.md`
**Status**: Approved

A abordagem já foi decidida pelo dono do projeto em `~/career-ops/projects/gateway-de-pagamentos/docs/fase-1.md`
(outbox + Kafka + consumer com commit manual, Minimal APIs, EF Core com schema por módulo). Por isso não há
exploração de alternativas: este documento registra componentes, contratos e os pontos em que a
implementação diverge ou completa o guia. Os trechos de código do guia são a referência de forma.

---

## Architecture Overview

```mermaid
graph LR
    L[Lojista] -->|POST /payments| PM[Payments.Module]
    PM --> PA[Payments.Application<br/>CreatePaymentHandler]
    PA -->|Payment + OutboxMessage<br/>1 transação| PDB[(payments.*)]
    PDB --> OP1[OutboxPublisher&lt;PaymentsDbContext&gt;]
    OP1 -->|payments.payment-requested.v1| K{{Kafka}}
    K -->|group processing| PRH[PaymentRequestedHandler]
    PRH -->|HTTP| SIM[Acquirer.Simulator]
    PRH -->|PaymentAttempt + OutboxMessage| RDB[(processing.*)]
    RDB --> OP2[OutboxPublisher&lt;ProcessingDbContext&gt;]
    OP2 -->|processing.payment-authorized/declined.v1| K
    K -->|group payments| RH[PaymentAuthorized/DeclinedHandler]
    RH --> PDB
```

---

## Code Reuse Analysis

| Component | Location | How to Use |
| --------- | -------- | ---------- |
| `IModule` + carregamento por `Modules:Enabled` | `src/BuildingBlocks/BuildingBlocks.Abstractions/IModule.cs`, `src/Gateway.Host/Program.cs` | Cada módulo registra DbContext, handlers, publisher e consumer no próprio `Register` |
| `public partial class Program` | `src/Gateway.Host/Program.cs:24` | `WebApplicationFactory<Program>` nos testes de integração |
| Tópicos e consumer groups | `docker-compose.yml` (kafka-init) | Mesmos nomes como constantes nos `*.Contracts` |
| Testes de arquitetura | `tests/ArchitectureTests/ModuleBoundaryTests.cs` | Continuam valendo como gate a cada task |

| System | Integration Method |
| ------ | ------------------ |
| Postgres | Um `DbContext` por módulo, schema próprio, `MigrationsHistoryTable` no schema, snake_case |
| Kafka | Producer único (`Acks.All`, idempotente) compartilhado; um consumer `BackgroundService` por módulo |
| Acquirer.Simulator | `HttpClient` tipado (`IAcquirerClient`), `BaseAddress` de `Acquirer:BaseUrl`, timeout 5 s |

---

## Components

### BuildingBlocks.Abstractions
- **Purpose**: Contratos mínimos compartilhados.
- **Interfaces**: `IModule` (existente); `IIntegrationEvent { Guid EventId; DateTimeOffset OccurredAt; }` (novo, AD-002).

### BuildingBlocks.Messaging
- **Purpose**: Infra de eventos sem regra de negócio.
- **Interfaces**:
  - `OutboxMessage` (`Id`, `Topic`, `Key`, `Type`, `Payload`, `OccurredAt`, `ProcessedAt`, `Error`) + `OutboxMessage.From(IIntegrationEvent evt, string topic, string key)`.
  - `IIntegrationEventHandler<T>` com `Task Handle(T evt, CancellationToken ct)`.
  - `OutboxPublisher<TDbContext>` (`BackgroundService`): lote de 50, `FOR UPDATE SKIP LOCKED`, SQL montado no construtor (evita EF1002).
  - `KafkaConsumerWorker` (`BackgroundService`, um por módulo, `GroupId` e tópicos por opções).
  - `IntegrationEventDispatcher`: mapa `event-type → (Type, handler)` montado no registro; desserializa e resolve o handler no escopo.
  - Extensões: `AddKafkaMessaging(config)` (producer + opções), `AddOutboxPublisher<TDbContext>(schema)`, `AddKafkaConsumer(groupId, topics)`, `AddIntegrationEventHandler<TEvent, THandler>()`.
- **Dependencies**: Confluent.Kafka, EF Core Relational.

### BuildingBlocks.Persistence
- **Purpose**: Mapeamento reutilizável.
- **Interfaces**: `ModelBuilder.ConfigureOutbox()` (tabela `outbox_messages`, índice parcial em `occurred_at` onde `processed_at IS NULL`); `MigrateOnStartupAsync<TDbContext>()` quando `Database:MigrateOnStartup=true`.

### Payments (Domain / Application / Infrastructure / Module)
- **Domain**: `Payment`, `PaymentStatus`, `DomainException`, `InvalidPaymentTransitionException` (guia F1-05).
- **Application**: `IPaymentsDbContext`, `CreatePaymentHandler`, `PaymentAuthorizedHandler`, `PaymentDeclinedHandler`, DTOs `CreatePaymentRequest`, `PaymentResponse`.
- **Infrastructure**: `PaymentsDbContext` (internal, schema `payments`), configuração de `Payment`, migration `Initial`.
- **Module**: `PaymentsModule.Register` (DbContext, handlers, outbox publisher, consumer `payments`) e `MapEndpoints` (`POST /payments`, `GET /payments/{id:guid}`), mapeamento `DomainException → 422`.

### Processing (Domain / Application / Infrastructure / Module)
- **Domain**: `PaymentAttempt` (`Id`, `PaymentId`, `Status` Approved/Declined, `AcquirerTransactionId`, `DeclineReason`, `StartedAt`, `CompletedAt`).
- **Application**: `IProcessingDbContext`, `IAcquirerClient` + `AcquirerResult`, `PaymentRequestedHandler`.
- **Infrastructure**: `ProcessingDbContext` (schema `processing`), `AcquirerClient` (anti-corruption layer), migration `Initial`.
- **Module**: `ProcessingModule.Register` (DbContext, `HttpClient` tipado, handler, outbox publisher, consumer `processing`).

### Acquirer.Simulator
- `POST /authorizations` conforme ACQ-01..05; `Simulator:SlowDelay` configurável; porta 5100.

---

## Data Models

```csharp
// payments.payments
Payment { Guid Id; string MerchantId; long AmountInCents; string Currency; PaymentStatus Status;
          string? AcquirerTransactionId; string? DeclineReason; DateTimeOffset CreatedAt; DateTimeOffset UpdatedAt; }

// processing.payment_attempts
PaymentAttempt { Guid Id; Guid PaymentId; AttemptStatus Status; string? AcquirerTransactionId;
                 string? DeclineReason; DateTimeOffset StartedAt; DateTimeOffset CompletedAt; }

// <schema>.outbox_messages
OutboxMessage { Guid Id; string Topic; string Key; string Type; string Payload (jsonb);
                DateTimeOffset OccurredAt; DateTimeOffset? ProcessedAt; string? Error; }

// Contracts (Payments.Contracts / Processing.Contracts)
PaymentRequested(EventId, OccurredAt, PaymentId, MerchantId, AmountInCents, Currency, CardToken)
PaymentAuthorized(EventId, OccurredAt, PaymentId, AcquirerTransactionId)
PaymentDeclined(EventId, OccurredAt, PaymentId, Reason)
```

Status são gravados como texto (`HasConversion<string>()`), para leitura direta no banco.

---

## Error Handling Strategy

| Error Scenario | Handling | User Impact |
| -------------- | -------- | ----------- |
| Corpo inválido no `POST /payments` | Validação nativa (`AddValidation`) → `400 ValidationProblemDetails` | Lojista vê o campo inválido |
| `DomainException` | Filtro do grupo `/payments` → `422 ProblemDetails` | Lojista vê a regra violada |
| Kafka indisponível ao publicar | Exceção logada; linha fica com `processed_at` nulo; próxima volta do loop tenta de novo | Status continua `Pending` até o Kafka voltar |
| Handler lança exceção | Log + `Seek` + 2 s de espera; offset não é confirmado | Atraso no status, sem perda |
| Adquirente 5xx/timeout | `AcquirerClient` lança; cai no caso acima | Atraso no status |

---

## Risks & Concerns

| Concern | Location (file:line) | Impact | Mitigation |
| ------- | -------------------- | ------ | ---------- |
| Pacotes sem uso no Host (JwtBearer, Mvc.NewtonsoftJson, Swashbuckle) | `src/Gateway.Host/Gateway.Host.csproj` | Superfície e restore maiores | Fora do escopo da fase; anotado para limpeza separada |
| Mensagem venenosa trava a partição (Seek infinito) | `KafkaConsumerWorker` (novo) | Partição parada | Limitação consciente da fase 1; DLQ na F2-07 |
| Cobrança dupla se cair entre a aprovação do adquirente e o commit | `PaymentRequestedHandler` (novo) | Duplicidade | Limitação conhecida; F2-04 |
| Imagem Kafka do Testcontainers diferente da do compose | `tests/IntegrationTests` | Diferença de comportamento | Usar `apache/kafka:4.4.0` se o `KafkaBuilder` suportar; senão a imagem padrão do módulo (⚠️ a confirmar na implementação) |
| Duas classes `Program` (Host e Simulator) no mesmo projeto de teste | `tests/` | Ambiguidade de tipo | Simulator ganha projeto próprio `tests/Acquirer.Simulator.Tests` |

---

## Tech Decisions

| Decision | Choice | Rationale |
| -------- | ------ | --------- |
| Validação | `AddValidation()` nativo do .NET 10 com DataAnnotations | Sem dependência extra (FluentValidation) |
| Producer Kafka | Um `IProducer<string,string>` singleton para o Host | Thread-safe e caro de criar |
| Dispatcher | Mapa por nome do tipo (`typeof(T).Name`) registrado em `AddIntegrationEventHandler` | Explícito, sem scan de assemblies (mesma linha do `IModule`) |
| Testes do Simulator | Projeto `tests/Acquirer.Simulator.Tests`, roda no gate `quick` | Sem Docker; evita conflito de `Program` |
| Gate `quick` | Roda todos os projetos de teste exceto `IntegrationTests` | Novos projetos de teste entram no gate sem editar o script |
