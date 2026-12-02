variable "region" {
  description = "Região AWS do projeto."
  type        = string
  default     = "us-east-1"
}

variable "alert_email" {
  description = "E-mail que recebe os alertas do orçamento."
  type        = string

  validation {
    condition     = can(regex("^[^@[:space:]]+@[^@[:space:]]+\\.[^@[:space:]]+$", var.alert_email))
    error_message = "alert_email precisa ser um e-mail válido (ex.: nome@dominio.com)."
  }
}

variable "monthly_budget_usd" {
  description = "Limite mensal do orçamento de custo, em dólares."
  type        = number
  default     = 30
}

variable "github_repository" {
  description = "Repositório GitHub (dono/nome) autorizado a assumir o papel de deploy."
  type        = string
  default     = "portillodev1/payments"
}
