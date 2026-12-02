# TFD-01..06 com providers mockados. "apply" no mock gera os ids e ARNs que regras e segredos referenciam (nada vai
# para a AWS).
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

# ARNs distintos por serviço, para o teste distinguir o registro do Kafka do registro do Redis.
override_resource {
  target = aws_service_discovery_service.this["kafka"]
  values = {
    arn = "arn:aws:servicediscovery:us-east-1:123456789012:service/srv-kafka"
  }
}

override_resource {
  target = aws_service_discovery_service.this["redis"]
  values = {
    arn = "arn:aws:servicediscovery:us-east-1:123456789012:service/srv-redis"
  }
}

variables {
  ecr_registry = "123456789012.dkr.ecr.us-east-1.amazonaws.com"
  image_tag    = "3f2a9c1"
}

run "rds_postgres_17_micro_gp3_criptografado" {
  command = apply

  assert {
    condition     = aws_db_instance.this.engine == "postgres" && aws_db_instance.this.engine_version == "17"
    error_message = "TFD-01: o RDS precisa ser PostgreSQL 17."
  }

  assert {
    condition     = aws_db_instance.this.instance_class == "db.t4g.micro"
    error_message = "TFD-01: a classe do RDS precisa ser db.t4g.micro."
  }

  assert {
    condition     = aws_db_instance.this.allocated_storage == 20 && aws_db_instance.this.storage_type == "gp3"
    error_message = "TFD-01: o RDS precisa de 20 GB gp3."
  }

  assert {
    condition     = aws_db_instance.this.storage_encrypted == true
    error_message = "TFD-01: o armazenamento do RDS precisa ser criptografado."
  }

  assert {
    condition     = toset(aws_db_subnet_group.this.subnet_ids) == toset([for s in aws_subnet.private : s.id]) && aws_db_instance.this.db_subnet_group_name == aws_db_subnet_group.this.name
    error_message = "TFD-01: o RDS precisa ficar nas subnets privadas."
  }
}

run "rds_privado_e_5432_so_do_host_e_do_migrate" {
  command = apply

  assert {
    condition     = aws_db_instance.this.publicly_accessible == false
    error_message = "TFD-02: o RDS não pode ser publicamente acessível."
  }

  assert {
    condition     = aws_db_instance.this.vpc_security_group_ids == toset([aws_security_group.this["rds"].id])
    error_message = "TFD-02: o RDS precisa usar só o security group rds."
  }

  assert {
    condition = toset([for r in aws_vpc_security_group_ingress_rule.internal : r.referenced_security_group_id
      if r.security_group_id == aws_security_group.this["rds"].id]) == toset([
      aws_security_group.this["host"].id, aws_security_group.this["migrate"].id,
    ])
    error_message = "TFD-02: o RDS só pode aceitar dos security groups do Host e do migrate."
  }

  assert {
    condition = alltrue([for r in aws_vpc_security_group_ingress_rule.internal :
    r.from_port == 5432 && r.to_port == 5432 && r.ip_protocol == "tcp" if r.security_group_id == aws_security_group.this["rds"].id])
    error_message = "TFD-02: a entrada do RDS precisa ser só tcp 5432."
  }
}

run "kafka_kraft_da_versao_do_compose_registrado_no_cloud_map" {
  command = apply

  assert {
    condition = toset([for m in regexall("image:\\s*(apache/kafka:\\S+)", file("${path.module}/../../../docker-compose.yml")) : m[0]]) == toset([
      jsondecode(aws_ecs_task_definition.kafka.container_definitions)[0].image,
    ])
    error_message = "TFD-03: o Kafka precisa da mesma imagem apache/kafka do docker-compose.yml."
  }

  assert {
    condition = (aws_ecs_service.kafka.launch_type == "FARGATE"
    && aws_ecs_service.kafka.task_definition == aws_ecs_task_definition.kafka.arn && aws_ecs_service.kafka.cluster == aws_ecs_cluster.this.id)
    error_message = "TFD-03: o Kafka precisa rodar como serviço ECS Fargate no cluster do ambiente."
  }

  assert {
    condition = (one({ for k, v in jsondecode(aws_ecs_task_definition.kafka.container_definitions)[0].environment : v.name => v.value...
    }["KAFKA_PROCESS_ROLES"]) == "broker,controller")
    error_message = "TFD-03: o Kafka precisa ser um broker KRaft (broker,controller)."
  }

  assert {
    condition = (aws_service_discovery_private_dns_namespace.this.name == "gateway.local"
      && aws_service_discovery_service.this["kafka"].name == "kafka"
      && one(aws_service_discovery_service.this["kafka"].dns_config).namespace_id == aws_service_discovery_private_dns_namespace.this.id
    && one(aws_ecs_service.kafka.service_registries).registry_arn == aws_service_discovery_service.this["kafka"].arn)
    error_message = "TFD-03: o serviço do Kafka precisa estar registrado no Cloud Map como kafka.gateway.local."
  }
}

