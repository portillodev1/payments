# Fase 1 — Núcleo Specification

## Problem Statement

O gateway tem só o esqueleto: nenhum pagamento pode ser criado nem processado. A fase 1 entrega o fluxo
ponta a ponta local: o lojista cria um pagamento via API, o módulo Processing o autoriza com o adquirente
simulado e o status muda de `Pending` para `Authorized` ou `Declined`, com os módulos conversando só pelo
Kafka e cada evento saindo por outbox. Fonte do desenho: `~/career-ops/projects/gateway-de-pagamentos/docs/fase-1.md`.

## Goals

- [ ] Um `POST /payments` com `tok_approved` resulta em `GET /payments/{id}` com status `Authorized` em até 15 s, rodando localmente.
- [ ] Nenhum evento é publicado fora de uma transação de banco (outbox em todo módulo que publica).
- [ ] `scripts/verify.sh full` passa do zero com Docker rodando.

## Out of Scope

| Feature | Reason |
| ------- | ------ |
| Idempotency-Key na API, inbox, idempotência no adquirente | Fase 2 (F2-01..F2-04) |
| Retry com backoff, retry topics, DLQ, circuit breaker | Fase 2 (F2-05..F2-07) |
| Autenticação/autorização do lojista | Não está no roadmap da fase 1 |
| Captura, estorno, webhooks, ledger | Fase 6 |
| Métricas, tracing, dashboards | Fase 4 |
| Tag `v0.1.0` | Criada na `main` depois do merge do PR (operação remota, exige aprovação) |

---

## Assumptions & Open Questions

| Assumption / decision | Chosen default | Rationale | Confirmed? |
| --------------------- | -------------- | --------- | ---------- |
| Onde fica `IIntegrationEvent` | `BuildingBlocks.Abstractions` (AD-002) | Contracts não podem depender de Kafka/EF | y |
| Validação de entrada do `POST /payments` | DataAnnotations + validação nativa do .NET 10 → `400` `ValidationProblemDetails` | Guia F1-07; sem dependência extra | y |
| Regra de domínio violada (moeda ≠ BRL) | `422` `ProblemDetails` | Guia F1-07: `DomainException` vira 422 | y |
| Moedas aceitas | Só `BRL` | Guia F1-05 | y |
| Aplicação de migrations | No startup, quando `Database:MigrateOnStartup=true` (Development e testes) | Guia F1-06; produção fica para F3-07 | y |
| Serialização dos eventos | JSON camelCase (System.Text.Json), tipo no header `event-type` = nome do record | Guia F1-04 | y |
| Consumer groups | `payments` e `processing`, `AutoOffsetReset=Earliest`, commit manual | Guia F1-04/F1-10 | y |
| Falha no handler | Log + `Seek` para o mesmo offset + espera de 2 s (sem limite de tentativas) | Guia F1-04; DLQ é fase 2 | y |
| Falha técnica do adquirente (5xx, timeout 5 s) | Handler lança exceção → mensagem é reprocessada; nada é gravado nem publicado | Guia F1-09; retry com Polly é F2-05 | y |
| Atraso do `tok_slow` | Configurável (`Simulator:SlowDelay`), padrão 8 s | Teste não pode esperar 8 s | y |
| Testes de integração | Fake de `IAcquirerClient`; Postgres e Kafka reais via Testcontainers | Guia F1-11 | y |

**Dimensions sweep:** validação de entrada → PAY-03/PAY-04; falha parcial → MSG-03, PRC-04; idempotência/duplicidade → DOM-06/07, RES-03 (no-op do agregado; inbox é fase 2); auth → N/A porque não há autenticação na fase 1; concorrência/ordem → MSG-02 (chave = PaymentId) e `FOR UPDATE SKIP LOCKED`; ciclo de vida/expiração → N/A porque não há expiração de pagamento na fase 1; observabilidade → N/A além de logs de erro do consumer (fase 4); falha de dependência externa → PRC-04; integridade de transições → DOM-04..09.

**Open questions:** none - all resolved or logged above.

---

## User Stories

### P1: Publicação confiável de eventos (outbox + Kafka) ⭐ MVP

**User Story**: Como módulo do gateway, quero publicar e consumir eventos de integração sem perdê-los, para que os módulos se comuniquem só pelo Kafka.

**Why P1**: Todo o fluxo depende disso (F1-04).

**Acceptance Criteria**:

