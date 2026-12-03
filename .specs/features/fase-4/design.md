# Fase 4 — Observabilidade Design

**Spec**: `.specs/features/fase-4/spec.md`
**Status**: Approved

---

## Architecture Overview

Os dois serviços .NET usam o SDK do OpenTelemetry e exportam os três sinais por OTLP. Localmente vão para um
Collector, que separa métricas (Prometheus), traces (Tempo) e logs (Loki); o Grafana lê os três. Na AWS, o app exporta
direto para o endpoint OTLP do Grafana Cloud (sem collector no ECS).

```mermaid
graph LR
    subgraph Apps
        HOST[Gateway.Host] -->|OTLP| COL
        SIM[Acquirer.Simulator] -->|OTLP| COL
    end
    subgraph "compose profile observability"
        COL[otel-collector] -->|remote write| PROM[(Prometheus)]
        COL -->|OTLP| TEMPO[(Tempo)]
        COL -->|OTLP| LOKI[(Loki)]
        GRAF[Grafana] --> PROM & TEMPO & LOKI
    end
    HOST -. AWS, grafana_cloud_enabled .-> GC[Grafana Cloud OTLP]
```

Trace de um pagamento (PRP-06):

```
POST /payments (SERVER, Host)
 ├─ INSERT payments + outbox (Npgsql)         ← outbox grava traceparent
 └─ ... outbox publisher, outra thread:
    payments.payment-requested.v1 publish (PRODUCER, pai = traceparent da linha)
     └─ payments.payment-requested.v1 process (CONSUMER, Processing)
         ├─ POST /authorizations (CLIENT) → Simulator (SERVER)
         └─ INSERT attempt + outbox            ← outbox grava traceparent
            processing.payment-authorized.v1 publish (PRODUCER)
             └─ processing.payment-authorized.v1 process (CONSUMER, Payments) → UPDATE payment
```

---

## Code Reuse Analysis

### Existing Components to Leverage

| Component | Location | How to Use |
| --------- | -------- | ---------- |
| `OutboxMessage.From` | `src/BuildingBlocks/BuildingBlocks.Messaging/Outbox/OutboxMessage.cs:25` | Captura `Activity.Current` → `TraceParent`/`TraceState` |
| `OutboxPublisher.PublishPendingAsync` | `src/BuildingBlocks/BuildingBlocks.Messaging/Outbox/OutboxPublisher.cs:81` | Abre o span `PRODUCER` por mensagem e injeta o header `traceparent` ao lado de `event-id`/`event-type` |
| `MessageProcessor` | `src/BuildingBlocks/BuildingBlocks.Messaging/Consumer/MessageProcessor.cs:33` | Extrai o `traceparent` e envolve o handler + inbox num span `CONSUMER` |
| `FailureRouter` | `src/BuildingBlocks/BuildingBlocks.Messaging/Consumer/FailureRouter.cs:47` | Já copia os headers originais (o `traceparent` segue para retry/DLQ); ganha os contadores MET-05/06 |
| `OutboxModelBuilderExtensions` | `src/BuildingBlocks/BuildingBlocks.Persistence/OutboxModelBuilderExtensions.cs:6` | Mapeia as colunas novas `trace_parent`/`trace_state` (uma migration por módulo) |
| `DeadLetter` + `<schema>.dead_letters` | `src/BuildingBlocks/BuildingBlocks.Messaging/DeadLetters/` | Fonte do gauge MET-07 |
| `CapturingLoggerProvider` | `tests/IntegrationTests/Infrastructure/CapturingLoggerProvider.cs` | Testes de LOG-* |
| `GatewayFactory` | `tests/IntegrationTests/Infrastructure/GatewayFactory.cs:21` | Ganha exporters em memória (traces, métricas, logs) para os testes |
| `scripts/verify.sh infra` | `scripts/verify.sh` | Passos novos: validação das configs da stack e `k6 inspect` |
| `env` Terraform (`host.tf`, `simulator.tf`, `secrets.tf`) | `infra/terraform/env/` | Variáveis OTLP e segredo do Grafana Cloud atrás de `var.grafana_cloud_enabled` |

