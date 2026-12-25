# Creates the factory's permanent database on an installed PostgreSQL, or brings an existing one up to date.
# Run it again after a change that adds a migration.
#
# Only the first run needs the administrator password. psql asks for it itself, and it is not stored.
# The factory gets its own login and database. Their connection string is saved outside the repository.
param(
    [int] $Port = 5432,
    [string] $Admin = 'postgres',
    [ValidatePattern('^[a-z_][a-z0-9_]*$')]
    [string] $Database = 'factory'
)

$ErrorActionPreference = 'Stop'
$repository = Split-Path $PSScriptRoot -Parent
$file = if ($env:FACTORY_DATABASE_FILE) { $env:FACTORY_DATABASE_FILE } else {
    Join-Path ([Environment]::GetFolderPath('LocalApplicationData', 'Create')) 'factory/database.txt'
}

if (Test-Path -LiteralPath $file) {
    "Using the connection saved in $file"
}
else {
    $bytes = New-Object byte[] 24
    [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    $password = [BitConverter]::ToString($bytes).Replace('-', '')
    $sql = Join-Path ([IO.Path]::GetTempPath()) "factory-setup-$([guid]::NewGuid().ToString('N')).sql"
    Set-Content -LiteralPath $sql -Encoding ascii -Value @"
DO `$`$ BEGIN
  IF EXISTS (SELECT FROM pg_database WHERE datname = '$Database' AND pg_get_userbyid(datdba) <> '$Database') THEN
    RAISE EXCEPTION 'A database named $Database already belongs to someone else. Nothing was changed.';
  END IF;
END `$`$;
SELECT 'CREATE ROLE $Database LOGIN' WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname = '$Database') \gexec
ALTER ROLE $Database LOGIN PASSWORD '$password';
SELECT 'CREATE DATABASE $Database OWNER $Database ENCODING ''UTF8'' TEMPLATE template0'
  WHERE NOT EXISTS (SELECT FROM pg_database WHERE datname = '$Database') \gexec
"@
    try {
        "Creating the login and database '$Database'. psql asks for the password of '$Admin'."
        psql -X -q -v ON_ERROR_STOP=1 -h 127.0.0.1 -p $Port -U $Admin -d postgres -f $sql
        if ($LASTEXITCODE) { throw 'The database was not created.' }
    }
    finally {
        Remove-Item -LiteralPath $sql
    }
    New-Item -ItemType Directory -Force (Split-Path $file -Parent) | Out-Null
    Set-Content -LiteralPath $file -Encoding ascii `
        -Value "Host=127.0.0.1;Port=$Port;Database=$Database;Username=$Database;Password=$password"
    "Saved the connection in $file"
}

$previous = $env:ConnectionStrings__Factory
Push-Location $repository
try {
    $env:ConnectionStrings__Factory = (Get-Content -LiteralPath $file -Raw).Trim()
    dotnet build Factory.slnx --nologo -v quiet
    if ($LASTEXITCODE) { throw 'The build failed.' }
    'Applying migrations...'
    foreach ($module in 'Projects', 'Execution', 'Workflow', 'Verification', 'Infrastructure') {
        $project = if ($module -eq 'Infrastructure') { 'Factory.Infrastructure' } else { "Factory.Module.$module" }
        # Shown only on failure: a first run logs a harmless failed query for the missing history table.
        $log = dotnet ef database update --project "src/$project" --startup-project src/Factory.Api `
            --context "${module}DbContext" --no-build
        if ($LASTEXITCODE) {
            $log
            throw "The $module migrations failed."
        }
    }
    'The database is ready.'
}
finally {
    $env:ConnectionStrings__Factory = $previous
    Pop-Location
}
