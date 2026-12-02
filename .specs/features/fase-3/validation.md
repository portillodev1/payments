# Fase 3 — Nuvem Validation

**Date**: 2026-12-02
**Spec**: `.specs/features/fase-3/spec.md`
**Diff range**: `main..feat/fase-3` (base `0ccdb25`; 23 commits, `3b8b188`..`e4b8fbd`)
**Verifier**: independent sub-agent (author ≠ verifier), re-verification iteration 2 of 3

**Verdict**: PASS ✅ (iteração 2)

---

## Validation: fase-3 — Iteração 2 — PASS ✅

**Scope**: the 4 fix commits since iteration 1 (`24de4b4`, `0d06e35`, `1b25228`, `e4b8fbd`). Together they touch 4 files and add 38 lines and remove 8 (`git diff --stat ca1e784 e4b8fbd`): `infra/terraform/bootstrap/tests/github_oidc.tftest.hcl`, `infra/terraform/env/tests/data.tftest.hcl`, `.github/workflows/deploy.yml`, `scripts/verify.sh`. There are no C# or production Terraform changes.

All 4 iteration-1 findings are closed. M11, M12 and M17 are now killed, and so are 7 of 8 fresh mutants aimed at the new checks. The one fresh survivor (F8) is in `deploy.yml`, which has no computational sensor, and the CD Independent Test explicitly accepts a structural check there (`spec.md:239`). That is the same category M17 was in during iteration 1. 68/68 ACs now match the spec outcome.

### Iteration-1 gaps, re-checked

