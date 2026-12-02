#!/usr/bin/env bash
# Liga, desliga e mostra o ambiente demo na AWS (OPS-01..05).
# Uso: scripts/aws-env.sh up|down|status
#   down:   desired_count 0 em todos os serviços ECS e para o RDS (o ALB continua cobrando).
#   up:     inicia o RDS, sobe Kafka e Redis, roda scripts/aws-migrate.sh e sobe Simulator e Host.
#   status: desired/running de cada serviço, estado do RDS e URL do ALB.
# up e down são idempotentes: valores absolutos no ECS e o RDS só recebe start/stop quando precisa.
# Pré-requisitos: aws CLI com credencial, terraform, jq e a raiz infra/terraform/env inicializada com o backend remoto.
set -euo pipefail
cd "$(dirname "$0")/.." || exit 1

usage() { echo "uso: scripts/aws-env.sh up|down|status" >&2; exit 2; }
# Validação antes de qualquer chamada a aws/terraform (OPS-05).
[[ $# -eq 1 ]] || usage
mode="$1"
case "$mode" in up | down | status) ;; *) usage ;; esac

fail() { printf 'FAIL [aws-env:%s] %s\n' "$mode" "$1" >&2; exit 1; }
step() { printf '==> %s\n' "$1"; }

outputs="$(terraform -chdir=infra/terraform/env output -json)" \
  || fail "não consegui ler os outputs do Terraform; rode o init da raiz env com o backend remoto."
out() { jq -r "$1 // empty" <<<"$outputs"; }

cluster="$(out .cluster_name.value)"
db="$(out .db_instance_id.value)"
alb_url="$(out .alb_url.value)"
kafka="$(out .service_names.value.kafka)"
redis="$(out .service_names.value.redis)"
simulator="$(out .service_names.value.simulator)"
host="$(out .service_names.value.host)"
[[ -n "$cluster" && -n "$db" && -n "$kafka" && -n "$redis" && -n "$simulator" && -n "$host" ]] \
  || fail "outputs do env ausentes; o ambiente já foi aplicado (terraform apply)?"

db_status() {
  aws rds describe-db-instances --db-instance-identifier "$db" \
    --query 'DBInstances[0].DBInstanceStatus' --output text
}

# Espera o RDS chegar a um estado (o waiter do CLI só cobre 'available').
wait_db_status() {
  local expected="$1"
  for _ in $(seq 1 120); do
    [[ "$(db_status)" == "$expected" ]] && return 0
    sleep 15
  done
  fail "o RDS $db não chegou a '$expected' em 30 min."
}

scale() {
  local count="$1"; shift
  for service in "$@"; do
    aws ecs update-service --cluster "$cluster" --service "$service" --desired-count "$count" >/dev/null
    echo "$service: desired_count=$count"
  done
}

wait_stable() {
  aws ecs wait services-stable --cluster "$cluster" --services "$@" \
    || fail "os serviços $* não estabilizaram; veja os eventos do serviço no console do ECS."
}

case "$mode" in
  down)
    step "serviços ECS → 0"
    scale 0 "$host" "$simulator" "$kafka" "$redis"

    step "RDS $db"
    case "$(db_status)" in
      stopped | stopping) echo "RDS já parado ou parando" ;;
      available) aws rds stop-db-instance --db-instance-identifier "$db" >/dev/null && echo "RDS parando" ;;
      *)
        aws rds wait db-instance-available --db-instance-identifier "$db"
        aws rds stop-db-instance --db-instance-identifier "$db" >/dev/null && echo "RDS parando"
        ;;
    esac
    echo "Ambiente desligado. O ALB continua cobrando; a AWS religa o RDS sozinha depois de 7 dias parado."
    ;;

  up)
    step "RDS $db"
    case "$(db_status)" in
      stopping) wait_db_status stopped; aws rds start-db-instance --db-instance-identifier "$db" >/dev/null ;;
      stopped) aws rds start-db-instance --db-instance-identifier "$db" >/dev/null ;;
    esac
    aws rds wait db-instance-available --db-instance-identifier "$db" \
      || fail "o RDS $db não ficou 'available'."
    echo "RDS available"

    step "Kafka e Redis → 1"
    scale 1 "$kafka" "$redis"
    wait_stable "$kafka" "$redis"

    step "migrate (migrations + tópicos; o Kafka é efêmero)"
    scripts/aws-migrate.sh

    step "Simulator e Host → 1"
    scale 1 "$simulator" "$host"
    wait_stable "$simulator" "$host"
    echo "Ambiente ligado: $alb_url"
    ;;

  status)
    aws ecs describe-services --cluster "$cluster" --services "$kafka" "$redis" "$simulator" "$host" \
      --query 'services[].{servico:serviceName,desired:desiredCount,running:runningCount}' --output table
    echo "RDS $db: $(db_status)"
    echo "ALB: $alb_url"
    ;;
esac
