param([switch]$Uninstall)
$ErrorActionPreference = 'Stop'

$principal = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
if (!$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    $arguments = '-NoProfile -ExecutionPolicy Bypass -File "' + $PSCommandPath + '"'
    if ($Uninstall) { $arguments += ' -Uninstall' }
    $elevated = Start-Process -FilePath (Join-Path $PSHOME 'powershell.exe') -Verb RunAs -ArgumentList $arguments -Wait -PassThru
    exit $elevated.ExitCode
}

$classes = 'HKLM:\SOFTWARE\Classes\CLSID\{1D72C5AC-46E1-446E-8F64-A0C7DDE294C7}'
$provider = $classes + '\InprocServer32'
$programs = [Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFiles)
$base = Join-Path $programs 'Halo Control'
$moduleFolder = Join-Path $base 'Camera'
foreach ($folder in @($base, $moduleFolder)) {
    if ((Test-Path -LiteralPath $folder) -and ((Get-Item -LiteralPath $folder -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'The Halo Camera install folder cannot be a symbolic link or junction.'
    }
}
if ($Uninstall) {
    if (Test-Path -LiteralPath $provider) { Remove-Item -LiteralPath $provider }
    if (Test-Path -LiteralPath $classes) { Remove-Item -LiteralPath $classes }
    if (Test-Path -LiteralPath $moduleFolder) {
        Get-ChildItem -LiteralPath $moduleFolder -Filter 'HaloCameraSource-*.dll' -File |
            Where-Object { $_.Name -match '^HaloCameraSource-[0-9a-f]{12}\.dll$' -and !($_.Attributes -band [IO.FileAttributes]::ReparsePoint) } |
            ForEach-Object { Remove-Item -LiteralPath $_.FullName -ErrorAction Continue }
    }
    Write-Output 'Halo Camera registration removed.'
    exit 0
}
$source = Join-Path $PSScriptRoot 'HaloCameraSource.dll'
if (!(Test-Path -LiteralPath $source -PathType Leaf)) { throw 'Extract the full Halo release ZIP before running the installer.' }
New-Item -ItemType Directory -Path $moduleFolder -Force | Out-Null
$hash = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash.ToLowerInvariant()
$installed = Join-Path $moduleFolder ('HaloCameraSource-' + $hash.Substring(0,12) + '.dll')
if (!(Test-Path -LiteralPath $installed)) { Copy-Item -LiteralPath $source -Destination $installed }
if ((Get-FileHash -LiteralPath $installed -Algorithm SHA256).Hash -ne $hash) { throw 'The installed camera module did not match the release.' }
New-Item -Path $provider -Force | Out-Null
Set-Item -LiteralPath $classes -Value 'Halo Camera Media Source'
Set-ItemProperty -LiteralPath $provider -Name ThreadingModel -Value Both
Set-Item -LiteralPath $provider -Value $installed
Write-Output 'Halo Camera is installed. Open Studio effects in Halo and select Use in calls.'
