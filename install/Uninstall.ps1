#Requires -RunAsAdministrator
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$target = Join-Path $env:ProgramFiles 'PowerModes'
$data = Join-Path $env:ProgramData 'PowerModes'
$ownerFile = Join-Path $data 'owner.sid'
if (-not (Test-Path -LiteralPath $ownerFile) -or [IO.File]::ReadAllText($ownerFile) -ne [Security.Principal.WindowsIdentity]::GetCurrent().User.Value) {
    throw 'Run as the account that installed this copy of PowerModes.'
}
foreach ($directory in $target,$data) {
    $item = Get-Item -LiteralPath $directory
    if (-not $item.PSIsContainer -or $item.FullName -ne $directory -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Unexpected installation path $directory."
    }
}
if (Get-Process -Name 'PowerModes.Tray','Universal x86 Tuning Utility' -ErrorAction SilentlyContinue) { throw 'Exit PowerModes.Tray and UXTU first.' }
$service = Get-Service -Name PowerModes -ErrorAction SilentlyContinue
if ($service) {
    $expected = '"' + (Join-Path $target 'Service\PowerModes.Service.exe') + '" --service'
    if ((Get-CimInstance Win32_Service -Filter "Name='PowerModes'").PathName -ne $expected) { throw 'Unexpected PowerModes service path.' }
    Stop-Service -Name PowerModes
}
$tray = Join-Path $target 'Tray\PowerModes.Tray.exe'
if (Test-Path -LiteralPath $tray) {
    $restore = Start-Process -FilePath $tray -ArgumentList '--installed --restore-user' -WindowStyle Hidden -PassThru -Wait
    if ($restore.ExitCode -ne 0) { throw 'Could not restore the GPU preferences. Backups retained.' }
}

$originals = Join-Path $data 'power-backup.json'
if (Test-Path -LiteralPath $originals) {
    $power = Join-Path $env:windir 'System32\powercfg.exe'
    $active = [regex]::Match((& $power /getactivescheme | Out-String), '[a-fA-F0-9-]{36}').Value
    if (-not $active) { throw 'Cannot identify the active power plan.' }
    foreach ($v in (Get-Content -Raw -Encoding UTF8 -LiteralPath $originals | ConvertFrom-Json)) {
        $action = if ($v.ac) { '/setacvalueindex' } else { '/setdcvalueindex' }
        & $power $action ([guid]$v.scheme).ToString() SUB_PROCESSOR ([guid]$v.setting).ToString() ([uint32]$v.value)
        if ($LASTEXITCODE -ne 0) { throw 'Restoring the power plan failed. Backups retained.' }
    }
    & $power /setactive $active
    if ($LASTEXITCODE -ne 0) { throw 'Could not refresh power plan.' }
}
$backup = Join-Path $data 'uxtu.original.config'
if ((Test-Path -LiteralPath $backup) -and (Test-Path -LiteralPath "$data\uxtu.path")) {
    $config = [IO.File]::ReadAllText("$data\uxtu.path")
    if (-not $config.StartsWith("$env:LOCALAPPDATA\JamesCJ60\", [StringComparison]::OrdinalIgnoreCase) -or [IO.Path]::GetFileName($config) -ne 'user.config') {
        throw 'Invalid UXTU settings path.'
    }
    if ((Test-Path -LiteralPath $config) -and (Test-Path -LiteralPath "$data\uxtu.sha256") -and
        (Get-FileHash -LiteralPath $config).Hash -ne [IO.File]::ReadAllText("$data\uxtu.sha256")) {
        # Keep unrelated UXTU preferences edited since installation.
        $original = New-Object Xml.XmlDocument
        $current = New-Object Xml.XmlDocument
        $original.XmlResolver = $null
        $current.XmlResolver = $null
        $original.Load($backup)
        $current.Load($config)
        foreach ($name in 'AutoReapply','ApplyOnStart') {
            $xpath = "//setting[@name='$name']/value"
            $current.SelectSingleNode($xpath).InnerText = $original.SelectSingleNode($xpath).InnerText
        }
        $current.Save($config)
    } else {
        Copy-Item -LiteralPath $backup -Destination $config -Force
    }
}
if ($service) {
    & "$env:windir\System32\sc.exe" delete PowerModes
    if ($LASTEXITCODE -ne 0) { throw 'Could not remove the service.' }
}
if (Get-ScheduledTask -TaskName CpuAutoProfile -ErrorAction SilentlyContinue) { Write-Warning 'The old CpuAutoProfile task still exists. Review it separately.' }
if (Test-Path -LiteralPath "$data\settings.json") {
    $archive = Join-Path $env:LOCALAPPDATA 'PowerModes'
    [IO.Directory]::CreateDirectory($archive) | Out-Null
    Copy-Item -LiteralPath "$data\settings.json" -Destination "$archive\settings-$(Get-Date -Format yyyyMMdd-HHmmss).json"
}
foreach ($directory in $target,$data) {
    if ((Resolve-Path -LiteralPath $directory).Path -ne $directory -or (Get-Item -LiteralPath $directory).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw 'Refusing to remove an unexpected installation path.'
    }
    Remove-Item -LiteralPath $directory -Recurse -Force
}
Write-Output 'PowerModes removed. Restart UXTU or reboot to refresh firmware limits.'
