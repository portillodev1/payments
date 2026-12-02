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

  mock_resource "aws_lb" {
    defaults = {
      arn = "arn:aws:elasticloadbalancing:us-east-1:123456789012:loadbalancer/app/gateway-demo/50dc6c495c0c9188"
    }
  }

  mock_resource "aws_lb_target_group" {
    defaults = {
      arn = "arn:aws:elasticloadbalancing:us-east-1:123456789012:targetgroup/gateway-demo-host/73e2d6bc24d8a067"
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

override_resource {
  target = aws_lb.this
  values = {
    arn      = "arn:aws:elasticloadbalancing:us-east-1:123456789012:loadbalancer/app/gateway-demo/50dc6c495c0c9188"
    dns_name = "gateway-demo-1234567890.us-east-1.elb.amazonaws.com"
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

run "cluster_com_host_e_simulator_em_fargate_na_tag_da_variavel" {
  command = apply

  assert {
    condition = alltrue([for svc in [aws_ecs_service.host, aws_ecs_service.simulator] :
    svc.launch_type == "FARGATE" && svc.cluster == aws_ecs_cluster.this.id])
    error_message = "TFC-01: Host e Simulator precisam rodar como serviços Fargate no cluster do ambiente."
  }

  assert {
    condition     = jsondecode(aws_ecs_task_definition.host.container_definitions)[0].image == "123456789012.dkr.ecr.us-east-1.amazonaws.com/gateway-host:3f2a9c1"
    error_message = "TFC-01: o Host precisa usar a imagem gateway-host do ECR na tag var.image_tag."
  }

  assert {
    condition     = jsondecode(aws_ecs_task_definition.simulator.container_definitions)[0].image == "123456789012.dkr.ecr.us-east-1.amazonaws.com/acquirer-simulator:3f2a9c1"
    error_message = "TFC-01: o Simulator precisa usar a imagem acquirer-simulator do ECR na tag var.image_tag."
  }
}

run "alb_publico_80_para_o_host_8080_com_health_check" {
  command = apply

  assert {
    condition     = aws_lb.this.internal == false && aws_lb.this.load_balancer_type == "application"
    error_message = "TFC-02: o ALB precisa ser público e do tipo application."
  }

  assert {
    condition = (aws_lb_listener.http.port == 80 && aws_lb_listener.http.protocol == "HTTP"
      && one(aws_lb_listener.http.default_action).type == "forward"
    && one(aws_lb_listener.http.default_action).target_group_arn == aws_lb_target_group.host.arn)
    error_message = "TFC-02: o listener HTTP 80 precisa encaminhar para o target group do Host."
  }

  assert {
    condition     = aws_lb_target_group.host.port == 8080 && aws_lb_target_group.host.protocol == "HTTP" && aws_lb_target_group.host.target_type == "ip"
    error_message = "TFC-02: o target group precisa apontar para a porta 8080 das tasks (target type ip)."
  }

  assert {
    condition     = one(aws_lb_target_group.host.health_check).path == "/health"
    error_message = "TFC-02: o health check precisa ser GET /health."
  }

  assert {
    condition = (one(aws_ecs_service.host.load_balancer).target_group_arn == aws_lb_target_group.host.arn
    && one(aws_ecs_service.host.load_balancer).container_name == "host" && one(aws_ecs_service.host.load_balancer).container_port == 8080)
    error_message = "TFC-02: o serviço do Host precisa registrar o container host:8080 no target group."
  }
}

run "alb_aceita_80_so_de_allowed_cidrs" {
  command = apply

  variables {
    allowed_cidrs = ["203.0.113.0/24", "198.51.100.7/32"]
  }

  assert {
    condition = (toset([for r in aws_vpc_security_group_ingress_rule.alb_http : r.cidr_ipv4]) == toset(["203.0.113.0/24", "198.51.100.7/32"])
    && alltrue([for r in aws_vpc_security_group_ingress_rule.alb_http : r.security_group_id == aws_security_group.this["alb"].id]))
    error_message = "TFC-03: o ALB só pode aceitar dos CIDRs de var.allowed_cidrs."
  }

  assert {
    condition     = alltrue([for r in aws_vpc_security_group_ingress_rule.alb_http : r.from_port == 80 && r.to_port == 80 && r.ip_protocol == "tcp"])
    error_message = "TFC-03: a entrada do ALB precisa ser só tcp 80."
  }

  assert {
    condition     = length([for r in aws_vpc_security_group_ingress_rule.internal : r if r.security_group_id == aws_security_group.this["alb"].id]) == 0
    error_message = "TFC-03: o ALB não pode ter outra regra de entrada além de allowed_cidrs."
  }

  assert {
    condition     = aws_lb.this.security_groups == toset([aws_security_group.this["alb"].id])
    error_message = "TFC-03: o ALB precisa usar só o security group alb."
  }
}

run "host_recebe_connection_string_e_admin_key_so_por_secrets" {
  command = apply

  assert {
    condition = ({ for s in jsondecode(aws_ecs_task_definition.host.container_definitions)[0].secrets : s.name => s.valueFrom } == {
      ConnectionStrings__Gateway = "arn:aws:secretsmanager:us-east-1:123456789012:secret:gateway/demo/connection-string-AbCdEf"
      Admin__ApiKey              = "arn:aws:secretsmanager:us-east-1:123456789012:secret:gateway/demo/admin-api-key-GhIjKl"
    })
    error_message = "TFC-04: ConnectionStrings__Gateway e Admin__ApiKey precisam vir dos ARNs do Secrets Manager no campo secrets."
  }

  assert {
    condition = length(setintersection(
      toset([for e in jsondecode(aws_ecs_task_definition.host.container_definitions)[0].environment : e.name]),
      toset(["ConnectionStrings__Gateway", "Admin__ApiKey"]),
    )) == 0
    error_message = "TFC-04: ConnectionStrings__Gateway e Admin__ApiKey não podem aparecer no campo environment."
  }
}

run "host_sem_migration_no_startup_e_com_os_dois_modulos" {
  command = apply

  assert {
    condition     = { for e in jsondecode(aws_ecs_task_definition.host.container_definitions)[0].environment : e.name => e.value }["Database__MigrateOnStartup"] == "false"
    error_message = "TFC-06: o Host precisa rodar com Database__MigrateOnStartup=false."
  }

  assert {
    condition     = { for e in jsondecode(aws_ecs_task_definition.host.container_definitions)[0].environment : e.name => e.value }["Modules__Enabled__0"] == "Payments"
    error_message = "TFC-06: Modules__Enabled__0 precisa ser Payments."
  }

  assert {
    condition     = { for e in jsondecode(aws_ecs_task_definition.host.container_definitions)[0].environment : e.name => e.value }["Modules__Enabled__1"] == "Processing"
    error_message = "TFC-06: Modules__Enabled__1 precisa ser Processing."
  }
}

run "host_chama_o_simulator_pelo_cloud_map" {
  command = apply

  assert {
    condition     = { for e in jsondecode(aws_ecs_task_definition.host.container_definitions)[0].environment : e.name => e.value }["Acquirer__BaseUrl"] == "http://simulator.gateway.local:8080"
    error_message = "TFC-08: o Host precisa chamar o Simulator em http://simulator.gateway.local:8080."
  }
}

run "url_do_alb_exposta_como_output" {
  command = apply

  assert {
    condition     = output.alb_url == "http://gateway-demo-1234567890.us-east-1.elb.amazonaws.com"
    error_message = "TFC-09: o output alb_url precisa ser http://<dns do ALB>."
  }
}

run "host_com_log_group_proprio_de_7_dias" {
  command = apply

  assert {
    condition     = aws_cloudwatch_log_group.service["host"].retention_in_days == 7
    error_message = "TFC-07: o log group do Host precisa reter 7 dias."
  }

  assert {
    condition     = jsondecode(aws_ecs_task_definition.host.container_definitions)[0].logConfiguration.options.awslogs-group == aws_cloudwatch_log_group.service["host"].name
    error_message = "TFC-07: o Host precisa mandar logs para o próprio log group."
  }
}

run "task_de_migrate_com_a_imagem_do_host_e_comando_migrate" {
  command = apply

  assert {
    condition     = aws_ecs_task_definition.migrate.family == "gateway-migrate"
    error_message = "MIG-06: a task definition precisa da família gateway-migrate."
  }

  assert {
    condition     = jsondecode(aws_ecs_task_definition.migrate.container_definitions)[0].command == ["migrate"]
    error_message = "MIG-06: o container precisa rodar o comando migrate."
  }

  assert {
    condition     = jsondecode(aws_ecs_task_definition.migrate.container_definitions)[0].image == jsondecode(aws_ecs_task_definition.host.container_definitions)[0].image
    error_message = "MIG-06: o migrate precisa usar a mesma imagem do Host."
  }

  assert {
    condition     = jsondecode(aws_ecs_task_definition.migrate.container_definitions)[0].secrets == jsondecode(aws_ecs_task_definition.host.container_definitions)[0].secrets
    error_message = "MIG-06: o migrate precisa receber os mesmos segredos do Host."
  }

  assert {
    condition     = aws_cloudwatch_log_group.service["migrate"].retention_in_days == 7 && jsondecode(aws_ecs_task_definition.migrate.container_definitions)[0].logConfiguration.options.awslogs-group == aws_cloudwatch_log_group.service["migrate"].name
    error_message = "TFC-07: o migrate precisa mandar logs para o próprio log group, com 7 dias."
  }
}

run "outputs_operacionais_para_os_scripts" {
  command = apply

  assert {
    condition     = output.cluster_name == aws_ecs_cluster.this.name
    error_message = "MIG-06: falta o output cluster_name."
  }

  assert {
    condition     = output.migrate_task_definition == aws_ecs_task_definition.migrate.arn
    error_message = "MIG-06: falta o output migrate_task_definition com o ARN da task de migrate."
  }

  assert {
    condition     = toset(output.task_subnet_ids) == toset([for s in aws_subnet.public : s.id]) && length(output.task_subnet_ids) == 2
    error_message = "MIG-06: o output task_subnet_ids precisa ser as 2 subnets públicas."
  }

  assert {
    condition     = output.migrate_security_group_id == aws_security_group.this["migrate"].id
    error_message = "MIG-06: o output migrate_security_group_id precisa ser o security group do migrate."
  }

  assert {
    condition     = output.db_instance_id == aws_db_instance.this.identifier
    error_message = "MIG-06: falta o output db_instance_id."
  }

  assert {
    condition     = output.service_names == { kafka = "kafka", redis = "redis", simulator = "simulator", host = "host" }
    error_message = "MIG-06: o output service_names precisa trazer os 4 serviços do cluster."
  }
}
