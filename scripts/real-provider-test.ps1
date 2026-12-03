# Runs the real-provider test (HTML + Arabic + attachment over STARTTLS + AUTH) against a real SMTP account.
# The password is read without echo and only lives in this PowerShell process.
#   powershell -ExecutionPolicy Bypass -File scripts\real-provider-test.ps1
param(
    [string]$SmtpHost = 'smtp.gmail.com',
    [int]$Port = 587,
    [ValidateSet('StartTls', 'ImplicitTls')][string]$Tls = 'StartTls',
    [ValidateSet('Plain', 'Login')][string]$Auth = 'Login'
)
$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot -Parent)

$user = Read-Host 'SMTP username (e.g. you@gmail.com)'
$secure = Read-Host 'App password (16 characters, input hidden)' -AsSecureString
$to = Read-Host "Recipient EMAIL ADDRESS (press Enter to send to $user)"
if ([string]::IsNullOrWhiteSpace($to)) { $to = $user }
if ($to -notmatch '^[^@\s]+@[^@\s]+\.[^@\s]+$') {
    Write-Host "'$to' is not an email address. Run the script again and enter an address like name@gmail.com." -ForegroundColor Red
    exit 1
}

$bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
try {
    $env:SMTPENGINE_REAL_PASSWORD = ([Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr)) -replace '\s', ''
} finally {
    [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
}
$env:SMTPENGINE_REAL_HOST = $SmtpHost
$env:SMTPENGINE_REAL_PORT = "$Port"
$env:SMTPENGINE_REAL_TLS = $Tls
$env:SMTPENGINE_REAL_AUTH = $Auth
$env:SMTPENGINE_REAL_USER = $user
$env:SMTPENGINE_REAL_FROM = $user
$env:SMTPENGINE_REAL_TO = $to
$env:DOTNET_ROLL_FORWARD = 'Major'

$out = Join-Path (Get-Location) '.verify'
New-Item -ItemType Directory -Force $out | Out-Null
try {
    dotnet test tests\SmtpEngine.Tests --filter "FullyQualifiedName~RealSmtpProviderTests" `
        --logger "trx;LogFileName=real-provider.trx" --logger "console;verbosity=normal" --results-directory $out
    Write-Host "Exit code: $LASTEXITCODE  (results: .verify\real-provider.trx)"
} finally {
    Remove-Item Env:SMTPENGINE_REAL_PASSWORD -ErrorAction SilentlyContinue
}
