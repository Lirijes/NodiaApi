# CI, PR-flöde och auto-merge – NodiaApi

Allt utvecklingsarbete sker på feature-brancher. `main` ändras bara via PR:er
som har passerat alla obligatoriska kontroller. Samma upplägg finns i frontendrepot
`nodia` (som dessutom har en Lovable-branch, se dess `CI.md`).

## Flödet

Inga manuella steg behövs:

1. Pusha en branch som heter `feature/<något>`.
2. **Auto PR** skapar en PR mot `main` (om ingen öppen PR finns) och slår på
   **auto-merge** (squash).
3. **Backend CI** körs på PR:en vid varje push.
4. GitHub mergar automatiskt när CI är grön. Blir CI röd stannar PR:en tills en
   ny push gör den grön.

Direkt push, force push och radering av `main` blockeras av rulesetet
`main-protection`. Inga undantag finns – inte för admin, inte för appen.

**Dependabot-PR:er:** patch- och minor-uppdateringar får auto-merge och mergas när
CI är grön. Major-uppdateringar ligger kvar för granskning och mergas manuellt.

## Workflows

| Fil | Händelse | Gör | Rättigheter |
|---|---|---|---|
| `ci.yml` | PR mot `main`, push till `main` | restore, beroendegranskning (high/critical), build, `dotnet test` (integrationstester med Testcontainers/PostgreSQL, inklusive säkerhetstesterna) | `contents: read` |
| `dependency-review.yml` | PR mot `main` | stoppar PR:er som lägger till sårbara beroenden (high/critical) | `contents: read` |
| `auto-pr.yml` | push till `feature/**` | skapar PR om ingen finns och branchen har ändringar; slår på auto-merge (squash) | app-token: contents write, pull requests write |
| `dependabot-auto-merge.yml` | PR mot `main` från Dependabot | slår på auto-merge för patch/minor; major lämnas för granskning; stänger av auto-merge om någon annan pushar till branchen | `GITHUB_TOKEN`: contents write, pull-requests write |

Inga workflows använder `pull_request_target`. GitHub blockerar det eventet som
standard i publika repon, och flödet behöver det inte.

## Dependabot

Dependabot öppnar PR:er för sårbara paket (security updates).
`dependabot-auto-merge.yml` avgör vad som händer med dem:

| Uppdatering | Vad händer |
|---|---|
| patch, minor | auto-merge (squash) slås på – mergas när CI är grön |
| major | inget – granska och merga manuellt (ofta krävs kodändringar) |

Skydd:

- Auto-merge slås bara på när både PR:ens författare och den som startade körningen
  är `dependabot[bot]`. Pushar någon annan till en Dependabot-branch stängs
  auto-merge av, och PR:en måste mergas manuellt.
- CI är fortfarande den obligatoriska kontrollen; en röd Dependabot-PR mergas aldrig.
- `dependabot/fetch-metadata` är låst till en commit-SHA.

Begränsning: Dependabot-mergar görs med `GITHUB_TOKEN`, så workflows som triggas
av push till `main` (t.ex. CI på `main`) startar inte för just dessa mergar. CI
har redan passerat på PR:en.

Kräver en uppdatering att projektets egen konfiguration ändras (t.ex. en låst
version i `overrides`) blir CI röd. Gör då ändringen i en egen `feature/`-PR och
stäng Dependabots PR.

## Obligatoriska kontroller (status checks)

| Check | Workflow |
|---|---|
| `Restore, build & test` | `ci.yml` |
| `Dependency review` | `dependency-review.yml` |

Kontrollerna är låsta till GitHub Actions (`integration_id` 15368), så ingen kan sätta
en grön status manuellt via API:t. Byter du namn på ett jobb måste rulesetet uppdateras.
Branchen behöver inte vara uppdaterad mot `main` före merge
(`strict_required_status_checks_policy: false`), så flera öppna PR:er kräver ingen
*Update branch*.

## Säkerhet utan manuell granskning

PR:er granskas inte manuellt. Skyddet är att säkerhetstesterna måste passera:

- arkitekturtest: varje route med `{companyId}` kräver `[CompanyMember]`
- isolationstester: ingen användare når ett annat företags data
- `DatabaseSecurityTests`: RLS på alla tabeller, inga grants till `anon`/`authenticated`
- autentisering, filvalidering och storage

### Tredjepartsberoenden (SCA)

Tre lager, med olika uppgifter:

| Lager | Fångar | Blockerar merge |
|---|---|---|
| Audit-steg i `ci.yml` | känd sårbarhet (high/critical) i produktionsberoenden, även transitiva – backend: NuGetAudit (`NU1903`/`NU1904`), frontend: `npm audit --omit=dev --audit-level=high` | ja |
| `dependency-review.yml` | PR:er som **lägger till** ett beroende med känd sårbarhet (high/critical) | ja |
| Dependabot alerts och security updates | sårbarheter i befintliga beroenden; öppnar PR:er med fix | nej (patch/minor auto-mergas) |

