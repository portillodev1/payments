# Ambiente "demo" (rede, dados e compute), aplicado pelo CD a cada push na main com o papel gateway-deploy.
# Backend S3 parcial (TFB-02): o bucket vem do bootstrap e entra no init do CD com
# -backend-config=bucket=$TF_STATE_BUCKET. O lock usa o próprio S3 (use_lockfile), sem DynamoDB.
# O gate local roda init -backend=false.
terraform {
  required_version = "~> 1.17"

  required_providers {
    aws = {
      source  = "hashicorp/aws"
      version = "~> 6.74"
    }
    random = {
      source  = "hashicorp/random"
      version = "~> 3.9"
    }
  }

  backend "s3" {
    key          = "env/demo.tfstate"
    region       = "us-east-1"
    encrypt      = true
    use_lockfile = true
  }
}

provider "aws" {
  region = var.region

  default_tags {
    tags = {
      Project     = "gateway"
      ManagedBy   = "terraform"
      Root        = "env"
      Environment = var.environment
    }
  }
}
