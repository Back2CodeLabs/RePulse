# Lance le backend .NET et le frontend Angular dans deux terminaux séparés (développement)
$root = $PSScriptRoot

Start-Process powershell -ArgumentList "-NoExit", "-Command", "cd '$root\backend'; dotnet run --launch-profile http"
Start-Process powershell -ArgumentList "-NoExit", "-Command", "cd '$root\frontend'; npm start"

Write-Host "Backend  => http://localhost:5000"
Write-Host "Frontend => http://localhost:4200 (proxy /api -> backend)"
