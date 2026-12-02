# Conta AWS e primeiro deploy

Guia do dono para preparar a conta, aplicar o bootstrap e ligar o deploy automático. Siga na ordem: cada passo
depende do anterior. Os comandos não têm nenhum valor de conta embutido; o que muda por conta sai dos outputs do
Terraform.

Região: `us-east-1`. Arquitetura e custos: `README.md` (seção AWS) e `docs/adr/0001-kafka-na-aws.md`.

## Pré-requisitos na máquina

- AWS CLI v2, Terraform 1.17.x, `jq` e GitHub CLI (`gh`) autenticado no repositório.
- No macOS: `brew install awscli hashicorp/tap/terraform jq gh`.

## 1. MFA no usuário root

1. Entre no console com o e-mail do root.
2. Menu da conta → **Security credentials** → **Assign MFA device** (app autenticador ou chave física).
3. Não crie access key para o root. Depois deste guia, o root só serve para tarefas de faturamento e recuperação.

## 2. Usuário administrador com MFA

Opção recomendada, IAM Identity Center:

1. Console → **IAM Identity Center** → **Enable** (na região `us-east-1`).
2. **Users** → crie seu usuário; **Permission sets** → crie um com a policy `AdministratorAccess`.
3. **AWS accounts** → atribua o usuário e o permission set à conta.
4. Em **Settings** → **Authentication**, exija MFA a cada login. Ative o MFA no primeiro acesso pelo portal.
5. Configure o perfil local e entre:

```bash
aws configure sso --profile gateway-admin
aws sso login --profile gateway-admin
export AWS_PROFILE=gateway-admin
aws sts get-caller-identity
```

Alternativa sem Identity Center: um usuário IAM com `AdministratorAccess`, MFA obrigatório e acesso só ao console;
use `aws configure` com uma chave temporária só para o passo 3 e apague a chave depois.

## 3. Aplicar o bootstrap

A raiz `infra/terraform/bootstrap` cria o bucket do state remoto, os repositórios ECR, o papel `gateway-deploy`
(OIDC do GitHub) e o orçamento mensal (US$ 30 com avisos em 50%, 80% e 100% do real e 100% do previsto).

```bash
export AWS_PROFILE=gateway-admin
terraform -chdir=infra/terraform/bootstrap init
terraform -chdir=infra/terraform/bootstrap apply -var "alert_email=voce@exemplo.com"
terraform -chdir=infra/terraform/bootstrap output
```

Troque `voce@exemplo.com` pelo seu e-mail. Passe valores por `-var`, não por arquivo `.tfvars` (o `.gitignore` não
cobre esses arquivos).

O state do bootstrap fica **local**, em `infra/terraform/bootstrap/terraform.tfstate` (ignorado pelo git). Guarde uma
cópia num lugar seguro: sem ele, o Terraform perde o controle desses recursos. Se a conta já tiver um OIDC provider
`token.actions.githubusercontent.com`, o apply falha nesse recurso; importe-o com `terraform import` antes de repetir.

## 4. Configurar o GitHub

O CI só chama o deploy quando a variável `AWS_DEPLOY_ROLE_ARN` existe. Por isso ela é a última: crie antes o
environment e as outras variáveis.

```bash
# Environment usado pelo job de deploy (a trust do papel aceita o sub ...:environment:demo).
gh api -X PUT "repos/{owner}/{repo}/environments/demo"

gh variable set TF_STATE_BUCKET --body "$(terraform -chdir=infra/terraform/bootstrap output -raw state_bucket)"
gh variable set ECR_REGISTRY --body "$(terraform -chdir=infra/terraform/bootstrap output -json ecr_repository_urls \
  | jq -r '."gateway-host" | split("/")[0]')"
gh variable set AWS_DEPLOY_ROLE_ARN --body "$(terraform -chdir=infra/terraform/bootstrap output -raw deploy_role_arn)"

gh variable list
```

São variáveis de repositório, não secrets: nenhuma é credencial. O login na AWS é só por OIDC; nunca cadastre
`AWS_ACCESS_KEY_ID` nem `AWS_SECRET_ACCESS_KEY` no GitHub (o gate `infra` falha se um workflow citar essas chaves).

## 5. Primeiro deploy

Faça merge de um PR na `main` (ou um push direto). O workflow `ci` roda `verify` e `infra`; com os dois verdes, o job
`deploy` (workflow `deploy.yml`):

1. Constrói as imagens ARM64 e publica no ECR com a tag igual ao SHA do commit.
2. Roda `terraform apply` na raiz `infra/terraform/env` (no primeiro deploy cria VPC, RDS, ECS, ALB: ~15 min).
3. Roda a task `gateway-migrate` (migrations + tópicos Kafka) e falha se ela sair com código ≠ 0.
4. Espera os serviços ficarem estáveis e chama `GET /health` no ALB (5 tentativas, 10 s entre elas).

Acompanhe e pegue a URL:

```bash
gh run list --workflow ci --limit 3
gh run watch
```

A URL do ALB aparece no fim do passo **Smoke GET /health** e no output `alb_url` (seção seguinte).
Para voltar a uma versão anterior, rode de novo o workflow do commit antigo (`gh run rerun <id>`): o ECR guarda as 10
últimas imagens.

## 6. Ligar e desligar

Os scripts leem os outputs do state remoto. Inicialize a raiz `env` uma vez, com o perfil de admin:

```bash
export AWS_PROFILE=gateway-admin
terraform -chdir=infra/terraform/env init \
  -backend-config="bucket=$(terraform -chdir=infra/terraform/bootstrap output -raw state_bucket)"
terraform -chdir=infra/terraform/env output alb_url
```

Depois:

```bash
scripts/aws-env.sh status   # desired/running de cada serviço, estado do RDS, URL do ALB
scripts/aws-env.sh down     # serviços ECS em 0 e RDS parado
scripts/aws-env.sh up       # RDS, Kafka e Redis, migrate, Simulator e Host
```

`up` e `down` podem rodar de novo sem erro. `scripts/aws-migrate.sh` roda só a task de migrate.

## 7. Custos e pegadinhas

- **Ligado 24/7** o ambiente não cabe no orçamento de US$ 30. Ligue para a demo e desligue depois.
- **Desligado**, compute e banco param de cobrar, mas o **ALB continua cobrando (~US$ 0,55/dia)**, além do
  armazenamento do RDS e das imagens no ECR. Para zerar de vez, destrua a raiz `env` com o perfil de admin.
- **O RDS religa sozinho depois de 7 dias parado** (regra da AWS). Rode `scripts/aws-env.sh down` de novo se o
  ambiente ficar desligado por mais tempo.
- **O Kafka é efêmero**: ao subir de novo, o broker volta sem tópicos. O `migrate` recria os tópicos; o `up` e o deploy
  sempre o rodam.
- **Deploy com o ambiente desligado**: o `terraform apply` volta os serviços para `desired_count = 1`, mas o RDS
  continua parado e o migrate falha (o deploy fica vermelho). Rode `scripts/aws-env.sh up` e depois execute o workflow
  de novo (`gh run rerun <id>`).
- O orçamento avisa por e-mail; ele não desliga nada sozinho.
