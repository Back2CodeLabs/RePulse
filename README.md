# Repulse

Outil de scan de sécurité pour dépôts de code multi-sources (Azure DevOps on-prem et cloud). Repulse liste les dépôts et branches d'une ou plusieurs organisations Azure DevOps, détecte les frameworks utilisés et fait remonter les vulnérabilités connues associées.

## Architecture

- **backend/** — API .NET (`Repulse.Api`, .NET 10) qui interroge Azure DevOps via PAT (Personal Access Token) et orchestre l'analyse.
  - `Services/AzureDevOpsService.cs` — client Azure DevOps (REST API, auth Basic via PAT).
  - `Services/FrameworkCheckService.cs` — détection des frameworks/dépendances d'un dépôt.
  - `Services/VulnerabilityService.cs` — croisement des dépendances avec des vulnérabilités connues.
  - `Services/ScanOrchestrator.cs` — orchestration du scan sur l'ensemble des sources configurées.
  - `Controllers/RepositoriesController.cs` — API exposée au frontend.
- **frontend/** — application Angular (v22) : dashboard, sélection de dépôt/branche, affichage des frameworks et vulnérabilités détectées.

## Prérequis

- [.NET SDK 10](https://dotnet.microsoft.com/download)
- [Node.js](https://nodejs.org/) (v20+) et npm
- Angular CLI (`npm install -g @angular/cli`) — optionnel, `npx ng` fonctionne aussi

## Configuration

Le backend lit la liste des sources Azure DevOps depuis la configuration (`AzureDevOpsSources`). Le fichier `backend/appsettings.json` versionné n'en déclare aucune (une source sans `Organization` ou sans `PersonalAccessToken` est ignorée avec un avertissement). Structure d'une source :

```json
{
  "AzureDevOpsSources": [
    {
      "Label": "Example (On-Prem)",
      "Organization": "your-org",
      "Project": "your-project",
      "PersonalAccessToken": "",
      "ServerUrl": "https://your-tfs-server:port",
      "IgnoreSslErrors": false
    }
  ]
}
```

Pour développer avec vos vraies sources/PAT **sans les committer**, créez un fichier `backend/appsettings.Development.json` (ignoré par git, chargé automatiquement en environnement `Development`) avec la même structure :

```json
{
  "AzureDevOpsSources": [
    {
      "Label": "Mon organisation",
      "Organization": "mon-org",
      "Project": "mon-projet",
      "PersonalAccessToken": "xxxxxxxxxxxxxxxxxxxxxxxx",
      "ServerUrl": "",
      "IgnoreSslErrors": false
    }
  ]
}
```

- `ServerUrl` vide = Azure DevOps Cloud (`https://dev.azure.com`). Renseignez une URL pour un serveur on-prem (Azure DevOps Server / TFS).
- Le PAT doit avoir au minimum les droits de lecture sur **Code** (dépôts/branches).

D'autres clés de configuration (`backend/appsettings.json`) :

| Clé | Défaut | Rôle |
|---|---|---|
| `Scan:Branches` | `develop,staging,master,main` | Branches analysées (séparées par des virgules) |
| `Scan:CacheMinutes` | `15` | Durée de vie du cache des résultats de scan |
| `Scan:MaxConcurrentRequestsPerSource` | `8` | Appels simultanés max vers une même source Azure DevOps |
| `Scan:CsprojExcludePatterns` | `test` | Fragments de chemin des `.csproj` à ignorer (séparés par des virgules) |
| `GitHub:Token` | vide | Jeton GitHub (aucun scope requis) : quota de l'API Advisory 60 → 5 000 req/h |
| `AllowedOrigins` | `http://localhost:4200` | Origines CORS (utile en dev seulement ; en Docker, front et API partagent l'origine) |

Toute clé se surcharge par variable d'environnement en remplaçant `:` par `__` (ex. `Scan__Branches=main,develop`, `AzureDevOpsSources__0__PersonalAccessToken=...`).

## Lancer le projet

### Option rapide (Windows)

```powershell
./start.ps1
```

Ouvre deux terminaux : le backend (`http://localhost:5000`) et le frontend (`http://localhost:4200`, qui relaie `/api` vers le backend via `frontend/proxy.conf.json`).

### Manuellement

```bash
# Backend
cd backend
dotnet run

# Frontend (dans un autre terminal)
cd frontend
npm install
npm start
```

Le frontend est servi sur `http://localhost:4200` ; il appelle l'API en relatif (`/api/...`), relayée vers `http://localhost:5000` par le proxy de `ng serve`.

## Docker

Deux images (registre `myregistry.azurecr.io`, tags `:<VERSION>` et `:latest`) :

| Image | Contenu | Port |
|---|---|---|
| `repulse-back` | API .NET 10 (`mcr.microsoft.com/dotnet/aspnet:10.0`, utilisateur non-root) | 8080 |
| `repulse-front` | Angular servi par nginx non-root, qui relaie `/api` et `/health` vers le back (`BACKEND_URL`) | 8080 |

- **Build / push manuel** : `./docker-build.ps1 [-Push] [-Only front|back]` (version lue dans `VERSION`).
- **CI** : `azure-pipelines.yml` construit et pousse les deux images à chaque push sur `main` (connexion de service `DockerRegistryConnection`).
- **Déploiement** : `docker-compose.yml` (images seules, compatible éditeur de stack Portainer). Variables : `ADO_ORG`, `ADO_PROJECT`, `ADO_PAT`, `ADO_SERVER_URL` (vide = cloud), `ADO_LABEL`, `ADO_IGNORE_SSL`, `GITHUB_TOKEN`, `SCAN_BRANCHES`, `REPULSE_PORT`, `REPULSE_VERSION`.
- **Build local** : `docker compose -f docker-compose.yml -f docker-compose.build.yml up -d --build`.
- **AC interne** (Azure DevOps Server on-prem) : monter le certificat et définir `SSL_CERT_DIR=/certs:/etc/ssl/certs` plutôt que `IgnoreSslErrors`.
- **Volume** `/app/data` (back) : utilisateurs, clés de chiffrement des sessions, historique et dernier scan complet. À conserver.

## Connexion

L'utilisateur saisit son adresse, clique sur « Recevoir un code », puis saisit le code à 6 chiffres reçu par e-mail (valable 10 min, usage unique, 5 essais). Session de `SESSION_HOURS` h (cookie `rp_session`, HttpOnly). Limites anti-abus : 1 code/min et 5/h par adresse, 20 demandes et 60 vérifications/h par IP ; la réponse est identique que l'adresse soit autorisée ou non.

Peuvent se connecter : les `ADMIN_EMAILS`, les utilisateurs ajoutés dans la page **Admin**, et toute adresse d'un domaine de `ALLOWED_EMAIL_DOMAINS`. Retirer un utilisateur coupe sa session immédiatement. La page Admin permet aussi d'envoyer un e-mail de test (l'erreur Microsoft et un conseil s'affichent en cas d'échec) et de lancer un scan complet. La connexion Entra ID viendra remplacer ce mécanisme.

**Envoi des e-mails** :
- Microsoft 365 OAuth2 (recommandé) : `SMTP_PROVIDER=microsoft365`, `SMTP_USER`, `SMTP_FROM`, `SMTP_OAUTH_TENANT_ID`, `SMTP_OAUTH_CLIENT_ID`, `SMTP_OAUTH_CLIENT_SECRET` (permission `SMTP.SendAsApp`, principal de service Exchange, droit FullAccess sur la boîte).
- Microsoft 365 authentification simple : `SMTP_PASSWORD` au lieu de `SMTP_OAUTH_*` (⚠ désactivée par défaut par Microsoft fin décembre 2026).
- Autre serveur : `SMTP_PROVIDER` vide, `SMTP_HOST`, `SMTP_PORT`, `SMTP_SECURE`, `SMTP_STARTTLS`, `SMTP_TLS_INSECURE`.
- Mandrill : `MAIL_TRANSPORT=mandrill`, `MANDRILL_API_KEY`, `MANDRILL_FROM_EMAIL`.
- Développement : `DEV_SHOW_CODE=true` écrit les codes dans les logs.

## Scan planifié, historique et alertes

Un scan complet de tous les dépôts tourne toutes les `SCAN_SCHEDULE_HOURS` h (6 par défaut, `0` = désactivé) ; un administrateur peut aussi le lancer depuis la page Admin. Chaque scan ajoute une ligne à l'historique (page **Historique**, `GET /api/history?days=30`).

Si de nouvelles vulnérabilités de sévérité ≥ `ALERT_MIN_SEVERITY` (défaut `high`) apparaissent sur les branches `ALERT_BRANCHES` (défaut `master,main`) par rapport au scan précédent, **un seul e-mail groupé** part vers `ALERT_EMAILS` (dépôt, paquet, version installée, CVE, version corrective, lien). Le premier scan sert de référence et un dépôt nouvellement apparu non plus ne déclenche pas d'alerte : pas de rafale au démarrage.

## Tableau de bord

La page d'accueil résume le **dernier scan complet** (tous les dépôts, toutes les sources, branches d'un même dépôt fusionnées) en deux volets distincts :

- **Sécurité** : failles par sévérité, dépôts touchés, part transitive / corrigeable, évolution, dépôts les plus exposés, failles les plus graves et répandues (CVE, version corrective, nombre de dépôts).
- **Obsolescence** : chaque framework (Angular, .NET, .NET Framework, Node.js via `engines.node`, React, Vue) avec la version utilisée, **sa date de fin de support**, la dernière version et **sa date de fin de support** (source [endoflife.date](https://endoflife.date), recalculée à chaque affichage, cache 12 h ; le serveur doit pouvoir joindre `https://endoflife.date` — sinon un bandeau l'indique — ou un miroir via `EOL_API_URL`) ; composants hors support, en fin de support sous 6 mois, à monter de version, à jour.

Navigation : barre commune (Tableau de bord · Dépôts · Historique · Admin), bouton **← Retour** sur la page d'un dépôt ; l'écran Dépôts garde ses résultats, filtres et position au retour.

## Sources multi-projets

`Project` d'une source accepte un projet, une liste (`ProjetA,ProjetB`) ou `*` (tous les projets de l'organisation / collection). Chaque dépôt est lu dans son propre projet ; les écrans regroupent par source puis par projet (`Projet / dépôt`). Deux collections d'un même serveur (ex. `CollectionA` et `CollectionB`) = deux sources.

## US de remédiation (Azure DevOps)

Page d'un dépôt → **🛠 Créer une US** (ou « US pour ces failles » depuis un fichier) : choix des failles, aperçu détaillé (tableau par paquet avec version cible recommandée, avis avec score CVSS et liens, fichiers concernés, marche à suivre npm / NuGet / transitive / PyPI / Maven, critères d'acceptation), **Vérifier** (validation Azure DevOps sans création) puis **Créer l'US dans DevOps**. Type choisi selon le process du projet (User Story, Product Backlog Item, Issue…), priorité selon la pire faille, tags `RePulse; Sécurité`, lien vers le dépôt. Chaque champ a un bouton **Copier** (HTML collable dans Azure DevOps) si la création n'est pas possible. Les US créées sont mémorisées (`data/workitems.json`) et signalées dans la sélection. Le PAT de la source doit avoir le scope **Work Items (Read & write)**.

## Paquets corrigés en interne

Admin → **Paquets corrigés en interne** : choisir le ou les dépôts qui contiennent vos versions corrigées de paquets NuGet, servies par votre flux privé sous le même nom et la même version (ex. un dépôt organisé en `/Paquet/version/…`). L'inventaire est déduit de l'arborescence (`/Paquet/version/`, fichiers `id.version.nupkg`, sous-paquets `Paquet.Xxx.csproj`), avec pour date de correctif le dernier commit du dossier.

Dans les autres dépôts, une faille NuGet sur un paquet / une version de l'inventaire :
- avis publié **avant** le correctif → **corrigé en interne** : hors compteurs, listée à part (écrans, Excel, API, MCP) ;
- avis publié **après** → reste comptée, marquée **à vérifier** (le correctif interne ne la couvre peut-être pas).

Une remarque signale les dépôts sans `nuget.config` déclarant un flux autre que nuget.org (le flux peut être déclaré au niveau machine).

## API, agents et MCP

- **Swagger** : `/api/swagger` (document OpenAPI : `/api/openapi/v1.json`), réservé aux sessions.
- **Clés d'API** : Admin → Clés d'API (création — clé affichée une seule fois —, révocation, dernière utilisation). En-tête `Authorization: Bearer rp_…` ou `X-Api-Key`. Une clé lit les résultats (GET) et demande des analyses ; jamais d'administration, d'actualisation globale ni de création d'US.
- **Analyse par un agent** : `POST /api/agent/scan` `{ "url": "https://…/{projet}/_git/{dépôt}" }` (ou `repo` + `project` + `source`) → failles (score CVSS, version corrective, fichiers) et frameworks (fin de support) par branche ; `GET /api/agent/repos?query=`, `GET /api/agent/report?url=` (dernier scan complet).
- **MCP** (Streamable HTTP) : `POST /api/mcp`, outils `list_repos`, `scan_repo`, `get_repo_vulnerabilities`, `get_dashboard`, `get_eol_status`. Claude Code : `claude mcp add --transport http repulse https://<repulse>/api/mcp --header "Authorization: Bearer rp_…"`.

## Dépôts actifs

Page **Admin → Dépôts actifs** : une case par dépôt (toutes sources), avec la date du dernier commit ; bouton « Désactiver sans commit depuis 12 mois ». Un dépôt inactif n'est plus scanné et disparaît immédiatement de tous les écrans (tableau de bord, dépôts, sélection, historique — y compris les courbes des scans 1.4.0+), sans attendre un nouveau scan. Stocké dans `data/repo-settings.json`.

## Version

Fichier `VERSION` à la racine = seule référence : lu par le backend en build local (`.csproj`), passé aux images Docker par `docker-build.ps1` et le pipeline (`--build-arg APP_VERSION`), recopié dans `frontend/package.json` au build de l'image. Affiché dans la barre de menu (et la version de l'API si elle diffère), renvoyé par `GET /api/version` et `/health`. À chaque montée de version : modifier `VERSION` (et `frontend/package.json` pour `npm start` en local).

## Historique et évolution

Chaque scan complet est **archivé** (`data/scans/*.json.gz`, conservé `SNAPSHOT_DAYS` jours, 90 par défaut) et exportable en Excel depuis la page Historique. L'historique (`HISTORY_DAYS`, 365 j) garde les compteurs globaux, par source et **par dépôt** : courbes globales / par source (Historique) et par dépôt (onglet **Évolution** de la page du dépôt).

## Export Excel

Bouton **⬇ Excel** du tableau de bord (dépôts sélectionnés, `GET /api/repositories/export?repoIds=…`) et de la page Historique (dernier scan complet, toutes sources, `GET /api/history/last/export`). Un onglet par type d'information, une ligne par élément, sans formule, filtres et en-têtes figés ; chaque onglet commence par Source / Projet / Dépôt / Branche pour croiser les feuilles :

| Onglet | Contenu |
|---|---|
| Synthèse | une ligne par dépôt et par branche : dernier commit, nombre de paquets, vulnérabilités par sévérité, frameworks obsolètes, erreurs |
| Vulnérabilités | une ligne par avis : écosystème, paquet, version, directe / transitive, sévérité, GHSA, CVE, titre, version corrective, lien |
| Frameworks | Angular / .NET / Node : version actuelle, dernière version, statut |
| Paquets | inventaire complet des dépendances (transitives comprises avec `package-lock.json`), vulnérable oui / non |
| Fichiers analysés | `package.json`, `package-lock.json`, `.csproj`, `Directory.Packages.props` lus |
| Erreurs | limites du scan (fichier illisible, version introuvable, source en erreur…) |

## Consultation d'un dépôt

Clic sur le nom d'un dépôt (tableau de bord, historique) : page **Dépôt** en lecture seule, avec choix de la branche, arborescence dépliable (chargée à la demande), filtre **Fichiers avec failles** (fichiers qui déclarent un paquet vulnérable — `package-lock.json`, `.csproj`, `Directory.Packages.props`… — avec la liste des failles et les lignes concernées surlignées), aperçu des fichiers texte (1 Mo max, numéros de ligne), téléchargement, README du dossier affiché, 50 derniers commits et onglet Analyse (résultat du scan). L'état est dans l'URL : un lien vers un fichier se partage. Les accès passent par le PAT de la source (scope *Code (Read)* suffisant) : tout utilisateur connecté à RePulse voit ce que ce PAT voit.

## Détection des vulnérabilités

Par défaut (`VULN_PROVIDER=osv`), via [OSV.dev](https://osv.dev) (agrège GitHub Advisory, npm, PyPA…), sans clé ni quota :

| Écosystème | Fichiers lus |
|---|---|
| npm | `package-lock.json` (versions installées, **dépendances transitives comprises**), sinon `package.json` |
| NuGet | `.csproj` + `Directory.Packages.props` (gestion centralisée des versions, le plus proche du projet) |
| PyPI | `requirements.txt` (versions épinglées `==`) |
| Maven | `pom.xml` (versions explicites, `${propriétés}` du pom résolues) |

Chaque faille porte son **score CVSS** (0-10) et son vecteur : calculé depuis le vecteur CVSS v3.x de l'avis ; pour les avis publiés uniquement en CVSS v4, score repris de GitHub Advisory (cache disque `data/cvss-scores.json`, 60 avis/h sans jeton, `GITHUB_TOKEN` recommandé ; un score manquant est complété au scan suivant). Les doublons entre bases (GHSA / PYSEC / CVE) sont fusionnés ; la sévérité vient de l'avis GitHub ou, à défaut, du score CVSS v3. `VULN_PROVIDER=legacy` revient à l'ancien mode (API npm + GitHub Advisory, npm et NuGet uniquement).

## Supervision

- `GET /health` : liveness du backend.
- `GET /health/sources` : interroge chaque source Azure DevOps avec son PAT ; `200` si toutes répondent, `503` sinon (PAT expiré, serveur injoignable…), avec le détail par source.
- `GET /metrics` : format Prometheus pour Grafana (dernier scan complet) — `repulse_vulnerabilities{source,repo,branch,severity}`, `repulse_frameworks_outdated`, `repulse_branch_last_commit_timestamp_seconds`, `repulse_source_up`, `repulse_last_full_scan_timestamp_seconds`, `repulse_full_scan_running`. Protégé par `METRICS_TOKEN` (Bearer) s'il est défini.

Ces trois points d'accès ne demandent pas de session ; tout le reste de l'API (`/api/...`) exige d'être connecté.

## Évolutions de ce fork (par rapport à Back2CodeLabs/RePulse)

- **Docker** : images front/back, compose Portainer, pipeline Azure DevOps, `docker-build.ps1`, fichier `VERSION`.
- **Front** : URL d'API relative (n'est plus figée sur `http://localhost:5000`), proxy de dev, suppression du gabarit Angular inutilisé.
- **Vulnérabilités NuGet** : chaque avis GitHub était signalé quelle que soit la version installée (`IsVersionAffected` renvoyait toujours `true`) → filtrage par l'API sur `paquet@version`, `first_patched_version` correctement lu, avis retirés ignorés, paquets dédoublonnés entre `.csproj`, cache 6 h, jeton GitHub optionnel, échecs (quota) remontés dans les diagnostics au lieu d'un « 0 vulnérabilité » trompeur.
- **Détection .NET** : `net10.0` était lu comme « .NET 1 » ; prise en charge de `net8.0-windows`, `netcoreappX.Y`, .NET Framework (`net48`…) ; URL des métadonnées .NET mise à jour (l'ancien CDN `dotnetcli.azureedge.net` est retiré).
- **Lecture des `.csproj`** : parseur XML (attribut ou élément `Version`, `Update`, ordre quelconque des attributs).
- **Scan** : branches configurables (ajout de `main`), cache par filtre avec sa propre date (une date globale invalidait mal les entrées), limitation des appels simultanés par source, filtres `.csproj` propres au client rendus configurables.
- **Connexion** par e-mail + code, page Admin (utilisateurs, e-mail de test, scan complet).
- **Scan planifié, historique, alertes e-mail** et **/metrics** Prometheus.
- **OSV.dev** : npm (lockfile, transitives), NuGet (`Directory.Packages.props`), PyPI, Maven.
- **1.5.2** : inventaire des correctifs internes sans les projets de tests / benchmarks.
- **1.5.1** : paquets corrigés en interne : « corrigé en interne » / « à vérifier » ; export Excel : colonnes Statut, Publié le, Correctif interne, onglet Frameworks avec fins de support (dates à jour à l'export).
- **1.5.0** : sources multi-projets et affichage par projet, US de remédiation Azure DevOps (aperçu, création, copie), Swagger, clés d'API agents, `POST /api/agent/scan`, serveur MCP.
- **1.4.3** : score CVSS (et vecteur) sur chaque faille : tableau de bord, détail de branche, fichiers avec failles, export Excel.
- **1.4.2** : liste des dépôts d'une faille dépliée vers le bas avec « Replier », dépôts actifs / inactifs (Admin), numéro de version affiché et propagé aux images.
- **1.4.1** : dépôts concernés par chaque faille (dépliables), fins de support calculées à l'affichage (y compris anciens scans), versions antérieures au plus vieux cycle référencé = hors support, bandeau si endoflife.date injoignable.
- **1.4.0** : tableau de bord sécurité / obsolescence avec dates de fin de support, navigation commune et retour, scans archivés exportables, évolution par dépôt.
- **1.3.0** : arborescence dépliable, filtre des fichiers liés à une faille, lignes surlignées, colonne Fichiers dans l'export.
- **1.2.0** : export Excel exhaustif, regroupement par source (tableau de bord, sélection, historique), consultation des dépôts, branche `main` affichée sur les cartes, recherche du tableau de bord réactive.
- **Robustesse** : un `HttpClient` réutilisé par source (au lieu d'un par requête), caches thread-safe, paramètres d'URL échappés, erreurs d'authentification Azure DevOps remontées, endpoint `/health/sources`.

## Sécurité

Ne committez jamais de Personal Access Token en clair. `backend/appsettings.Development.json` (et tout `appsettings.*.Local.json`) est exclu du dépôt via `.gitignore` — c'est là que doivent vivre vos vrais tokens en local.
