# Fase 2 — Confiabilidade Validation

**Date**: 2026-12-02
**Spec**: `.specs/features/fase-2/spec.md`
**Diff range**: `ecd4223..HEAD` (26 commits, `97ab7cc`..`7761687`, branch `feat/fase-2`); fix iteration 1 = `994e409`, `b95acfa`, `7761687` (tests only)
**Verifier**: independent sub-agent (author ≠ verifier), iteration 1 re-verify

**Verdict**: PASS ✅

All 65 requirements are backed by a spec-anchored assertion. The three gaps from the first run (IDM-05, RTY-02, INB-05) are closed by test-only commits, and mutants M2 and M7 that survived before are now killed. The gate is green with 179 tests.

---

## Task Completion

| Task | Status | Notes |
| ---- | ------ | ----- |
| T1–T22 | ✅ Done | All `Done when` boxes in `tasks.md` checked (0 unchecked) |
| Fix 1–3 | ✅ Done | `994e409`, `b95acfa`, `7761687`; only `tests/IntegrationTests/**` (+ this report in `7761687`) |

---

## Spec-Anchored Acceptance Criteria

Test paths are relative to `tests/`. IT = `IntegrationTests/`.

### P1: Idempotência no `POST /payments`

| Req | Spec-defined outcome | `file:line` + assertion | Result |
| --- | -------------------- | ----------------------- | ------ |
| IDM-01 | 202; `idempotency_keys` row (merchant, key, hash, payment id, status, body) with payment + outbox | `IT/Payments/IdempotencyTests.cs:29` `Assert.Equal(HttpStatusCode.Accepted, …)`; `:36-44` `record.PaymentId == id`, `record.StatusCode == 202`, `record.Location == "/payments/{id}"`, `RequestHash` matches `^[0-9a-f]{64}$`, body `id`/`status`, 1 payment, 1 outbox row | ✅ (single `SaveChangesAsync`, `CreatePaymentHandler.cs:58`) |
| IDM-02 | 400 ProblemDetails, no payment | `IdempotencyTests.cs:61-62` `AssertProblemAsync(…, BadRequest)` (checks `application/problem+json` + `status`), `PaymentsOfAsync == 0`; cases null and `""` | ✅ |
| IDM-03 | 400 for > 64 chars or char outside `[A-Za-z0-9_.:-]` | `IdempotencyTests.cs:67-79` 65 chars, space, `/`, `*` → 400 + 0 payments; boundary `:84-91` 64 allowed chars → 202 | ✅ |
| IDM-04 | same status, body, `Location`; `Idempotent-Replayed: true`; no new payment/outbox | `IdempotencyTests.cs:105-112` status equal + 202, body string equal, `Location` equal, `Assert.Single(GetValues("Idempotent-Replayed")) == "true"`, 1 payment, 1 outbox | ✅ |
| IDM-05 | different payload hash → 422 ProblemDetails, no payment | `IdempotencyTests.cs:126-129` (amount) and `:154-158` `[Theory]` over `amountInCents`, `currency`, `cardToken`: first 202, then `AssertProblemAsync(…, UnprocessableEntity)` (problem+json, `status == 422`), `detail == "A Idempotency-Key '{key}' já foi usada com um payload diferente."`, no `Idempotent-Replayed`, 1 payment. `merchantId` is the key scope (IDM-06) | ✅ (M2 killed) |
| IDM-06 | same key, other merchant → new key | `IdempotencyTests.cs:172-177` 202, no replay header, different ids, 1 payment for the second merchant | ✅ |
| IDM-07 | spacing/field order does not change hash | `IdempotencyTests.cs:200-203` reordered + whitespace body → 202 with `Idempotent-Replayed: true`, same body, 1 payment | ✅ |
| IDM-08 | 400/422 not stored; repeat gives same error | `IdempotencyTests.cs:217-222` 400 twice, `KeyExistsAsync == false`, then the same key is accepted with no replay header; `:236-239` 422 twice, key absent, 0 payments | ✅ |

### P1: Lock e cache no Redis

