# End-to-end rehearsal of the mandatory demonstration.
# Starts 4 fake SMTP servers (normal / tempfail-once / permfail / drop-after-data), the API and TWO workers,
# then drives every demo step through the REST API and records PASS/FAIL + evidence in .verify\demo.
#   powershell -ExecutionPolicy Bypass -File scripts\demo-rehearsal.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root
$out = Join-Path $root '.verify\demo'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory -Force $out | Out-Null
$checks = Join-Path $out 'checks.txt'
$procs = @()

function Check([string]$name, [bool]$ok, [string]$detail = '') {
    $line = '{0}  {1}  {2}' -f ($(if ($ok) { 'PASS' } else { 'FAIL' })), $name, $detail
    Add-Content -Path $checks -Value $line -Encoding UTF8
    if ($ok) { Write-Host $line -ForegroundColor Green } else { Write-Host $line -ForegroundColor Red }
}
function Save([string]$file, $obj) { $obj | ConvertTo-Json -Depth 12 | Out-File (Join-Path $out $file) -Encoding UTF8 }

$base = 'http://localhost:5180'
$admin = @{ 'X-Api-Key' = 'dev-admin-key-change-me' }
$sender = @{ 'X-Api-Key' = 'dev-sender-key-change-me' }
function Api([string]$method, [string]$path, $body = $null, $headers = $admin) {
    $req = @{ Method = $method; Uri = "$base$path"; Headers = $headers; ContentType = 'application/json; charset=utf-8' }
    if ($null -ne $body) { $req.Body = [Text.Encoding]::UTF8.GetBytes(($body | ConvertTo-Json -Depth 12)) }
    try { return @{ Status = 200; Body = (Invoke-RestMethod @req) } }
    catch {
        $code = 0; $text = ''
        if ($_.Exception.Response) {
            $code = [int]$_.Exception.Response.StatusCode
            try { $text = (New-Object IO.StreamReader($_.Exception.Response.GetResponseStream())).ReadToEnd() } catch { }
        }
        return @{ Status = $code; Body = $text }
    }
}
function WaitStatus([string]$id, [string[]]$wanted, [int]$seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    do {
        $s = (Api GET "/api/emails/$id" $null $sender).Body
        if ($s -and ($wanted -contains $s.status)) { return $s }
        Start-Sleep -Milliseconds 700
    } while ((Get-Date) -lt $deadline)
    return $s
}

