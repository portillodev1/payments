# Um security group por componente. Só o ALB aceita tráfego de fora (de var.allowed_cidrs); o resto aceita só do
# security group de quem o usa.
resource "aws_security_group" "this" {
  for_each = toset(["alb", "host", "simulator", "kafka", "redis", "migrate", "rds"])

  name        = "${local.name}-${each.key}"
  description = "gateway ${var.environment}: ${each.key}"
  vpc_id      = aws_vpc.this.id

  tags = { Name = "${local.name}-${each.key}" }
}

resource "aws_vpc_security_group_ingress_rule" "alb_http" {
  for_each = toset(var.allowed_cidrs)

  security_group_id = aws_security_group.this["alb"].id
  description       = "HTTP publico"
  cidr_ipv4         = each.value
  ip_protocol       = "tcp"
  from_port         = 80
  to_port           = 80
}

locals {
  # destino => porta e security groups de origem
  internal_ingress = {
    host      = { port = 8080, sources = ["alb"] }
    simulator = { port = 8080, sources = ["host"] }
    kafka     = { port = 9092, sources = ["host", "migrate"] }
    redis     = { port = 6379, sources = ["host"] }
    rds       = { port = 5432, sources = ["host", "migrate"] }
  }

  internal_ingress_rules = merge([
    for target, rule in local.internal_ingress : {
      for source in rule.sources : "${target}-from-${source}" => {
        target = target
        source = source
        port   = rule.port
      }
    }
  ]...)
}

resource "aws_vpc_security_group_ingress_rule" "internal" {
  for_each = local.internal_ingress_rules

  security_group_id            = aws_security_group.this[each.value.target].id
  description                  = "${each.value.source} -> ${each.value.target}"
  referenced_security_group_id = aws_security_group.this[each.value.source].id
  ip_protocol                  = "tcp"
  from_port                    = each.value.port
  to_port                      = each.value.port
}

# Saída liberada para quem roda em Fargate (imagens, Secrets Manager, CloudWatch e as dependências) e para o ALB
# alcançar o Host. O RDS não inicia conexões.
resource "aws_vpc_security_group_egress_rule" "all" {
  for_each = toset(["alb", "host", "simulator", "kafka", "redis", "migrate"])

  security_group_id = aws_security_group.this[each.key].id
  description       = "saida liberada"
  cidr_ipv4         = "0.0.0.0/0"
  ip_protocol       = "-1"
}