| Req | Spec-defined outcome | `file:line` + assertion | Result |
| --- | -------------------- | ----------------------- | ------ |
| LCK-01 | `idem:lock:<merchantId>:<key>`, `SET NX PX 10000`, own token | `IT/Payments/RedisIdempotencyTests.cs:103-107` first `Acquired`, second `Busy`, TTL in [9 s, 10 s]; key name pinned by `:33` + 409 | ✅ |
| LCK-02 | 409 ProblemDetails + `Retry-After: 1`, no payment | `RedisIdempotencyTests.cs:37-41` `Conflict`, `application/problem+json`, `RetryAfter.Delta == 1 s`, body `status == 409`, 0 payments | ✅ |
| LCK-03 | release only own token, on success and on error | `RedisIdempotencyTests.cs:56` foreign lock untouched; `:71-72` lock gone after 202 and after 422; `:89` reacquired lock (`novo-dono`) survives old lease dispose | ✅ |
| LCK-04 | 202 cached at `idem:resp:<merchantId>:<key>` with 24 h TTL | `RedisIdempotencyTests.cs:125-129` TTL in [24 h − 1 min, 24 h], cached `body.id`, `statusCode == 202`, `location`; `:142-143` 422 not cached | ✅ |
| LCK-05 | Redis down → Postgres only, IDM-01..05 kept, ≤ 1 payment | `RedisIdempotencyTests.cs:179-184` (Redis at `127.0.0.1:1`) 202, replay with header + same body, 422 on mismatch, 1 payment; `IdempotencyTests.cs:258-264` 10 concurrent without Redis → all 202, 1 id, 1 payment, 1 outbox | ✅ |
| LCK-06 | cache miss + Postgres hit → replay from Postgres | `RedisIdempotencyTests.cs:154-162` cache key deleted, replay 202 + `Idempotent-Replayed: true`, same body/Location, 1 payment | ✅ |

### P1: Consumer idempotente (inbox)

| Req | Spec-defined outcome | `file:line` + assertion | Result |
| --- | -------------------- | ----------------------- | ------ |
| INB-01 | `event-id` in `<schema>.inbox_messages` in the handler's transaction | `IT/Messaging/InboxTests.cs:46-48` one effect + one inbox row with `EventType`; `MessageProcessor.cs:57-74` single explicit transaction | ✅ |
| INB-02 | known `event-id` → handler not called, offset committed | `InboxTests.cs:44-46` committed offset `== 2`, `probe.Calls == 1`, one effect | ✅ |
| INB-03 | handler failure → no inbox row, no effects | `InboxTests.cs:68-76` throws, handler ran and saved, `Assert.Empty(effects)`, `Assert.Empty(inbox)` | ✅ |
| INB-04 | no valid GUID `event-id` → module DLQ, handler not called | `IT/Messaging/FailureRoutingTests.cs:105-112` (missing and `nao-e-um-guid`) offset 1, `Assert.Empty(probe.Calls)`, DLQ key/value/original-topic/error/failed-at/dead-letter-id | ✅ |
| INB-05 | inbox on `PaymentAuthorized`, `PaymentDeclined` (Payments) and `PaymentRequested`, `PaymentStatusCheckRequested` (Processing) | `InboxTests.cs:102-105` PaymentRequested twice → 1 attempt, 1 acquirer call, inbox row; `:131-134` PaymentStatusCheckRequested twice (offset past the 2nd delivery) → `Assert.Single` processing outbox row with topic `PaymentAuthorized`, `Assert.Single` inbox row with `EventType == PaymentStatusCheckRequested`; `:165-166` Authorized/Declined inbox rows | ✅ (M14 killed) |

### P1: Idempotência no adquirente

| Req | Spec-defined outcome | `file:line` + assertion | Result |
| --- | -------------------- | ----------------------- | ------ |
| AQI-01 | `Idempotency-Key: <PaymentId>` on every `POST /authorizations` | `IT/Processing/AcquirerClientTests.cs` (`Envia_o_paymentId_como_Idempotency_Key`) `Assert.Equal(PaymentId.ToString(), handler.IdempotencyKey)` | ✅ |
| AQI-02 | same body (status + transactionId/reason), `Idempotent-Replayed: true` | `Acquirer.Simulator.Tests/IdempotentAuthorizationTests.cs:24-30` same `transactionId`, header `true`; `:42-45` declined replay keeps `insufficient_funds` with another token; `:59-64` 10 concurrent → 1 transactionId, 9 replays | ✅ |
| AQI-03 | 503 not stored; next call processed again | `IdempotentAuthorizationTests.cs:77-80` 503 twice, no replay header, GET 404; `:92-95` after 503 the same key approves, no replay header | ✅ |
| AQI-04 | `tok_flaky` 503 on first `FlakyFailures` (2) calls per key, then approves | `IdempotentAuthorizationTests.cs:109-115` 503, 503, 200 approved `acq_*`, other key 503; `:129-130` `FlakyFailures=1` → 503, 200 | ✅ |
| AQI-05 | GET of answered key → 200 + stored result | `IdempotentAuthorizationTests.cs:143-146` approved + same transactionId; `:158-161` declined + reason | ✅ |
| AQI-06 | GET of unknown key → 404 | `IdempotentAuthorizationTests.cs:170` `NotFound` | ✅ |

