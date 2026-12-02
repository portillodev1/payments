# TFB-05/TFB-06 com provider mockado. "apply" no mock gera os ARNs que as policies referenciam (nada vai para a AWS).
mock_provider "aws" {
  override_data {
    target = data.aws_caller_identity.current
    values = {
      account_id = "123456789012"
    }
  }
}

variables {
  alert_email = "dono@example.com"
}

run "oidc_provider_do_github_com_audiencia_sts" {
  command = apply

  assert {
    condition     = aws_iam_openid_connect_provider.github.url == "https://token.actions.githubusercontent.com"
    error_message = "TFB-05: o OIDC provider precisa ser token.actions.githubusercontent.com."
  }

  assert {
    condition     = aws_iam_openid_connect_provider.github.client_id_list == toset(["sts.amazonaws.com"])
    error_message = "TFB-05: o OIDC provider só pode aceitar o client id sts.amazonaws.com."
  }
}

run "trust_do_papel_so_aceita_main_ou_environment_demo_com_aud_sts" {
  command = apply

  assert {
    condition     = aws_iam_role.deploy.name == "gateway-deploy"
    error_message = "TFB-05: o papel precisa se chamar gateway-deploy."
  }

  assert {
    condition     = length(jsondecode(aws_iam_role.deploy.assume_role_policy).Statement) == 1
    error_message = "TFB-05: a trust policy precisa ter um único statement."
  }

  assert {
    condition = (jsondecode(aws_iam_role.deploy.assume_role_policy).Statement[0].Principal.Federated == aws_iam_openid_connect_provider.github.arn
    && jsondecode(aws_iam_role.deploy.assume_role_policy).Statement[0].Action == "sts:AssumeRoleWithWebIdentity")
    error_message = "TFB-05: só o OIDC provider do GitHub pode assumir o papel, via AssumeRoleWithWebIdentity."
  }

  assert {
    condition     = jsondecode(aws_iam_role.deploy.assume_role_policy).Statement[0].Condition.StringEquals["token.actions.githubusercontent.com:aud"] == "sts.amazonaws.com"
    error_message = "TFB-05: aud precisa ser sts.amazonaws.com."
  }

  assert {
    condition = toset(jsondecode(aws_iam_role.deploy.assume_role_policy).Statement[0].Condition.StringEquals["token.actions.githubusercontent.com:sub"]) == toset([
      "repo:portillodev1/payments:ref:refs/heads/main",
      "repo:portillodev1/payments:environment:demo",
    ])
    error_message = "TFB-05: sub precisa aceitar exatamente a main e o environment demo do repositório."
  }

  assert {
    condition     = keys(jsondecode(aws_iam_role.deploy.assume_role_policy).Statement[0].Condition) == ["StringEquals"]
    error_message = "TFB-05: a trust policy não pode ter condição curinga (StringLike) que amplie o sub."
  }
}

run "papel_de_deploy_sem_admin_nem_curinga_total" {
  command = apply

  assert {
    condition = alltrue([for s in jsondecode(aws_iam_role_policy.deploy.policy).Statement :
    !(contains(flatten([s.Action]), "*") && contains(flatten([s.Resource]), "*"))])
    error_message = "TFB-06: nenhum statement pode ter Action \"*\" e Resource \"*\" juntos."
  }

  assert {
    condition     = length(aws_iam_role.deploy.managed_policy_arns) == 0
    error_message = "TFB-06: o papel não pode ter políticas gerenciadas anexadas (AdministratorAccess)."
  }

  assert {
    condition = length([for f in fileset(path.module, "*.tf") : f
      if can(regex("resource\\s+\"aws_iam_(role_)?policy_attachment\"\\s+\"[^\"]+\"\\s*\\{[^}]*(aws_iam_role\\.deploy|gateway-deploy)",
    file("${path.module}/${f}")))]) == 0
    error_message = "TFB-06: nenhum aws_iam_role_policy_attachment/aws_iam_policy_attachment pode anexar política gerenciada ao papel de deploy."
  }

  assert {
    condition = length([for f in fileset(path.module, "*.tf") : f
    if strcontains(file("${path.module}/${f}"), "AdministratorAccess")]) == 0
    error_message = "TFB-06: a raiz bootstrap não pode referenciar a política AdministratorAccess."
  }

  assert {
    condition = alltrue([for s in jsondecode(aws_iam_role_policy.deploy.policy).Statement :
      alltrue([for r in flatten([s.Resource]) : r == "*" || !startswith(r, "arn:aws:iam::") ||
        startswith(r, "arn:aws:iam::123456789012:role/gateway/") || startswith(r, "arn:aws:iam::123456789012:policy/gateway/") ||
    startswith(r, "arn:aws:iam::123456789012:role/aws-service-role/")])])
    error_message = "TFB-06: recursos IAM só podem ser roles/policies com path /gateway/ (e service-linked roles)."
  }

  assert {
    condition = alltrue([for s in jsondecode(aws_iam_role_policy.deploy.policy).Statement :
    alltrue([for a in flatten([s.Action]) : !startswith(a, "iam:") || flatten([s.Resource]) != ["*"]])])
    error_message = "TFB-06: nenhuma ação IAM pode valer para Resource \"*\"."
  }
}

run "outputs_para_o_github_e_o_cd" {
  command = apply

  assert {
    condition     = output.deploy_role_arn == aws_iam_role.deploy.arn
    error_message = "deploy_role_arn precisa expor o ARN do papel."
  }

  assert {
    condition     = output.state_bucket == "gateway-tfstate-123456789012"
    error_message = "state_bucket precisa expor o bucket do state."
  }

  assert {
    condition     = toset(keys(output.ecr_repository_urls)) == toset(["gateway-host", "acquirer-simulator"])
    error_message = "ecr_repository_urls precisa ter os dois repositórios."
  }
}
