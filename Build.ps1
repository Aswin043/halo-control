param([string]$Destination = (Join-Path $PSScriptRoot 'dist\Halo.exe'))

$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
if (!(Test-Path -LiteralPath $compiler)) { throw 'The 64-bit .NET Framework compiler is required.' }

$sdk = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\UnionMetadata'
$metadata = Get-ChildItem -LiteralPath $sdk -Directory -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -match '^10\.' } |
    Sort-Object { [version]$_.Name } -Descending |
    ForEach-Object { Join-Path $_.FullName 'Windows.winmd' } |
    Where-Object { Test-Path -LiteralPath $_ } |
    Select-Object -First 1
if (!$metadata) { throw 'Install a Windows 11 SDK with Windows.winmd to build Halo.' }

$runtime = Get-ChildItem -LiteralPath "$env:windir\Microsoft.NET\assembly\GAC_MSIL\System.Runtime" -Recurse -Filter System.Runtime.dll |
    Select-Object -First 1 -ExpandProperty FullName
$references = @(
    "$framework\WPF\PresentationFramework.dll"
    "$framework\WPF\PresentationCore.dll"
    "$framework\WPF\WindowsBase.dll"
    "$framework\WPF\UIAutomationTypes.dll"
    "$framework\System.Xaml.dll"
    "$framework\System.Management.dll"
    "$framework\System.Windows.Forms.dll"
    "$framework\System.Runtime.WindowsRuntime.dll"
    "$framework\System.Runtime.InteropServices.WindowsRuntime.dll"
    $metadata
    $runtime
)
$Destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
New-Item -ItemType Directory -Path (Split-Path -Parent $Destination) -Force | Out-Null
$arguments = @('/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/utf8output', "/out:$Destination")
$arguments += "/win32manifest:$(Join-Path $PSScriptRoot 'Halo.manifest')"
$arguments += $references | ForEach-Object { "/reference:$_" }
$arguments += Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src') -Filter '*.cs' | ForEach-Object FullName
& $compiler @arguments
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Output $Destination