### P1: Resiliência HTTP

| Req | Spec-defined outcome | `file:line` + assertion | Result |
| --- | -------------------- | ----------------------- | ------ |
| RSL-01 | 503 ×2 (`tok_flaky`) → approval in the same `AuthorizeAsync` | `IT/Processing/AcquirerResilienceTests.cs:40-42` `Approved`, `acq_*`, `counter.Count == 3` against the real simulator | ✅ |
| RSL-02 | per-attempt timeout cancels and retries (`tok_slow`) | `AcquirerResilienceTests.cs:53-58` `TimeoutRejectedException`, 4 requests, elapsed < 5 s slow delay | ✅ |
| RSL-03 | all attempts fail → throws, no result | `AcquirerResilienceTests.cs:68-72` `HttpRequestException` 503, 4 requests | ✅ |
| RSL-04 | 4xx other than 408/429 not retried | `AcquirerResilienceTests.cs:85-89` 400/404/422 → 1 request; `:102-105` 408/429/500 → 4 requests | ✅ |
| RSL-05 | breaker open → immediate failure, no HTTP | `AcquirerResilienceTests.cs:121-127` after 2 failures `BrokenCircuitException`, count stays 2 | ✅ |
| RSL-06 | values from `Acquirer:Resilience`, spec defaults | `AcquirerResilienceTests.cs:138-145` defaults 3 / 200 ms / 2 s / 15 s / 0.5 / 10 / 30 s / 15 s; `:162-169` overrides read | ✅ |

### P1: Retry topics

| Req | Spec-defined outcome | `file:line` + assertion | Result |
| --- | -------------------- | ----------------------- | ------ |
| RTY-01 | `<module>.retry.1`, `original-topic`, `attempt=1`, `error`, `not-before` = now + delay 1; original offset committed | `IT/Messaging/FailureRoutingTests.cs:39-48` offset 1, `attempt == "1"`, `original-topic`, error text, `not-before` within [before + 40 s − 1 s, after + 40 s] | ✅ |
| RTY-02 | retry.N fail (N<3) → retry.N+1, `attempt=N+1`, `not-before` = now + delay N+1 | `IT/Messaging/RetryWorkerTests.cs:39-44` `attempt` "2"/"3", `original-topic`; `:83-86` with distinct delays 200 ms / 1.2 s / 2.4 s, `AssertNotBefore` (`:191` `Assert.InRange(notBefore, expected − 1 ms, expected + 800 ms)`) for retry.1/2/3 against handler-failure time + delay of that level (tolerance below the gap between neighbor delays); `:111-112` recovery from retry.1 | ✅ (M7 killed) |
| RTY-03 | retry.3 fail → `<module>.dlq`, `original-topic`, `attempt=4`, `error`, `failed-at` | `RetryWorkerTests.cs:38` 4 handler calls; `:46-54` `attempt == "4"`, `original-topic`, error, `failed-at`, `dead-letter-id`, key/value/event-id/event-type kept | ✅ |
| RTY-04 | handler not called before `not-before` | `RetryWorkerTests.cs:140-141` single call at time ≥ `notBefore` (+4 s) | ✅ |
| RTY-05 | publish failure → offset not committed, same message retried | `IT/Messaging/KafkaConsumerTests.cs` (`Falha_ao_publicar_no_retry_…`) ≥ 2 deliveries of the same event, `CommittedOffset == null` while failing, then offset 1 and message in retry.1 | ✅ |
| RTY-06 | next message processed without waiting | `FailureRoutingTests.cs:71-75` next succeeds, committed offset 2, failing message called once (its 40 s retry still pending) | ✅ |
| RTY-07 | log origin topic, `event-id`, attempt, error | `FailureRoutingTests.cs:138-142` Warning containing topic, retry.1, `tentativa 1`, error, `event-id` | ✅ |
| RTY-08 | key, payload, `event-id`, `event-type` kept | `FailureRoutingTests.cs:40-43`; `RetryWorkerTests.cs:51-54` (DLQ) | ✅ |
| RTY-09 | 8 failure topics in `kafka-init` and in the fixture | `docker-compose.yml:59-60`; `IT/Infrastructure/IntegrationFixture.cs:27-34`; exercised by `DeadLetterAdminTests.cs:131` (`processing.retry.1`) | ✅ (static + exercised) |