1. MSG-01: The system SHALL gravar cada evento de integração na tabela `<schema>.outbox_messages` do módulo publicador na mesma transação da mudança do agregado.
2. MSG-02: WHEN existe uma linha da outbox com `processed_at` nulo THEN the OutboxPublisher SHALL publicá-la no tópico da linha com chave igual à `Key` da linha, valor igual ao `Payload` e headers `event-id` (= `Id`) e `event-type` (= `Type`), e SHALL preencher `processed_at`.
3. MSG-03: IF a publicação no Kafka falhar THEN the OutboxPublisher SHALL manter `processed_at` nulo na linha.
4. MSG-04: WHEN o consumer recebe uma mensagem cujo `event-type` tem handler registrado THEN the consumer SHALL entregar o evento desserializado ao handler e SHALL confirmar o offset só depois que o handler terminar.
5. MSG-05: IF o handler lançar exceção THEN the consumer SHALL não confirmar o offset e SHALL entregar a mesma mensagem de novo.

**Independent Test**: gravar uma `OutboxMessage` num DbContext de teste e ver o handler de teste recebê-la pelo Kafka.

---

### P1: Agregado Payment com máquina de estados ⭐ MVP

**User Story**: Como gateway, quero que o pagamento proteja as próprias transições, para que um pagamento recusado nunca vire autorizado.

**Why P1**: Regra central do domínio (F1-05).

**Acceptance Criteria**:

1. DOM-01: WHEN `Payment.Create` recebe valor > 0 e moeda `BRL` THEN the Payment SHALL ter status `Pending`, `Id` GUID versão 7 e `CreatedAt` = `UpdatedAt` = o instante informado.
2. DOM-02: IF `amountInCents` ≤ 0 THEN `Payment.Create` SHALL lançar `DomainException`.
3. DOM-03: IF a moeda for diferente de `BRL` THEN `Payment.Create` SHALL lançar `DomainException`.
4. DOM-04: WHILE o status é `Pending`, WHEN `Authorize(txId, now)` é chamado the Payment SHALL ficar `Authorized`, com `AcquirerTransactionId` = `txId` e `UpdatedAt` = `now`.
5. DOM-05: WHILE o status é `Pending`, WHEN `Decline(reason, now)` é chamado the Payment SHALL ficar `Declined`, com `DeclineReason` = `reason` e `UpdatedAt` = `now`.
6. DOM-06: WHILE o status é `Authorized` com o mesmo `txId`, WHEN `Authorize(txId, now)` é chamado de novo the Payment SHALL permanecer inalterado, sem exceção.
7. DOM-07: WHILE o status é `Declined` com o mesmo `reason`, WHEN `Decline(reason, now)` é chamado de novo the Payment SHALL permanecer inalterado, sem exceção.
8. DOM-08: IF `Authorize` for chamado com status `Declined`, ou com status `Authorized` e outro `txId`, THEN the Payment SHALL lançar `InvalidPaymentTransitionException`.
9. DOM-09: IF `Decline` for chamado com status `Authorized`, ou com status `Declined` e outro `reason`, THEN the Payment SHALL lançar `InvalidPaymentTransitionException`.

**Independent Test**: testes unitários em `tests/Payments.Domain.Tests`.

---

### P1: API de pagamentos ⭐ MVP

**User Story**: Como lojista, quero criar um pagamento e consultar o status, para saber se a compra foi aprovada.

**Why P1**: Porta de entrada do produto (F1-06, F1-07).

**Acceptance Criteria**:

1. PAY-01: WHEN `POST /payments` recebe um corpo válido THEN the API SHALL responder `202`, header `Location: /payments/{id}` e corpo `{ "id": "<id>", "status": "Pending" }`.
2. PAY-02: WHEN `POST /payments` recebe um corpo válido THEN the system SHALL gravar o pagamento como `Pending` em `payments.payments` e uma linha em `payments.outbox_messages` com tópico `payments.payment-requested.v1`, chave = id do pagamento e payload `PaymentRequested` com `paymentId`, `merchantId`, `amountInCents`, `currency` e `cardToken` do pedido.
3. PAY-03: IF `merchantId`, `currency` ou `cardToken` estiver vazio, ou `amountInCents` ≤ 0, THEN the API SHALL responder `400` com `ValidationProblemDetails` contendo o campo inválido e não gravar nada.
4. PAY-04: IF a moeda for diferente de `BRL` THEN the API SHALL responder `422` com `ProblemDetails` e não gravar nada.
5. PAY-05: WHEN `GET /payments/{id}` recebe um id existente THEN the API SHALL responder `200` com `id`, `merchantId`, `amountInCents`, `currency`, `status`, `acquirerTransactionId`, `declineReason`, `createdAt` e `updatedAt`.
6. PAY-06: IF `GET /payments/{id}` recebe um id inexistente THEN the API SHALL responder `404`.
7. PAY-07: The Payments module SHALL guardar suas tabelas no schema `payments`, com histórico de migrations em `payments.__EFMigrationsHistory`.

