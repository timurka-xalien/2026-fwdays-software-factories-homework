# Runs the built controller against the permanent database that Initialize-Database.ps1 prepared.
#   scripts/factory.ps1 run <projectId> <task.txt>
#   scripts/factory.ps1 --urls http://127.0.0.1:5080
# The controller is started as a DLL, so agents keep running when it stops.
$ErrorActionPreference = 'Stop'
$file = if ($env:FACTORY_DATABASE_FILE) { $env:FACTORY_DATABASE_FILE } else {
    Join-Path ([Environment]::GetFolderPath('LocalApplicationData', 'Create')) 'factory/database.txt'
}
if (-not (Test-Path -LiteralPath $file)) { throw 'Run scripts/Initialize-Database.ps1 first.' }
$controller = Join-Path (Split-Path $PSScriptRoot -Parent) 'src/Factory.Api/bin/Debug/net10.0/Factory.Api.dll'

$previous = $env:ConnectionStrings__Factory
try {
    $env:ConnectionStrings__Factory = (Get-Content -LiteralPath $file -Raw).Trim()
    dotnet $controller @args
    $code = $LASTEXITCODE
}
finally {
    $env:ConnectionStrings__Factory = $previous
}
exit $code
