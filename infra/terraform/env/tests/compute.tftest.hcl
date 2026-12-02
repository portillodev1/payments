# TFC-01..09 e MIG-06 com providers mockados. "apply" no mock gera os ids e ARNs que policies, regras e task
# definitions referenciam (nada vai para a AWS).
mock_provider "aws" {
  # O provider valida o formato dos ARNs que recebe; o mock gera texto aleatório, então os ARNs referenciados
  # ganham um valor fixo e válido.
  mock_resource "aws_iam_role" {
    defaults = {
      arn = "arn:aws:iam::123456789012:role/gateway/mock"
    }
  }

  mock_resource "aws_service_discovery_service" {
    defaults = {
      arn = "arn:aws:servicediscovery:us-east-1:123456789012:service/srv-mock"
    }
  }
}

mock_provider "random" {}

# ARNs distintos para o teste distinguir cada segredo e o registro do Simulator.
override_resource {
  target = aws_secretsmanager_secret.connection_string
  values = {
    arn = "arn:aws:secretsmanager:us-east-1:123456789012:secret:gateway/demo/connection-string-AbCdEf"
  }
}

override_resource {
  target = aws_secretsmanager_secret.admin_api_key
  values = {
    arn = "arn:aws:secretsmanager:us-east-1:123456789012:secret:gateway/demo/admin-api-key-GhIjKl"
  }
}

override_resource {
  target = aws_service_discovery_service.this["simulator"]
  values = {
    arn = "arn:aws:servicediscovery:us-east-1:123456789012:service/srv-simulator"
  }
}

variables {
  ecr_registry = "123456789012.dkr.ecr.us-east-1.amazonaws.com"
  image_tag    = "3f2a9c1"
}

run "execution_role_le_so_os_dois_segredos" {
  command = apply

  assert {
    condition     = length([for s in jsondecode(aws_iam_role_policy.task_execution.policy).Statement : s if anytrue([for a in flatten([s.Action]) : startswith(a, "secretsmanager:")])]) == 1
    error_message = "TFC-05: só um statement da execution role pode tocar o Secrets Manager."
  }

  assert {
    condition = one([for s in jsondecode(aws_iam_role_policy.task_execution.policy).Statement : flatten([s.Action])
    if anytrue([for a in flatten([s.Action]) : startswith(a, "secretsmanager:")])]) == ["secretsmanager:GetSecretValue"]
    error_message = "TFC-05: a execution role só pode ter secretsmanager:GetSecretValue."
  }

  assert {
    condition = toset(one([for s in jsondecode(aws_iam_role_policy.task_execution.policy).Statement : flatten([s.Resource])
      if anytrue([for a in flatten([s.Action]) : startswith(a, "secretsmanager:")])])) == toset([
      "arn:aws:secretsmanager:us-east-1:123456789012:secret:gateway/demo/connection-string-AbCdEf",
      "arn:aws:secretsmanager:us-east-1:123456789012:secret:gateway/demo/admin-api-key-GhIjKl",
    ])
    error_message = "TFC-05: GetSecretValue só pode valer para os ARNs da connection string e da admin key."
  }

  assert {
    condition     = aws_iam_role.task_execution.path == "/gateway/" && aws_iam_role_policy.task_execution.role == aws_iam_role.task_execution.id
    error_message = "TFC-05: a policy precisa estar na execution role, com path /gateway/ (o único que o papel de deploy cria)."
  }
}

run "simulator_alcancavel_pelo_host_e_sem_entrada_publica" {
  command = apply

  assert {
    condition = (aws_service_discovery_service.this["simulator"].name == "simulator"
    && one(aws_ecs_service.simulator.service_registries).registry_arn == "arn:aws:servicediscovery:us-east-1:123456789012:service/srv-simulator")
    error_message = "TFC-08: o Simulator precisa estar registrado no Cloud Map como simulator.gateway.local."
  }

  assert {
    condition     = jsondecode(aws_ecs_task_definition.simulator.container_definitions)[0].portMappings[0].containerPort == 8080
    error_message = "TFC-08: o Simulator precisa escutar na porta 8080."
  }

  assert {
    condition = [for r in aws_vpc_security_group_ingress_rule.internal : r.referenced_security_group_id
    if r.security_group_id == aws_security_group.this["simulator"].id] == [aws_security_group.this["host"].id]
    error_message = "TFC-08: o Simulator só pode aceitar do security group do Host."
  }

  assert {
    condition = alltrue([for r in aws_vpc_security_group_ingress_rule.internal :
    r.from_port == 8080 && r.to_port == 8080 && r.ip_protocol == "tcp" if r.security_group_id == aws_security_group.this["simulator"].id])
    error_message = "TFC-08: a entrada do Simulator precisa ser só tcp 8080."
  }

  assert {
    condition     = length(aws_ecs_service.simulator.load_balancer) == 0 && one(aws_ecs_service.simulator.network_configuration).security_groups == toset([aws_security_group.this["simulator"].id])
    error_message = "TFC-08: o Simulator não pode ficar atrás de load balancer nem usar outro security group."
  }
}

run "simulator_com_log_group_proprio_de_7_dias" {
  command = apply

  assert {
    condition     = aws_cloudwatch_log_group.service["simulator"].retention_in_days == 7
    error_message = "TFC-07: o log group do Simulator precisa reter 7 dias."
  }

  assert {
    condition     = jsondecode(aws_ecs_task_definition.simulator.container_definitions)[0].logConfiguration.options.awslogs-group == aws_cloudwatch_log_group.service["simulator"].name
    error_message = "TFC-07: o Simulator precisa mandar logs para o próprio log group."
  }
}
