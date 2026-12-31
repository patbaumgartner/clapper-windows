# Tests Clapper.Shell.psm1 in a real interactive PowerShell of the same version that runs this file:
#   powershell -ExecutionPolicy Bypass -File test-powershell.ps1
#   pwsh -File test-powershell.ps1

$ErrorActionPreference = 'Stop'
$onWindows = [Environment]::OSVersion.Platform -eq 'Win32NT'
$hostExe = (Get-Process -Id $PID).Path
$work = Join-Path $PSScriptRoot ".work-$PID"
$staging = Join-Path $work 'staging'
$stagingFile = Join-Path $staging 'clapper-events.jsonl'
$utf8 = New-Object Text.UTF8Encoding $false
$script:failures = 0

function Check([string]$Name, $Expected, $Actual) {
    if ("$Expected" -ceq "$Actual") { Write-Host "  ok    $Name"; return }
    Write-Host "  FAIL  $Name`n        expected: $Expected`n        actual:   $Actual"
    $script:failures++
}

function Start-Session([string[]]$Lines) {
    $info = New-Object Diagnostics.ProcessStartInfo $hostExe, '-NoProfile -NoLogo -ExecutionPolicy Bypass'
    $info.UseShellExecute = $false
    $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.WorkingDirectory = [Environment]::SystemDirectory   # cmd.exe cannot start in a network folder
    if (-not $onWindows) { $info.WorkingDirectory = $work }
    $process = [Diagnostics.Process]::Start($info)
    $output = $process.StandardOutput.ReadToEndAsync()
    $errors = $process.StandardError.ReadToEndAsync()
    $bytes = $utf8.GetBytes(($Lines -join "`n") + "`nexit`n")
    $process.StandardInput.BaseStream.Write($bytes, 0, $bytes.Length)
    $process.StandardInput.BaseStream.Flush()
    @{ Process = $process; Output = $output; Errors = $errors }
}

function Complete-Session($Session) {
    if (-not $Session.Process.WaitForExit(120000)) { $Session.Process.Kill(); throw 'The session did not end.' }
    $Session.Output.Result
}

function Read-Events {
    foreach ($line in [IO.File]::ReadAllLines($stagingFile, $utf8)) {
        # ConvertFrom-Json turns the time into a DateTime in some versions, so check the raw text.
        if ($line -notmatch '^\{"at":"(\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{3}Z)","kind":"command",') { throw "Bad line: $line" }
        $at = [DateTimeOffset]::Parse($Matches[1], [Globalization.CultureInfo]::InvariantCulture)
        $json = ConvertFrom-Json $line
        [pscustomobject]@{ At = $at; Command = $json.command; DurationMs = $json.durationMs; ExitCode = $json.exitCode }
    }
}

# Fake secrets, assembled from fragments so GitHub push protection does not flag this file.
$sk = 'sk-' + 'abc123def456ghi789jkl012mno345'
$ghp = 'ghp_' + 'abcdefghij1234567890abcdefghij'
$akia = 'AKIA' + 'IOSFODNN7EXAMPLE'
$jwt = 'eyJhbGciOiJIUzI1NiJ9' + '.abc'
$xoxb = 'xoxb-' + '123456789012-abcdefghijklmnop'
$glpat = 'glpat-' + 'abcdefgh123456789012'
$stripe = 'sk_live_' + 'hunter2hunter2hunter2'
$R = '[redacted]'

