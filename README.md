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

Le backend lit la liste des sources Azure DevOps depuis la configuration (`AzureDevOpsSources`). Le fichier `backend/appsettings.json` versionné ne contient qu'un exemple sans secret :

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

| Clé | Rôle |
|---|---|
| `AllowedOrigins` | Origines CORS autorisées pour le frontend |
| `Urls` | URL d'écoute du backend |

## Lancer le projet

### Option rapide (Windows)

```powershell
./start.ps1
```

Ouvre deux terminaux : le backend (`http://localhost:5000`) et le frontend (`http://localhost:4200`).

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

Le frontend est servi sur `http://localhost:4200` et consomme l'API backend (`http://localhost:5083` en profil `http` via `dotnet run`, `http://localhost:5000` via `start.ps1`).

## Sécurité

Ne committez jamais de Personal Access Token en clair. `backend/appsettings.Development.json` (et tout `appsettings.*.Local.json`) est exclu du dépôt via `.gitignore` — c'est là que doivent vivre vos vrais tokens en local.
