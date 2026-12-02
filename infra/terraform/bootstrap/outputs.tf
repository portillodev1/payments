output "state_bucket" {
  description = "Bucket do state remoto da raiz env (variável TF_STATE_BUCKET no GitHub)."
  value       = aws_s3_bucket.state.bucket
}

output "ecr_repository_urls" {
  description = "URL de cada repositório ECR, por nome."
  value       = { for name, repo in aws_ecr_repository.this : name => repo.repository_url }
}

output "deploy_role_arn" {
  description = "ARN do papel de deploy (variável AWS_DEPLOY_ROLE_ARN no GitHub)."
  value       = aws_iam_role.deploy.arn
}
