#Requires -Version 7.4
# Default to an offline replay of the recorded Python answer. Only -Live contacts a running factory.
param(
    [switch] $Live,
    [string] $Candidate = (Join-Path $PSScriptRoot '../../KBD-01-Python/candidate'),
    [int] $Port = 5080,
    [string] $Report = (Join-Path ([IO.Path]::GetTempPath()) "kbd-$([guid]::NewGuid()).json")
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = (Resolve-Path "$PSScriptRoot/..").Path
$card = Get-Content -Raw -LiteralPath "$root/docs/KBD-01-Python.md"
$request = ($card -split '## Task sent to the factory\r?\n', 2)[1].Trim()
$recording = '65ec71dabcdca309588144a4748dff9ac29a9996'
if (Test-Path -LiteralPath $Report) { throw 'Choose a new report file.' }

function Send-FactoryRequest($path, $body) {
    Invoke-RestMethod -Method Post -Uri "$api/$path" -ContentType 'application/json; charset=utf-8' -Body ($body | ConvertTo-Json -Depth 6)
}

function Wait-FactoryTask($id) {
    do {
        Start-Sleep -Seconds 1
        $task = Invoke-RestMethod "$api/tasks/$id"
    } while ($task.state -eq 'Active' -and $task.stage -ne 'Done')
    return $task
}

function Invoke-ConverterTask($api, $source) {
    # A committed skeleton lets the baseline pass before there is an implementation.
    git init --quiet -b main $source
    New-Item -ItemType Directory -Path "$source/kbd","$source/tests" | Out-Null
    Set-Content "$source/.gitignore" "__pycache__/"
    Set-Content "$source/kbd/.gitkeep" ''
    Set-Content "$source/pyproject.toml" "[project]`nname = 'kbd-01'`nversion = '0.1.0'"
    Set-Content "$source/tests/test_metadata.py" @'
import pathlib, tomllib, unittest
class Metadata(unittest.TestCase):
    def test_project(self):
        self.assertEqual(tomllib.loads(pathlib.Path("pyproject.toml").read_text())["project"]["name"], "kbd-01")
'@
    git -C $source add .
    git -C $source -c user.name=Factory -c user.email=agent@factory.invalid -c commit.gpgsign=false commit --quiet -m 'Empty Python package'
    $project = Send-FactoryRequest projects @{
        name = "kbd-$([guid]::NewGuid())"; repository = $source; base = 'main'; model = 'haiku'
        checks = @('python -m compileall -q kbd tests', 'python -m unittest discover -s tests')
    }
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $draftId = (Send-FactoryRequest tasks @{ projectId = $project.projectId; kind = 'Holdout'; text = $request }).taskId
    $draft = Wait-FactoryTask $draftId
    $clock.Stop()
    $code = $null
    if ($draft.question.kind -eq 'Approval') {
        $decision = 'Approve'
        if ($Live) {
            Write-Host $draft.question.prompt
            if ((Read-Host 'Read the file and type Approve to run these checks, or anything else to stop') -cne 'Approve') {
                $decision = 'Stop'
            }
        }
        $null = Send-FactoryRequest "tasks/$draftId/answers" @{ questionId = $draft.question.questionId; answer = $decision }
        if ($decision -eq 'Approve') {
            $clock.Start()
            $id = (Send-FactoryRequest tasks @{ projectId = $project.projectId; holdoutTaskId = $draftId }).taskId
            $code = Wait-FactoryTask $id
            $clock.Stop()
        }
    }
    $runs = @(@($draft.attempts) + @($code.attempts) | Where-Object runState)
    $result = [ordered]@{
        mode = if ($Live) { 'live' } else { 'offline' }
        recordedAnswer = if (!$Live) { $recording }
        draftTask = $draftId
        codeTask = $code.taskId
        holdoutVersion = $draft.holdoutVersion
        verdict = if ($code.stage -eq 'Done') { 'Passed' } else { 'Incomplete' }
        question = if ($code) { $code.question.kind } else { $draft.question.kind }
        commit = $code.commitSha
        attempts = @($runs | Select-Object runId, runState, commitSha, verdict, verdictReason)
        seconds = [math]::Round($clock.Elapsed.TotalSeconds, 2)
        estimatedUsd = if (!$Live) { 0 } elseif (!($runs | Where-Object { $null -eq $_.costUsd })) {
            ($runs | Measure-Object costUsd -Sum).Sum
        }
    }
    $result | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $Report
    Write-Host "KBD-01 $($result.verdict) in $($result.seconds)s. Report saved to $Report"
    if ($result.verdict -ne 'Passed') { throw 'KBD-01 stopped before acceptance. See the report.' }
}

if ($Live) {
    Invoke-ConverterTask "http://127.0.0.1:$Port" ([IO.Directory]::CreateTempSubdirectory('kbd-source-').FullName)
    return
}

# Replay uses the stand-in and a disposable database. No user-configured API or provider.
if (!(Test-Path -LiteralPath $Candidate)) { throw 'Pass -Candidate pointing to the saved Step 3 Python checkout.' }
$suffix = [IO.Path]::GetExtension((Get-Command dotnet -CommandType Application | Select-Object -First 1).Source)
$standIn = (Resolve-Path "$root/tests/Factory.ClaudeStandIn/bin/Debug/net10.0/Factory.ClaudeStandIn$suffix").Path
& "$root/tests/Test-Migrations.ps1" -Scenario {
    param($connection, $cluster)
    $storage = "$cluster/factory"
    $replay = "$storage/replay"
    New-Item -ItemType Directory -Path $replay -Force | Out-Null
    git -C $Candidate archive --format=zip "--output=$cluster/answer.zip" $recording -- kbd tests
    [IO.Compression.ZipFile]::ExtractToDirectory("$cluster/answer.zip", "$replay/answer")
    # Synthetic drafting response. Generate a fresh unseen prefix outside Git and the coding request.
    $prefix = [guid]::NewGuid().ToString('N')
    $reply = @{ checks = @(@{
        requirement = 'Preserve the prefix, trailing whitespace, tabs and line endings exactly.'
        extension = 'py'
        command = 'python {script}'
        script = @"
import subprocess, sys
actual = subprocess.check_output([sys.executable, '-m', 'kbd'], input='$prefix\tGhbdtn \r\n'.encode())
sys.exit(actual != '$prefix\tПривет \r\n'.encode())
"@
    }) }
    $reply | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath "$replay/draft.json"
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $listener.Start()
    $url = "http://127.0.0.1:$($listener.LocalEndpoint.Port)"
    $listener.Stop()
    $start = [Diagnostics.ProcessStartInfo]::new('dotnet')
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.Environment['ConnectionStrings__Factory'] = $connection
    $start.Environment['Factory__DataDirectory'] = $storage
    $start.Environment['Factory__ClaudeCodeExecutable'] = $standIn
    $start.Environment['Logging__LogLevel__Default'] = 'Warning'
    $start.ArgumentList.Add("$root/src/Factory.Api/bin/Debug/net10.0/Factory.Api.dll")
    $start.ArgumentList.Add("--urls=$url")
    $hostProcess = [Diagnostics.Process]::Start($start)
    try {
        for ($i = 0; $i -lt 60; $i++) {
            if ($hostProcess.HasExited) { throw 'Replay controller exited.' }
            try { $null = Invoke-RestMethod "$url/health"; break } catch { Start-Sleep -Seconds 1 }
        }
        Invoke-ConverterTask $url "$cluster/source"
    } finally {
        if (!$hostProcess.HasExited) { $hostProcess.Kill($true); $hostProcess.WaitForExit() }
        $hostProcess.Dispose()
    }
}
