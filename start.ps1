# Lance le backend .NET et le frontend Angular dans deux terminaux séparés (développement)
$root = $PSScriptRoot

# Variables d'environnement de dev (ADMIN_EMAILS, DEV_SHOW_CODE...) : voir backend/.env.example
$envFile = "$root\backend\.env"
$envSetters = ""
if (Test-Path $envFile) {
    Get-Content $envFile | ForEach-Object {
        $line = $_.Trim()
        if ($line -and -not $line.StartsWith("#") -and $line.Contains("=")) {
            $key, $value = $line.Split("=", 2)
            $envSetters += "`$env:$($key.Trim())='$($value.Trim())'; "
        }
    }
} else {
    Write-Warning "backend\.env absent : copier backend\.env.example vers backend\.env (ADMIN_EMAILS requis pour se connecter)."
}

Start-Process powershell -ArgumentList "-NoExit", "-Command", "$envSetters cd '$root\backend'; dotnet run --launch-profile http"
Start-Process powershell -ArgumentList "-NoExit", "-Command", "cd '$root\frontend'; npm start"

Write-Host "Backend  => http://localhost:5000"
Write-Host "Frontend => http://localhost:4200 (proxy /api -> backend)"
