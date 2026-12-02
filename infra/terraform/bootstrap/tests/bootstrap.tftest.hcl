# terraform test com provider mockado: nenhuma credencial nem chamada à AWS.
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

run "orcamento_mensal_de_custo_com_limite_padrao_30" {
  command = plan

  assert {
    condition     = aws_budgets_budget.monthly.budget_type == "COST" && aws_budgets_budget.monthly.time_unit == "MONTHLY"
    error_message = "ACC-01: o budget precisa ser de custo e mensal."
  }

  assert {
    condition     = aws_budgets_budget.monthly.limit_amount == "30" && aws_budgets_budget.monthly.limit_unit == "USD"
    error_message = "ACC-01: o limite padrão precisa ser 30 USD."
  }
}

run "orcamento_avisa_o_email_em_50_80_100_real_e_100_previsto" {
  command = plan

  assert {
    condition     = length(aws_budgets_budget.monthly.notification) == 4
    error_message = "ACC-02: o budget precisa de exatamente 4 avisos."
  }

  assert {
    condition = length([for n in aws_budgets_budget.monthly.notification : n if
      n.notification_type == "ACTUAL" && n.threshold == 50 && n.threshold_type == "PERCENTAGE" &&
    n.comparison_operator == "GREATER_THAN" && contains(n.subscriber_email_addresses, "dono@example.com")]) == 1
    error_message = "ACC-02: falta o aviso de 50% do gasto real para alert_email."
  }

  assert {
    condition = length([for n in aws_budgets_budget.monthly.notification : n if
      n.notification_type == "ACTUAL" && n.threshold == 80 && n.threshold_type == "PERCENTAGE" &&
    n.comparison_operator == "GREATER_THAN" && contains(n.subscriber_email_addresses, "dono@example.com")]) == 1
    error_message = "ACC-02: falta o aviso de 80% do gasto real para alert_email."
  }

  assert {
    condition = length([for n in aws_budgets_budget.monthly.notification : n if
      n.notification_type == "ACTUAL" && n.threshold == 100 && n.threshold_type == "PERCENTAGE" &&
    n.comparison_operator == "GREATER_THAN" && contains(n.subscriber_email_addresses, "dono@example.com")]) == 1
    error_message = "ACC-02: falta o aviso de 100% do gasto real para alert_email."
  }

  assert {
    condition = length([for n in aws_budgets_budget.monthly.notification : n if
      n.notification_type == "FORECASTED" && n.threshold == 100 && n.threshold_type == "PERCENTAGE" &&
    n.comparison_operator == "GREATER_THAN" && contains(n.subscriber_email_addresses, "dono@example.com")]) == 1
    error_message = "ACC-02: falta o aviso de 100% do gasto previsto para alert_email."
  }
}

run "limite_do_orcamento_segue_a_variavel" {
  command = plan

  variables {
    monthly_budget_usd = 45
  }

  assert {
    condition     = aws_budgets_budget.monthly.limit_amount == "45"
    error_message = "ACC-01: o limite precisa vir de var.monthly_budget_usd."
  }
}

run "email_invalido_falha_na_validacao" {
  command = plan

  variables {
    alert_email = "nao-e-um-email"
  }

  expect_failures = [var.alert_email]
}

run "bucket_de_state_versionado_criptografado_e_sem_acesso_publico" {
  command = plan

  assert {
    condition     = aws_s3_bucket.state.bucket == "gateway-tfstate-123456789012"
    error_message = "TFB-01: o bucket precisa se chamar gateway-tfstate-<account_id>."
  }

  assert {
    condition     = aws_s3_bucket_versioning.state.versioning_configuration[0].status == "Enabled"
    error_message = "TFB-01: o bucket de state precisa de versionamento."
  }

  assert {
    condition = one([for r in aws_s3_bucket_server_side_encryption_configuration.state.rule :
    r.apply_server_side_encryption_by_default[0].sse_algorithm]) == "AES256"
    error_message = "TFB-01: o bucket de state precisa de criptografia SSE."
  }

  assert {
    condition = alltrue([
      aws_s3_bucket_public_access_block.state.block_public_acls,
      aws_s3_bucket_public_access_block.state.block_public_policy,
      aws_s3_bucket_public_access_block.state.ignore_public_acls,
      aws_s3_bucket_public_access_block.state.restrict_public_buckets,
    ])
    error_message = "TFB-01: o bucket de state precisa bloquear todo acesso público."
  }
}

run "ecr_dos_dois_servicos_imutavel_com_scan_on_push" {
  command = plan

  assert {
    condition     = toset(keys(aws_ecr_repository.this)) == toset(["gateway-host", "acquirer-simulator"])
    error_message = "TFB-03: os repositórios precisam ser gateway-host e acquirer-simulator."
  }

  assert {
    condition     = alltrue([for r in aws_ecr_repository.this : r.image_tag_mutability == "IMMUTABLE"])
    error_message = "TFB-03: as tags precisam ser imutáveis."
  }

  assert {
    condition     = alltrue([for r in aws_ecr_repository.this : r.image_scanning_configuration[0].scan_on_push])
    error_message = "TFB-03: scan on push precisa estar ligado."
  }
}

run "ecr_mantem_so_as_10_imagens_mais_recentes" {
  command = plan

  assert {
    condition     = toset(keys(aws_ecr_lifecycle_policy.this)) == toset(["gateway-host", "acquirer-simulator"])
    error_message = "TFB-04: cada repositório precisa de lifecycle policy."
  }

  assert {
    condition = alltrue([for p in aws_ecr_lifecycle_policy.this :
      jsondecode(p.policy).rules[0].selection.countType == "imageCountMoreThan" &&
      jsondecode(p.policy).rules[0].selection.countNumber == 10 &&
      jsondecode(p.policy).rules[0].selection.tagStatus == "any" &&
    jsondecode(p.policy).rules[0].action.type == "expire"])
    error_message = "TFB-04: a lifecycle policy precisa expirar tudo além das 10 imagens mais recentes."
  }
}
