# Segredos do Host e do migrate, injetados pelo campo "secrets" da task definition (nunca em "environment").
# O state guarda os valores (S3 criptografado, acesso restrito), aceito na spec.
resource "random_password" "admin_api_key" {
  length  = 40
  special = false
}

# SSL Mode=Require: no Npgsql a conexão é criptografada sem validar o certificado do servidor (sem proteção contra
# man-in-the-middle, só contra escuta), o que basta dentro da VPC e evita embutir o bundle de CA da AWS na imagem.
locals {
  connection_string = join(";", [
    "Host=${aws_db_instance.this.address}",
    "Port=5432",
    "Database=${aws_db_instance.this.db_name}",
    "Username=${aws_db_instance.this.username}",
    "Password=${random_password.db.result}",
    "SSL Mode=Require",
  ])
}

resource "aws_secretsmanager_secret" "connection_string" {
  name                    = "gateway/${var.environment}/connection-string"
  description             = "ConnectionStrings__Gateway do Host e do migrate."
  recovery_window_in_days = 0 # demo: destroy/apply de novo reaproveita o nome na hora
}

resource "aws_secretsmanager_secret_version" "connection_string" {
  secret_id     = aws_secretsmanager_secret.connection_string.id
  secret_string = local.connection_string
}

resource "aws_secretsmanager_secret" "admin_api_key" {
  name                    = "gateway/${var.environment}/admin-api-key"
  description             = "Admin__ApiKey do Host."
  recovery_window_in_days = 0
}

resource "aws_secretsmanager_secret_version" "admin_api_key" {
  secret_id     = aws_secretsmanager_secret.admin_api_key.id
  secret_string = random_password.admin_api_key.result
}