| Req | Spec-defined outcome | `file:line` + assertion (now) | Result |
| --- | -------------------- | ----------------------------- | ------ |
| TFB-06 | `gateway-deploy` SHALL NOT have `AdministratorAccess`, nor a statement with `Action "*"` + `Resource "*"` (`spec.md:135`) | `infra/terraform/bootstrap/tests/github_oidc.tftest.hcl:70-73` no `*`/`*` statement; `:76-78` `length(aws_iam_role.deploy.managed_policy_arns) == 0`; **new** `:81-85` regex over every `*.tf` of the root: no `resource "aws_iam_(role_)?policy_attachment"` block whose body references `aws_iam_role.deploy` or `gateway-deploy` → count `== 0`; **new** `:88-91` `strcontains(file(f), "AdministratorAccess")` over every `*.tf` → count `== 0` | ✅ (M11, F1, F2', F3 killed) |
| TFD-03 | Kafka image `apache/kafka` at the **same version as `docker-compose.yml`** (`spec.md:154`) | `infra/terraform/env/tests/data.tftest.hcl:112-116` `toset([for m in regexall("image:\\s*(apache/kafka:\\S+)", file("${path.module}/../../../docker-compose.yml")) : m[0]]) == toset([<kafka task image>])`. The compose file has 2 matches (`docker-compose.yml:26,50`), and both must equal the task image. 0 matches also fails (an empty set never equals a 1-element set) | ✅ (M12, F5 killed) |
| TFD-05 | Redis at the compose version (`spec.md:156`) | `infra/terraform/env/tests/data.tftest.hcl:166-170` same `regexall("image:\\s*(redis:\\S+)", …)` set equality against the redis task image (`docker-compose.yml:18`) | ✅ (F4 killed) |
| CD-06 | fail unless `GET /health` returns `200` within 5 tries × 10 s (`spec.md:235`) | `.github/workflows/deploy.yml:93` `for attempt in 1 2 3 4 5`; `:94` `code="$(curl -sS -o /dev/null -w '%{http_code}' …/health \|\| true)"` (no `-f`, no `-L`, so a 301 stays 301); `:95` `[[ "$code" == "200" ]]` → `exit 0`; `:100` `sleep 10` between tries; `:103` `exit 1` | ✅ (structural + actionlint, matching the spec's CD Independent Test; F8 survives the gate, see Sensor) |
| CD-08 (optional hardening) | without `AWS_DEPLOY_ROLE_ARN`, skip without failing | `scripts/verify.sh:105-108` awk extracts the `if:` of the `deploy:` job in `ci.yml` and `fail infra:deploy-guard` unless it contains `vars.AWS_DEPLOY_ROLE_ARN != ''`; guard is at `.github/workflows/ci.yml:62` | ✅ (M17, F6 killed) |
| GATE-01/02 (optional hardening) | `terraform test` in both roots; a failing step means exit ≠ 0 + `FAIL [infra:<passo>]` | `scripts/verify.sh:78` `terraform_in "$root" test \| tee "$tf_test_log"` (failures still propagate under `set -euo pipefail`); `:81-83` `passed` parsed from `N passed` and `(( ${passed:-0} > 0 )) \|\| fail infra:terraform-test "nenhum teste rodou…"` | ✅ (F7 killed) |

### Regression spot-check of the other ACs

- The fix commits change no file that holds evidence for any other AC, except line shifts inside the 4 files above. Each shifted citation was re-read. The TFB-06 inline-policy IAM-path asserts moved to `github_oidc.tftest.hcl:94-105`. TFD-04 is now at `data.tftest.hcl:141-159`, TFD-05 at `:170-193`, TFD-06 at `:202-203` and TFC-07 (kafka/redis) at `:207-218`. The verify.sh infra steps moved +5/+11 lines, with the same `fail infra:<step>` calls. Their assertion expressions are unchanged.
- Every sensor-backed AC was re-proven by the gate run below: `terraform test` bootstrap 11/11 and env 24/24, IntegrationTests 139/139 (MIG-01..05), ArchitectureTests 27/27 (CFG-01/02), image user/size/smokes (IMG-02..05), aws-env usage (OPS-05), access-key grep (CD-02) and shellcheck (OPS-06).
- The doc and structural ACs (ACC-03, ADR-01/02, CI-01..05, CD-01..05/07, OPS-01..04, GATE-04, CFG-03) live in files that the fix commits do not touch: `git diff --stat ca1e784 e4b8fbd` lists only the 4 files above.

**Status**: ✅ 68/68 ACs match the spec-defined outcome

### Discrimination Sensor (iteration 2)

Scratch: `git worktree add --detach $HOME/.verifier-fase3-XXXXXX feat/fase-3` at `e4b8fbd`, placed under `$HOME` so Colima's VM can see the bind mount. Each mutant was applied with `cat`/`sed`/`git rm` in the worktree, the covering check ran (`terraform test` with `hashicorp/terraform:1.17.3`, `scripts/verify.sh infra` run from the worktree, or `rhysd/actionlint:1.7.12`), then `git checkout -- . && git clean -fd` was run and the worktree's `git status --porcelain` was confirmed empty. The worktree baseline was bootstrap 11 passed and env 24 passed, matching the real gate. The worktree was removed with `git worktree remove --force` and pruned. Afterwards the real tree's `git status --porcelain` was identical to the baseline recorded first (` M .specs/LESSONS.md`, ` M .specs/lessons.json`, `?? .specs/features/fase-3/validation.md`), and `stash@{0}: On feat/fase-3: appsettings-local` still exists. No `git stash` was used.

| # | File | Mutation | Check run | Killed? |
| - | ---- | -------- | --------- | ------- |
| M11 (rerun) | `infra/terraform/bootstrap/github_oidc.tf` (+5 lines) | `aws_iam_role_policy_attachment` `role = aws_iam_role.deploy.name`, `policy_arn = …/AdministratorAccess` | `terraform test` bootstrap | ✅ Killed (10 passed, 1 failed; both new TFB-06 asserts fire) |
| F1 | new `bootstrap/extra.tf` | `aws_iam_policy_attachment` with `roles = [aws_iam_role.deploy.name]` + AdministratorAccess | `terraform test` bootstrap | ✅ Killed (both new asserts) |
| F2' | new `bootstrap/extra.tf` | attachment through `local.deploy_role_name`, so the attachment regex cannot see the role, with a literal AdministratorAccess ARN | `terraform test` bootstrap | ✅ Killed (string assert `:88-91` alone) |
| F3 | new `bootstrap/extra.tf` | `aws_iam_role_policy_attachments_exclusive` with `policy_arns = [AdministratorAccess]` (a resource type the regex does not cover) | `terraform test` bootstrap | ✅ Killed (string assert) |
| M12 (rerun) | `docker-compose.yml:26,50` | Kafka bumped to `4.5.0` in compose only | `terraform test` env | ✅ Killed (TFD-03, 23/24) |
| F4 | `docker-compose.yml:18` | Redis bumped to `7.4.9` in compose only | `terraform test` env | ✅ Killed (TFD-05, 23/24) |
| F5 | `docker-compose.yml:50` | only `kafka-init` bumped (compose inconsistent with itself) | `terraform test` env | ✅ Killed (TFD-03: set of 2 ≠ set of 1) |
| M17 (rerun) | `.github/workflows/ci.yml:62` | `&& vars.AWS_DEPLOY_ROLE_ARN != ''` removed from the deploy `if:` | `scripts/verify.sh infra` | ✅ Killed (`FAIL [infra:deploy-guard]`, exit 1) |
| F6 | `ci.yml:60,62` | guard removed from `if:` and left only as a comment on the `deploy:` line | `scripts/verify.sh infra` | ✅ Killed (`FAIL [infra:deploy-guard]`; awk reads only `    if:` lines) |
| F7 | `infra/terraform/env/tests/*.tftest.hcl` | all env test files removed (Terraform reports `Success! 0 passed`, exit 0) | `scripts/verify.sh infra` | ✅ Killed (`FAIL [infra:terraform-test] nenhum teste rodou em infra/terraform/env (0 passed)…`, exit 1) |
| F8 | `.github/workflows/deploy.yml:95` | `[[ "$code" == "200" \|\| "$code" == "301" ]]` | actionlint + access-key grep (the only gate checks over `deploy.yml`) | ⚪ Survived, accepted by the spec: CD's Independent Test (`spec.md:239`) is "actionlint passa; … conferidas no arquivo"; the exact `== "200"` comparison was verified by reading `deploy.yml:95` |

A first F2 variant used `data "aws_iam_policy"` by name. It was killed for an unrelated reason: the mock provider produced an invalid ARN and every run failed. It was discarded as invalid and is not counted. F2' replaced it.

**Sensor depth**: expanded (11 mutations: 3 iteration-1 survivors rerun + 8 fresh on the new checks)
**Result**: 10/11 killed, 1 survivor (F8) accepted by the spec's structural Independent Test → PASS ✅

### Gate Check (iteration 2)

- **quick**: `scripts/verify.sh quick` → exit 0. 61 tests (Simulator 15, Architecture 27, Payments.Domain 16, Processing.Domain 3), 0 failed, 0 skipped.
- **full**: `scripts/verify.sh full` → exit 0 on a clean run. 200 tests (61 + IntegrationTests 139), 0 failed, 0 skipped.
  - ⚠️ Note: the first `full` run exited 1. Three `KafkaTopicProvisionerTests` failed (`Segunda_chamada…`, `Topico_existente…`, `Cria_os_12_topicos…`) while the verifier was running Terraform mutant containers on the same Colima VM at the same time. Run alone, the class passed 5/5. A full re-run with no other Docker workload passed 200/200. No C# changed between iteration 1 (200/200) and now. This is environmental contention, not a regression. It does show that these Testcontainers Kafka tests are sensitive to Docker load (informational, non-blocking).
- **infra**: `scripts/verify.sh infra` → exit 0 (`PASS verify infra`). Terraform test bootstrap 11 passed, env 24 passed. The new `guarda do job deploy no ci.yml` step is green. tflint, shellcheck, actionlint, access-key grep, aws-env usage, hadolint ×2, build/user/size ×2 and both smokes are green.
- **Test count**: same as iteration 1 (200 C#, 35 `terraform test` runs). The fix commits add 2 Terraform asserts to an existing run (TFB-06), replace 2 literal asserts with compose-reading asserts (TFD-03/05) and add 2 gate checks. Nothing was removed or weakened.

### Repository Rules (iteration 2)

- No AI attribution: `git log --format=%B main..feat/fase-3 | grep -ciE 'co-authored-by|generated with|claude|anthropic'` → `0` across 23 commits; author and committer are the repository owner for all 23.
- No filled appsettings values: all 4 `git ls-files '*appsettings*.json'` files were read and secret/URL keys are `""`. The only appsettings diff in the range is still `src/Gateway.Host/appsettings.Development.json`, which blanks values.
- Nothing pushed: `git rev-parse --abbrev-ref feat/fase-3@{upstream}` → `fatal: no upstream configured`; there is no `origin/*fase-3*` remote branch.

### Requirement Traceability Update (iteration 2)

| Requirement | Previous Status (iteração 1) | New Status |
| ----------- | ---------------------------- | ---------- |
| TFB-06 | ❌ Needs Fix | ✅ Verified |
| TFD-03, TFD-05 | ⚠️ Needs Fix | ✅ Verified |
| CD-06 | ⚠️ Needs Fix | ✅ Verified (structural, per spec) |
| All other 64 | ✅ Verified | ✅ Verified (no regression) |

### Summary (iteration 2)

**Overall**: ✅ Ready
**Spec-anchored check**: 68/68
**Sensor**: 10/11 killed. F8 survived and is accepted by the spec's structural test for CD.
**Gate**: quick 61, full 200, infra PASS (tf bootstrap 11, env 24)
**Residual, non-blocking**: (1) the CD smoke status comparison has no computational sensor (F8). To make it mutation-testable, move the loop into a script the `infra` gate can exercise with a stub `curl`. (2) `KafkaTopicProvisionerTests` failed under concurrent Docker load (see Gate Check).

---

# Iteração 1 (histórico)

> The original iteration-1 report follows, kept unchanged except for its first lines (moved into the header above) and the sensor result token. Its verdict was **reprovado**: M11 and M12 survived, and CD-06 had a precision gap.

**Verifier**: independent sub-agent (author ≠ verifier), first run. Range at the time: 19 commits, `3b8b188`..`ca1e784`.

All three gates are green and 64 of 68 ACs have assertions that match the spec outcome. The failure comes from the discrimination sensor. Of 17 mutants, 3 survived. The one that blocks is M11: the TFB-06 test does not catch `AdministratorAccess` attached to the `gateway-deploy` role through a separate `aws_iam_role_policy_attachment`, even though its error message says it covers that case. M12 shows that the "same version as `docker-compose.yml`" tests (TFD-03/TFD-05) compare against hardcoded image tags, so they never read the compose file. M17 has no computational sensor, but the spec accepts a structural check for that AC, so it is informational only. CD-06 also has a precision gap: the smoke test accepts any 2xx/3xx where the AC requires `200`.

---

## Task Completion

| Task | Status | Notes |
| ---- | ------ | ----- |
| T1–T18 | ✅ Done | All headings marked ✅ in `tasks.md`; 0 unchecked `- [ ]` boxes |
| Unrelated change | ⚠️ Note | `3b8b188` deletes `.specs/features/fase-2/tasks.md` (552 lines). The commit message says why ("Remove the finished phase 2 task list"). Fase-2 `spec.md`, `design.md` and `validation.md` are kept. Not blocking |

---

## Spec-Anchored Acceptance Criteria

Abbreviations: `BT/` = `infra/terraform/bootstrap/tests/`, `ET/` = `infra/terraform/env/tests/`, `IT/` = `tests/IntegrationTests/Hosting/`, `AT` = `tests/ArchitectureTests/AppSettingsTests.cs`, `V` = `scripts/verify.sh`.

### P1: Conta e orçamento seguros

| Req | Spec-defined outcome | `file:line` + assertion | Result |
| --- | -------------------- | ----------------------- | ------ |
| ACC-01 | monthly COST budget, limit `var.monthly_budget_usd` (default 30) | `BT/bootstrap.tftest.hcl:19` `budget_type == "COST" && time_unit == "MONTHLY"`; `:24` `limit_amount == "30" && limit_unit == "USD"`; `:74` with `monthly_budget_usd = 45` → `limit_amount == "45"` | ✅ |
| ACC-02 | `alert_email` notified at 50/80/100 % ACTUAL and 100 % FORECASTED | `BT/bootstrap.tftest.hcl:33` `length(notification) == 4`; `:38-61` one assertion per threshold (type, threshold, PERCENTAGE, GREATER_THAN, `contains(subscriber_email_addresses, "dono@example.com")`) | ✅ (M8 killed) |
| ACC-03 | `docs/aws-setup.md`: root MFA → Identity Center/IAM admin with MFA → apply bootstrap with that user → `AWS_DEPLOY_ROLE_ARN` in GitHub, in that order | `docs/aws-setup.md:14` §1 MFA root, `:20` §2 admin + MFA (`:27` MFA required), `:40` §3 bootstrap with `AWS_PROFILE=gateway-admin`, `:59` §4 `gh variable set AWS_DEPLOY_ROLE_ARN` (`:71`, last) | ✅ (doc) |
| ACC-04 | invalid `alert_email` fails `validate`/`plan` with a validation message | `BT/bootstrap.tftest.hcl:79-87` `alert_email = "nao-e-um-email"`, `expect_failures = [var.alert_email]`; rule `bootstrap/variables.tf:11-14` | ✅ |

### P1: Imagens de container

| Req | Spec-defined outcome | `file:line` + assertion | Result |
| --- | -------------------- | ----------------------- | ------ |
| IMG-01 | multi-stage Dockerfiles, SDK 10 build, `aspnet` chiseled runtime, pinned tags | `src/Gateway.Host/Dockerfile:2` `sdk:10.0.402 AS build`, `:27` `aspnet:10.0.15-noble-chiseled`; `src/Acquirer.Simulator/Dockerfile:2,13` same; hadolint `V:117` | ✅ (structural + lint) |
| IMG-02 | `Config.User` not empty, `root` or `0` | `V:128-131` `[[ -n "$user" && "$user" != "root" && "$user" != "0" ]]`; observed `1654` for both | ✅ (M9 killed) |
| IMG-03 | ≤ 250 MB uncompressed | `V:31` `MAX_IMAGE_BYTES=$((250*1000*1000))`, `V:134-136` `(( size <= MAX_IMAGE_BYTES ))`; observed host 103.2 MB, simulator 52.6 MB | ✅ (M10 killed: SDK runtime = 393.6 MB → `FAIL [infra:size]`) |
| IMG-04 | Host with Postgres/Kafka/Redis: `GET /health` on 8080 → 200 | `V:150-165` compose infra + `wait_http 200 "http://127.0.0.1:$port/health"` (container port 8080) | ✅ |
| IMG-05 | Simulator `POST /authorizations` `tok_approved` on 8080 → 200, approved | `V:140-146` `wait_http 200 -X POST …/authorizations … tok_approved` && `$body == *'"status":"approved"'*` | ✅ |
| IMG-06 | `.dockerignore` excludes `bin/`, `obj/`, `.git/`, `.specs/`, `tests/` | `.dockerignore:2-6` `**/bin/`, `**/obj/`, `.git/`, `.specs/`, `tests/` | ✅ (structural; no sensor, matching the spec's Independent Test) |

### P1: Decisão do Kafka registrada

| Req | Spec-defined outcome | `file:line` + assertion | Result |
| --- | -------------------- | ----------------------- | ------ |
| ADR-01 | ADR with context, 3 options, monthly cost of each with source + date, decision, consequences | `docs/adr/0001-kafka-na-aws.md:8` Contexto; `:20` MSK Serverless ~US$ 587 + source/date `:29`; `:34` MSK provisioned ~US$ 300 + `:42`; `:47` ECS ~US$ 18,67 + sources dated `:62-66`; `:71` Decisão; `:78` Consequências | ✅ (doc) |
| ADR-02 | `STATE.md` records `AD-008` pointing to the ADR | `.specs/STATE.md:14` `AD-008 … Ver docs/adr/0001-kafka-na-aws.md` | ✅ (doc) |

### P1: Terraform base

| Req | Spec-defined outcome | `file:line` + assertion | Result |
| --- | -------------------- | ----------------------- | ------ |
| TFB-01 | state bucket: versioning, SSE, full public block | `BT/bootstrap.tftest.hcl:98` `status == "Enabled"`; `:103` `sse_algorithm == "AES256"`; `:109-114` all 4 public-access-block flags | ✅ |
| TFB-02 | env backend S3 with `use_lockfile = true` | `ET/network.tftest.hcl:40` regex `backend "s3" {…use_lockfile = true` over `versions.tf` | ✅ |
| TFB-03 | ECR `gateway-host` + `acquirer-simulator`, IMMUTABLE, scan on push | `BT/bootstrap.tftest.hcl:123` exact key set; `:128` `IMMUTABLE`; `:133` `scan_on_push` | ✅ |
| TFB-04 | lifecycle keeps only the 10 most recent | `BT/bootstrap.tftest.hcl:142` policy per repo; `:147-151` `imageCountMoreThan`, `countNumber == 10`, `tagStatus == "any"`, `expire` | ✅ |
| TFB-05 | OIDC provider; trust only `sub` ∈ {main, environment:demo}, `aud == sts.amazonaws.com` | `BT/github_oidc.tftest.hcl:19,24` URL + client id; `:49` aud; `:54-57` exact `sub` set; `:62` `keys(Condition) == ["StringEquals"]` | ✅ (M6 killed) |
| TFB-06 | no `AdministratorAccess`, no statement with `Action "*"` + `Resource "*"` | `BT/github_oidc.tftest.hcl:71-72` no `*`/`*` statement (✅); `:76-77` `length(aws_iam_role.deploy.managed_policy_arns) == 0` covers only the role's inline attribute | ❌ GAP: M11 attaches `AdministratorAccess` with `aws_iam_role_policy_attachment` and every test passes (11/11) |
| TFB-07 | VPC, 2 public + 2 private subnets in 2 distinct AZs, IGW | `ET/network.tftest.hcl:49-66` counts and distinct AZs; `:74` IGW in the VPC; `:79-81` public route → IGW | ✅ |
| TFB-08 | no `aws_nat_gateway` | `ET/network.tftest.hcl:90-91` regex over every `*.tf` == 0 | ✅ |
| TFB-09 | private subnets have no route to the IGW | `ET/network.tftest.hcl:100` associated with the private table; `:105` no `0.0.0.0/0` / gateway route | ✅ |

### P1: Terraform dados

| Req | Spec-defined outcome | `file:line` + assertion | Result |
| --- | -------------------- | ----------------------- | ------ |
| TFD-01 | RDS PostgreSQL 17, `db.t4g.micro`, 20 GB gp3, encrypted, private subnets | `ET/data.tftest.hcl:56,61,66,71,76` engine/version, class, storage, `storage_encrypted == true`, subnet group == private subnets | ✅ |
| TFD-02 | `publicly_accessible = false`; 5432 only from the Host + migrate SGs | `ET/data.tftest.hcl:85` `== false`; `:90` only SG rds; `:95-98` source set == {host, migrate}; `:103-104` tcp 5432 | ✅ (M4 killed) |
| TFD-03 | Fargate Kafka, KRaft, `apache/kafka` at the **compose version**, Cloud Map `kafka.<ns>` | `ET/data.tftest.hcl:113` `image == "apache/kafka:4.4.0"` (literal); `:118` Fargate; `:124` `KAFKA_PROCESS_ROLES == "broker,controller"`; `:130-133` registry | ⚠️ Today's value is correct, but the test hardcodes it instead of reading `docker-compose.yml`: M12 (compose → 4.5.0) survived |
| TFD-04 | 9092 only from the Host + migrate SGs | `ET/data.tftest.hcl:142,147-150,155-156` | ✅ |
| TFD-05 | Fargate Redis at the **compose version**, `redis.<ns>`, 6379 only from Host | `ET/data.tftest.hcl:165` `image == "redis:7.4.8"` (literal); `:170,175-176,181-182,187-188` | ⚠️ Same drift as TFD-03 |
| TFD-06 | Kafka advertises the Cloud Map name | `ET/data.tftest.hcl:197-198` `KAFKA_ADVERTISED_LISTENERS == "PLAINTEXT://kafka.gateway.local:9092"` | ✅ |

### P1: Terraform compute

| Req | Spec-defined outcome | `file:line` + assertion | Result |
| --- | -------------------- | ----------------------- | ------ |
| TFC-01 | cluster + Fargate Host/Simulator, ECR images at `var.image_tag` | `ET/compute.tftest.hcl:147-148` Fargate in cluster; `:153` `…/gateway-host:3f2a9c1`; `:158` `…/acquirer-simulator:3f2a9c1` | ✅ |
| TFC-02 | public ALB, HTTP 80 → Host 8080, health check `/health` | `ET/compute.tftest.hcl:167,172-174,179,184,189-190` | ✅ |
| TFC-03 | ALB 80 only from `var.allowed_cidrs` | `ET/compute.tftest.hcl:203-204` CIDR set == the custom variable; `:209` tcp 80; `:214` no other ingress; `:219` single SG | ✅ (M7 killed) |
| TFC-04 | `ConnectionStrings__Gateway` + `Admin__ApiKey` only through `secrets`, never `environment` | `ET/compute.tftest.hcl:228-231` exact `secrets` map → ARNs; `:236-239` intersection with `environment` names == 0 | ✅ (M5 killed) |
| TFC-05 | execution role `GetSecretValue` only on those ARNs | `ET/compute.tftest.hcl:72,77-78,83-87` one SM statement, action == `["secretsmanager:GetSecretValue"]`, resources == the 2 ARNs | ✅ (M13 killed) |
| TFC-06 | `Database__MigrateOnStartup=false`, `Modules__Enabled` = Payments, Processing | `ET/compute.tftest.hcl:248,253,258` | ✅ |
| TFC-07 | one log group per service, 7 days | `ET/data.tftest.hcl:207,212-213` (kafka, redis); `ET/compute.tftest.hcl:133,138` (simulator), `:285,290` (host), `:319` (migrate) | ✅ |
| TFC-08 | Simulator at `http://simulator.<ns>:8080`, no public ingress | `ET/compute.tftest.hcl:101-102` registry; `:107` port 8080; `:112-113` ingress only from SG host; `:124` no LB; `:267` `Acquirer__BaseUrl == "http://simulator.gateway.local:8080"` | ✅ |
| TFC-09 | ALB URL output | `ET/compute.tftest.hcl:276` `output.alb_url == "http://gateway-demo-….elb.amazonaws.com"` | ✅ |

### P1: Migrations como task separada

| Req | Spec-defined outcome | `file:line` + assertion | Result |
| --- | -------------------- | ----------------------- | ------ |
| MIG-01 | `migrate` applies the migrations of each enabled module, exit 0, no HTTP, no consumers | `IT/MigrateModeTests.cs:49` `ExitCode == 0`; `:50` `DoesNotContain("Now listening on")`; `:52-55` tables + `__EFMigrationsHistory` of both modules. Consumers: the host is built but never started (`src/Gateway.Host/Program.cs:35-41`) | ✅ |
| MIG-02 | creates each missing contract + `FailureTopics.All` topic, 3 partitions, RF 1 | `IT/MigrateModeTests.cs:57` all 12 topics `== 3` partitions; `IT/KafkaTopicProvisionerTests.cs:46-52` set == registered, `Count == 12`, 3 partitions, `Assert.Single(p.Replicas)`; `:99` registered == `kafka-init` list of the compose | ✅ (M3 killed) |
| MIG-03 | rerun → exit 0, DB and topics unchanged | `IT/MigrateModeTests.cs:71-75` exit 0, history equal, topics equal, no "Applying migration"; `IT/KafkaTopicProvisionerTests.cs:66-67`; edge case `:79-80` (1 partition kept + warning) | ✅ |
| MIG-04 | DB or Kafka unreachable → exit ≠ 0 + error logged | `IT/MigrateModeTests.cs:86-87` (Postgres) and `:99-100` (Kafka) `NotEqual(0)` + `"migrate falhou"` | ✅ (M2 killed) |
| MIG-05 | unknown first arg → exit 2 + accepted modes logged; `--k=v` accepted | `IT/MigrateModeTests.cs:108-109` `Equal(2)`, `"Modos aceitos: (nenhum) \| migrate"`; `:121-123` `--urls=…` boots the API | ✅ |
| MIG-06 | task definition `gateway-migrate`, Host image, command `migrate` | `ET/compute.tftest.hcl:299,304,309,314` family, `command == ["migrate"]`, same image + secrets as Host | ✅ |

### P1: CI no GitHub Actions (structural + actionlint)

| Req | Spec-defined outcome | `file:line` + evidence | Result |
| --- | -------------------- | ---------------------- | ------ |
| CI-01 | PR to main / push to main → `verify.sh full` + `infra` | `.github/workflows/ci.yml:6-10` `pull_request`/`push` on `[main]`; `:35` `scripts/verify.sh full`; `:57` `scripts/verify.sh infra` | ✅ |
| CI-02 | fail on vulnerable package | `ci.yml:40-45` `dotnet list … --vulnerable --include-transitive` + `grep -q "has the following vulnerable packages"` → `exit 1` | ✅ |
| CI-03 | third-party actions pinned by SHA; workflow `permissions: contents: read` | `ci.yml:12-13`; every `uses:` matches `@[0-9a-f]{40} #` (grep found only the local `./.github/workflows/deploy.yml`) | ✅ |
| CI-04 | any failing step → workflow fails, red check | default `run` semantics, no `continue-on-error` in `ci.yml`; `V:8` `set -euo pipefail` | ✅ |
| CI-05 | new push on the same PR cancels the previous run | `ci.yml:16-18` `group: ci-${{ github.ref }}`, `cancel-in-progress: ${{ github.event_name == 'pull_request' }}` | ✅ |

### P1: CD com OIDC (structural + actionlint)

| Req | Spec-defined outcome | `file:line` + evidence | Result |
| --- | -------------------- | ---------------------- | ------ |
| CD-01 | CI green on push to main + variable set → build/push both images, tag = SHA | `ci.yml:61-62` `needs: [verify, infra]` + `if: push && refs/heads/main && vars.AWS_DEPLOY_ROLE_ARN != ''`; `deploy.yml:45-61` both images `tags: …:${{ github.sha }}`, `push: true` | ✅ |
| CD-02 | OIDC only (`id-token: write` + `role-to-assume`), no access key | `ci.yml:63-65`, `deploy.yml:10-12` `id-token: write`; `deploy.yml:34-38` `role-to-assume`; `V:95-97` grep forbids `AWS_ACCESS_KEY_ID`/`AWS_SECRET_ACCESS_KEY` | ✅ (M16 killed) |
| CD-03 | `terraform apply` on `env` with `image_tag` = SHA | `deploy.yml:73-76` `-var "image_tag=$IMAGE_TAG"`, `IMAGE_TAG: ${{ github.sha }}` (`:28`) | ✅ |
| CD-04 | after apply: run `gateway-migrate`, wait for it, then wait services stable | step order `deploy.yml:73` apply → `:79-80` `scripts/aws-migrate.sh` (`aws ecs wait tasks-stopped`, `aws-migrate.sh:32`) → `:82-87` `services-stable` | ✅ |
| CD-05 | migrate exit ≠ 0 → CD fails | `scripts/aws-migrate.sh:40-41` `[[ "$exit_code" == "0" ]] \|\| fail` (`exit 1`), `set -euo pipefail` `:7` | ✅ |
| CD-06 | `GET /health` on the ALB, fail without `200` in 5 tries × 10 s | `deploy.yml:93-101` 5 attempts, `sleep 10`, `exit 1`; check is `curl -fsS` | ⚠️ Precision: `curl -f` treats every 2xx/3xx as success, not only `200` |
| CD-07 | at most one run at a time, no cancelling the running one | `deploy.yml:21-23` `group: deploy-demo`, `cancel-in-progress: false` | ✅ |
| CD-08 | without `AWS_DEPLOY_ROLE_ARN` skip without failing | `ci.yml:62` `vars.AWS_DEPLOY_ROLE_ARN != ''` on the calling job (a skipped job does not fail the run) | ✅ (structural, as the spec says; M17 has no sensor, see Sensor) |

### P2: Ligar e desligar o ambiente

| Req | Spec-defined outcome | `file:line` + evidence | Result |
| --- | -------------------- | ---------------------- | ------ |
| OPS-01 | `down`: `desired_count 0` on every service + stop RDS | `scripts/aws-env.sh:66` `scale 0 host simulator kafka redis` (all 4 from `output.service_names`, pinned by `ET/compute.tftest.hcl:353`); `:69-76` stop RDS | ✅ (structural; the spec leaves the AWS run to the owner) |
| OPS-02 | `up`: start RDS → wait `available` → Kafka+Redis → migrate → Simulator+Host = 1 | `aws-env.sh:81-88` start + `wait db-instance-available`; `:91-92` Kafka/Redis; `:95` `aws-migrate.sh`; `:98-99` Simulator/Host | ✅ (structural) |
| OPS-03 | already in the requested state → exit 0 | `aws-env.sh:70` stopped/stopping no-op; `:82-85` start only when stopped; `update-service` with an absolute count | ✅ (structural) |
| OPS-04 | `status`: desired/running per service, RDS state, ALB URL | `aws-env.sh:104-107` | ✅ (structural) |
| OPS-05 | invalid subcommand → usage + exit 2 | `aws-env.sh:12-16` before any aws/terraform call; sensor `V:100-112` stubs `aws`/`terraform`, checks `code == 2`, usage text, stub not called, for `foo` and no argument | ✅ (M14, M15 killed) |
| OPS-06 | passes `shellcheck` in `infra` | `V:86-87` `shellcheck scripts/*.sh scripts/hooks/*`; green in this run | ✅ |

### P1: Gate de infraestrutura e documentação

| Req | Spec-defined outcome | `file:line` + evidence | Result |
| --- | -------------------- | ---------------------- | ------ |
| GATE-01 | `infra` runs pinned-image fmt/validate/test (2 roots), tflint, actionlint, hadolint, shellcheck, IMG-02..05 | `V:25-29` pinned images; `V:67,73-78,81,86,90,117,128-165`; observed `bootstrap` 11 passed, `env` 24 passed | ✅ |
| GATE-02 | failing step → exit ≠ 0 + `FAIL [infra:<passo>] <o que fazer>` | `V:18` `fail()` prints `FAIL [%s] %s` + `exit 1`; every infra step calls `fail infra:<step> "<action>"` (`V:68,74,76,78,82,87,91,96,109,118,125,131,136,146,152,165`) | ✅ |
| GATE-03 | Docker down → same message as `full` | `V:61` and `V:188` both call `require_docker` → `FAIL [docker] Docker não está rodando…` | ✅ |
| GATE-04 | AGENTS.md, HARNESS.md, README.md document the `infra` gate, `infra/terraform`, first deploy | `AGENTS.md:20` (infra/terraform), `:22` (aws-setup.md first deploy), `:37` (gate); `HARNESS.md:30-41` (gate section, roots, `docs/aws-setup.md`); `README.md:156-157` (terraform), `:164` (first deploy), `:171` (gate) | ✅ (doc) |

### P1: Configuração sem valores no repositório

| Req | Spec-defined outcome | `file:line` + assertion | Result |
| --- | -------------------- | ----------------------- | ------ |
| CFG-01 | versioned `appsettings*.json`: `""` under `ConnectionStrings` and for keys ending in the 6 suffixes | `AT:45-55` scans `git ls-files *appsettings*.json` → 0 violations; the 4 tracked files were read and every matching key is `""` | ✅ |
| CFG-02 | violation → `quick` fails naming the file + key path | `AT:10-23` one `InlineData` per rule (`ConnectionStrings:Gateway`, `ConnectionStrings:Outra`, each of the 6 suffixes) → `Assert.Single` + exact message `"src/X/appsettings.json: {keyPath} precisa ser \"\" …"`; negative case `AT:27-41` | ✅ (M1 killed) |
| CFG-03 | README: run locally with values from a `git stash` applied only to the working tree | `README.md:45-69` (stash once, `git stash apply stash^{/appsettings-local}`, `git checkout --` before committing) | ✅ (doc) |

**Status**: ❌ 1 gap (TFB-06) · ⚠️ 3 precision/drift flags (TFD-03, TFD-05, CD-06) · 64/68 fully matched

---

## Edge Cases

- [x] `migrate` with an existing topic that has a different partition count → kept, warning logged: `IT/KafkaTopicProvisionerTests.cs:79-80`
- [x] CD while the environment is `down` → migrate fails (CD-05), documented in `docs/aws-setup.md:130-132`
- [x] Fork PR → CI has no secrets (`ci.yml` uses no `secrets.*`; `persist-credentials: false`); CD does not run (`ci.yml:62` push + main only; trust `sub` pinned, TFB-05)

---

## Discrimination Sensor

Expanded tier, because the changes touch security and cost invariants. Scratch: `git worktree add --detach <scratchpad>/verifier-wt feat/fase-3` (the branch is checked out in the real tree, so `--detach` was needed). Each mutant was applied with `sed`/`python`, the covering check ran, then `git checkout -- .` restored the file and `git status --porcelain` was confirmed empty in the worktree. Colima does not share `/private/tmp` into its VM, so Terraform and actionlint ran on a `tar` copy piped into the same pinned images (`hashicorp/terraform:1.17.3`, `rhysd/actionlint:1.7.12`). The baseline in that setup matched the real gate (env 24, bootstrap 11). Image checks re-ran `V:117-136` against `docker build` of the mutated Dockerfile (temporary `:mutant` tags, removed afterwards). The aws-env checks re-ran the `V:100-112` stub logic. No `git stash` was used. Real tree: `git status --porcelain` was empty before and after `git worktree remove --force`; the `appsettings-local` stash still exists.

| # | File:line | Mutation | Check run | Killed? |
| - | --------- | -------- | --------- | ------- |
| M1 | `tests/ArchitectureTests/AppSettingsTests.cs:85` | Drop `BaseUrl` from `ForbiddenSuffixes` | ArchitectureTests `~AppSettings` | ✅ Killed (`Acquirer:BaseUrl` case) |
| M2 | `src/Gateway.Host/MigrateCommand.cs:32` | `catch` returns `0` | IT `MigrateModeTests` | ✅ Killed (Postgres + Kafka unreachable) |
| M3 | `src/BuildingBlocks/BuildingBlocks.Messaging/Topics/KafkaTopicProvisioner.cs:71` | `NumPartitions = Partitions - 1` | IT `Hosting` | ✅ Killed (3 tests) |
| M4 | `infra/terraform/env/rds.tf:29` | `publicly_accessible = true` | `terraform test` env | ✅ Killed (TFD-02) |
| M5 | `infra/terraform/env/host.tf:12,17` | `Admin__ApiKey` moved from `secrets` to `environment` | `terraform test` env | ✅ Killed (TFC-04 ×2) |
| M6 | `infra/terraform/bootstrap/github_oidc.tf:28-31` | `sub` → `StringLike "repo:<repo>:*"` | `terraform test` bootstrap | ✅ Killed (TFB-05) |
| M7 | `infra/terraform/env/security_groups.tf:14` | ALB ingress `for_each = ["0.0.0.0/0"]` (ignores `allowed_cidrs`) | `terraform test` env | ✅ Killed (TFC-03) |
| M8 | `infra/terraform/bootstrap/budget.tf:5` | ACTUAL threshold 80 → 90 | `terraform test` bootstrap | ✅ Killed (ACC-02) |
| M9 | `src/Acquirer.Simulator/Dockerfile:18` | `USER root` | hadolint + `V:128-131` | ✅ Killed (`FAIL [infra:user]`, hadolint also fails) |
| M10 | `src/Gateway.Host/Dockerfile:27` | runtime `FROM sdk:10.0.402` | `V:134-136` | ✅ Killed (`FAIL [infra:size]`, 393.6 MB) |
| M11 | `infra/terraform/bootstrap/github_oidc.tf` (+5 lines) | `aws_iam_role_policy_attachment` of `arn:aws:iam::aws:policy/AdministratorAccess` to `aws_iam_role.deploy` | `terraform test` bootstrap | ❌ **Survived** (11 passed, 0 failed) → Fix 1 |
| M12 | `docker-compose.yml:26,50` | Kafka bumped to `4.5.0` in compose only (env keeps 4.4.0, drift) | `terraform test` env | ❌ **Survived** (24 passed) → Fix 2 |
| M13 | `infra/terraform/env/ecs_cluster.tf:89` | `GetSecretValue` on `Resource = "*"` | `terraform test` env | ✅ Killed (TFC-05) |
| M14 | `scripts/aws-env.sh:12` | `terraform output` called before the argument check | `V:100-112` logic | ✅ Killed (stub called) |
| M15 | `scripts/aws-env.sh:12` | usage exits `1` instead of `2` | `V:100-112` logic | ✅ Killed (code=1) |
| M16 | `.github/workflows/deploy.yml:36` | static `aws-access-key-id`/`aws-secret-access-key` from secrets | `V:95-97` grep | ✅ Killed (`FAIL [infra:access-key]`) |
| M17 | `.github/workflows/ci.yml:62` | `vars.AWS_DEPLOY_ROLE_ARN != ''` guard removed | actionlint | ⚪ Survived, accepted: the spec's Independent Test for CD says "a lógica de skip … conferida no arquivo" (structural, verified above). Optional hardening in Fix 4 |

**Sensor depth**: expanded (17 mutations across C#, Terraform, Dockerfiles, shell and workflows)
**Result**: 14/17 killed; M11 and M12 survived and are fix tasks; M17 is accepted by the spec → reprovado ❌

---

## Code Quality

| Principle | Status |
| --------- | ------ |
| Minimum code | ✅ |
| Surgical changes | ✅ (one documented unrelated deletion: fase-2 `tasks.md`) |
| No scope creep | ✅ |
| Matches patterns | ✅ (`IDatabaseMigrator` mirrors `MigrateOnStartup`; topics registered at each module's registration point) |
| Spec-anchored outcome check | ⚠️ 64/68; TFB-06 gap, TFD-03/05 drift, CD-06 precision |
| Per-layer Coverage Expectation met | ⚠️ Terraform: one `assert` per AC clause, except the TFB-06 `AdministratorAccess` clause, which only checks the role's inline attribute |
| Every test maps to a spec requirement | ✅ every `run`/`assert` carries its AC id in `error_message`; C# tests carry `// CFG-…`, `// MIG-…` |
| Documented guidelines followed: `rules/testing.md`, `rules/architecture.md`, `HARNESS.md`, `AGENTS.md` | ✅ |
| `SPEC_DEVIATION` | `src/Gateway.Host/Dockerfile:30-32`, `src/Acquirer.Simulator/Dockerfile:16-18`: `USER 1654` instead of `USER app` (hadolint DL3066). Accepted: 1654 is the base image's `app` UID, and IMG-02 is still met and enforced (M9 killed) |

---

## Repository Rules

- No commit in range has `Co-Authored-By` or AI attribution (`git log --format=%B main..feat/fase-3`, grep `co-authored-by|generated with|claude|anthropic` → 0); author and committer = repository owner.
- No committed `appsettings*.json` has filled values: the 4 tracked files were read; the only appsettings diff in range (`aa68a35`) adds `""` values.
- Nothing pushed: `feat/fase-3` has no upstream (`git rev-parse feat/fase-3@{upstream}` → "no upstream configured"; `origin/feat/fase-3` does not exist).

---

## Gate Check

- **quick**: `scripts/verify.sh quick` → exit 0, 61 tests (Simulator 15, Architecture 27, Payments.Domain 16, Processing.Domain 3), 0 failed, 0 skipped
- **full**: `scripts/verify.sh full` → exit 0, 200 tests (61 + IntegrationTests 139), 0 failed, 0 skipped
- **infra**: `scripts/verify.sh infra` → exit 0 (`PASS verify infra`); terraform test bootstrap 11 passed, env 24 passed; tflint, shellcheck, actionlint, access-key grep, aws-env usage, hadolint ×2, build/user/size ×2, both smokes green
- **Test count before feature** (fase-2 validation): 179 → **after**: 200 → **delta** +21 (ArchitectureTests +10, IntegrationTests +11), plus 35 new `terraform test` runs. No tests removed or weakened.

---

## Fix Plans

### Fix 1: TFB-06 does not detect `AdministratorAccess` attached outside the role resource (Major, security)

- **Root cause**: `BT/github_oidc.tftest.hcl:76-77` checks only `aws_iam_role.deploy.managed_policy_arns`. A `aws_iam_role_policy_attachment` (or `aws_iam_policy_attachment`) that grants `AdministratorAccess` to `gateway-deploy` passes the suite (M11).
- **Fix task**: (a) Assert at the configuration level that no `aws_iam_role_policy_attachment`/`aws_iam_policy_attachment` resource and no `AdministratorAccess` string appears in the bootstrap root. The existing TFB-08 `fileset`+`regex` pattern works here. Optionally, (b) declare `aws_iam_role_policy_attachments_exclusive` with an empty `policy_arns` for the deploy role, so apply also removes out-of-band attachments, and assert `policy_arns` is empty.
- **Verify**: re-run M11 → `terraform test` bootstrap fails with a TFB-06 message.

### Fix 2: TFD-03/TFD-05 "same version as `docker-compose.yml`" is hardcoded (Minor)

- **Root cause**: `ET/data.tftest.hcl:113,165` compare the image to the literals `apache/kafka:4.4.0` / `redis:7.4.8`. A compose bump without a matching env change goes unnoticed (M12).
- **Fix task**: read `file("${path.module}/../../../docker-compose.yml")`, extract the `apache/kafka:`/`redis:` tags with `regex`, and assert equality with the task definition image.
- **Verify**: re-run M12 → env test fails with TFD-03.

### Fix 3: CD-06 accepts non-200 success codes (Minor)

- **Root cause**: `deploy.yml:94` `curl -fsS` succeeds on any status below 400.
- **Fix task**: `code="$(curl -sS -o /dev/null -w '%{http_code}' "$alb_url/health" || true)"; [[ "$code" == 200 ]]`.
- **Verify**: actionlint + shellcheck green; read the step.

### Fix 4 (optional hardening, non-blocking)

- Add a `V` grep that requires `vars.AWS_DEPLOY_ROLE_ARN != ''` on the `deploy` job's `if:` (M17).
- `terraform test` reports "Success! 0 passed" and exits 0 when the repository bind mount is empty (seen when running from a path Colima does not share). The gate's shellcheck step would still fail in that case, but the Terraform steps pass vacuously. Consider failing `infra:terraform-test` when the passed count is 0.

---

## Requirement Traceability Update

| Requirement | Previous Status | New Status |
| ----------- | --------------- | ---------- |
| TFB-06 | Done | ❌ Needs Fix (Fix 1) |
| TFD-03, TFD-05 | Done | ⚠️ Needs Fix (Fix 2) |
| CD-06 | Done | ⚠️ Needs Fix (Fix 3) |
| All other 64 | Done | ✅ Verified |

---

## Summary

**Overall**: ❌ Not Ready (one blocking security-sensor gap, two minor fixes)

**Spec-anchored check**: 64/68 matched; 1 gap (TFB-06), 3 precision/drift flags (TFD-03, TFD-05, CD-06)
**Sensor**: 14/17 killed (M11, M12 survived; M17 accepted by spec)
**Gate**: quick 61 passed, full 200 passed, infra PASS

**What works**: appsettings sensor (CFG), `migrate` mode with real-process integration tests (MIG-01..05), images (non-root, size, smokes), Terraform tests for network, data and compute with value-level assertions, the OIDC trust policy, ALB CIDR restriction, secrets via `secrets` only, CI/CD structure and SHA pins, and the ops script usage guard.

**Next steps**: route Fix 1 (blocking), then Fix 2 and Fix 3, to an implementer; re-verify (iteration 1 of 3).
