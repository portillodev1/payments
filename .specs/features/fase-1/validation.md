# Fase 1 — Núcleo: Validation

**Verdict**: PASS ✅
**Date**: 2026-12-01
**Spec**: `.specs/features/fase-1/spec.md` (+ `design.md`)
**Diff range**: `a1a4383..HEAD` (HEAD = `8fbd2e8`, branch `feat/fase-1`)
**Verifier**: independent sub-agent (author ≠ verifier); coverage re-derived from the spec, evidence-or-zero

---

## Task Completion

| Task | Status | Notes |
| ---- | ------ | ----- |
| T1–T16 | ✅ Done | All 16 tasks marked ✅ in `tasks.md`; all checklist items `[x]` |

---

## Spec-Anchored Acceptance Criteria

### P1: Publicação confiável de eventos (outbox + Kafka)

| ID | Spec-defined outcome | `file:line` + assertion | Result |
| -- | -------------------- | ----------------------- | ------ |
| MSG-01 | Event row in `<schema>.outbox_messages`, same transaction as the aggregate | `tests/IntegrationTests/Payments/CreatePaymentTests.cs:43-49` - payment `Pending` **and** outbox row `Topic == "payments.payment-requested.v1"` both persisted; `tests/IntegrationTests/Processing/PaymentRequestedTests.cs:36` + `:29` - attempt and outbox row both persisted; co-absence on failure: `PaymentRequestedTests.cs:75-76` (`Assert.Empty(attempts)`, `Assert.Null(outbox)`), `CreatePaymentTests.cs:97` (`Assert.Equal(before, counts)`). Single `SaveChangesAsync` in `src/Modules/Payments/Payments.Application/Create/CreatePaymentHandler.cs:22` and `src/Modules/Processing/Processing.Application/PaymentRequestedHandler.cs:42` | ✅ PASS (atomicity proven by co-presence/co-absence + single SaveChanges; no forced-rollback test - acceptable, EF wraps one SaveChanges in one transaction) |
| MSG-02 | Published to row's topic, key = `Key`, value = `Payload`, headers `event-id`=`Id`, `event-type`=`Type`; `processed_at` set | `tests/IntegrationTests/Messaging/OutboxPublisherTests.cs:30` consumed from the row's topic; `:33` `Assert.Equal(key, consumed.Message.Key)`; `:34` `Assert.Equal(row!.Payload, consumed.Message.Value)`; `:36` `event-id == evt.EventId`; `:37` `event-type == nameof(MessagingTestEvent)`; `:31/:38` `ProcessedAt is not null` | ✅ PASS (all 5 payload fields asserted on value) |
| MSG-03 | Kafka failure → `processed_at` stays null | `OutboxPublisherTests.cs:57` `ThrowsAnyAsync<KafkaException>`; `:61` `Assert.Null(row.ProcessedAt)` | ✅ PASS |
| MSG-04 | Deserialized event delivered; offset committed only after handler finishes | `tests/IntegrationTests/Messaging/KafkaConsumerTests.cs:28` `Assert.Equal(evt, Assert.Single(probe.Received))`; `:29` `Assert.Null(CommittedOffset)` while handler blocked; `:34` `Assert.Equal(1, committed)` after release | ✅ PASS |
| MSG-05 | Handler throws → no commit, same message redelivered | `KafkaConsumerTests.cs:53-54` two deliveries, `Assert.All(received, r => Assert.Equal(evt, r))`; `:55` `Assert.Null(CommittedOffset)` after failure; `:60` commit = 1 only after success | ✅ PASS |

### P1: Agregado Payment

