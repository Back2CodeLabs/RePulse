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
- ⚠ L'application n'a pas d'authentification : ne l'exposer que sur le réseau interne ou derrière un middleware d'auth Traefik.

## Supervision

- `GET /health` : liveness du backend.
- `GET /health/sources` : interroge chaque source Azure DevOps avec son PAT ; `200` si toutes répondent, `503` sinon (PAT expiré, serveur injoignable…), avec le détail par source.

## Évolutions de ce fork (par rapport à Back2CodeLabs/RePulse)

- **Docker** : images front/back, compose Portainer, pipeline Azure DevOps, `docker-build.ps1`, fichier `VERSION`.
- **Front** : URL d'API relative (n'est plus figée sur `http://localhost:5000`), proxy de dev, suppression du gabarit Angular inutilisé.
- **Vulnérabilités NuGet** : chaque avis GitHub était signalé quelle que soit la version installée (`IsVersionAffected` renvoyait toujours `true`) → filtrage par l'API sur `paquet@version`, `first_patched_version` correctement lu, avis retirés ignorés, paquets dédoublonnés entre `.csproj`, cache 6 h, jeton GitHub optionnel, échecs (quota) remontés dans les diagnostics au lieu d'un « 0 vulnérabilité » trompeur.
- **Détection .NET** : `net10.0` était lu comme « .NET 1 » ; prise en charge de `net8.0-windows`, `netcoreappX.Y`, .NET Framework (`net48`…) ; URL des métadonnées .NET mise à jour (l'ancien CDN `dotnetcli.azureedge.net` est retiré).
- **Lecture des `.csproj`** : parseur XML (attribut ou élément `Version`, `Update`, ordre quelconque des attributs).
- **Scan** : branches configurables (ajout de `main`), cache par filtre avec sa propre date (une date globale invalidait mal les entrées), limitation des appels simultanés par source, filtres `.csproj` propres au client rendus configurables.
- **Robustesse** : un `HttpClient` réutilisé par source (au lieu d'un par requête), caches thread-safe, paramètres d'URL échappés, erreurs d'authentification Azure DevOps remontées, endpoint `/health/sources`.

## Sécurité

Ne committez jamais de Personal Access Token en clair. `backend/appsettings.Development.json` (et tout `appsettings.*.Local.json`) est exclu du dépôt via `.gitignore` — c'est là que doivent vivre vos vrais tokens en local.
