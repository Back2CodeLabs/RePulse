<#
  Construit les images Docker de RePulse (front Angular/nginx et back .NET) en les taguant avec le
  numéro de version du fichier VERSION (en plus de :latest), puis les pousse si -Push est passé.

  Images produites (par défaut) :
    myregistry.azurecr.io/repulse-front:<version> et :latest
    myregistry.azurecr.io/repulse-back:<version>  et :latest

  Prérequis pour -Push : être connecté au registre (az acr login --name myregistry,
  ou docker login myregistry.azurecr.io).

  Usage :
    ./docker-build.ps1                         # build local des deux images
    ./docker-build.ps1 -Push                   # build puis push des deux tags de chaque image
    ./docker-build.ps1 -Only front -Push       # une seule image (front ou back)
    ./docker-build.ps1 -Registry "autre.azurecr.io" -Prefix "repulse"
#>
param(
  [string]$Registry = 'myregistry.azurecr.io',
  [string]$Prefix = 'repulse',
  [ValidateSet('all', 'front', 'back')]
  [string]$Only = 'all',
  [switch]$Push
)
$ErrorActionPreference = 'Stop'

$versionFile = Join-Path $PSScriptRoot 'VERSION'
if (-not (Test-Path $versionFile)) { throw "Fichier VERSION introuvable ($versionFile)." }
$version = (Get-Content -Path $versionFile -Raw).Trim()
if (-not $version) { throw "Fichier VERSION vide." }

$components = if ($Only -eq 'all') { @('front', 'back') } else { @($Only) }
$contexts = @{ front = 'frontend'; back = 'backend' }

foreach ($component in $components) {
  $context = Join-Path $PSScriptRoot $contexts[$component]
  $image = "$Registry/$Prefix-$component"
  $tagLatest = "${image}:latest"
  $tagVersion = "${image}:$version"

  Write-Host "Build $tagVersion (+ $tagLatest)..."
  # APP_VERSION : affiché dans le site (front) et renvoyé par /api/version (back)
  docker build --build-arg APP_VERSION=$version -t $tagLatest -t $tagVersion $context
  if ($LASTEXITCODE -ne 0) { throw "docker build ($component) a échoué." }

  if ($Push) {
    foreach ($tag in @($tagLatest, $tagVersion)) {
      Write-Host "Push $tag..."
      docker push $tag
      if ($LASTEXITCODE -ne 0) { throw "docker push ($tag) a échoué. Connecté au registre ? (az acr login --name $($Registry.Split('.')[0]))" }
    }
  }

  Write-Host "OK : $tagVersion"
}