| ID | Spec-defined outcome | `file:line` + assertion | Result |
| -- | -------------------- | ----------------------- | ------ |
| DOM-01 | `Pending`, Id GUID v7, `CreatedAt == UpdatedAt == now` | `tests/Payments.Domain.Tests/PaymentTests.cs:17` `Pending`; `:18` `Assert.Equal(7, payment.Id.Version)`; `:19-20` `T0` both | ✅ PASS |
| DOM-02 | amount ≤ 0 → `DomainException` | `PaymentTests.cs:28-32` (0, -1) `Assert.Throws<DomainException>` | ✅ PASS |
| DOM-03 | currency ≠ `BRL` → `DomainException` | `PaymentTests.cs:37-41` (`USD`, `brl`) `Assert.Throws<DomainException>` | ✅ PASS |
| DOM-04 | Pending + Authorize → `Authorized`, txId, `UpdatedAt = now` | `PaymentTests.cs:52-54` | ✅ PASS |
| DOM-05 | Pending + Decline → `Declined`, reason, `UpdatedAt = now` | `PaymentTests.cs:65-67` | ✅ PASS |
| DOM-06 | Re-Authorize same txId → unchanged, no exception | `PaymentTests.cs:79-81` status/txId unchanged, `UpdatedAt == T1` (not T2) | ✅ PASS |
| DOM-07 | Re-Decline same reason → unchanged | `PaymentTests.cs:93-95` | ✅ PASS |
| DOM-08 | Authorize on Declined, or Authorized w/ other txId → `InvalidPaymentTransitionException` | `PaymentTests.cs:105` and `:116` `Assert.Throws<InvalidPaymentTransitionException>` (+ state unchanged `:106`, `:117`) | ✅ PASS |
| DOM-09 | Decline on Authorized, or Declined w/ other reason → `InvalidPaymentTransitionException` | `PaymentTests.cs:127` and `:138` (+ state unchanged `:128`, `:139`) | ✅ PASS |

### P1: API de pagamentos

| ID | Spec-defined outcome | `file:line` + assertion | Result |
| -- | -------------------- | ----------------------- | ------ |
| PAY-01 | `202`, `Location: /payments/{id}`, body `{id, status:"Pending"}` | `tests/IntegrationTests/Payments/CreatePaymentTests.cs:24` `HttpStatusCode.Accepted`; `:26-27` id + `"Pending"`; `:28` `Location == $"/payments/{id}"` | ✅ PASS |
| PAY-02 | Payment `Pending` in `payments.payments`; outbox row topic `payments.payment-requested.v1`, key = id, payload paymentId/merchantId/amountInCents/currency/cardToken | `CreatePaymentTests.cs:43-46` payment fields; `:48` row located by `Key == id.ToString()`; `:49` topic; `:50` type; `:52-56` all 5 payload fields asserted on value | ✅ PASS |
| PAY-03 | Empty merchantId/currency/cardToken or amount ≤ 0 → `400` ValidationProblemDetails with the field; nothing written | `CreatePaymentTests.cs:59-66` five cases; `:77` `BadRequest`; `:80` `errors` contains the field name; `:81` row counts unchanged | ✅ PASS |
| PAY-04 | currency ≠ BRL → `422` ProblemDetails; nothing written | `CreatePaymentTests.cs:93` `UnprocessableEntity`; `:94` `application/problem+json`; `:96` `status == 422`; `:97` counts unchanged | ✅ PASS |
| PAY-05 | `200` with id, merchantId, amountInCents, currency, status, acquirerTransactionId, declineReason, createdAt, updatedAt | `tests/IntegrationTests/Payments/GetPaymentTests.cs:31` `OK`; `:33-41` all 9 fields asserted on value, both Authorized and Declined variants | ✅ PASS |
| PAY-06 | Unknown id → `404` | `GetPaymentTests.cs:51` `HttpStatusCode.NotFound` | ✅ PASS |
| PAY-07 | Tables in schema `payments`, history in `payments.__EFMigrationsHistory` | `tests/IntegrationTests/Payments/PaymentsPersistenceTests.cs:16-19` (incl. `DoesNotContain("public.__EFMigrationsHistory")`) | ✅ PASS |

### P1: Adquirente simulado

| ID | Spec-defined outcome | `file:line` + assertion | Result |
| -- | -------------------- | ----------------------- | ------ |
| ACQ-01 | `200`, `approved`, `transactionId` starts with `acq_` | `tests/Acquirer.Simulator.Tests/AuthorizationEndpointTests.cs:24-26` | ✅ PASS |
| ACQ-02 | `200`, `declined`, `insufficient_funds` | `AuthorizationEndpointTests.cs:35-37` | ✅ PASS |
| ACQ-03 | waits `Simulator:SlowDelay`, then `200 approved` | `AuthorizationEndpointTests.cs:48-51` (`Elapsed >= SlowDelay` with SlowDelay overridden to 300 ms at `:86`). Default 8 s is config only: `src/Acquirer.Simulator/Program.cs:5` | ✅ PASS (default value not test-asserted; read from source) |
| ACQ-04 | `503` | `AuthorizationEndpointTests.cs:60` `ServiceUnavailable` | ✅ PASS |
| ACQ-05 | other token → `200`, `declined`, `invalid_card` | `AuthorizationEndpointTests.cs:69-71` | ✅ PASS |