### Integration Points

| System | Integration Method |
| ------ | ------------------ |
| Host / Simulator | `builder.AddGatewayTelemetry("gateway-host")` / `("acquirer-simulator")` no `Program.cs` |
| Kafka | Header `traceparent` (W3C), formatado/lido com `Propagators.DefaultTextMapPropagator` |
| Postgres | Colunas `trace_parent`, `trace_state` (`text null`) em `<schema>.outbox_messages` |
| Grafana local | Provisioning por arquivo em `observability/grafana/provisioning/` + dashboards em `observability/grafana/dashboards/` |
| Grafana Cloud | Variáveis padrão `OTEL_EXPORTER_OTLP_ENDPOINT` + `OTEL_EXPORTER_OTLP_HEADERS` (segredo) + `OTEL_EXPORTER_OTLP_PROTOCOL=http/protobuf` |

---

## Components

### `BuildingBlocks.Observability` (projeto novo)

- **Purpose**: Uma chamada que liga traces, métricas e logs com as mesmas regras nos dois serviços.
- **Location**: `src/BuildingBlocks/BuildingBlocks.Observability/TelemetryExtensions.cs`
- **Interfaces**:
  - `WebApplicationBuilder AddGatewayTelemetry(this WebApplicationBuilder builder, string serviceName)` — resource (`service.name`, `service.version` do assembly, `deployment.environment.name` de `Telemetry:Environment`, padrão `local`); tracing com ASP.NET Core (filtro: path `/health` não gera span), HttpClient, `Npgsql` e as fontes `Gateway.*`; métricas com ASP.NET Core, HttpClient, Runtime e os meters `Gateway.*`; logs com `IncludeFormattedMessage`, `IncludeScopes`, e `AddJsonConsole` com `ActivityTrackingOptions = TraceId | SpanId`.
  - Exporter OTLP só é adicionado quando `OTEL_EXPORTER_OTLP_ENDPOINT` está definido (OTL-07); sem ele, nenhum exporter.
  - `public const string ActivitySourceName = "Gateway.Messaging"` e meters `Gateway.Payments`, `Gateway.Messaging` em `TelemetryNames` (no `BuildingBlocks.Abstractions`, para Messaging e Payments.Application usarem sem depender do SDK).
- **Dependencies**: `OpenTelemetry.Extensions.Hosting`, `OpenTelemetry.Exporter.OpenTelemetryProtocol`, `OpenTelemetry.Instrumentation.AspNetCore`, `.Http`, `.Runtime`, `Npgsql.OpenTelemetry`.
- **Reuses**: nada; o Simulator passa a referenciar só este projeto de BuildingBlocks.
- **Note**: `OpenTelemetry.Instrumentation.EntityFrameworkCore` só existe em beta; OTL-03 é coberto pelo `Npgsql.OpenTelemetry` (estável), que gera os spans de banco por baixo do EF.

### Propagação pelo Kafka

- **Location**: `src/BuildingBlocks/BuildingBlocks.Messaging/Tracing/MessagingTracing.cs`
- **Interfaces**:
  - `static (string? parent, string? state) Capture()` — do `Activity.Current`, usado em `OutboxMessage.From`.
  - `static Activity? StartPublish(OutboxMessage msg)` — `PRODUCER`, nome `<topic> publish`, pai = contexto da linha.
  - `static void Inject(Activity?, Headers)` — escreve `traceparent`/`tracestate`.
  - `static Activity? StartProcess(ConsumeResult<string,string> msg, string module)` — `CONSUMER`, nome `<topic> process`, pai = header (inválido/ausente → raiz, PRP-05), atributos `messaging.system`, `messaging.destination.name`, `messaging.message.id`, `messaging.consumer.group.name`.
- **Uses**: `ActivitySource("Gateway.Messaging")`, `Propagators.DefaultTextMapPropagator`.

### Métricas de negócio

