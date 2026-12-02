output "alb_url" {
  description = "URL pública da API (TFC-09)."
  value       = "http://${aws_lb.this.dns_name}"
}

# Usados por scripts/aws-migrate.sh e scripts/aws-env.sh (terraform output -json).
output "cluster_name" {
  description = "Nome do cluster ECS."
  value       = aws_ecs_cluster.this.name
}

output "migrate_task_definition" {
  description = "ARN (com revisão) da task definition gateway-migrate, para aws ecs run-task."
  value       = aws_ecs_task_definition.migrate.arn
}

output "task_subnet_ids" {
  description = "Subnets públicas onde a task de migrate roda (com IP público)."
  value       = [for s in aws_subnet.public : s.id]
}

output "migrate_security_group_id" {
  description = "Security group da task de migrate (o RDS e o Kafka aceitam conexões dele)."
  value       = aws_security_group.this["migrate"].id
}

output "db_instance_id" {
  description = "Identificador da instância RDS (para aws rds stop/start-db-instance)."
  value       = aws_db_instance.this.identifier
}

output "service_names" {
  description = "Nome de cada serviço ECS do cluster, por papel."
  value = {
    kafka     = aws_ecs_service.kafka.name
    redis     = aws_ecs_service.redis.name
    simulator = aws_ecs_service.simulator.name
    host      = aws_ecs_service.host.name
  }
}
