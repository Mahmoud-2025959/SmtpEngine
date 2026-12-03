# Restores, builds, generates the EF migration + SQL script and runs every test.
# All output goes to .verify\ so the results can be reviewed afterwards.
#   pwsh -File scripts\verify.ps1            (or: powershell -ExecutionPolicy Bypass -File scripts\verify.ps1)
$ErrorActionPreference = 'Continue'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root
$out = Join-Path $root '.verify'
New-Item -ItemType Directory -Force $out | Out-Null
Remove-Item (Join-Path $out '*') -Recurse -Force -ErrorAction SilentlyContinue

# Tests target net8.0; allow them to run on a newer runtime if .NET 8 is not installed.
$env:DOTNET_ROLL_FORWARD = 'Major'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$summary = Join-Path $out 'summary.txt'

function Step([string]$name, [string]$log, [scriptblock]$action) {
    $path = Join-Path $out $log
    Write-Host "==> $name" -ForegroundColor Cyan
    & $action *> $path
    $code = $LASTEXITCODE
    "$name : exit $code" | Add-Content $summary
    Write-Host "    exit $code  ($log)"
    return $code
}

"Started $(Get-Date -Format o)" | Set-Content $summary
Step 'sdks'    '00-sdks.log'    { dotnet --info } | Out-Null
Step 'restore' '01-restore.log' { dotnet restore SmtpEngine.sln } | Out-Null
$build = Step 'build' '02-build.log' { dotnet build SmtpEngine.sln --no-restore -c Debug }

if ($build -eq 0) {
    Step 'tool-restore' '03-tool-restore.log' { dotnet tool restore } | Out-Null
    if (-not (Test-Path 'src\SmtpEngine.Persistence\Migrations')) {
        Step 'migration' '04-migration.log' {
            dotnet tool run dotnet-ef migrations add InitialCreate --project src\SmtpEngine.Persistence --startup-project src\SmtpEngine.Persistence --output-dir Migrations
        } | Out-Null
    }
    New-Item -ItemType Directory -Force 'docs\database' | Out-Null
    Step 'sql-script' '05-sql-script.log' {
        dotnet tool run dotnet-ef migrations script --idempotent --project src\SmtpEngine.Persistence --startup-project src\SmtpEngine.Persistence -o docs\database\schema.sql
    } | Out-Null
    Step 'build-after-migration' '06-build2.log' { dotnet build SmtpEngine.sln -c Debug } | Out-Null
    Step 'test' '07-test.log' {
        dotnet test SmtpEngine.sln --no-build -c Debug --logger "trx;LogFileName=results.trx" --logger "console;verbosity=normal" --results-directory $out
    } | Out-Null
}
"Finished $(Get-Date -Format o)" | Add-Content $summary
Get-Content $summary