- **Location**: `src/Modules/Payments/Payments.Application/Metrics/PaymentMetrics.cs`, `src/BuildingBlocks/BuildingBlocks.Messaging/Metrics/MessagingMetrics.cs`, `src/BuildingBlocks/BuildingBlocks.Messaging/DeadLetters/DeadLetterGaugeWorker.cs`
- **Instruments** (nome .NET → nome no Prometheus):
  - `gateway.payments.created` (Counter, `{payment}`, tag `currency`) → `gateway_payments_created_total`
  - `gateway.payments.completed` (Counter, tag `status`) → `gateway_payments_completed_total`
  - `gateway.payment.duration` (Histogram, `s`, tag `status`, buckets 0.05…30 s) → `gateway_payment_duration_seconds`
  - `gateway.messages.retried` (Counter, tags `module`, `level`) → `gateway_messages_retried_total`
  - `gateway.messages.dead_lettered` (Counter, tag `module`) → `gateway_messages_dead_lettered_total`
  - `gateway.dead_letters.pending` (ObservableGauge, tag `module`) → `gateway_dead_letters_pending`
- **Where recorded**: MET-01 no `CreatePaymentHandler` só no caminho de criação (não no replay); MET-02/03 nos handlers de resultado **depois** do `SaveChanges` bem-sucedido e só quando a transição aconteceu (a inbox já impede repetição, MET-04); MET-05/06 no `FailureRouter` depois do `ProduceAsync` bem-sucedido; MET-07 lê um valor em cache atualizado a cada 15 s pelo `DeadLetterGaugeWorker` (nunca consulta o banco dentro do callback do gauge).
- **Naming check**: o `promhttp`/remote write converte `.` em `_`, adiciona unidade e `_total`; o teste do dashboard (DSH-04) usa os nomes do Prometheus.

### Logs

- `PaymentId` via `logger.BeginScope(new Dictionary<string, object> { ["PaymentId"] = id })` nos endpoints e nos handlers de evento (LOG-02).
- LOG-05: nenhum `cardToken` em template de log; teste varre os logs capturados de um fluxo completo procurando o token, a connection string e a admin key.

### Stack local

- **Location**: `observability/` — `otel-collector.yaml`, `prometheus.yml`, `tempo.yaml`, `loki.yaml`, `grafana/provisioning/{datasources,dashboards}/*.yaml`, `grafana/dashboards/gateway-overview.json`; serviços no `docker-compose.yml` com `profiles: [observability]`.
- **Images** (consultadas em 2026-12-03): `otel/opentelemetry-collector-contrib:0.166.0`, `prom/prometheus:v3.16.0`, `grafana/tempo:3.1.1`, `grafana/loki:3.7.11`, `grafana/grafana:13.3.2`; k6: `grafana/k6:2.4.0`.
- **Ports**: Grafana 3000, Prometheus 9090, Tempo 3200, Loki 3100, Collector 4317/4318. O Kafka UI já usa 8080.
- **Prometheus**: recebe por remote write (`--web.enable-remote-write-receiver`), `--storage.tsdb.retention.time=72h`.
- **Grafana**: login anônimo como Viewer + admin local; datasources com UIDs fixos (`prometheus`, `tempo`, `loki`) usados pelo dashboard via variável.
- `scripts/observability-up.sh` — `docker compose --profile observability up -d` e espera os `/ready`/`/api/health`.

### k6

- `load/k6/payments.js` (cenários `steady` e `duplicates`, selecionados por `SCENARIO`), `scripts/load-test.sh` (checa `/health`, roda a imagem com `--add-host host.docker.internal:host-gateway`, grava `load/results/<data>.json`, ignorado no git).

### Terraform (Grafana Cloud)

- `var.grafana_cloud_enabled` (bool, `false`), `var.grafana_cloud_otlp_endpoint` (string, `""`, validação: obrigatório e `https://` quando enabled).
- `aws_secretsmanager_secret.grafana_cloud_otlp_headers` com `count` = enabled; valor preenchido pelo dono via CLI (`put-secret-value`), nunca pelo Terraform.
- Host e Simulator: `OTEL_RESOURCE_ATTRIBUTES=deployment.environment.name=demo` sempre (CLD-06); `OTEL_EXPORTER_OTLP_ENDPOINT`/`_PROTOCOL` em `environment` e `OTEL_EXPORTER_OTLP_HEADERS` em `secrets` só quando enabled.

