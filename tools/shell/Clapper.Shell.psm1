# Clapper.Shell.psm1
#
# PowerShell shell hook for Clapper: logs every command you run (with duration and
# pass/fail) into a staging file that `clapper ingest` folds into the active take's
# event log. Command text is secret-masked before it is written — the same shapes as
# Clapper.Core's SecretMasker, mirrored here so nothing sensitive ever touches disk.
#
# Install (in your $PROFILE):
#   Import-Module <path-to>/tools/shell/Clapper.Shell.psm1
#
# The hook is inert until you import the module, and it costs one Get-History scan
# per prompt. Importing again is safe (the hook installs only once).

$script:ClapperState = @{
    Installed             = $false
    OriginalPromptText    = $null
    OriginalPromptBlock   = $null
    LastHistoryId         = $null
    NativeCommandCache    = @{}
}

function Get-ClapperStagingDirectory {
    if ($env:CLAPPER_STAGING_DIR) {
        return $env:CLAPPER_STAGING_DIR
    }

    if ($IsWindows -or $env:LOCALAPPDATA) {
        $base = if ($env:LOCALAPPDATA) { $env:LOCALAPPDATA } else { [Environment]::GetFolderPath('LocalApplicationData') }
        return (Join-Path $base 'Clapper\staging')
    }

    return (Join-Path $HOME '.clapper/staging')
}

function Get-ClapperStagingPath {
    Join-Path (Get-ClapperStagingDirectory) 'clapper-events.jsonl'
}

