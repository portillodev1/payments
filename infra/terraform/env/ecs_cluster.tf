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
  ecs_services = ["kafka", "redis", "simulator", "host", "migrate"]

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

  ecr_account_id = split(".", var.ecr_registry)[0]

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
      {
        Sid      = "EcrLogin"
        Effect   = "Allow"
        Action   = ["ecr:GetAuthorizationToken"]
        Resource = "*"
      },
      {
        Sid      = "EcrPull"
        Effect   = "Allow"
        Action   = ["ecr:BatchCheckLayerAvailability", "ecr:BatchGetImage", "ecr:GetDownloadUrlForLayer"]
        Resource = [for repo in ["gateway-host", "acquirer-simulator"] : "arn:aws:ecr:${var.region}:${local.ecr_account_id}:repository/${repo}"]
      },
      {
        # TFC-05: só os dois segredos do ambiente.
        Sid      = "AppSecrets"
        Effect   = "Allow"
        Action   = ["secretsmanager:GetSecretValue"]
        Resource = [aws_secretsmanager_secret.connection_string.arn, aws_secretsmanager_secret.admin_api_key.arn]
      },
    ]
  })
}

# Papel da aplicação dentro do container. O gateway não chama nenhuma API da AWS, então não tem permissão alguma.
resource "aws_iam_role" "task" {
  name = "${local.name}-task"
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