---

## Data Models

### `<schema>.outbox_messages` (Payments e Processing)

| Coluna nova | Tipo | Regra |
| ----------- | ---- | ----- |
| `trace_parent` | `text null` | W3C `traceparent` do span ativo na gravação; `null` sem span |
| `trace_state` | `text null` | W3C `tracestate`, se houver |

Linhas antigas ficam `null` (Edge Case: publica sem header).

---

## Error Handling Strategy

| Error Scenario | Handling | User Impact |
| -------------- | -------- | ----------- |
| Collector/Grafana Cloud fora | Exporter OTLP em batch descarta após retentativas, sem bloquear | Perda de telemetria do intervalo; API normal (OTL-06) |
| `traceparent` inválido no Kafka | `Propagators` devolve contexto vazio → span raiz | Trace novo (PRP-05) |
| Linha antiga da outbox sem contexto | Span `PRODUCER` raiz, header não enviado | Trace novo |
| Gauge de dead letters sem banco | Worker loga warning e mantém o último valor | Gauge desatualizado até o banco voltar |
| `grafana_cloud_enabled = true` sem endpoint | Validação do Terraform falha no `plan` | Deploy não sobe configuração quebrada |
| k6 sem servidor | `load-test.sh` sai 2 antes da carga (LOAD-05) | — |

---

## Risks & Concerns

| Concern | Location (file:line) | Impact | Mitigation |
| ------- | -------------------- | ------ | ---------- |
| Integração usa `FakeAcquirerClient`, então não existe span `CLIENT` HTTP no fluxo dos testes | `tests/IntegrationTests/Infrastructure/GatewayFactory.cs:17` | PRP-06/OTL-02 não seriam provados ponta a ponta | O teste de PRP-06 usa o `AcquirerClient` real apontando para o Simulator rodando em Kestrel numa porta local (o handler do `TestServer` não passa pelo `DiagnosticsHandler` do HttpClient); OTL-02 tem teste próprio |
| Tempo 3.x mudou configuração em relação ao 2.x | `observability/tempo.yaml` (novo) | Config de exemplo antiga não sobe | Validar com o binário fixado no gate (STK-05) e seguir a doc da 3.1 |
| Pacotes desnecessários no Host (`JwtBearer`, `NewtonsoftJson`, `Swashbuckle`) | `src/Gateway.Host/Gateway.Host.csproj:11-23` | Peso e superfície | Fora do escopo; anotado no Notion desde a fase 1 |
| Cardinalidade de métricas no plano gratuito | `PaymentMetrics.cs` (novo) | Estouro de cota | MET-08 + teste que lista as tags permitidas |
| Logs JSON no console mudam o formato que o dev vê localmente | `TelemetryExtensions.cs` (novo) | Leitura no terminal fica pior | `Telemetry:ConsoleFormat=simple` opcional para dev; padrão JSON |
| Migration nova na outbox com dados existentes | migrations dos dois módulos | Colunas nulas | Colunas `null` e sem default; Edge Case coberto |

---

## Tech Decisions (only non-obvious ones)

| Decision | Choice | Rationale |
| -------- | ------ | --------- |
| Spans de banco | `Npgsql.OpenTelemetry` em vez da instrumentação EF Core | A do EF Core só tem beta |
| Contexto na outbox | Colunas próprias, não dentro do payload | Payload é contrato de integração; trace é metadado |
| Export na AWS | Direto do app, sem collector | Um container a menos por task (custo) |
| Prometheus local | Remote write a partir do Collector | Sem scrape de containers efêmeros; mesma forma do Grafana Cloud |
| Gauge de DLQ | Cache atualizado por worker | Callback de gauge não pode fazer I/O |
| Onde ficam os nomes de fonte/meter | `BuildingBlocks.Abstractions` | Messaging e Application emitem sem depender do SDK do OTel |

Sem decisão nova de projeto para o `STATE.md` além do ADR 0003 (CLD-01), que vira `AD-011` quando a T7 for mergeada.