### P1: Processamento do pagamento

| ID | Spec-defined outcome | `file:line` + assertion | Result |
| -- | -------------------- | ----------------------- | ------ |
| PRC-01 | Acquirer called with event's paymentId, amountInCents, cardToken | Handler: `tests/IntegrationTests/Processing/PaymentRequestedTests.cs:28` and `:50` `Assert.Contains((PaymentId, 15990L, token), Acquirer.Calls)`; HTTP wire: `tests/IntegrationTests/Processing/AcquirerClientTests.cs:23-28` (POST `/authorizations`, 3 body fields) | ✅ PASS |
| PRC-02 | Attempt `Approved` in `processing.payment_attempts`; outbox `PaymentAuthorized`, topic `processing.payment-authorized.v1`, key = paymentId, with acquirer transactionId | `PaymentRequestedTests.cs:29` topic; `:30` key; `:31` type; `:33-34` payload paymentId + txId; `:36-39` single attempt `Approved` with txId | ✅ PASS |
| PRC-03 | Attempt `Declined`; outbox `PaymentDeclined`, topic `processing.payment-declined.v1`, key = paymentId, with reason | `PaymentRequestedTests.cs:51` topic; `:52` key; `:53` type; `:55-56` payload paymentId + `insufficient_funds`; `:58-61` single attempt `Declined` with reason | ✅ PASS |
| PRC-04 | Non-2xx or no response in 5 s → throws; no attempt, no event | `PaymentRequestedTests.cs:72` `ThrowsAsync<HttpRequestException>`; `:75` `Assert.Empty(attempts)`; `:76` `Assert.Null(outbox)`; `AcquirerClientTests.cs:63-65` real client throws `HttpRequestException` with `503`; `AcquirerClientTests.cs:81` `http.Timeout == 5 s` | ✅ PASS (timeout proven by configuration, not by a hanging-server test; non-2xx proven only for 503 - see notes) |
| PRC-05 | Tables in schema `processing`, history in `processing.__EFMigrationsHistory` | `tests/IntegrationTests/Processing/ProcessingPersistenceTests.cs:17-20` | ✅ PASS |

### P1: Payments aplica o resultado

| ID | Spec-defined outcome | `file:line` + assertion | Result |
| -- | -------------------- | ----------------------- | ------ |
| RES-01 | `Authorized` with event's `acquirerTransactionId` | `tests/IntegrationTests/Payments/PaymentResultTests.cs:25-26` (via Kafka) | ✅ PASS |
| RES-02 | `Declined` with event's `declineReason` | `PaymentResultTests.cs:39-40` (via Kafka) | ✅ PASS |
| RES-03 | Same event twice → status kept, no failure | `PaymentResultTests.cs:53-56` group `payments` commits past the 2nd delivery (commit only after handler success, MSG-04/05); `:58-59` status/txId unchanged | ✅ PASS |

### P1: Fluxo ponta a ponta e demo

| ID | Spec-defined outcome | `file:line` + assertion | Result |
| -- | -------------------- | ----------------------- | ------ |
| E2E-01 | `tok_approved` → `GET` shows `Authorized` within 15 s | `tests/IntegrationTests/EndToEnd/PaymentFlowTests.cs:46-51` poll bounded by `TimeSpan.FromSeconds(15)`; `:21` `"Authorized"`; `:22` txId | ✅ PASS |
| E2E-02 | `tok_declined` → `Declined`, `declineReason = "insufficient_funds"` within 15 s | `PaymentFlowTests.cs:34-35` (same 15 s poll) | ✅ PASS |
| DEMO-01 | `requests.http` with approved, declined, invalid amount, GET unknown id | `requests.http:6`, `requests.http:21`, `requests.http:36` (`amountInCents: 0`), `requests.http:47` | ✅ PASS (doc; reviewed, ports match `launchSettings.json`) |
| DEMO-02 | README "Como rodar": infra, Simulator, Host, OpenAPI, Kafka UI | `README.md:4` heading; `README.md:10` infra; `README.md:14` Simulator; `README.md:18` Host; `README.md:27` OpenAPI; `README.md:28` Kafka UI | ✅ PASS (doc) |

