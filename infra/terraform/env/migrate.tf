# Task avulsa (MIG-06): mesma imagem e configuração do Host, com o comando "migrate". Aplica as migrations e cria os
# tópicos Kafka que faltam, depois sai. O CD (scripts/aws-migrate.sh) roda antes de esperar os serviços ficarem
# estáveis; não é um serviço ECS.
resource "aws_ecs_task_definition" "migrate" {
  family                   = "gateway-migrate"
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
    name             = "migrate"
    image            = local.host_image
    essential        = true
    command          = ["migrate"]
    environment      = local.host_environment
    secrets          = local.host_secrets
    logConfiguration = local.log_configuration["migrate"]
  }])
}
