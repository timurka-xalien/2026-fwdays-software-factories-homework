# Run from the repository root after dotnet build.
# Use the installed PostgreSQL binaries with a private, disposable data directory.
#Requires -Version 7.4
param(
    [Alias('IncludeMessaging')][switch] $IncludeTests,
    [string] $TestFilter,
    [scriptblock] $Scenario
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$cluster = Join-Path $tempRoot "factory-check-$([guid]::NewGuid().ToString('N'))"
$listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$listener.Start()
$port = $listener.LocalEndpoint.Port
$listener.Stop()

$previousPassword = $env:PGPASSWORD
$started = $false
New-Item -ItemType Directory -Path $cluster | Out-Null
try {
    $env:PGPASSWORD = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    $data = Join-Path $cluster 'data'
    $passwordFile = Join-Path $cluster 'initpw'
    Set-Content -LiteralPath $passwordFile -Value $env:PGPASSWORD -Encoding ascii
    initdb -D $data -U factory_check --auth=scram-sha-256 --pwfile=$passwordFile --encoding=UTF8 --locale=C
    Remove-Item -LiteralPath $passwordFile
    $options = "-h 127.0.0.1 -p $port"
    if ($IsLinux) { $options += " -k '$cluster'" }
    pg_ctl -D $data -l "$cluster/server.log" -o $options -w start
    $started = $true
    createdb -h 127.0.0.1 -p $port -U factory_check -w factory_check
    $connection = "Host=127.0.0.1;Port=$port;Database=factory_check;Username=factory_check"

    function Get-FactoryTables {
        psql -X -w -h 127.0.0.1 -p $port -U factory_check -d factory_check -At -c @'
SELECT schemaname || '.' || tablename FROM pg_tables
WHERE schemaname NOT IN ('pg_catalog', 'information_schema')
ORDER BY 1;
'@
    }

    $expected = @()
    foreach ($module in 'Projects', 'Execution', 'Workflow', 'Verification', 'Infrastructure') {
        $project = if ($module -eq 'Infrastructure') { 'Factory.Infrastructure' } else { "Factory.Module.$module" }
        dotnet ef database update --project "src/$project" --startup-project src/Factory.Api `
            --context "${module}DbContext" --no-build --connection $connection

        $expected += "$($module.ToLowerInvariant()).migration_history"
        if ($module -eq 'Projects') {
            $expected += 'projects.projects', 'projects.configuration_versions'
        }
        if ($module -eq 'Execution') {
            $expected += 'execution.agent_runs', 'execution.attempts', 'execution.cli_runs'
        }
        if ($module -eq 'Workflow') {
            $expected += 'workflow.tasks', 'workflow.questions', 'workflow.human_decisions', 'workflow.continuations', 'workflow.authorization_checks',
                'workflow.agent_tasks', 'workflow.agent_attempts', 'workflow.agent_questions'
        }
        if ($module -eq 'Verification') {
            $expected += 'verification.reports'
        }
        if ($module -eq 'Infrastructure') {
            $expected += 'infrastructure.inbox', 'infrastructure.outbox', 'infrastructure.event_log',
                'infrastructure.outbox_routes', 'infrastructure.outbox_deliveries'
        }
        $tables = @(Get-FactoryTables)
        if (Compare-Object $expected $tables) {
            throw "Unexpected tables after $module migration. Found $($tables -join ', ')"
        }
    }
    $tables
    if ($Scenario) {
        & $Scenario $connection $cluster
    }
    if ($IncludeTests -or $TestFilter) {
        $previousPort = $env:FACTORY_TEST_PORT
        try {
            $env:FACTORY_TEST_PORT = $port
            $options = if ($TestFilter) { @('--filter', $TestFilter) } else { @() }
            dotnet test Factory.slnx --no-build --logger "console;verbosity=normal" @options
        }
        finally {
            $env:FACTORY_TEST_PORT = $previousPort
        }
    }
}
finally {
    $env:PGPASSWORD = $previousPassword
    if ($started) { pg_ctl -D $data -m fast -w stop }
    if ((Test-Path -LiteralPath $cluster) -and !(Test-Path -LiteralPath "$cluster/data/postmaster.pid")) {
        $resolved = (Resolve-Path -LiteralPath $cluster).Path
        if ($resolved -eq $cluster -and (Split-Path $resolved -Parent) -eq $tempRoot.TrimEnd('\', '/') -and
            (Split-Path $resolved -Leaf) -match '^factory-check-[0-9a-f]{32}$') {
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
}
