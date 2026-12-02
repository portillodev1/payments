# Um broker KRaft (broker + controller no mesmo processo), sem persistência (AD-008). Env igual ao
# docker-compose.yml, com um listener PLAINTEXT anunciado pelo nome do Cloud Map (TFD-06).
resource "aws_ecs_task_definition" "kafka" {
  family                   = "${local.name}-kafka"
  requires_compatibilities = ["FARGATE"]
  network_mode             = "awsvpc"
  cpu                      = "512"
  memory                   = "1024"
  execution_role_arn       = aws_iam_role.task_execution.arn

  runtime_platform {
    cpu_architecture        = "ARM64"
    operating_system_family = "LINUX"
  }

  container_definitions = jsonencode([{
    name         = "kafka"
    image        = "apache/kafka:4.4.0"
    essential    = true
    portMappings = [{ containerPort = 9092, protocol = "tcp" }]
    environment = [for k, v in {
      CLUSTER_ID                                     = "MkU3OEVBNTcwNTJENDM2Qk"
      KAFKA_NODE_ID                                  = "1"
      KAFKA_PROCESS_ROLES                            = "broker,controller"
      KAFKA_LISTENERS                                = "PLAINTEXT://:9092,CONTROLLER://:9093"
      KAFKA_ADVERTISED_LISTENERS                     = "PLAINTEXT://kafka.${local.namespace}:9092"
      KAFKA_LISTENER_SECURITY_PROTOCOL_MAP           = "PLAINTEXT:PLAINTEXT,CONTROLLER:PLAINTEXT"
      KAFKA_INTER_BROKER_LISTENER_NAME               = "PLAINTEXT"
      KAFKA_CONTROLLER_LISTENER_NAMES                = "CONTROLLER"
      KAFKA_CONTROLLER_QUORUM_VOTERS                 = "1@localhost:9093"
      KAFKA_OFFSETS_TOPIC_REPLICATION_FACTOR         = "1"
      KAFKA_TRANSACTION_STATE_LOG_REPLICATION_FACTOR = "1"
      KAFKA_TRANSACTION_STATE_LOG_MIN_ISR            = "1"
      KAFKA_GROUP_INITIAL_REBALANCE_DELAY_MS         = "0"
      KAFKA_AUTO_CREATE_TOPICS_ENABLE                = "false"
      KAFKA_HEAP_OPTS                                = "-Xmx512m -Xms512m"
    } : { name = k, value = v }]
    logConfiguration = local.log_configuration["kafka"]
  }])
}

resource "aws_ecs_service" "kafka" {
  name            = "kafka"
  cluster         = aws_ecs_cluster.this.id
  task_definition = aws_ecs_task_definition.kafka.arn
  desired_count   = var.desired_count
  launch_type     = "FARGATE"

  # Um broker só: o deploy derruba o antigo antes de subir o novo (nunca dois brokers com o mesmo node id).
  deployment_minimum_healthy_percent = 0
  deployment_maximum_percent         = 100

  network_configuration {
    subnets          = local.task_network.subnets
    security_groups  = [aws_security_group.this["kafka"].id]
    assign_public_ip = local.task_network.assign_public_ip
  }

  service_registries {
    registry_arn = aws_service_discovery_service.this["kafka"].arn
  }
}