# What is typed, what must be logged. The lines are comments, so nothing runs.
$maskCases = @(
    @("export OPENAI_API_KEY=$sk", "export OPENAI_API_KEY=$R"),
    @("git clone https://$ghp@github.com/x/y.git", "git clone https://$R@github.com/x/y.git"),
    @("aws configure with $akia", "aws configure with $R"),
    @("aws configure with $($akia.ToLower())", "aws configure with $($akia.ToLower())"),
    @("curl -H 'Authorization: Bearer $jwt'", "curl -H 'Authorization: Bearer $R'"),
    @("curl -H 'authorization: BASIC hunter2hunter2=='", "curl -H 'authorization: BASIC $R'"),
    @("slack token $xoxb", "slack token $R"),
    @("gitlab $glpat", "gitlab $R"),
    @("stripe --key $stripe", "stripe --key $R"),
    @('password=hunter2', "password=$R"),
    @('TOKEN: hunter2', "TOKEN: $R"),
    @('--api-key=hunter2', "--api-key=$R"),
    @('GITHUB_TOKEN=hunter2', "GITHUB_TOKEN=$R"),
    @('AZURE_CLIENT_SECRET=hunter2 apply', "AZURE_CLIENT_SECRET=$R apply"),
    @("`$env:DB_PASSWORD = 'hunter2 with spaces'", "`$env:DB_PASSWORD = $R"),
    @('mysql --password hunter2 -h db', "mysql --password $R -h db"),
    @('tool --client-secret "hunter2 x" -v', "tool --client-secret $R -v"),
    @('password="my hunter2 phrase" next', "password=$R next"),
    @('password="a\"b hunter2" next', "password=$R next"),
    @("token=$sk.hunter2", "token=$R"),
    @('curl -u bob:"hunter2 x" https://example.com', "curl -u bob:$R https://example.com"),
    @("curl -u bob:'hunter2 x' https://example.com", "curl -u bob:$R https://example.com"),
    @('git clone https://bob:p@hunter2@example.com/x.git', "git clone https://bob:$R@example.com/x.git"),
    @('{"password": "hunter2 x"}', "{`"password`": $R}"),
    @('curl -u admin:hunter2 https://example.com', "curl -u admin:$R https://example.com"),
    @("curl --user 'admin:hunter2' https://example.com", "curl --user 'admin:$R' https://example.com"),
    @('https://deploy:hunter2@example.com/app.zip', "https://deploy:$R@example.com/app.zip"),
    @("'https://x.example.net/a?sv=1&sig=hunter2'", "'https://x.example.net/a?sv=1&sig=$R'"),
    @('Server=db;Password=hunter2;Database=x', "Server=db;Password=$R;Database=x"),
    @('-----BEGIN RSA PRIVATE KEY----- hunter2', $R),
    @('use the token the API gave you', 'use the token the API gave you'),
    @('docker run -u 1000 -p 8080:80 nginx', 'docker run -u 1000 -p 8080:80 nginx')
)

try {
    $null = New-Item -ItemType Directory $staging
    $env:CLAPPER_STAGING_DIR = $staging
    $env:CLAPPER_TEST_WORK = $work
    $env:CLAPPER_TEST_MODULE = Join-Path (Split-Path $PSScriptRoot) 'Clapper.Shell.psm1'
    try { [Console]::InputEncoding = $utf8 } catch { Write-Host '  note  no console, sessions use the default encoding' }
    Write-Host "Clapper.Shell.psm1 on PowerShell $($PSVersionTable.PSVersion)"

    $exit = if ($onWindows) { { param($n) "cmd /c exit $n" } } else { { param($n) "sh -c 'exit $n'" } }
    $stderr = if ($onWindows) { 'cmd /c "echo x>&2" 2>$null' } else { 'sh -c "echo x >&2" 2>$null' }
    $letters = [char]0xFC + [string][char]0x20AC + [char]::ConvertFromUtf32(0x1F600)
    $special = 'Write-Output "quote`" back\slash {0}" ''<z>'''
    $long = "'" + ('word ' * 1500) + "'"

    $session = Start-Session (@(
            'Remove-Module PSReadLine -ErrorAction Ignore'   # it fails on redirected input and fills $Error
            'function prompt { [IO.File]::AppendAllText("$env:CLAPPER_TEST_WORK/prompts", "$? $global:LASTEXITCODE`n"); "user prompt> " }'
            '$originalPrompt = ${function:prompt}'
            '$global:LASTEXITCODE = 0'
            'Set-StrictMode -Version Latest'
            'Import-Module $env:CLAPPER_TEST_MODULE'
            'Import-Module $env:CLAPPER_TEST_MODULE'
            '[IO.File]::WriteAllText("$env:CLAPPER_TEST_WORK/began", [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()); Start-Sleep -Seconds 1'
            (& $exit 3)
            (& $exit 3)
            'Get-Item no-such-item'
            'Get-Item other-item -ErrorAction Ignore'
            'function Invoke-Build { ' + (& $exit 4) + ' }'
            'Invoke-Build'
            'Write-Output fine'
            (& $exit 0)
            'throw "boom"'
            'Get-Date )'
            'Write-Output recovered'
            $stderr
            ('[IO.File]::WriteAllText("$env:CLAPPER_TEST_WORK/letters", "' + $letters + '")')
            $special.Replace('{0}', $letters)
            $long
            'if ($true) {'
            '  "x"'
            '}'
            ''
        ) + ($maskCases | ForEach-Object { '# ' + $_[0] }) + @(
            '$errorsBefore = $Error.Count'
            '$env:CLAPPER_STAGING_DIR = "$env:CLAPPER_TEST_WORK/began/nope"'
            'Write-Output "broken staging"'
            '$env:CLAPPER_STAGING_DIR = "$env:CLAPPER_TEST_WORK/staging"'
            '[IO.File]::WriteAllText("$env:CLAPPER_TEST_WORK/errors", $Error.Count - $errorsBefore)'
            'Remove-Module Clapper.Shell'
            '[IO.File]::WriteAllText("$env:CLAPPER_TEST_WORK/removed", [object]::ReferenceEquals($originalPrompt, ${function:prompt}))'
            'Import-Module $env:CLAPPER_TEST_MODULE'
            'Uninstall-ClapperHook'
            'Write-Output "after uninstall"'
            '[IO.File]::WriteAllText("$env:CLAPPER_TEST_WORK/uninstalled", [object]::ReferenceEquals($originalPrompt, ${function:prompt}))'
        ))
    $output = Complete-Session $session

    $events = @(Read-Events)
    Write-Host '  ok    every line is valid JSON'
    function Get-ExitCodes([string]$Command) {
        $found = @($events | Where-Object { $_.Command -ceq $Command })
        if ($found.Count -eq 0) { return 'not logged' }
        ($found | ForEach-Object { if ($null -eq $_.ExitCode) { 'null' } else { $_.ExitCode } }) -join ' '
    }

    $sleep = @($events | Where-Object { $_.Command -like '*Start-Sleep*' })[0]
    $began = [long][IO.File]::ReadAllText("$work/began")
    $startedAgo = $began - $sleep.At.ToUnixTimeMilliseconds()
    Check "duration ($($sleep.DurationMs) ms for Start-Sleep 1)" $true ($sleep.DurationMs -ge 990 -and $sleep.DurationMs -lt 6000)
    Check "at is the start time ($startedAgo ms before the command's own clock)" $true ($startedAgo -ge -20 -and $startedAgo -lt 5000)

    Check 'native failure, twice in a row' '3 3' (Get-ExitCodes (& $exit 3))
    Check 'cmdlet failure does not reuse a stale $LASTEXITCODE' '1' (Get-ExitCodes 'Get-Item no-such-item')
    Check 'a definition after a failure has no exit code of its own' 'null' (Get-ExitCodes ('function Invoke-Build { ' + (& $exit 4) + ' }'))
    Check 'native failure hidden in a function is unknown' 'null' (Get-ExitCodes 'Invoke-Build')
    Check 'cmdlet success after a native failure' '0' (Get-ExitCodes 'Write-Output fine')
    Check 'native success' '0' (Get-ExitCodes (& $exit 0))
    Check 'exception' '1' (Get-ExitCodes 'throw "boom"')
    Check 'syntax error' '1' (Get-ExitCodes 'Get-Date )')
    Check 'success after errors' '0' (Get-ExitCodes 'Write-Output recovered')
    $expected = if ($PSVersionTable.PSVersion.Major -lt 6) { 'null' } else { '0' }
    Check 'native success with redirected stderr' $expected (Get-ExitCodes $stderr)
    # Compare with what the session read: without a console it does not decode its input as UTF-8.
    $received = [IO.File]::ReadAllText("$work/letters")
    Check 'special characters' '0' (Get-ExitCodes $special.Replace('{0}', $received))
    Check 'long command' '0' (Get-ExitCodes $long)
    Check 'multi-line command' '0' (Get-ExitCodes "if (`$true) {`n  `"x`"`n}")

    foreach ($case in $maskCases) {
        $expected = @($maskCases | Where-Object { $_[1] -ceq $case[1] }).Count
        Check "mask: $($case[1])" $expected @($events | Where-Object { $_.Command -ceq "# $($case[1])" }).Count
    }
    Check 'no secret reached the disk' $false ([IO.File]::ReadAllText($stagingFile).Contains('hunter2'))

    $prompts = [IO.File]::ReadAllLines("$work/prompts")
    Check 'the user''s prompt is still shown' $true $output.Contains('user prompt> ')
    # Prompts 1-6 belong to the set-up lines, 7 to Start-Sleep.
    Check 'the user''s prompt sees $? and $LASTEXITCODE' 'False 3, False 3, False 3' ($prompts[7..9] -join ', ')
    Check 'a broken staging directory adds nothing to $Error' '0' ([IO.File]::ReadAllText("$work/errors"))
    Check 'Remove-Module restores the prompt' 'True' ([IO.File]::ReadAllText("$work/removed"))
    Check 'Uninstall-ClapperHook restores the prompt' 'True' ([IO.File]::ReadAllText("$work/uninstalled"))
    Check 'nothing is logged after uninstall' 'not logged' (Get-ExitCodes 'Write-Output "after uninstall"')

    Remove-Item $stagingFile
    $lines = @('Import-Module $env:CLAPPER_TEST_MODULE') + (1..15 | ForEach-Object { "$_"; $long })
    $sessions = 1..5 | ForEach-Object { Start-Session $lines }
    $sessions | ForEach-Object { $null = Complete-Session $_ }
    Check 'parallel shells: valid JSON, no line lost' 150 @(Read-Events).Count
}
finally {
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}

if ($script:failures) { Write-Host "$($script:failures) check(s) failed"; exit 1 }
Write-Host 'all checks passed'