# Masks secrets with the same shapes as Clapper.Core's SecretMasker. Fragments are
# deliberately assembled from pieces in the tests so GitHub push protection stays happy.
function Get-ClapperMaskedText {
    param([AllowNull()][string]$Text)

    if ([string]::IsNullOrEmpty($Text)) {
        return $Text
    }

    $rules = @(
        @{ Pattern = 'sk-[A-Za-z0-9_\-]{16,}';                    Replacement = '[redacted]' }
        @{ Pattern = 'ghp_[A-Za-z0-9]{20,}';                      Replacement = '[redacted]' }
        @{ Pattern = 'github_pat_[A-Za-z0-9_]{20,}';              Replacement = '[redacted]' }
        @{ Pattern = 'gho_[A-Za-z0-9]{20,}';                      Replacement = '[redacted]' }
        @{ Pattern = 'ghs_[A-Za-z0-9]{20,}';                      Replacement = '[redacted]' }
        @{ Pattern = 'glpat-[A-Za-z0-9_\-]{20,}';                 Replacement = '[redacted]' }
        @{ Pattern = 'AKIA[0-9A-Z]{16}';                          Replacement = '[redacted]' }
        @{ Pattern = 'xox[baprs]-[A-Za-z0-9\-]{10,}';             Replacement = '[redacted]' }
        @{ Pattern = 'Bearer\s+[A-Za-z0-9._~+/\-]+=*';            Replacement = 'Bearer [redacted]' }
        @{ Pattern = '(?<key>\b(?:password|passwd|pwd|secret|token|api[_-]?key|apikey|access[_-]?key|private[_-]?key)\b\s*[=:]\s*)(?<value>\S+)'; Replacement = '${key}[redacted]' }
        @{ Pattern = '(?<prefix>[A-Za-z][A-Za-z0-9+.\-]*://[^:/\s@]+:)(?<value>[^@\s]+)(?<suffix>@)'; Replacement = '${prefix}[redacted]${suffix}' }
        @{ Pattern = '(?<prefix>\b(?:Password|Pwd)\s*=\s*)(?<value>[^;\s]+)'; Replacement = '${prefix}[redacted]' }
    )

    $result = $Text
    foreach ($rule in $rules) {
        $result = [regex]::Replace($result, $rule.Pattern, $rule.Replacement, [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
    }

    return $result
}

function Test-ClapperNativeCommand {
    param([string]$CommandLine)

    if ([string]::IsNullOrWhiteSpace($CommandLine)) {
        return $false
    }

    $firstToken = ($CommandLine.Trim() -split '\s+')[0]
    if ($script:ClapperState.NativeCommandCache.ContainsKey($firstToken)) {
        return $script:ClapperState.NativeCommandCache[$firstToken]
    }

    $isNative = $false
    try {
        $command = Get-Command -Name $firstToken -CommandType Application -ErrorAction SilentlyContinue
        $isNative = $null -ne $command
    }
    catch {
        $isNative = $false
    }

    $script:ClapperState.NativeCommandCache[$firstToken] = $isNative
    return $isNative
}

function ConvertTo-ClapperEventLine {
    param(
        [Parameter(Mandatory)][string]$CommandLine,
        [Parameter(Mandatory)][datetime]$At,
        [Parameter(Mandatory)][long]$DurationMs,
        [AllowNull()][int]$ExitCode
    )

    $masked = Get-ClapperMaskedText $CommandLine
    $atJson = $At.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", [System.Globalization.CultureInfo]::InvariantCulture)
    $commandJson = $masked | ConvertTo-Json -ErrorAction Stop
    $exitJson = if ($null -ne $ExitCode) { $ExitCode.ToString() } else { 'null' }

    return '{"at":' + $atJson + ',"kind":"command","command":' + $commandJson + ',"durationMs":' + $DurationMs.ToString() + ',"exitCode":' + $exitJson + '}'
}

function Write-ClapperStagingLine {
    param([Parameter(Mandatory)][string]$Line)

    $directory = Get-ClapperStagingDirectory
    if (-not (Test-Path $directory)) {
        New-Item -ItemType Directory -Path $directory -Force | Out-Null
    }

    # Open with FileShare.ReadWrite so several shells can append concurrently.
    $stream = [System.IO.File]::Open((Get-ClapperStagingPath), [System.IO.FileMode]::Append, [System.IO.FileAccess]::Write, [System.IO.FileShare]::ReadWrite)
    try {
        $writer = [System.IO.StreamWriter]::new($stream, [System.Text.UTF8Encoding]::new($false))
        try {
            $writer.WriteLine($Line)
        }
        finally {
            $writer.Dispose()
        }
    }
    finally {
        $stream.Dispose()
    }
}

function Write-ClapperHistoryEvents {
    # Capture the previous command's outcome BEFORE anything else runs (calling
    # Get-History itself would overwrite $? ).
    $previousExitCode = $LASTEXITCODE
    $previousSuccess = $?

    if (-not $script:ClapperState.Installed) {
        return
    }

    $history = @(Get-History -ErrorAction SilentlyContinue)
    if ($history.Count -eq 0) {
        return
    }

    $maxId = ($history | Measure-Object -Property Id -Maximum).Maximum

    if ($null -eq $script:ClapperState.LastHistoryId) {
        # First run: remember where we are; do not log the whole session history.
        $script:ClapperState.LastHistoryId = $maxId
        return
    }

    $newEntries = @($history | Where-Object { $_.Id -gt $script:ClapperState.LastHistoryId } | Sort-Object Id)
    if ($newEntries.Count -eq 0) {
        $script:ClapperState.LastHistoryId = $maxId
        return
    }

    for ($i = 0; $i -lt $newEntries.Count; $i++) {
        $entry = $newEntries[$i]
        $isLast = ($i -eq $newEntries.Count - 1)

        $durationMs = [long](($entry.EndExecutionTime - $entry.StartExecutionTime).TotalMilliseconds)
        if ($durationMs -lt 0) { $durationMs = 0 }

        # Only the most recent command's outcome is still attributable; older entries
        # in the same batch get no exit code rather than a wrong one.
        $exitCode = $null
        if ($isLast) {
            if (Test-ClapperNativeCommand $entry.CommandLine) {
                $exitCode = $previousExitCode
            }
            else {
                $exitCode = if ($previousSuccess) { 0 } else { 1 }
            }
        }

        $line = ConvertTo-ClapperEventLine -CommandLine $entry.CommandLine -At $entry.EndExecutionTime -DurationMs $durationMs -ExitCode $exitCode
        Write-ClapperStagingLine -Line $line
    }

    $script:ClapperState.LastHistoryId = $maxId
}

function Install-ClapperHook {
    if ($script:ClapperState.Installed) {
        Write-Information 'Clapper shell hook is already installed.' -InformationAction Continue
        return
    }

    # Preserve whatever prompt exists (including the built-in default look).
    if (Test-Path Function:\global:prompt) {
        $script:ClapperState.OriginalPromptText = ${function:global:prompt}
        $script:ClapperState.OriginalPromptBlock = [scriptblock]::Create($script:ClapperState.OriginalPromptText)
    }

    $script:ClapperState.LastHistoryId = $null
    $script:ClapperState.NativeCommandCache = @{}

    Set-Item -Path Function:\global:prompt -Value {
        Write-ClapperHistoryEvents
        if ($null -ne (Get-Command -Name Get-ClapperOriginalPromptBlock -Module Clapper.Shell -ErrorAction SilentlyContinue)) {
            $block = Get-ClapperOriginalPromptBlock
            if ($null -ne $block) {
                & $block
                return
            }
        }
        "PS $($executionContext.SessionState.Path.CurrentLocation)$('>' * ($nestedPromptLevel + 1)) "
    }

    $script:ClapperState.Installed = $true
    Write-Information "Clapper shell hook installed. Commands are logged to $(Get-ClapperStagingPath) (secrets masked). Fold them in with: clapper ingest <project> --take <take>" -InformationAction Continue
}

function Get-ClapperOriginalPromptBlock {
    return $script:ClapperState.OriginalPromptBlock
}

function Uninstall-ClapperHook {
    if (-not $script:ClapperState.Installed) {
        return
    }

    if ($null -ne $script:ClapperState.OriginalPromptText) {
        Set-Item -Path Function:\global:prompt -Value ([scriptblock]::Create($script:ClapperState.OriginalPromptText))
    }
    else {
        Remove-Item -Path Function:\global:prompt -ErrorAction SilentlyContinue
    }

    $script:ClapperState.Installed = $false
    Write-Information 'Clapper shell hook removed.' -InformationAction Continue
}

Export-ModuleMember -Function Install-ClapperHook, Uninstall-ClapperHook, Write-ClapperHistoryEvents,
    Get-ClapperMaskedText, Get-ClapperStagingPath, Get-ClapperStagingDirectory, ConvertTo-ClapperEventLine,
    Get-ClapperOriginalPromptBlock

# Auto-install on import: importing the module IS opting in.
Install-ClapperHook