### P1: DLQ e admin

| Req | Spec-defined outcome | `file:line` + assertion | Result |
| --- | -------------------- | ----------------------- | ------ |
| DLQ-01 | missing/wrong `X-Admin-Key` → 401, action not executed | `IT/Messaging/DeadLetterAdminTests.cs:31` 401 (null, wrong); `:44-47` reprocess 401 and row still `Pending`, `ReprocessedAt` null | ✅ |
| DLQ-02 | no `Admin:ApiKey` → 401 for everything | `DeadLetterAdminTests.cs:56-61` key `""` and the real key → 401 (killed M8) | ✅ |
| DLQ-03 | DLQ message → `dead_letters` row with all fields, `Pending`, once | `IT/Messaging/DeadLetterStoreTests.cs:33-43` id, original topic, key, event-id, event-type, payload, error, attempts 4, failed_at, `Pending`; `:69` two deliveries → 1 row; `:94-95` table in both schemas | ✅ |
| DLQ-04 | 200, module's rows by `failed_at` desc, max 100 | `DeadLetterAdminTests.cs:81-96` 200, 100 of 101, exact descending id order, fields | ✅ |
| DLQ-05 | publish to `<module>.retry.1` with `attempt=0`, `not-before` = now; `Reprocessed` + `reprocessed_at`; 202 | `DeadLetterAdminTests.cs:130-146` 202, retry.1 message with `attempt == "0"`, `not-before` ≈ now, key/event-type, `Reprocessed`, `ReprocessedAt` set, payment ends `Authorized` | ✅ |
| DLQ-06 | unknown id → 404 | `DeadLetterAdminTests.cs:158` | ✅ |
| DLQ-07 | already `Reprocessed` → 409, no republish | `DeadLetterAdminTests.cs:171-176` 409, `ReprocessedAt` unchanged, nothing in retry.1 within 3 s | ✅ |
| DLQ-08 | unknown module → 404 | `DeadLetterAdminTests.cs:189` GET and POST | ✅ |

### P2: Reconsulta de presos

| Req | Spec-defined outcome | `file:line` + assertion | Result |
| --- | -------------------- | ----------------------- | ------ |
| STK-01 | ≤ batch `Pending`, `created_at` < now − Threshold, last check null or < now − Threshold | `IT/Payments/StuckPaymentScanTests.cs:49-72` stuck and checked-long-ago selected; fresh and checked-recently not; `:86-87` second scan before Threshold → still 1 outbox row; `:107-113` batch 2 of 3 | ✅ |
| STK-02 | `last_status_check_at` = now + outbox `payments.payment-status-check-requested.v1`, key = PaymentId, same transaction | `StuckPaymentScanTests.cs:53-59` timestamp ≥ before, topic, key, type, payload `paymentId` | ✅ |
| STK-03 | acquirer result → `PaymentAuthorized`/`PaymentDeclined` with stored data | `IT/Processing/PaymentStatusCheckTests.cs:44-50` e2e `Authorized`, `acq_stk03`, timeline; `:62-67` declined outbox topic/type/reason | ✅ |
| STK-04 | 404 → no result, warning with PaymentId | `PaymentStatusCheckTests.cs:80-81` empty outbox, Warning containing id | ✅ |
| STK-05 | non-`Pending` never selected | `StuckPaymentScanTests.cs:64-72` Authorized and Declined: no outbox, no timeline, `LastStatusCheckAt` null (killed M11) | ✅ |
| STK-06 | `Payments:StuckCheck`, defaults 30 s / 60 s / 100 | `StuckPaymentScanTests.cs:99-100` overrides; `:124-128` timer with Interval 200 ms runs alone; `:142-144` defaults | ✅ |

### P2: Linha do tempo

