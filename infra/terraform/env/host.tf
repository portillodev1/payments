# Gateway.Host atrás do ALB (TFC-01, TFC-04, TFC-06). Segredos só pelo campo "secrets"; o resto da configuração
# por variáveis de ambiente. Migrations não rodam no startup: a task gateway-migrate faz isso antes do deploy.
locals {
  host_image = "${var.ecr_registry}/gateway-host:${var.image_tag}"

  host_environment = [for k, v in {
    Database__MigrateOnStartup = "false"
    Modules__Enabled__0        = "Payments"
    Modules__Enabled__1        = "Processing"
    Kafka__BootstrapServers    = "kafka.${local.namespace}:9092"
    Redis__ConnectionString    = "redis.${local.namespace}:6379"
    Acquirer__BaseUrl          = "http://simulator.${local.namespace}:8080"
  } : { name = k, value = v }]

  host_secrets = [
    { name = "ConnectionStrings__Gateway", valueFrom = aws_secretsmanager_secret.connection_string.arn },
    { name = "Admin__ApiKey", valueFrom = aws_secretsmanager_secret.admin_api_key.arn },
  ]
}

resource "aws_ecs_task_definition" "host" {
  family                   = "${local.name}-host"
  requires_compatibilities = ["FARGATE"]
  network_mode             = "awsvpc"
  cpu                      = "512"
  memory                   = "1024"
  execution_role_arn       = aws_iam_role.task_execution.arn
  task_role_arn            = aws_iam_role.task.arn

  runtime_platform {
    cpu_architecture        = "ARM64"
    operating_system_family = "LINUX"
  }

  container_definitions = jsonencode([{
    name             = "host"
    image            = local.host_image
    essential        = true
    portMappings     = [{ containerPort = 8080, protocol = "tcp" }]
    environment      = local.host_environment
    secrets          = local.host_secrets
    logConfiguration = local.log_configuration["host"]
  }])
}

resource "aws_ecs_service" "host" {
  name            = "host"
  cluster         = aws_ecs_cluster.this.id
  task_definition = aws_ecs_task_definition.host.arn
  desired_count   = var.desired_count
  launch_type     = "FARGATE"

  health_check_grace_period_seconds = 60

  network_configuration {
    subnets          = local.task_network.subnets
    security_groups  = [aws_security_group.this["host"].id]
    assign_public_ip = local.task_network.assign_public_ip
  }

  load_balancer {
    target_group_arn = aws_lb_target_group.host.arn
    container_name   = "host"
    container_port   = 8080
  }

  depends_on = [aws_lb_listener.http]
}