Audit-steget kan göra en orelaterad PR röd när ett nytt larm publiceras. Det är
avsiktligt: kod med kända allvarliga sårbarheter ska inte mergas. Åtgärda beroendet
(ofta finns redan en Dependabot-PR) i stället för att stänga av steget. Saknar
Dependabot en fix för ett transitivt beroende: lyft det som direkt beroende med en
kommentar om varför (se `Microsoft.Bcl.Cryptography` i `NodiaApi.csproj`).

### Övriga skydd i repot (kräver inget per PR)

- **Secret scanning med push protection** stoppar pushar som innehåller nycklar.

Avvägning: en PR kan i princip försvaga sina egna tester eller `ci.yml`. Det syns
i diffen men stoppas inte automatiskt. Får fler personer skrivrätt, eller tas
PR:er från utomstående emot, bör en granskare krävas i rulesetet igen.

## GitHub App (`PR_BOT`)

En egen GitHub App behövs eftersom PR:er och mergar som görs med `GITHUB_TOKEN`
inte startar andra workflows. Utan appen skulle CI aldrig köras på de automatiska
PR:erna och auto-merge skulle aldrig slutföras.

**Repository permissions** (allt annat: *No access*):

| Behörighet | Nivå | Används till |
|---|---|---|
| Contents | Read and write | jämföra brancher; utföra squash-mergen; (frontend) synka `feature/lovable` |
| Pull requests | Read and write | skapa PR, slå på auto-merge |
| Metadata | Read-only | obligatorisk |

Appen får **inte** ha *Workflows*, *Administration* eller bypass i något ruleset.
Den kan ändå squash-merga PR:er som ändrar `.github/workflows/**` (verifierat), men
kan inte själv pusha sådana ändringar (se Lovable-synken i frontendens `CI.md`).

Varje workflow begränsar dessutom sin token till det steget behöver.

## Inställningar att göra i GitHub

Gör stegen i denna ordning. Ruleset aktiveras sist, så att PR:en som inför
workflowen kan mergas.

### 1. Skapa GitHub-appen (en gång, gemensam för båda repona)
*Settings (ditt konto) → Developer settings → GitHub Apps → New GitHub App*

- **GitHub App name:** valfritt unikt namn, t.ex. `nodia-pr-bot-<suffix>`
- **Homepage URL:** repots URL
- **Webhook:** avmarkera *Active*
- **Repository permissions:** enligt tabellen ovan
- **Where can this GitHub App be installed?** *Only on this account*
- Skapa appen → notera **Client ID** → *Generate a private key* (`.pem`-fil)
- *Install App* → ditt konto → **Only select repositories**: `NodiaApi` och `nodia`

### 2. Variabel och secret (i båda repona)
*Settings → Secrets and variables → Actions*

- **Variables** → `PR_BOT_CLIENT_ID` = appens Client ID
- **Secrets** → `PR_BOT_PRIVATE_KEY` = hela innehållet i `.pem`-filen

Radera `.pem`-filen lokalt efteråt.

### 3. Säkerhetsinställningar
*Settings → Advanced Security*

- ☑ Secret scanning och ☑ Push protection
- ☑ Dependabot alerts och ☑ Dependabot security updates

### 4. Pull Requests-inställningar
*Settings → General → Pull Requests*

- ☐ Allow merge commits
- ☑ Allow squash merging
- ☐ Allow rebase merging
- ☑ Always suggest updating pull request branches
- ☑ **Allow auto-merge**
- ☑ Automatically delete head branches (**NodiaApi**; se frontendens `CI.md` för `nodia`)

### 5. Actions-inställningar
*Settings → Actions → General*

- **Workflow permissions:** *Read repository contents and packages permissions*
- ☐ **Allow GitHub Actions to create and approve pull requests** (ska vara avstängd)
- **Approval for running fork pull request workflows:** *Require approval for all external contributors*

### 6. Merga workflowen till main
Pusha branchen `ci/pr-automation` och öppna en PR manuellt. Merga den när
`Restore, build & test` är grön. Rulesetet är ännu inte aktivt.

### 7. Importera rulesetet
*Settings → Rules → Rulesets → New ruleset → Import a ruleset* → välj
`.github/rulesets/main-protection.json`. Kontrollera att *Bypass list* är tom och att
*Enforcement status* är *Active*.

Alternativt med GitHub CLI:

```sh
gh api repos/Lirijes/NodiaApi/rulesets --method POST --input .github/rulesets/main-protection.json
```

### 8. Verifiera
1. Redigera en fil direkt på `main` i GitHubs webbgränssnitt → GitHub ska kräva att
   du skapar en ny branch (direkt commit till `main` är spärrad).
2. Pusha `feature/ci-smoke-test` med en ofarlig ändring (t.ex. i `DOCKER.md`) →
   en PR skapas med auto-merge påslaget, CI körs och PR:en squash-mergas automatiskt.
3. Pusha en ändring som får ett test att fallera → CI blir röd och PR:en mergas inte.

## Kända begränsningar

- Auto-merge reagerar på att en kontroll blir klar. Var CI redan grön innan
  auto-merge slogs på (eller innan rulesetet ändrades) händer ingenting – merga då
  manuellt eller pusha igen.
