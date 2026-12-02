# Cluster, log groups e execution role das tasks Fargate. Todas as tasks rodam em ARM64 (Graviton) nas subnets
# públicas com IP público (sem NAT).
resource "aws_ecs_cluster" "this" {
  name = local.name

  setting {
    name  = "containerInsights"
    value = "disabled"
  }
}

locals {
  ecs_services = ["kafka", "redis"]

  # logConfiguration de cada container: um log group por serviço.
  log_configuration = {
    for s in local.ecs_services : s => {
      logDriver = "awslogs"
      options = {
        awslogs-group         = aws_cloudwatch_log_group.service[s].name
        awslogs-region        = var.region
        awslogs-stream-prefix = s
      }
    }
  }

  task_network = {
    subnets          = [for s in aws_subnet.public : s.id]
    assign_public_ip = true
  }
}

# TFC-07: um log group por serviço, 7 dias de retenção.
resource "aws_cloudwatch_log_group" "service" {
  for_each = toset(local.ecs_services)

  name              = "/ecs/${local.name}/${each.key}"
  retention_in_days = 7
}

# Usada pelo agente do ECS para puxar imagem, escrever logs e ler segredos. Path /gateway/: é o único que o papel
# gateway-deploy pode criar e passar ao ECS.
resource "aws_iam_role" "task_execution" {
  name = "${local.name}-task-execution"
  path = "/gateway/"

  assume_role_policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{
      Effect    = "Allow"
      Principal = { Service = "ecs-tasks.amazonaws.com" }
      Action    = "sts:AssumeRole"
    }]
  })
}

resource "aws_iam_role_policy" "task_execution" {
  name = "${local.name}-task-execution"
  role = aws_iam_role.task_execution.id

  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [
      {
        Sid      = "Logs"
        Effect   = "Allow"
        Action   = ["logs:CreateLogStream", "logs:PutLogEvents"]
        Resource = [for g in aws_cloudwatch_log_group.service : "${g.arn}:*"]
      },
    ]
  })
}