**Independent Test**: `POST` seguido de `GET` via `WebApplicationFactory` com Postgres real.

---

### P1: Adquirente simulado ⭐ MVP

**User Story**: Como desenvolvedor, quero um adquirente falso com comportamento previsível por token, para exercitar aprovação, recusa e falhas reais de rede.

**Why P1**: O Processing precisa de alguém para chamar (F1-08).

**Acceptance Criteria**:

1. ACQ-01: WHEN `POST /authorizations` recebe `cardToken = tok_approved` THEN the simulator SHALL responder `200` com `status = "approved"` e `transactionId` começando com `acq_`.
2. ACQ-02: WHEN recebe `tok_declined` THEN the simulator SHALL responder `200` com `status = "declined"` e `reason = "insufficient_funds"`.
3. ACQ-03: WHEN recebe `tok_slow` THEN the simulator SHALL esperar `Simulator:SlowDelay` (padrão 8 s) e responder `200` com `status = "approved"`.
4. ACQ-04: WHEN recebe `tok_error` THEN the simulator SHALL responder `503`.
5. ACQ-05: WHEN recebe qualquer outro token THEN the simulator SHALL responder `200` com `status = "declined"` e `reason = "invalid_card"`.

**Independent Test**: testes em `tests/Acquirer.Simulator.Tests`.

---

### P1: Processamento do pagamento ⭐ MVP

**User Story**: Como gateway, quero que o Processing autorize cada pagamento pedido e publique o resultado, para que o Payments saiba o desfecho.

**Why P1**: Fecha a metade assíncrona do fluxo (F1-09).

**Acceptance Criteria**:

1. PRC-01: WHEN o Processing consome `PaymentRequested` THEN the Processing SHALL chamar o adquirente com `paymentId`, `amountInCents` e `cardToken` do evento.
2. PRC-02: WHEN o adquirente aprova THEN the Processing SHALL gravar um `PaymentAttempt` `Approved` em `processing.payment_attempts` e uma linha de outbox `PaymentAuthorized` no tópico `processing.payment-authorized.v1`, chave = `paymentId`, com o `transactionId` do adquirente.
3. PRC-03: WHEN o adquirente recusa THEN the Processing SHALL gravar um `PaymentAttempt` `Declined` e uma linha de outbox `PaymentDeclined` no tópico `processing.payment-declined.v1`, chave = `paymentId`, com o `reason` do adquirente.
4. PRC-04: IF o adquirente responder com status HTTP fora de 2xx ou não responder em 5 s THEN the Processing SHALL lançar exceção sem gravar tentativa nem evento.
5. PRC-05: The Processing module SHALL guardar suas tabelas no schema `processing`, com histórico de migrations em `processing.__EFMigrationsHistory`.

**Independent Test**: publicar `PaymentRequested` no Kafka com adquirente fake e ler o evento de resultado.

---

### P1: Payments aplica o resultado ⭐ MVP

**User Story**: Como lojista, quero que o status do pagamento reflita a decisão do adquirente.

**Why P1**: Fecha o ciclo (F1-10).

**Acceptance Criteria**:

1. RES-01: WHEN o Payments consome `PaymentAuthorized` THEN the Payments SHALL deixar o pagamento `Authorized` com `acquirerTransactionId` do evento.
2. RES-02: WHEN o Payments consome `PaymentDeclined` THEN the Payments SHALL deixar o pagamento `Declined` com `declineReason` do evento.
3. RES-03: WHEN o mesmo evento de resultado é consumido duas vezes THEN the Payments SHALL manter o status e não falhar.

**Independent Test**: publicar o evento de resultado no Kafka e consultar o `GET`.

---

### P1: Fluxo ponta a ponta e demo ⭐ MVP

**User Story**: Como dono do projeto, quero provar o fluxo completo e saber rodá-lo, para demonstrar a fase 1.

**Why P1**: Marco da fase (F1-11, F1-12).

**Acceptance Criteria**:

