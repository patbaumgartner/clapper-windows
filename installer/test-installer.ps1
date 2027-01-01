# Installs Clapper the way a user would, with all downloads, checks that it works, and uninstalls it again.
# Meant for the build server: it replaces an installed Clapper and removes it at the end.
param([Parameter(Mandatory)] [string] $Installer)

$ErrorActionPreference = 'Stop'
$app = "$env:LOCALAPPDATA\Programs\Clapper"
$tools = "$env:LOCALAPPDATA\Clapper\tools"
$log = Join-Path ([IO.Path]::GetTempPath()) 'clapper-setup.log'

function Assert([bool] $condition, [string] $message) {
    if (-not $condition) {
        if (Test-Path $log) { Get-Content $log -Tail 60 }
        throw $message
    }
    Write-Host "ok  $message"
}

function UserPath { [Environment]::GetEnvironmentVariable('Path', 'User') }

$before = UserPath
$setup = Start-Process (Resolve-Path $Installer) '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=`"$log`"" -Wait -PassThru
Assert ($setup.ExitCode -eq 0) 'the installer finishes'
Assert (Test-Path "$app\Clapper.App.exe") 'the app is there'
Assert ((UserPath) -like "*$app\cli*") 'clapper is in the PATH'
Assert (Test-Path "$tools\whisper\whisper-cli.exe") 'whisper was downloaded'
Assert (Test-Path "$tools\whisper\vcruntime140.dll") 'whisper has its C++ runtime'
Assert (@(Get-ChildItem "$tools\models\ggml-*.bin").Count -eq 1) 'the speech model was downloaded'

& "$app\cli\clapper.exe" doctor
Assert ($LASTEXITCODE -eq 0) 'clapper doctor is happy'
& "$app\cli\clapper.exe" setup
Assert ($LASTEXITCODE -eq 0) 'a second setup has nothing to do'

$uninstall = Start-Process "$app\unins000.exe" '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait -PassThru
Assert ($uninstall.ExitCode -eq 0) 'the uninstaller finishes'
for ($i = 0; $i -lt 20 -and (Test-Path $app); $i++) { Start-Sleep -Milliseconds 500 } # it removes itself last
Assert (-not (Test-Path $app)) 'the app is gone'
Assert (-not (Test-Path $tools)) 'the downloads are gone'
Assert ("$(UserPath)".Trim(';') -eq "$before".Trim(';')) 'the PATH is as it was'
