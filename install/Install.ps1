#Requires -RunAsAdministrator
[CmdletBinding()]
param(
    [switch]$EnableHardware,
    [switch]$NvidiaGateVerified
)

$ErrorActionPreference = 'Stop'
if (-not $EnableHardware) { throw 'Read README.md and explicitly pass -EnableHardware to install and apply real CPU limits.' }
if (-not [Environment]::Is64BitProcess) { throw 'Use 64-bit PowerShell.' }
$root = Split-Path -Parent $PSScriptRoot
$target = Join-Path $env:ProgramFiles 'PowerModes'
$data = Join-Path $env:ProgramData 'PowerModes'
$cli = Join-Path $env:ProgramFiles 'JamesCJ60\Universal x86 Tuning Utility\Universal X86 Tuning Utility CLI.exe'
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
if ((Test-Path -LiteralPath $target) -or (Test-Path -LiteralPath $data) -or (Get-Service -Name PowerModes -ErrorAction SilentlyContinue)) {
    throw 'PowerModes files or service already exist. Back up settings and uninstall the previous version first.'
}
if (Get-ItemProperty -LiteralPath $run -Name PowerModes -ErrorAction SilentlyContinue) { throw 'The PowerModes startup entry is already in use.' }
if (-not (Test-Path -LiteralPath $cli -PathType Leaf)) { throw "Missing UXTU CLI at $cli" }
if (-not (Test-Path -LiteralPath "$env:ProgramFiles\PawnIO\PawnIOLib.dll")) { throw 'Install PawnIO for CPU sensors first.' }
if ((Get-CimInstance Win32_Processor).Name -notmatch '7840H') { throw 'The supplied limits target the Ryzen 7 7840H only.' }
if (Get-Process -Name 'Universal x86 Tuning Utility','PowerModes.Tray','PowerModes.Service' -ErrorAction SilentlyContinue) {
    throw 'Exit the UXTU GUI and the PowerModes preview before installation.'
}
if (Get-ScheduledTask -TaskName CpuAutoProfile -ErrorAction SilentlyContinue | Where-Object State -ne 'Disabled') {
    throw 'The obsolete CpuAutoProfile task can overwrite CPU limits. Disable it first.'
}
if (-not ((dotnet --list-runtimes) -match '^Microsoft.WindowsDesktop.App 10\.')) { throw 'Install the .NET 10 Windows Desktop Runtime.' }
if (-not ((dotnet --list-sdks) -match '^10\.')) { throw 'Install the .NET 10 SDK first.' }
$config = Get-ChildItem -LiteralPath "$env:LOCALAPPDATA\JamesCJ60" -Filter user.config -Recurse -File |
    Where-Object { $_.FullName -like '*\Universal_x86_Tuning_Util_*\*\user.config' } |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $config) { throw 'UXTU user.config not found. Start UXTU once, then exit it.' }
$xml = New-Object Xml.XmlDocument
$xml.XmlResolver = $null
$xml.Load($config.FullName)
foreach ($name in 'AutoReapply','ApplyOnStart') {
    $node = $xml.SelectSingleNode("//setting[@name='$name']/value")
    if (-not $node) { throw "Unknown UXTU configuration. Missing $name." }
    $node.InnerText = 'False'
}

$serviceCreated = $false
$startupCreated = $false
$configChanged = $false
$backup = Join-Path $data 'uxtu.original.config'
try {
    New-Item -Path $target -ItemType Directory | Out-Null
    New-Item -Path $data -ItemType Directory | Out-Null
    & "$env:windir\System32\icacls.exe" $data /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Failed to restrict ProgramData permissions.' }
    [IO.File]::WriteAllText((Join-Path $data 'owner.sid'), $sid)
    foreach ($component in 'Service','Tray') {
        $project = Join-Path $root "src\PowerModes.$component"
        dotnet publish $project -c Release -o (Join-Path $target $component)
        if ($LASTEXITCODE -ne 0) { throw "Publish failed for $component." }
    }
    if ($NvidiaGateVerified) { New-Item -ItemType File -Path "$target\Tray\nvidia-approved.flag" | Out-Null }
    Copy-Item -LiteralPath $config.FullName -Destination $backup
    [IO.File]::WriteAllText((Join-Path $data 'uxtu.path'), $config.FullName)
    $configChanged = $true
    $xml.Save($config.FullName)
    [IO.File]::WriteAllText((Join-Path $data 'uxtu.sha256'), (Get-FileHash -LiteralPath $config.FullName).Hash)
    $serviceExe = Join-Path $target 'Service\PowerModes.Service.exe'
    $trayExe = Join-Path $target 'Tray\PowerModes.Tray.exe'
    New-Service -Name PowerModes -BinaryPathName ('"' + $serviceExe + '" --service') -DisplayName 'PowerModes' -StartupType Automatic | Out-Null
    $serviceCreated = $true
    & "$env:windir\System32\sc.exe" failure PowerModes reset= 86400 actions= restart/5000/restart/15000/restart/60000
    if ($LASTEXITCODE -ne 0) { throw 'Could not set service recovery options.' }
    New-ItemProperty -LiteralPath $run -Name PowerModes -Value ('"' + $trayExe + '" --installed') -PropertyType String | Out-Null
    $startupCreated = $true
    Start-Service -Name PowerModes
    Write-Output 'PowerModes is installed. Open Start-Installed.cmd as your normal user.'
} catch {
    if ($serviceCreated) { Stop-Service -Name PowerModes -ErrorAction SilentlyContinue }
    if ($startupCreated) { Remove-ItemProperty -LiteralPath $run -Name PowerModes }
    if ($configChanged) { Copy-Item -LiteralPath $backup -Destination $config.FullName -Force }
    Write-Warning 'Installation failed. Deployment files and any backups are retained. Run Uninstall.ps1 to clean up.'
    throw
}
