# LESSONS - auto-maintained by scripts/lessons.py

> Machine-owned. Do NOT hand-edit. Changes are overwritten on the next `lessons.py` write.
> Canonical state lives in `.specs/lessons.json`. Edit lessons only via the script.
> promote_threshold=2 distinct features · window_days=45 · quarantine_threshold=2

## Confirmed (load these at Specify/Design)

Corroborated across multiple features. Safe to apply as guidance.

_none_

## Candidates (under observation - do NOT load as guidance yet)

Seen once or not yet corroborated. Tracked, not trusted.

### L-001 - When an entity gains an intermediate state during implementation, update design.md and keep the persisted column constraints matching the states that are actually stored
- signal: `spec_deviation` · recurrence: 1 feature(s) · scope: `domain` · harmful: 0
- features: fase-1
- evidence: src/Modules/Processing/Processing.Domain/PaymentAttempt.cs:14 SPEC_DEVIATION (domain)
- last seen: 2026-12-01T20:25:21Z

### L-002 - For payload-hash idempotency, test a mismatch on every hashed field, not just one
- signal: `surviving_mutant` · recurrence: 1 feature(s) · scope: `idempotency` · harmful: 0
- features: fase-2
- evidence: M2 src/Modules/Payments/Payments.Application/Idempotency/RequestHash.cs:17 (IDM-05) (idempotency)
- last seen: 2026-12-02T03:17:49Z

### L-003 - Configure distinct per-level values in tests so a wrong-index lookup cannot pass, and assert each level's computed value
- signal: `surviving_mutant` · recurrence: 1 feature(s) · scope: `messaging` · harmful: 0
- features: fase-2
- evidence: M7 src/BuildingBlocks/BuildingBlocks.Messaging/Consumer/FailureRouter.cs:68 (RTY-02) (messaging)
- last seen: 2026-12-02T03:17:49Z

### L-004 - When an AC enumerates cases, write one assertion per listed case instead of relying on shared code paths
- signal: `ac_gap` · recurrence: 1 feature(s) · scope: `messaging` · harmful: 0
- features: fase-2
- evidence: INB-05 PaymentStatusCheckRequested (tests/IntegrationTests/Messaging/InboxTests.cs) (messaging)
- last seen: 2026-12-02T03:17:49Z

### L-005 - Model retry consumers as the main consumer parameterized by level instead of a separate worker type
- signal: `spec_deviation` · recurrence: 1 feature(s) · scope: `messaging` · harmful: 0
- features: fase-2
- evidence: SPEC_DEVIATION src/BuildingBlocks/BuildingBlocks.Messaging/Consumer/KafkaConsumerWorker.cs:19 (messaging)
- last seen: 2026-12-02T03:17:49Z

### L-006 - To forbid a permission on an IAM role, assert that no attachment resource anywhere in the root grants it, not just the role's own attributes
- signal: `surviving_mutant` · recurrence: 1 feature(s) · scope: `terraform` · harmful: 0
- features: fase-3
- evidence: M11 infra/terraform/bootstrap/tests/github_oidc.tftest.hcl:76 (TFB-06) (terraform)
- last seen: 2026-12-02T20:41:55Z

### L-007 - When an AC says a value must match another file, read that file in the test instead of hardcoding today's value
- signal: `surviving_mutant` · recurrence: 1 feature(s) · scope: `terraform` · harmful: 0
- features: fase-3
- evidence: M12 infra/terraform/env/tests/data.tftest.hcl:113,165 (TFD-03, TFD-05) (terraform)
- last seen: 2026-12-02T20:41:55Z

### L-008 - When an AC requires an exact HTTP status, compare the status code explicitly instead of relying on curl -f
- signal: `spec_precision_gap` · recurrence: 1 feature(s) · scope: `ci-cd` · harmful: 0
- features: fase-3
- evidence: CD-06 .github/workflows/deploy.yml:94 (ci-cd)
- last seen: 2026-12-02T20:41:56Z

### L-009 - Specify container users by numeric UID in design so hadolint DL3066 does not force a deviation
- signal: `spec_deviation` · recurrence: 1 feature(s) · scope: `docker` · harmful: 0
- features: fase-3
- evidence: SPEC_DEVIATION src/Gateway.Host/Dockerfile:30, src/Acquirer.Simulator/Dockerfile:16 (docker)
- last seen: 2026-12-02T20:41:56Z

### L-010 - Move workflow shell logic that enforces an AC into a script the gate can run with stubs, so mutations to it are caught
- signal: `surviving_mutant` · recurrence: 1 feature(s) · scope: `ci-cd` · harmful: 0
- features: fase-3
- evidence: validation.md iteração 2 F8 (.github/workflows/deploy.yml:95) (ci-cd)
- last seen: 2026-12-02T21:00:29Z

### L-011 - Run the Docker-backed full gate with no other container workload on the same VM; Testcontainers Kafka tests fail under contention
- signal: `gate_fail` · recurrence: 1 feature(s) · scope: `integration-tests` · harmful: 0
- features: fase-3
- evidence: validation.md iteração 2 Gate Check: KafkaTopicProvisionerTests 3 failures under concurrent Docker load (integration-tests)
- last seen: 2026-12-02T21:00:30Z

## Quarantined (failed when applied - ignore)

A confirmed lesson that recurred alongside failure. Kept for the maintainer to review.

_none_