| Req | Spec-defined outcome | `file:line` + assertion | Result |
| --- | -------------------- | ----------------------- | ------ |
| EVT-01 | 200, `{type, occurredAt, data}` ascending | `IT/Payments/PaymentTimelineTests.cs:23-27` `[PaymentRequested, PaymentAuthorized]`, ascending `occurredAt`, `data.acquirerTransactionId` | ✅ |
| EVT-02 | unknown payment → 404 | `PaymentTimelineTests.cs:71` | ✅ |
| EVT-03 | entries for created/authorized (txn)/declined (reason)/status check | `PaymentTimelineTests.cs:23-27`, `:39-40` reason, `:59-60` exactly one `PaymentRequested` after replay; `StuckPaymentScanTests.cs:61` `PaymentStatusCheckRequested` | ✅ |
| EVT-04 | repeated result (aggregate no-op) → no new entry | `PaymentTimelineTests.cs:91` still `[PaymentRequested, PaymentAuthorized]` after a second `PaymentAuthorized` with a new event-id (killed M12) | ✅ |

### P1: Provas e pendências

| Req | Spec-defined outcome | `file:line` + assertion | Result |
| --- | -------------------- | ----------------------- | ------ |
| DUP-01 | 20 concurrent → 1 payment, 1 `PaymentRequested` in outbox, all 202 (same id) or 409, ≥ one 202 | `IT/Reliability/DuplicateRequestTests.cs:41-50` status ∈ {202, 409}, `NotEmpty(accepted)`, single distinct id, single payment = that id, outbox count 1 (with Redis) | ✅ |
| CRS-01 | outbox republish after crash → 1 attempt, 1 transition | `IT/Reliability/CrashRecoveryTests.cs:49-72` ≥ 2 deliveries same event-id, `Authorized`, 1 attempt, timeline `[Requested, Authorized]` | ✅ |
| CRS-02 | crash after approval before SaveChanges → reprocess writes 1 attempt with the first `transactionId` | `CrashRecoveryTests.cs:93-103` first run throws, 0 attempts; second run: 1 `Approved` attempt with `crash.FirstTransactionId`, 2 calls to the real simulator | ✅ |
| FIX-01 | `completed_at NOT NULL`; status only `Approved`/`Declined` | `IT/Processing/ProcessingPersistenceTests.cs` `Banco_rejeita_tentativa_sem_completed_at` (`NotNullViolation` on `completed_at`), `Banco_rejeita_tentativa_com_status_Started` (`CheckViolation` `ck_payment_attempts_status`), Approved/Declined accepted | ✅ |
| DEMO-01 | `Idempotency-Key` on every `POST /payments`; replay, mismatch, `tok_flaky`, timeline, DLQ admin examples | `requests.http:17,35,47,71,88,106` key present; `:30,101` timeline; `:83-94` flaky; `:118-133` admin. Request #5 (`:56`) omits the key on purpose as the 400 example | ✅ |
| DEMO-02 | README: Redis, `Idempotency-Key`, retry/DLQ, `X-Admin-Key` | `README.md:8,45,60,65-77,82-92` | ✅ |
| DEMO-03 | `rules/architecture.md` rules 9, 10, 13 | `rules/architecture.md:13` (rule 9 topics), `:14` (rule 10, Seek only on publish failure), `:17` (rule 13 `tok_flaky`) | ✅ |

**Status**: 65/65 matched the spec outcome; no spec-precision gaps.

---

## Discrimination Sensor

Expanded tier (payments critical path). Scratch: `git worktree add --detach` under the session scratchpad; each mutant applied, built, the covering integration tests run, file restored; worktree removed afterwards. No `git stash` was used.

- Run 1 (first verification, M1–M13): real-tree porcelain empty before; after cleanup `src/` and `tests/` unchanged.
- Run 2 (iteration 1 re-verify, M2, M7 re-runs + M14, M15 new): worktree at `7761687`; real-tree `git status --porcelain` empty before and empty after `git worktree remove --force` + `prune`.