**Status**: ✅ 38/38 requirement IDs covered and matched to the spec-defined outcome. No spec-precision gap blocks the verdict.

---

## Edge Cases

- [x] Invalid JSON body → 400: declared "covered by framework, no own test"; accepted as declared.
- [x] Non-GUID id → 404: `tests/IntegrationTests/Payments/GetPaymentTests.cs:59-61` `NotFound`.
- [x] Result event for unknown payment → handler throws: `tests/IntegrationTests/Payments/PaymentResultTests.cs:68` `ThrowsAsync<InvalidOperationException>` (handler invoked directly; see deviations).

---

## Declared Deviations — Verifier judgement

1. **`PaymentAttempt` has a `Started` state with null `CompletedAt`** (`src/Modules/Processing/Processing.Domain/PaymentAttempt.cs:14-16`). Deviates from `design.md:78,96-97` (status only Approved/Declined, `CompletedAt` non-null), not from `spec.md`. Every persisted attempt is completed: the handler only adds the attempt after `Approve`/`Decline` (`PaymentRequestedHandler.cs:27,34,40`), proven by `PaymentRequestedTests.cs:37-39,59-61` (`Approved`/`Declined`, `CompletedAt` not null) and by mutant M10. **Accepted.** Residual: the migration makes `completed_at` nullable (`src/Modules/Processing/Processing.Infrastructure/Persistence/Migrations/20261201201318_Initial.cs:47`), so the DB no longer enforces "completed" as the design intended. Minor; reconcile `design.md` or tighten the column in a later phase.
2. **PRC-04 and "result for unknown payment" tested by calling the handler directly, not via Kafka.** The spec outcome for both is "the handler throws (and writes nothing)"; redelivery on exception is a consumer property proven generically by MSG-05 (`KafkaConsumerTests.cs:53-60`) and killed by mutants M3/M4. Driving a poison message through the shared test Kafka would retry forever and block the partition for other tests. **Accepted** - the composition (handler throws ∘ consumer redelivers) is covered by its two halves.

---

## Discrimination Sensor

Expanded tier (core payment path). Isolated scratch: `git worktree add --detach <scratchpad>/wt HEAD`; each mutant applied, its test project run (filtered to the covering class for integration tests), then `git checkout -- .` inside the worktree; worktree removed with `git worktree remove --force`. Real-tree `git status --porcelain` before = empty, after = empty (identical).

| # | File:line | Mutation (behavior) | Tests run | Killed? |
| - | --------- | ------------------- | --------- | ------- |
| M1 | `src/Modules/Payments/Payments.Domain/Payment.cs:51` | Allow `Declined → Authorized` (guard `!= Pending` → `== Authorized`) | Payments.Domain.Tests | ✅ Killed (1 fail: DOM-08) |
| M2 | `src/BuildingBlocks/BuildingBlocks.Messaging/Outbox/OutboxPublisher.cs:101` | Skip setting `processed_at` | OutboxPublisherTests | ✅ Killed (MSG-02 test) |
| M3 | `src/BuildingBlocks/BuildingBlocks.Messaging/Consumer/KafkaConsumerWorker.cs:68-69` | Commit offset before the handler runs | KafkaConsumerTests | ✅ Killed (2/2 fail) |
| M4 | `KafkaConsumerWorker.cs:74` | Commit offset on handler failure (instead of `Seek`) | KafkaConsumerTests | ✅ Killed (MSG-05 test) |
| M5 | `src/Modules/Processing/Processing.Application/PaymentRequestedHandler.cs:37` | Wrong topic for `PaymentDeclined` (authorized topic) | PaymentRequestedTests | ✅ Killed (PRC-03 test) |
| M6 | `src/Modules/Payments/Payments.Module/PaymentsEndpoints.cs:23` | `202 Accepted` → `201 Created` | CreatePaymentTests | ✅ Killed (PAY-01 test) |
| M7 | `src/Modules/Payments/Payments.Domain/Payment.cs:33` | Accept non-BRL currency | Payments.Domain.Tests; CreatePaymentTests | ✅ Killed (DOM-03 ×2; PAY-04) |
| M8 | `src/Modules/Processing/Processing.Infrastructure/Acquirer/AcquirerClient.cs:13` | Swallow acquirer 503 (drop `EnsureSuccessStatusCode`) | AcquirerClientTests | ✅ Killed (PRC-04 test) |
| M9 | `src/Modules/Payments/Payments.Domain/Payment.cs:50` | Remove idempotent no-op (re-Authorize same txId throws) | Payments.Domain.Tests | ✅ Killed (DOM-06) |
| M10 | `src/Modules/Processing/Processing.Application/PaymentRequestedHandler.cs:40` | Drop the attempt write (outbox only) | PaymentRequestedTests | ✅ Killed (PRC-02, PRC-03) |

