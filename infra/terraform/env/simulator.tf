# Adquirente falso (TFC-08): só o Host chama, em http://simulator.gateway.local:8080. Sem load balancer nem entrada
# pública.
resource "aws_ecs_task_definition" "simulator" {
  family                   = "${local.name}-simulator"
  requires_compatibilities = ["FARGATE"]
  network_mode             = "awsvpc"
  cpu                      = "256"
  memory                   = "512"
  execution_role_arn       = aws_iam_role.task_execution.arn
  task_role_arn            = aws_iam_role.task.arn

  runtime_platform {
    cpu_architecture        = "ARM64"
    operating_system_family = "LINUX"
  }

  container_definitions = jsonencode([{
    name             = "simulator"
    image            = "${var.ecr_registry}/acquirer-simulator:${var.image_tag}"
    essential        = true
    portMappings     = [{ containerPort = 8080, protocol = "tcp" }]
    logConfiguration = local.log_configuration["simulator"]
  }])
}

resource "aws_ecs_service" "simulator" {
  name            = "simulator"
  cluster         = aws_ecs_cluster.this.id
  task_definition = aws_ecs_task_definition.simulator.arn
  desired_count   = var.desired_count
  launch_type     = "FARGATE"

  network_configuration {
    subnets          = local.task_network.subnets
    security_groups  = [aws_security_group.this["simulator"].id]
    assign_public_ip = local.task_network.assign_public_ip
  }

  service_registries {
    registry_arn = aws_service_discovery_service.this["simulator"].arn
  }
}