| # | File:line | Mutation | Tests run | Killed? |
| - | --------- | -------- | --------- | ------- |
| M1 | `src/Modules/Payments/Payments.Application/Create/CreatePaymentHandler.cs:86` | Ignore hash mismatch on replay | IdempotencyTests + Redis (25) | ✅ Killed (2 failed) |
| M2 | `src/Modules/Payments/Payments.Application/Idempotency/RequestHash.cs:17` | Drop `CardToken` from the canonical hash | Run 1: IdempotencyTests + Redis (25), full IntegrationTests | ❌ Survived (run 1) |
| M2′ | same | same mutation, re-run after `994e409` | IdempotencyTests (28) | ✅ Killed (1: `…_responde_422_de_chave_reusada(field: "cardToken")`, expected 422, got 202) |
| M3 | `CreatePaymentHandler.cs:88` | Replay returns `Replayed: false` | IdempotencyTests (25) | ✅ Killed (4) |
| M4 | `CreatePaymentHandler.cs:30` | Ignore `LockStatus.Busy` | RedisIdempotencyTests + DuplicateRequestTests (11) | ✅ Killed (1) |
| M5 | `src/BuildingBlocks/BuildingBlocks.Messaging/Consumer/MessageProcessor.cs:59` | Skip inbox duplicate check | InboxTests (5) | ✅ Killed (2) |
| M6 | `src/BuildingBlocks/BuildingBlocks.Messaging/Consumer/FailureRouter.cs:59` | DLQ only when `level > 3` (off-by-one) | RetryWorkerTests (6) | ✅ Killed (1) |
| M7 | `FailureRouter.cs:68` | `not-before` always uses the first delay | RetryWorkerTests + FailureRoutingTests (11); full IntegrationTests ×2 | ❌ Survived in run 1 (targeted: 11/11 green; full run 1: one failure in a 2 m 42 s run, not reproducible; full run 2: exit 0. `GatewayFactory` sets all three delays to 200 ms, so the mutant is behavior-identical there and the one failure was a flake) |
| M7′ | `FailureRouter.cs:68` | `DelayFor(level)` → `DelayFor(0)`, re-run after `b95acfa` | RetryWorkerTests + FailureRoutingTests | ✅ Killed (1: `Not_before_de_cada_retry_usa_o_atraso_do_proprio_nivel`) |
| M8 | `src/BuildingBlocks/BuildingBlocks.Messaging/DeadLetters/AdminApiKeyMiddleware.cs:39` | Fail-closed check only for `null` (empty key authorizes empty header) | DeadLetterAdminTests (11) | ✅ Killed (1) |
| M9 | `src/Modules/Processing/Processing.Infrastructure/Acquirer/AcquirerClientExtensions.cs:37` | Retry every non-success status (incl. 4xx) | AcquirerResilienceTests (12) | ✅ Killed (3) |
| M10 | `src/Modules/Payments/Payments.Application/StuckCheck/StuckPaymentScanner.cs:61` | Drop the "last check older than Threshold" filter | StuckPaymentScanTests (5) | ✅ Killed (2) |
| M11 | `StuckPaymentScanner.cs:59` | Select every non-Declined payment | StuckPaymentScanTests (5) | ✅ Killed (2) |
| M12 | `src/Modules/Payments/Payments.Application/Results/PaymentAuthorizedHandler.cs:20` | Always add a timeline entry (no no-op guard) | PaymentTimelineTests (5) | ✅ Killed (1) |
| M13 | `src/BuildingBlocks/BuildingBlocks.Messaging/Consumer/KafkaConsumerWorker.cs:103` | Commit instead of Seek when routing fails | KafkaConsumerTests (2) | ✅ Killed (1) |
| M14 | `MessageProcessor.cs:59,67` | Bypass the inbox entirely (no duplicate check, no inbox row) for `event-type == PaymentStatusCheckRequested` | InboxTests (6) | ✅ Killed (1: second delivery published a second outbox result, `Assert.Single` saw 2) |
| M15 | `MessageProcessor.cs:59` | Skip only the duplicate check for `PaymentStatusCheckRequested` (inbox row still inserted) | InboxTests (6) | ⚪ Survived, accepted (see note) |

**M15 note**: with the inbox insert kept, the duplicate's transaction fails on the `inbox_messages` PK and rolls back, so effects stay single (one outbox result, one inbox row) and the observable difference is only that the handler runs again and the duplicate is routed to retry/DLQ. That is INB-02 behavior of the shared, type-agnostic `MessageProcessor`, already pinned by `InboxTests.cs:44-46` (`probe.Calls == 1`) and killed by M5. A per-event-type branch does not exist in the code, so M15 is an artificial fault, not a gap in INB-05 ("apply the inbox"), which M14 proves. Optional hardening (non-blocking): assert no `processing.dead_letters` row / one `GetAuthorizationAsync` call in the INB-05 status-check test.

**Sensor depth**: P0 expanded (13 mutations in run 1 + 4 in run 2)
**Result**: run 1 11/13 killed; run 2 M2′, M7′, M14 killed, M15 survived (accepted, artificial). All 13 distinct behavior mutations of run 1 are now killed, plus M14 — PASS ✅

