#!/usr/bin/env bash
# Roda a task avulsa gateway-migrate no ECS (migrations + tópicos Kafka) e espera ela terminar.
# Usado pelo CD (CD-04/CD-05) e pelo 'scripts/aws-env.sh up' (OPS-02).
# Pré-requisitos: aws CLI com credencial, terraform, jq e a raiz infra/terraform/env inicializada com o backend remoto
# (terraform -chdir=infra/terraform/env init -backend-config=bucket=<state_bucket>).
# Sai com 0 só se o container 'migrate' terminar com código 0.
set -euo pipefail
cd "$(dirname "$0")/.." || exit 1

fail() { printf 'FAIL [aws-migrate] %s\n' "$1" >&2; exit 1; }

outputs="$(terraform -chdir=infra/terraform/env output -json)" \
  || fail "não consegui ler os outputs do Terraform; rode o init da raiz env com o backend remoto."
out() { jq -r "$1 // empty" <<<"$outputs"; }

cluster="$(out .cluster_name.value)"
task_definition="$(out .migrate_task_definition.value)"
subnets="$(out '.task_subnet_ids.value | join(",")')"
security_group="$(out .migrate_security_group_id.value)"
[[ -n "$cluster" && -n "$task_definition" && -n "$subnets" && -n "$security_group" ]] \
  || fail "outputs do env ausentes; o ambiente já foi aplicado (terraform apply)?"

echo "==> run-task $task_definition"
task_arn="$(aws ecs run-task --cluster "$cluster" --task-definition "$task_definition" --launch-type FARGATE \
  --started-by gateway-migrate \
  --network-configuration "awsvpcConfiguration={subnets=[$subnets],securityGroups=[$security_group],assignPublicIp=ENABLED}" \
  --query 'tasks[0].taskArn' --output text)"
[[ -n "$task_arn" && "$task_arn" != "None" ]] \
  || fail "o ECS não iniciou a task de migrate; veja 'failures' em 'aws ecs run-task'."

echo "==> esperando $task_arn parar"
aws ecs wait tasks-stopped --cluster "$cluster" --tasks "$task_arn" \
  || fail "a task de migrate não parou dentro do tempo do waiter; confira no console do ECS."

result="$(aws ecs describe-tasks --cluster "$cluster" --tasks "$task_arn" \
  --query "tasks[0].[containers[?name=='migrate'].exitCode | [0], stoppedReason]" --output text)"
exit_code="${result%%$'\t'*}"
reason="${result#*$'\t'}"

[[ "$exit_code" == "0" ]] \
  || fail "o migrate saiu com código '${exit_code}' (${reason}); veja o log group /ecs/gateway-demo/migrate."
echo "migrate concluído (exit 0)"
