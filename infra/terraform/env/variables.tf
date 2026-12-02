variable "region" {
  description = "Região AWS do ambiente."
  type        = string
  default     = "us-east-1"
}

variable "environment" {
  description = "Nome do ambiente (entra em nomes de recursos e segredos)."
  type        = string
  default     = "demo"
}

variable "availability_zones" {
  description = "Duas AZs distintas para as subnets (variável em vez de data source para o provider mockado do teste)."
  type        = list(string)
  default     = ["us-east-1a", "us-east-1b"]

  validation {
    condition     = length(var.availability_zones) == 2 && length(distinct(var.availability_zones)) == 2
    error_message = "availability_zones precisa de exatamente 2 AZs distintas."
  }
}

variable "allowed_cidrs" {
  description = "CIDRs que podem chamar o ALB na porta 80."
  type        = list(string)
  default     = ["0.0.0.0/0"]
}

variable "desired_count" {
  description = "Réplicas de cada serviço ECS (scripts/aws-env.sh down zera fora do Terraform; o próximo apply volta a este valor)."
  type        = number
  default     = 1
}

variable "ecr_registry" {
  description = "Registry ECR das imagens, sem barra no fim (ex.: 123456789012.dkr.ecr.us-east-1.amazonaws.com)."
  type        = string
}

variable "image_tag" {
  description = "Tag das imagens gateway-host e acquirer-simulator (o CD passa o SHA do commit)."
  type        = string
}
