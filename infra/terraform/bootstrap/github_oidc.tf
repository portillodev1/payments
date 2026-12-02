# Login do GitHub Actions na AWS sem access key (TFB-05). O CD assume o papel gateway-deploy por OIDC.
resource "aws_iam_openid_connect_provider" "github" {
  url            = "https://token.actions.githubusercontent.com"
  client_id_list = ["sts.amazonaws.com"]
}

locals {
  account_id = data.aws_caller_identity.current.account_id

  # Só a main e o environment "demo" do repositório; PR (inclusive de fork) não assume o papel.
  deploy_subjects = [
    "repo:${var.github_repository}:ref:refs/heads/main",
    "repo:${var.github_repository}:environment:demo",
  ]
}

resource "aws_iam_role" "deploy" {
  name        = "gateway-deploy"
  description = "Papel do CD (GitHub Actions via OIDC) para publicar imagens e aplicar a raiz env."

  assume_role_policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{
      Effect    = "Allow"
      Principal = { Federated = aws_iam_openid_connect_provider.github.arn }
      Action    = "sts:AssumeRoleWithWebIdentity"
      Condition = {
        StringEquals = {
          "token.actions.githubusercontent.com:aud" = "sts.amazonaws.com"
          "token.actions.githubusercontent.com:sub" = local.deploy_subjects
        }
      }
    }]
  })
}

# Permissões por serviço (TFB-06): nunca "Action": "*" com "Resource": "*". IAM só mexe em roles e policies com
# path /gateway/, e iam:PassRole só entrega essas roles ao ECS.
resource "aws_iam_role_policy" "deploy" {
  name = "gateway-deploy"
  role = aws_iam_role.deploy.id

  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [
      {
        Sid      = "TerraformState"
        Effect   = "Allow"
        Action   = ["s3:ListBucket", "s3:GetObject", "s3:PutObject", "s3:DeleteObject"]
        Resource = [aws_s3_bucket.state.arn, "${aws_s3_bucket.state.arn}/*"]
      },
      {
        Sid      = "EcrLogin"
        Effect   = "Allow"
        Action   = ["ecr:GetAuthorizationToken"]
        Resource = "*"
      },
      {
        Sid    = "EcrPush"
        Effect = "Allow"
        Action = [
          "ecr:BatchCheckLayerAvailability", "ecr:BatchGetImage", "ecr:CompleteLayerUpload",
          "ecr:DescribeImages", "ecr:DescribeRepositories", "ecr:GetDownloadUrlForLayer",
          "ecr:InitiateLayerUpload", "ecr:PutImage", "ecr:UploadLayerPart",
        ]
        Resource = [for r in aws_ecr_repository.this : r.arn]
      },
      {
        Sid    = "EnvironmentServices"
        Effect = "Allow"
        Action = [
          "ec2:*", "ecs:*", "elasticloadbalancing:*", "rds:*", "secretsmanager:*", "logs:*",
          "servicediscovery:*", "route53:*", "application-autoscaling:*", "cloudwatch:*",
        ]
        Resource = "*"
      },
      {
        Sid      = "KmsForManagedKeys"
        Effect   = "Allow"
        Action   = ["kms:DescribeKey", "kms:CreateGrant", "kms:ListAliases"]
        Resource = "*"
      },
      {
        Sid    = "GatewayRolesAndPolicies"
        Effect = "Allow"
        Action = [
          "iam:CreateRole", "iam:DeleteRole", "iam:GetRole", "iam:UpdateRole", "iam:TagRole", "iam:UntagRole",
          "iam:ListRolePolicies", "iam:ListAttachedRolePolicies", "iam:ListInstanceProfilesForRole",
          "iam:PutRolePolicy", "iam:GetRolePolicy", "iam:DeleteRolePolicy",
          "iam:AttachRolePolicy", "iam:DetachRolePolicy", "iam:UpdateAssumeRolePolicy",
          "iam:CreatePolicy", "iam:DeletePolicy", "iam:GetPolicy", "iam:GetPolicyVersion",
          "iam:ListPolicyVersions", "iam:CreatePolicyVersion", "iam:DeletePolicyVersion", "iam:TagPolicy",
        ]
        Resource = [
          "arn:aws:iam::${local.account_id}:role/gateway/*",
          "arn:aws:iam::${local.account_id}:policy/gateway/*",
        ]
      },
      {
        Sid       = "PassGatewayRolesToEcs"
        Effect    = "Allow"
        Action    = ["iam:PassRole"]
        Resource  = "arn:aws:iam::${local.account_id}:role/gateway/*"
        Condition = { StringEquals = { "iam:PassedToService" = "ecs-tasks.amazonaws.com" } }
      },
      {
        Sid      = "ServiceLinkedRoles"
        Effect   = "Allow"
        Action   = ["iam:CreateServiceLinkedRole"]
        Resource = "arn:aws:iam::${local.account_id}:role/aws-service-role/*"
      },
    ]
  })
}