1. E2E-01: WHEN um pagamento é criado com `tok_approved` THEN the system SHALL mostrar status `Authorized` no `GET` em até 15 s.
2. E2E-02: WHEN um pagamento é criado com `tok_declined` THEN the system SHALL mostrar status `Declined` com `declineReason = "insufficient_funds"` no `GET` em até 15 s.
3. DEMO-01: The repository SHALL ter `requests.http` com os cenários aprovado, recusado, valor inválido e GET de id inexistente.
4. DEMO-02: The README SHALL ter a seção "Como rodar" com subir a infra, rodar Simulator e Host, e abrir OpenAPI e Kafka UI.

**Independent Test**: `scripts/verify.sh full` e execução manual dos cenários do `requests.http`.

---

## Edge Cases

- IF o corpo do `POST /payments` não for JSON válido THEN the API SHALL responder `400`. (coberto pelo framework; sem teste próprio)
- IF o `GET /payments/{id}` receber algo que não é GUID THEN the API SHALL responder `404` (restrição de rota `:guid`).
- IF chegar um evento de resultado para um pagamento inexistente THEN the handler SHALL lançar exceção (a mensagem é reprocessada; trata-se de dado inconsistente que a fase 2 manda para DLQ).

---

## Requirement Traceability

| Requirement ID | Story | Phase | Status |
| -------------- | ----- | ----- | ------ |
| MSG-01 | P1: Publicação confiável | Tasks | Verified |
| MSG-02 | P1: Publicação confiável | Tasks | Verified |
| MSG-03 | P1: Publicação confiável | Tasks | Verified |
| MSG-04 | P1: Publicação confiável | Tasks | Verified |
| MSG-05 | P1: Publicação confiável | Tasks | Verified |
| DOM-01 | P1: Agregado Payment | Tasks | Verified |
| DOM-02 | P1: Agregado Payment | Tasks | Verified |
| DOM-03 | P1: Agregado Payment | Tasks | Verified |
| DOM-04 | P1: Agregado Payment | Tasks | Verified |
| DOM-05 | P1: Agregado Payment | Tasks | Verified |
| DOM-06 | P1: Agregado Payment | Tasks | Verified |
| DOM-07 | P1: Agregado Payment | Tasks | Verified |
| DOM-08 | P1: Agregado Payment | Tasks | Verified |
| DOM-09 | P1: Agregado Payment | Tasks | Verified |
| PAY-01 | P1: API de pagamentos | Tasks | Verified |
| PAY-02 | P1: API de pagamentos | Tasks | Verified |
| PAY-03 | P1: API de pagamentos | Tasks | Verified |
| PAY-04 | P1: API de pagamentos | Tasks | Verified |
| PAY-05 | P1: API de pagamentos | Tasks | Verified |
| PAY-06 | P1: API de pagamentos | Tasks | Verified |
| PAY-07 | P1: API de pagamentos | Tasks | Verified |
| ACQ-01 | P1: Adquirente simulado | Tasks | Verified |
| ACQ-02 | P1: Adquirente simulado | Tasks | Verified |
| ACQ-03 | P1: Adquirente simulado | Tasks | Verified |
| ACQ-04 | P1: Adquirente simulado | Tasks | Verified |
| ACQ-05 | P1: Adquirente simulado | Tasks | Verified |
| PRC-01 | P1: Processamento | Tasks | Verified |
| PRC-02 | P1: Processamento | Tasks | Verified |
| PRC-03 | P1: Processamento | Tasks | Verified |
| PRC-04 | P1: Processamento | Tasks | Verified |
| PRC-05 | P1: Processamento | Tasks | Verified |
| RES-01 | P1: Payments aplica o resultado | Tasks | Verified |
| RES-02 | P1: Payments aplica o resultado | Tasks | Verified |
| RES-03 | P1: Payments aplica o resultado | Tasks | Verified |
| E2E-01 | P1: Fluxo ponta a ponta | Tasks | Verified |
| E2E-02 | P1: Fluxo ponta a ponta | Tasks | Verified |
| DEMO-01 | P1: Fluxo ponta a ponta | Tasks | Verified |
| DEMO-02 | P1: Fluxo ponta a ponta | Tasks | Verified |

**Coverage:** 38 total, 38 mapped to tasks, 0 unmapped.

---

## Success Criteria

- [ ] `scripts/verify.sh full` sai com 0 a partir de um clone limpo com Docker rodando.
- [ ] Com `scripts/infra-up.sh`, Simulator e Host rodando, o cenário aprovado do `requests.http` chega a `Authorized`.
- [ ] Os testes de arquitetura continuam verdes com o código de negócio presente.
