# Postgres do gateway (TFD-01/02): instância única e barata, criptografada, só nas subnets privadas. Entrada 5432 só
# dos security groups do Host e do migrate (security_groups.tf).
resource "aws_db_subnet_group" "this" {
  name       = local.name
  subnet_ids = [for s in aws_subnet.private : s.id]
}

resource "random_password" "db" {
  length  = 32
  special = false # o RDS recusa / @ " e espaço; sem especiais a connection string também não precisa de escape
}

resource "aws_db_instance" "this" {
  identifier     = local.name
  engine         = "postgres"
  engine_version = "17"
  instance_class = "db.t4g.micro"

  allocated_storage = 20
  storage_type      = "gp3"
  storage_encrypted = true

  db_name  = "gateway"
  username = "gateway"
  password = random_password.db.result

  db_subnet_group_name   = aws_db_subnet_group.this.name
  vpc_security_group_ids = [aws_security_group.this["rds"].id]
  publicly_accessible    = false
  multi_az               = false

  # Ambiente de demo: destruir não guarda snapshot.
  skip_final_snapshot = true
}