**Sensor depth**: expanded (P0 payment path, 10 manual behavior-level mutants)
**Result**: 10/10 killed - PASS ✅

Note on M8: the kill comes from `Assert.ThrowsAsync<HttpRequestException>` being exact - without `EnsureSuccessStatusCode` the empty 503 body raises a `JsonException` instead. The test would not distinguish a 503 that carries a valid approved body; acceptable for phase 1.

---

## Gate Check

- **Gate command**: `scripts/verify.sh full` (run on the real tree at `8fbd2e8`) → **exit 0**, `PASS verify full`
- Build (TreatWarningsAsErrors): ok; `dotnet format --verify-no-changes`: ok
- Acquirer.Simulator.Tests 5/5 · ArchitectureTests 17/17 · Payments.Domain.Tests 13/13 · Processing.Domain.Tests 3/3 (quick total **38 passed**)
- IntegrationTests **32/32 passed** (17 s)
- **Total**: 70 passed, 0 failed, 0 skipped
- **Test count before feature** (`a1a4383`): 19 (17 architecture + 2 placeholder `UnitTest1`)
- **After**: 70 · **Delta**: +51 (the 2 placeholder tests were removed with justification: replaced by real suites)

---

## Code Quality

| Principle | Status |
| --------- | ------ |
| Minimum code / no scope creep (no idempotency-key, retry, DLQ - all phase 2) | ✅ |
| Surgical changes / matches patterns (modules talk only via Contracts + Kafka; ArchitectureTests green) | ✅ |
| Spec-anchored outcome check (asserted values match spec) | ✅ |
| Per-layer coverage: domain 1:1 with DOM-xx; routes happy + each listed error | ✅ |
| Every test maps to a spec requirement or listed edge case | ✅ (`PaymentAttemptTests.cs:9` covers the declared `Started` deviation) |
| Documented guidelines followed: `AGENTS.md`, `rules/architecture.md`, `rules/testing.md` (fake acquirer, real Postgres/Kafka via Testcontainers) | ✅ |

Minor observations (non-blocking):
- `spec.md` "Dimensions sweep" references `PAY-09`, which does not exist (the idempotent no-op is DOM-06/07 + RES-03). Dangling ID in prose only.
- PRC-04 "no response in 5 s" is proven by the configured `HttpClient.Timeout` (`AcquirerClientTests.cs:81`), not by a behavioral timeout test; non-2xx proven for 503 only.

---

## Fix Plans

None required for PASS. Optional hardening (phase 2 candidates):
1. Make `processing.payment_attempts.completed_at` NOT NULL or update `design.md` to record the `Started` state (Minor).
2. Fix the dangling `PAY-09` reference in `spec.md` (Cosmetic).

---

## Summary

**Overall**: ✅ Ready

**Spec-anchored check**: 38/38 requirement IDs matched the spec-defined outcome; 0 blocking spec-precision gaps
**Sensor**: 10/10 mutations killed
**Gate**: `verify.sh full` exit 0 - 38 quick + 32 integration = 70 passed

**What works**: outbox + Kafka at-least-once with commit-after-handler; Payment state machine with idempotent no-ops; POST/GET contract (202/400/422/404); simulator per token; Processing writes attempt + result event atomically and throws on technical failure; end-to-end Authorized/Declined within 15 s.

**Next steps**: feature done; optional hardening items above.
