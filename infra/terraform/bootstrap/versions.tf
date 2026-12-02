# Raiz aplicada uma vez pelo dono, com credencial de administrador (docs/aws-setup.md). Cria o que o CD não pode
# criar para si mesmo: bucket do state, repositórios ECR, papel OIDC de deploy e orçamento.
# O state desta raiz fica local (terraform.tfstate, fora do git).
terraform {
  required_version = "~> 1.17"

  required_providers {
    aws = {
      source  = "hashicorp/aws"
      version = "~> 6.74"
    }
  }
}

provider "aws" {
  region = var.region

  default_tags {
    tags = {
      Project   = "gateway"
      ManagedBy = "terraform"
      Root      = "bootstrap"
    }
  }
}
