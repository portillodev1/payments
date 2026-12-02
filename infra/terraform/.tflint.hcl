# tflint das raízes em infra/terraform/*: só o ruleset embutido do Terraform (sem plugin baixado).
plugin "terraform" {
  enabled = true
  preset  = "recommended"
}