---

## Code Quality

| Principle | Status |
| --------- | ------ |
| Minimum code | ✅ |
| Surgical changes | ✅ |
| No scope creep | ✅ |
| Matches patterns | ✅ |
| Spec-anchored outcome check | ✅ 65/65 |
| Per-layer Coverage Expectation met | ✅ domain `RequestStatusCheck` in `Payments.Domain.Tests/PaymentTests.cs`; routes cover happy + edge + error |
| Every test maps to a spec requirement | ✅ each test carries a requirement comment (new tests: `// IDM-05`, `// RTY-02`, `// INB-05`) |
| Fix commits did not weaken assertions | ✅ diff of `IdempotencyTests.cs`, `RetryWorkerTests.cs`, `InboxTests.cs`: only additions; `AssertProblemAsync` now also returns the problem body; `Body`/`BuildHost` gained optional parameters with the old defaults; no assertion removed or relaxed |
| Documented guidelines followed: `rules/architecture.md`, `rules/testing.md`, `AGENTS.md` | ✅ failure hooks live only in `tests/` (`ProducerFaults.cs`, `FaultyProducer`) |

---

## Author Decisions Judged

| Decision | Judgment |
| -------- | -------- |
| `SPEC_DEVIATION` (`KafkaConsumerWorker.cs:19`): retry workers are the same consumer with `level` | Accepted. Behavior matches RTY-01..06 and is killed by M6/M13. Residual risk: the three level workers share group `<module>.retry` with different subscriptions, so a rebalance waits for a worker blocked in a `not-before` delay (≤ 120 s, under `max.poll.interval.ms`). Not a spec violation. |
| Phase-1 Seek test converted to RTY-05 | Accepted. The spec replaces unbounded Seek with retry topics; the new test keeps the "offset not committed + same message redelivered" assertion for the remaining Seek path (M13 killed). |
| `HttpClient.Timeout` asserted as Infinite instead of 5 s | Accepted. The timeout moved into the resilience pipeline; RSL-02 proves cancellation with the real `tok_slow` (elapsed < 5 s, 4 attempts). |
| `GatewayFactory` stuck interval = 1 day + test-only `FaultyProducer` | Accepted. Keeps the scanner from interfering with other tests; STK-06 overrides Interval to 200 ms and proves the timer. The producer proxy is pass-through unless armed and lives only in `tests/`. |
| CRS-02 calls the handler directly twice on a derived host | Accepted. The guarantee under test is acquirer idempotency; it uses the real `AcquirerClient` + resilience pipeline + real simulator, and the crashed run commits nothing (so the inbox would not have absorbed it). |
| T13 concurrency without Redis; DUP-01 with Redis | Accepted. Covers both the PK-race fallback (LCK-05) and the lock path (DUP-01: 202/409 mix). |
| Stuck scanner selection without row lock | Accepted for a single instance. Two concurrent scanners could each request a check for the same payment; downstream is idempotent (aggregate no-op, EVT-04). EF updates only `last_status_check_at`, so a concurrent authorization is not overwritten. |

---

## Edge Cases

- [x] Same `event-id` via original topic and retry at once: inbox PK lets one through (`inbox_messages` PK; `InboxTests.cs:44-46` for sequential duplicates).
- [x] Lock expires mid-request: PK of `idempotency_keys` + 23505 → replay (`CreatePaymentHandler.cs:60-71`; `IdempotencyTests.cs:258-264`).
- [x] `PaymentAuthorized` from a status check on an authorized payment: aggregate no-op, no timeline entry (`PaymentTimelineTests.cs:91`).

---

## Gate Check

- **Gate command**: `scripts/verify.sh full`
- **Result** (re-verify at `7761687`): exit 0 — 179 passed, 0 failed, 0 skipped
  - Acquirer.Simulator.Tests 15 · ArchitectureTests 17 · Payments.Domain.Tests 16 · Processing.Domain.Tests 3 · IntegrationTests 128 (1 m 20 s)
- **First verification**: 174 passed (IntegrationTests 123)
- **Test count before feature**: 70 (fase-1 `validation.md`)
- **Test count after feature**: 179
- **Delta**: +109 (+5 in fix iteration 1: 3 IDM-05 theory cases, 1 RTY-02, 1 INB-05)
- **Skipped tests**: none
- **Failures**: none

---

## Fix Plans (resolved in iteration 1)

### Fix 1: IDM-05 hash does not pin every payload field (M2)

