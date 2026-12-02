# Redis só para lock e cache da idempotência (AD-006): a API funciona sem ele, então roda sem persistência.
resource "aws_ecs_task_definition" "redis" {
  family                   = "${local.name}-redis"
  requires_compatibilities = ["FARGATE"]
  network_mode             = "awsvpc"
  cpu                      = "256"
  memory                   = "512"
  execution_role_arn       = aws_iam_role.task_execution.arn

  runtime_platform {
    cpu_architecture        = "ARM64"
    operating_system_family = "LINUX"
  }

  container_definitions = jsonencode([{
    name             = "redis"
    image            = "redis:7.4.8"
    essential        = true
    portMappings     = [{ containerPort = 6379, protocol = "tcp" }]
    logConfiguration = local.log_configuration["redis"]
  }])
}

resource "aws_ecs_service" "redis" {
  name            = "redis"
  cluster         = aws_ecs_cluster.this.id
  task_definition = aws_ecs_task_definition.redis.arn
  desired_count   = var.desired_count
  launch_type     = "FARGATE"

  deployment_minimum_healthy_percent = 0
  deployment_maximum_percent         = 100

  network_configuration {
    subnets          = local.task_network.subnets
    security_groups  = [aws_security_group.this["redis"].id]
    assign_public_ip = local.task_network.assign_public_ip
  }

  service_registries {
    registry_arn = aws_service_discovery_service.this["redis"].arn
  }
}
