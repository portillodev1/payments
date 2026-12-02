# TFB-02, TFB-07..09 com provider mockado. "apply" no mock gera os ids que as associações referenciam (nada vai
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

variables {
  ecr_registry = "123456789012.dkr.ecr.us-east-1.amazonaws.com"
  image_tag    = "3f2a9c1"
}

run "backend_s3_com_lock_nativo" {
  command = plan

  assert {
    condition     = can(regex("backend\\s+\"s3\"\\s*\\{[^}]*use_lockfile\\s*=\\s*true", file("${path.module}/versions.tf")))
    error_message = "TFB-02: a raiz env precisa de backend \"s3\" com use_lockfile = true."
  }
}

run "vpc_com_2_subnets_publicas_e_2_privadas_em_azs_distintas" {
  command = apply

  assert {
    condition     = length(aws_subnet.public) == 2
    error_message = "TFB-07: a VPC precisa de 2 subnets públicas."
  }

  assert {
    condition     = length(aws_subnet.private) == 2
    error_message = "TFB-07: a VPC precisa de 2 subnets privadas."
  }

  assert {
    condition     = length(distinct([for s in aws_subnet.public : s.availability_zone])) == 2
    error_message = "TFB-07: as subnets públicas precisam ficar em 2 AZs distintas."
  }

  assert {
    condition     = length(distinct([for s in aws_subnet.private : s.availability_zone])) == 2
    error_message = "TFB-07: as subnets privadas precisam ficar em 2 AZs distintas."
  }

  assert {
    condition     = alltrue([for s in concat(values(aws_subnet.public), values(aws_subnet.private)) : s.vpc_id == aws_vpc.this.id])
    error_message = "TFB-07: as 4 subnets precisam ficar na VPC do ambiente."
  }

  assert {
    condition     = aws_internet_gateway.this.vpc_id == aws_vpc.this.id
    error_message = "TFB-07: a VPC precisa de um Internet Gateway."
  }

  assert {
    condition = (one(aws_route_table.public.route).cidr_block == "0.0.0.0/0"
      && one(aws_route_table.public.route).gateway_id == aws_internet_gateway.this.id
    && alltrue([for a in aws_route_table_association.public : a.route_table_id == aws_route_table.public.id]))
    error_message = "TFB-07: as subnets públicas precisam sair pelo Internet Gateway."
  }
}

run "nenhum_nat_gateway_declarado" {
  command = plan

  assert {
    condition = length([for f in fileset(path.module, "*.tf") : f
    if can(regex("resource\\s+\"aws_nat_gateway\"", file("${path.module}/${f}")))]) == 0
    error_message = "TFB-08: a raiz env não pode declarar aws_nat_gateway."
  }
}

run "subnets_privadas_sem_rota_para_fora" {
  command = apply

  assert {
    condition     = alltrue([for a in aws_route_table_association.private : a.route_table_id == aws_route_table.private.id])
    error_message = "TFB-09: as subnets privadas precisam usar a tabela de rotas privada."
  }

  assert {
    condition     = length([for r in aws_route_table.private.route : r if r.cidr_block == "0.0.0.0/0" || r.gateway_id != ""]) == 0
    error_message = "TFB-09: a tabela das subnets privadas não pode ter rota 0.0.0.0/0 nem para o Internet Gateway."
  }
}