- **Root cause**: IDM-05 test varies only `amountInCents`; no test changes `cardToken` (or `currency`/`merchantId` with the same key) and expects 422.
- **Fix task**: in `tests/IntegrationTests/Payments/IdempotencyTests.cs`, add a `[Theory]` that replays the same key with each canonical field changed (`amountInCents`, `currency`, `cardToken`) and asserts 422 ProblemDetails, 1 payment. Do not change production code.
- **Priority**: Major (a retried request with another card would be silently replayed as the first payment).
- **Resolved**: `994e409`; M2 killed.

### Fix 2: RTY-02 `not-before` of retry.2 / retry.3 not asserted (M7)

- **Root cause**: `RetryWorkerTests` configures equal delays (1 s) and checks only `NotNull` on `not-before`.
- **Fix task**: configure distinct delays (e.g. 1 s, 2 s, 3 s) and assert each republished `not-before` is within [publish time + delay N+1 − tolerance, publish time + delay N+1 + tolerance] for retry.2 and retry.3.
- **Priority**: Major (wrong backoff silently breaks the 5 s / 30 s / 120 s policy).
- **Resolved**: `b95acfa`; M7 killed.

### Fix 3: INB-05 not asserted for `PaymentStatusCheckRequested`

- **Root cause**: `InboxTests` covers three of the four events named in INB-05.
- **Fix task**: add an `InboxTests` case that publishes the same `PaymentStatusCheckRequested` twice to `payments.payment-status-check-requested.v1` and asserts one inbox row in `processing.inbox_messages`, one `GET /authorizations` call, one outbox result.
- **Priority**: Minor.
- **Resolved**: `7761687` (asserts one outbox result + one inbox row; acquirer GET count not asserted, see M15 note); M14 killed.

---

## Requirement Traceability Update

Applied to `spec.md`:

| Requirement | Previous Status | New Status |
| ----------- | --------------- | ---------- |
| All 65 (IDM-01..08, LCK-01..06, INB-01..05, AQI-01..06, RSL-01..06, RTY-01..09, DLQ-01..08, STK-01..06, EVT-01..04, DUP-01, CRS-01..02, FIX-01, DEMO-01..03) | Implementing | ✅ Verified |

---

## Summary

**Overall**: ✅ Ready

**Spec-anchored check**: 65/65 matched
**Sensor**: run 1 11/13; run 2 M2′, M7′, M14 killed, M15 survived (accepted, artificial)
**Gate**: 179 passed, 0 failed

**What works**: Postgres-backed idempotency with replay/422/400 (every hashed field pinned), Redis lock + 24 h cache with Postgres fallback, inbox dedupe on all four consumed events, retry topics with per-level backoff → DLQ with Seek only on publish failure, DLQ admin with fail-closed key, acquirer idempotency + resilience pipeline, stuck-payment re-query, timeline, DUP/CRS proofs, FIX-01, docs.

**Next steps**: none required. Optional: harden the INB-05 status-check test (M15 note).

---

## Fix iteration 1

Test-only fixes; no production code changed. Gate: `scripts/verify.sh full` PASS, 179 tests (was 174).

- `994e409` test(payments): cover payload mismatch on every hashed field (IDM-05; kills M2: the `cardToken` case fails with `CardToken` dropped from `RequestHash`)
- `b95acfa` test(messaging): assert per-level retry backoff (RTY-02; delays 200 ms / 1.2 s / 2.4 s; kills M7: `not-before` of retry.2 falls below the expected range with `DelayFor(0)`)
- this commit: test(messaging): cover inbox dedupe for status check requests (INB-05 for `PaymentStatusCheckRequested`: one processing outbox result, one inbox row)

Re-verified in iteration 1: PASS ✅ (see Iteration History).

---

## Iteration History

| Iteration | Commit range | Gate | Spec-anchored | Sensor | Verdict |
| --------- | ------------ | ---- | ------------- | ------ | ------- |
| 0 (first verification) | `ecd4223..4bcd5b1` | 174 passed | 62/65 (IDM-05, RTY-02, INB-05 gaps) | 11/13 (M2, M7 survived) | FAIL ❌ |
| 1 (re-verify) | `ecd4223..7761687` | 179 passed | 65/65 | M2′, M7′, M14 killed; M15 survived (accepted) | PASS ✅ |

Lessons: no new lesson recorded (clean PASS; L-002..L-005 from iteration 0 unchanged).