run "kafka_9092_so_do_host_e_do_migrate" {
  command = apply

  assert {
    condition     = one(aws_ecs_service.kafka.network_configuration).security_groups == toset([aws_security_group.this["kafka"].id])
    error_message = "TFD-04: o Kafka precisa usar só o security group kafka."
  }

  assert {
    condition = toset([for r in aws_vpc_security_group_ingress_rule.internal : r.referenced_security_group_id
      if r.security_group_id == aws_security_group.this["kafka"].id]) == toset([
      aws_security_group.this["host"].id, aws_security_group.this["migrate"].id,
    ])
    error_message = "TFD-04: o Kafka só pode aceitar dos security groups do Host e do migrate."
  }

  assert {
    condition = alltrue([for r in aws_vpc_security_group_ingress_rule.internal :
    r.from_port == 9092 && r.to_port == 9092 && r.ip_protocol == "tcp" if r.security_group_id == aws_security_group.this["kafka"].id])
    error_message = "TFD-04: a entrada do Kafka precisa ser só tcp 9092."
  }
}

run "redis_da_versao_do_compose_registrado_e_6379_so_do_host" {
  command = apply

  assert {
    condition = toset([for m in regexall("image:\\s*(redis:\\S+)", file("${path.module}/../../../docker-compose.yml")) : m[0]]) == toset([
      jsondecode(aws_ecs_task_definition.redis.container_definitions)[0].image,
    ])
    error_message = "TFD-05: o Redis precisa da mesma imagem redis do docker-compose.yml."
  }

  assert {
    condition     = aws_ecs_service.redis.launch_type == "FARGATE" && aws_ecs_service.redis.task_definition == aws_ecs_task_definition.redis.arn
    error_message = "TFD-05: o Redis precisa rodar como serviço ECS Fargate."
  }

  assert {
    condition = (aws_service_discovery_service.this["redis"].name == "redis"
    && one(aws_ecs_service.redis.service_registries).registry_arn == aws_service_discovery_service.this["redis"].arn)
    error_message = "TFD-05: o serviço do Redis precisa estar registrado no Cloud Map como redis.gateway.local."
  }

  assert {
    condition = [for r in aws_vpc_security_group_ingress_rule.internal : r.referenced_security_group_id
    if r.security_group_id == aws_security_group.this["redis"].id] == [aws_security_group.this["host"].id]
    error_message = "TFD-05: o Redis só pode aceitar do security group do Host."
  }

  assert {
    condition = alltrue([for r in aws_vpc_security_group_ingress_rule.internal :
    r.from_port == 6379 && r.to_port == 6379 && r.ip_protocol == "tcp" if r.security_group_id == aws_security_group.this["redis"].id])
    error_message = "TFD-05: a entrada do Redis precisa ser só tcp 6379."
  }
}

run "kafka_anuncia_o_listener_pelo_nome_do_cloud_map" {
  command = apply

  assert {
    condition = (one({ for k, v in jsondecode(aws_ecs_task_definition.kafka.container_definitions)[0].environment : v.name => v.value...
    }["KAFKA_ADVERTISED_LISTENERS"]) == "PLAINTEXT://kafka.gateway.local:9092")
    error_message = "TFD-06: KAFKA_ADVERTISED_LISTENERS precisa ser PLAINTEXT://kafka.gateway.local:9092."
  }
}

run "kafka_e_redis_com_log_group_proprio_de_7_dias" {
  command = apply

  assert {
    condition     = aws_cloudwatch_log_group.service["kafka"].retention_in_days == 7 && aws_cloudwatch_log_group.service["redis"].retention_in_days == 7
    error_message = "TFC-07: os log groups de Kafka e Redis precisam reter 7 dias."
  }

  assert {
    condition = (jsondecode(aws_ecs_task_definition.kafka.container_definitions)[0].logConfiguration.options.awslogs-group == aws_cloudwatch_log_group.service["kafka"].name
    && jsondecode(aws_ecs_task_definition.redis.container_definitions)[0].logConfiguration.options.awslogs-group == aws_cloudwatch_log_group.service["redis"].name)
    error_message = "TFC-07: Kafka e Redis precisam mandar logs cada um para o próprio log group."
  }
}
