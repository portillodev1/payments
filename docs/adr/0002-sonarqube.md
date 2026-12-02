# ADR 0002 — Análise estática e cobertura com SonarQube Cloud

- **Status:** proposto (adiado; entra depois da fase 3)
- **Data:** 2026-12-02
- **Decisão no STATE:** ainda não (vira `AD-NNN` quando for aceito)
- **Fase:** a definir (candidata: fase 4 ou 5, junto da vitrine)

## Contexto

Os sensores de qualidade de hoje são computacionais e locais: compilador com `TreatWarningsAsErrors`, `dotnet format`,
testes de arquitetura (NetArchTest), testes de domínio e integração, `verify.sh infra` (Terraform, hadolint,
shellcheck, actionlint) e a checagem de pacotes vulneráveis no CI. Falta o que eles não medem:

- **Cobertura de testes visível.** O `coverlet.collector` já está em todos os projetos de teste
  (`Directory.Packages.props`), mas nenhum relatório é gerado nem publicado. A seção 7 do `ROADMAP.md` pede
  "cobertura de testes" como métrica real para citar em entrevista.
- **Code smells, duplicação e complexidade** ao longo do tempo, não só "compila e passa".
- **Análise de segurança do código (SAST)**, como injeção, segredos no código e uso inseguro de criptografia.
- **Um painel público** que um revisor do portfólio abre sem clonar o repositório.

O repositório é público (`portillodev1/payments`) e o CI já roda no GitHub Actions (`.github/workflows/ci.yml`).

## Opções

### 1. SonarQube Cloud, plano para open source

Serviço gerenciado da Sonar. Para organizações open source, o plano OSS é gratuito e inclui análise de branches e
de pull requests. Repositórios privados ficam limitados a 50 mil linhas no plano gratuito; o plano pago (Team) começa
em cerca de US$ 32/mês, mas não se aplica a repositório público.

Fontes: <https://docs.sonarsource.com/sonarqube-cloud/administering-sonarcloud/managing-subscription/subscription-plans>
e <https://www.sonarsource.com/products/sonarqube/cloud/pricing/> (consultados em 2026-12-02).

- Custo zero e nenhuma infraestrutura para manter.
- Decoração do PR (comentário e check com o quality gate) e painel público.
- Exige um token (`SONAR_TOKEN`) como secret do repositório. PRs de fork não recebem secrets, então a análise não roda
  neles. Aceitável num projeto de um dono só.

### 2. SonarQube Community Build, self-hosted

Gratuito, sem chave de licença, mas roda em infraestrutura própria. Fonte: <https://www.sonarsource.com/products/sonarqube/pricing/>
(consultado em 2026-12-02).

- Precisaria de um servidor ligado (mais um serviço ECS com Postgres) e entraria no orçamento de US$ 30/mês, que já
  está apertado (ADR 0001).
- Não está confirmado para o build atual se a edição Community analisa branches e PRs ou só a branch principal. Isso
  precisa ser verificado antes, se esta opção voltar à mesa.

### 3. Manter só os sensores atuais

Sem custo nem dependência externa, mas a cobertura continua invisível e não há SAST nem histórico de qualidade.

## Decisão (proposta)

Adotar o **SonarQube Cloud no plano OSS** numa fase futura, sem bloquear a fase 3. O formato esperado:

- Um job no `ci.yml` que roda `dotnet sonarscanner begin` → `dotnet build` → `dotnet test` com o coverlet gerando
  relatório OpenCover → `dotnet sonarscanner end`. A propriedade da cobertura é `sonar.cs.opencover.reportsPaths`; o
  SonarQube Cloud não gera cobertura, só lê o relatório que o build produz. Fonte:
  <https://docs.sonarsource.com/sonarqube-cloud/analyzing-source-code/test-coverage/dotnet-test-coverage/>
  (consultado em 2026-12-02).
- Usar o scanner oficial direto no workflow, não actions de terceiros. Se alguma action entrar, ela é fixada por SHA,
  como as outras (CI-03).
- O relatório de cobertura inclui os testes de integração (Testcontainers), senão a cobertura dos endpoints, consumers e
  outbox aparece artificialmente baixa.
- Quality gate aplicado ao **código novo** (padrão "Clean as You Code"), para não travar PRs por dívida antiga.
- O quality gate começa **informativo**: o check aparece no PR, mas não bloqueia o merge até calibrarmos regras e
  exclusões (migrations geradas pelo EF e `*.Designer.cs` ficam de fora da análise e da duplicação).
- `verify.sh` continua sendo o gate local. O Sonar é um sensor extra no PR, não substituto (AGENTS.md: o sensor local
  decide o "pronto").

## Consequências

- **Positivas:** cobertura real e histórico de qualidade para citar no README e em entrevista (ROADMAP §7); SAST e
  code smells no PR; painel público sem custo.
- **Negativas:** mais uma conta externa e um secret para gerenciar; o job do CI fica mais lento (build e testes com
  instrumentação); análise não roda em PR de fork.
- **A fazer quando for aceito:**
  1. Criar a organização e o projeto no SonarQube Cloud ligados ao GitHub, e o secret `SONAR_TOKEN`.
  2. Adicionar o job ao `ci.yml` e as exclusões (migrations, `*.Designer.cs`).
  3. Registrar a decisão como `AD-NNN` no `.specs/STATE.md` e o sensor no `HARNESS.md`.
  4. Publicar o badge e a cobertura no README.