try {
    Write-Host '==> build' -ForegroundColor Cyan
    dotnet build SmtpEngine.sln -c Debug *> (Join-Path $out 'build.log')
    if ($LASTEXITCODE -ne 0) { throw 'Build failed - see .verify\demo\build.log' }

    # ---- shared environment for API + workers ----
    $env:DOTNET_ROLL_FORWARD = 'Major'
    $env:ASPNETCORE_ENVIRONMENT = 'Development'
    $env:DOTNET_ENVIRONMENT = 'Development'
    $bytes = New-Object byte[] 32; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    $env:SmtpEngine__Security__CredentialEncryption__ActiveKeyId = 'k1'
    $env:SmtpEngine__Security__CredentialEncryption__Keys__k1 = [Convert]::ToBase64String($bytes)
    $env:SmtpEngine__Retry__BaseDelaySeconds = '5'
    $env:SmtpEngine__Retry__MaxAttempts = '3'
    $env:SmtpEngine__Retry__JitterFactor = '0'
    $env:SmtpEngine__Queue__PollingIntervalSeconds = '1'
    $env:SmtpEngine__Queue__BatchSize = '5'
    $env:SmtpEngine__Transport__LogTranscript = 'true'

    $localDb = $false
    try { sqllocaldb info *> $null; $localDb = ($LASTEXITCODE -eq 0) } catch { $localDb = $false }
    if ($localDb) {
        sqllocaldb start MSSQLLocalDB *> $null
        $dbName = 'SmtpEngineDemo_' + (Get-Date -Format 'yyyyMMdd_HHmmss')
        $env:SmtpEngine__Database__Provider = 'SqlServer'
        $env:ConnectionStrings__SmtpEngine = "Server=(localdb)\MSSQLLocalDB;Database=$dbName;Trusted_Connection=True"
        Write-Host "Database: SQL Server LocalDB ($dbName)"
    } else {
        $env:SmtpEngine__Database__Provider = 'Sqlite'
        $env:ConnectionStrings__SmtpEngine = "Data Source=$out\demo.db"
        Write-Host 'Database: SQLite (LocalDB not found)'
    }
    Add-Content $checks "Database provider: $env:SmtpEngine__Database__Provider" -Encoding UTF8

    # ---- fake SMTP servers ----
    $fakeDll = Join-Path $root 'tests\SmtpEngine.FakeSmtpServer\bin\Debug\net8.0\SmtpEngine.FakeSmtpServer.dll'
    $servers = [ordered]@{ normal = 2525; 'tempfail-once' = 2526; permfail = 2527; 'drop-after-data' = 2528; latency = 2529 }
    foreach ($s in $servers.Keys) {
        $procs += Start-Process dotnet -ArgumentList "`"$fakeDll`" --port $($servers[$s]) --scenario $s" -PassThru -WindowStyle Hidden `
            -RedirectStandardOutput (Join-Path $out "fake-$s.log") -RedirectStandardError (Join-Path $out "fake-$s.err")
    }

    # ---- API, then two workers ----
    $apiDir = Join-Path $root 'src\SmtpEngine.API\bin\Debug\net8.0'
    $env:SmtpEngine__Database__ApplyMigrationsOnStartup = 'true'
    $procs += Start-Process dotnet -ArgumentList "SmtpEngine.API.dll --urls $base" -WorkingDirectory $apiDir -PassThru -WindowStyle Hidden `
        -RedirectStandardOutput (Join-Path $out 'api.log') -RedirectStandardError (Join-Path $out 'api.err')
    $healthy = $false
    for ($i = 0; $i -lt 90 -and -not $healthy; $i++) {
        Start-Sleep 1
        try { $healthy = ((Invoke-WebRequest "$base/health" -UseBasicParsing -TimeoutSec 3).StatusCode -eq 200) } catch { }
    }
    Check 'API started, database migrated, /health = 200' $healthy
    if (-not $healthy) { throw 'API did not start - see .verify\demo\api.log / api.err' }

    $env:SmtpEngine__Database__ApplyMigrationsOnStartup = 'false'
    $workerDir = Join-Path $root 'src\SmtpEngine.Worker\bin\Debug\net8.0'
    foreach ($n in 1, 2) {
        $procs += Start-Process dotnet -ArgumentList 'SmtpEngine.Worker.dll' -WorkingDirectory $workerDir -PassThru -WindowStyle Hidden `
            -RedirectStandardOutput (Join-Path $out "worker$n.log") -RedirectStandardError (Join-Path $out "worker$n.err")
    }

    $pins = @{}
    foreach ($s in $servers.Keys) {
        for ($i = 0; $i -lt 30 -and -not $pins[$s]; $i++) {
            $m = Select-String -Path (Join-Path $out "fake-$s.log") -Pattern 'PinnedCertificateThumbprint\): ([0-9A-F]+)' -ErrorAction SilentlyContinue
            if ($m) { $pins[$s] = $m.Matches[0].Groups[1].Value } else { Start-Sleep 1 }
        }
    }
    Check 'Five fake SMTP servers listening (pins read)' ($pins.Count -eq 5)

    # ---- 1/2/3: configurations, validation, AUTH LOGIN / PLAIN, transcript ----
    function NewConfig([string]$name, [int]$port, [string]$pin, [string]$auth = 'Login', [string]$password = 'demo-password') {
        $r = Api POST '/api/smtp-configurations' @{
            name = $name; host = 'localhost'; port = $port; tlsMode = 'StartTls'; authMechanism = $auth
            username = 'demo'; password = $password; senderAddress = 'engine@smtp-engine.local'; senderDisplayName = 'SMTP Engine Demo'
            connectionTimeoutSeconds = 10; commandTimeoutSeconds = 15; maxConcurrentConnections = 3; maxMessagesPerMinute = 6000
            pinnedCertificateThumbprint = $pin }
        return $r.Body
    }
    $cfg = @{}
    foreach ($s in $servers.Keys) { $cfg[$s] = NewConfig $s $servers[$s] $pins[$s] }
    $plain = NewConfig 'normal-plain' 2525 $pins['normal'] 'Plain'
    $wrong = NewConfig 'normal-wrong-password' 2525 $pins['normal'] 'Login' 'wrong-password'
    Check 'Configurations created (password never returned)' (($cfg.normal.id -ne $null) -and ($cfg.normal.hasPassword -eq $true) -and -not ($cfg.normal.PSObject.Properties.Name -contains 'password'))

    $v = (Api POST "/api/smtp-configurations/$($cfg.normal.id)/validate").Body
    Save 'validate-login.json' $v; $v.transcript | Out-File (Join-Path $out 'transcript-validate-login.txt') -Encoding UTF8
    Check 'Validate: STARTTLS + AUTH LOGIN succeeded' ($v.succeeded -and $v.tlsEstablished -and $v.transcript -match 'C: AUTH LOGIN' -and $v.transcript -match 'S: 235')
    Check 'Transcript redacts credentials' ($v.transcript -match '<redacted>' -and $v.transcript -notmatch 'demo-password' -and $v.transcript -notmatch 'ZGVtby1wYXNzd29yZA')
    $vp = (Api POST "/api/smtp-configurations/$($plain.id)/validate").Body
    $vp.transcript | Out-File (Join-Path $out 'transcript-validate-plain.txt') -Encoding UTF8
    Check 'Validate: AUTH PLAIN succeeded and redacted' ($vp.succeeded -and $vp.transcript -match 'AUTH PLAIN <redacted>')
    $vw = (Api POST "/api/smtp-configurations/$($wrong.id)/validate").Body
    Check 'Validate: wrong password -> 535 Authentication' ((-not $vw.succeeded) -and $vw.smtpCode -eq 535 -and $vw.errorCategory -eq 'Authentication')

    # ---- 4: HTML + attachment ----
    $pdf = [Convert]::ToBase64String([Text.Encoding]::ASCII.GetBytes("%PDF-1.4`n1 0 obj<<>>endobj`ntrailer<<>>`n%%EOF"))
    $png = 'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=='
    $html = Api POST '/api/emails' @{ smtpConfigurationId = $cfg.normal.id; to = @(@{ address = 'alice@example.test'; name = 'Alice' }); bcc = @(@{ address = 'audit@example.test' })
        subject = 'Monthly report (HTML + attachment)'; textBody = 'Report attached.'; htmlBody = '<h2>Monthly report</h2><img src="cid:logo">'
        attachments = @(@{ fileName = 'report.pdf'; contentType = 'application/pdf'; content = $pdf }, @{ fileName = 'logo.png'; contentType = 'image/png'; content = $png; isInline = $true; contentId = 'logo' }) } $sender
    $s = WaitStatus $html.Body.messageId @('Accepted') 30
    Save 'status-html.json' $s
    $att = (Api GET "/api/emails/$($html.Body.messageId)/attempts?includeTranscript=true").Body
    $att[0].transcript | Out-File (Join-Path $out 'transcript-send-html.txt') -Encoding UTF8
    Check 'HTML + attachment accepted (status Accepted, not Delivered)' ($s.status -eq 'Accepted' -and $s.statusDescription -match 'not delivery')
    Check 'Send transcript shows MAIL/RCPT/DATA/250' ($att[0].transcript -match 'MAIL FROM' -and $att[0].transcript -match 'RCPT TO:<audit@example.test>' -and $att[0].transcript -match 'S: 250 2.0.0')

    # ---- 5: Arabic ----
    $ar = Api POST '/api/emails' @{ smtpConfigurationId = $cfg.normal.id; from = @{ address = 'engine@smtp-engine.local'; name = 'محرك البريد' }
        to = @(@{ address = 'mahmoud@example.test'; name = 'محمود كمال' }); subject = 'تقرير المشروع الشهري – ديسمبر ٢٠٢٦'
        textBody = 'مرحباً، هذه رسالة تجريبية باللغة العربية.'; htmlBody = '<div dir="rtl">مرحباً</div>'
        attachments = @(@{ fileName = 'ملاحظات.txt'; contentType = 'text/plain'; content = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes('محتوى المرفق')) }) } $sender
    $s = WaitStatus $ar.Body.messageId @('Accepted') 30
    $fakeNormal = Get-Content (Join-Path $out 'fake-normal.log') -Raw -Encoding UTF8
    Check 'Arabic/UTF-8 message accepted' ($s.status -eq 'Accepted')

    # ---- 6: 450 then retry by the worker ----
    $t = Api POST '/api/emails' @{ smtpConfigurationId = $cfg.'tempfail-once'.id; to = @(@{ address = 'busy@example.test' }); subject = 'Transient test'; textBody = 'x' } $sender
    $first = WaitStatus $t.Body.messageId @('RetryScheduled', 'Accepted') 30
    Save 'status-450-first.json' $first
    Check '450 -> RetryScheduled with next attempt time' ($first.status -eq 'RetryScheduled' -and $first.lastSmtpCode -eq 450 -and $first.nextAttemptAtUtc)
    $final = WaitStatus $t.Body.messageId @('Accepted') 45
    Save 'status-450-final.json' $final
    Check 'Worker picked up the scheduled retry -> Accepted after 2 attempts' ($final.status -eq 'Accepted' -and $final.attemptCount -eq 2 -and $final.attempts[0].smtpCode -eq 450 -and $final.attempts[1].smtpCode -eq 250)

    # ---- 7: 550 permanent ----
    $p = Api POST '/api/emails' @{ smtpConfigurationId = $cfg.permfail.id; to = @(@{ address = 'gone@example.test' }); subject = 'Permanent test'; textBody = 'x' } $sender
    $ps = WaitStatus $p.Body.messageId @('Rejected') 30
    Start-Sleep 12
    $ps = (Api GET "/api/emails/$($p.Body.messageId)" $null $sender).Body
    Save 'status-550.json' $ps
    Check '550 -> Rejected, Permanent, single attempt, never retried' ($ps.status -eq 'Rejected' -and $ps.lastErrorCategory -eq 'Permanent' -and $ps.attemptCount -eq 1 -and -not $ps.nextAttemptAtUtc)

    # ---- 8: connection lost after DATA ----
    $d = Api POST '/api/emails' @{ smtpConfigurationId = $cfg.'drop-after-data'.id; to = @(@{ address = 'x@example.test' }); subject = 'Drop test'; textBody = 'x' } $sender
    $ds = WaitStatus $d.Body.messageId @('Unknown') 45
    Save 'status-unknown.json' $ds
    Check 'Drop after end-of-data -> Unknown (commit point reached), no auto retry' ($ds.status -eq 'Unknown' -and $ds.attempts[0].commitPointReached -and $ds.attemptCount -eq 1)
    $r1 = Api POST "/api/emails/$($d.Body.messageId)/retry"
    Check 'Manual retry of Unknown without confirmation -> 409' ($r1.Status -eq 409)
    $r2 = Api POST "/api/emails/$($d.Body.messageId)/retry?acceptPossibleDuplicate=true"
    Check 'Manual retry with acceptPossibleDuplicate=true -> requeued' ($r2.Status -eq 200 -and $r2.Body.status -eq 'Queued')

    # ---- header injection ----
    $inj = Api POST '/api/emails' @{ smtpConfigurationId = $cfg.normal.id; to = @(@{ address = 'v@example.test' }); subject = "Hi`r`nBcc: attacker@evil.test"; textBody = 'x' } $sender
    Check 'Header injection -> 400' ($inj.Status -eq 400)

    # ---- 9: bulk with two workers ----
    $bulk = @(); for ($i = 1; $i -le 40; $i++) { $bulk += @{ smtpConfigurationId = $cfg.latency.id; to = @(@{ address = ('bulk{0:D2}@example.test' -f $i) }); subject = "Bulk $i"; textBody = "Body $i" } }
    $b = Api POST '/api/emails/bulk' $bulk $sender
    $ids = @($b.Body.items | ForEach-Object { $_.messageId })
    $deadline = (Get-Date).AddSeconds(60); $workers = @{}; $done = 0
    do {
        Start-Sleep 1
        $done = 0
        foreach ($id in $ids) { if ((Api GET "/api/emails/$id" $null $sender).Body.status -eq 'Accepted') { $done++ } }
    } while ($done -lt $ids.Count -and (Get-Date) -lt $deadline)
    $single = $true
    foreach ($id in $ids) {
        $a = (Api GET "/api/emails/$id/attempts").Body
        if (@($a).Count -ne 1) { $single = $false }
        $w = ($a[0].workerId -split '#')[0]; $workers[$w] = 1 + [int]$workers[$w]
    }
    Save 'bulk-worker-distribution.json' $workers
    Check "Bulk 40 messages all Accepted ($done/40)" ($done -eq 40)
    Check 'Each bulk message exactly one attempt (no duplicate processing)' $single
    Check "Messages processed by more than one worker process ($($workers.Count): $(($workers.Values) -join ' / '))" ($workers.Count -ge 2)
    Start-Sleep 11   # let the workers write their connection-pool statistics
    $poolLines = Select-String -Path (Join-Path $out 'worker*.log') -Pattern 'SMTP connection pool: opened (\d+), reused (\d+)'
    $opened = 0; $reused = 0
    foreach ($line in $poolLines) { $opened = [Math]::Max($opened, [int]$line.Matches[0].Groups[1].Value); $reused = [Math]::Max($reused, [int]$line.Matches[0].Groups[2].Value) }
    Check "Workers reuse SMTP connections (max per worker: opened $opened, reused $reused)" ($reused -gt $opened)

    # ---- 10: credentials ----
    $c = (Api GET "/api/smtp-configurations/$($cfg.normal.id)").Body
    $logs = (Get-ChildItem $out -Filter '*.log' | Where-Object { $_.Name -notlike 'fake-*' } | ForEach-Object { Get-Content $_.FullName -Raw }) -join "`n"
    Check 'Config API exposes hasPassword only' ($c.hasPassword -eq $true -and -not ($c.PSObject.Properties.Name -contains 'password'))
    Check 'API/worker logs contain no password (plain or base64)' ($logs -notmatch 'demo-password' -and $logs -notmatch 'ZGVtby1wYXNzd29yZA')
    if ($localDb) {
        $enc = $null
        try { $enc = sqlcmd -S '(localdb)\MSSQLLocalDB' -d $dbName -h -1 -W -Q "SET NOCOUNT ON; SELECT TOP 1 EncryptedPassword FROM SmtpConfigurations" 2>$null } catch { }
        if ($enc) { Add-Content $checks "Stored password column sample: $(($enc | Select-Object -First 1).Substring(0, 24))..." -Encoding UTF8
                    Check 'Database stores AES-GCM ciphertext (v1:k1:...)' (($enc | Select-Object -First 1) -like 'v1:k1:*') }
    }

    # ---- monitoring ----
    $summary = (Api GET '/api/monitoring/summary').Body; Save 'monitoring-summary.json' $summary
    Save 'monitoring-response-codes.json' (Api GET '/api/monitoring/response-codes').Body
    Save 'monitoring-configuration-health.json' (Api GET '/api/monitoring/configuration-health').Body
    $pool = (Api GET '/api/monitoring/connection-pool').Body; Save 'monitoring-pool.json' $pool
    Save 'audit-logs.json' (Api GET '/api/audit-logs?pageSize=200').Body
    Check 'Monitoring summary counts accepted / rejected / unknown' ($summary.accepted -ge 43 -and $summary.rejected -ge 1)
    $filtered = (Api GET "/api/emails?recipient=gone@&status=Rejected").Body
    Check 'Search filter by recipient + status works' ($filtered.totalCount -eq 1)
}
catch {
    Check 'Rehearsal aborted' $false $_.Exception.Message
}
finally {
    foreach ($p in $procs) { try { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue } catch { } }
    Write-Host ''
    $all = Get-Content $checks
    $fails = @($all | Where-Object { $_ -like 'FAIL*' }).Count
    $passes = @($all | Where-Object { $_ -like 'PASS*' }).Count
    $result = "RESULT: $passes passed, $fails failed"
    Add-Content -Path $checks -Value $result -Encoding UTF8
    Write-Host $result -ForegroundColor Yellow
}
