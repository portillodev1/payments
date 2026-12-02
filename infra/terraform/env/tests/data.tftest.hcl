# TFD-01..06 com providers mockados. "apply" no mock gera os ids e ARNs que regras e segredos referenciam (nada vai
# para a AWS).
mock_provider "aws" {}
mock_provider "random" {}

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
