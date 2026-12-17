param([Parameter(Mandatory)][string]$Destination, [switch]$SmokeTest)
$ErrorActionPreference = 'Stop'
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (!(Test-Path -LiteralPath $vswhere)) { throw 'Install Visual Studio Build Tools with the C++ desktop workload.' }
$vs = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$vs) { throw 'The Visual Studio x64 C++ compiler is required.' }
$msvc = Get-ChildItem (Join-Path $vs 'VC\Tools\MSVC') -Directory |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
$kits = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10'
$sdk = Get-ChildItem (Join-Path $kits 'Include') -Directory |
    Where-Object { Test-Path (Join-Path $_.FullName 'um\mfvirtualcamera.h') } |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (!$sdk) { throw 'Install the Windows 11 SDK to build the virtual camera.' }
$include = $sdk.FullName
$lib = Join-Path (Join-Path $kits 'Lib') $sdk.Name
$compiler = Join-Path $msvc.FullName 'bin\Hostx64\x64\cl.exe'
$dll = Join-Path $Destination 'HaloCameraSource.dll'
$obj = Join-Path $Destination 'HaloCameraSource.obj'
$arguments = @('/nologo','/LD','/std:c++17','/MT','/EHsc','/O2','/W4','/wd4458',"/Fo$obj","/Fe$dll",
    "/I$($msvc.FullName)\include", "/I$include\ucrt", "/I$include\shared", "/I$include\um", "/I$include\winrt",
    (Join-Path $PSScriptRoot 'HaloCameraSource.cpp'), '/link','/EXPORT:DllGetClassObject','/EXPORT:DllCanUnloadNow',
    "/LIBPATH:$($msvc.FullName)\lib\x64", "/LIBPATH:$lib\um\x64", "/LIBPATH:$lib\ucrt\x64",
    'ole32.lib','mfplat.lib','mfuuid.lib','mf.lib','ksuser.lib','cfgmgr32.lib')
& $compiler @arguments
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
if ($SmokeTest) {
    $smokeExe = Join-Path $Destination 'CameraSourceSmoke.exe'
    $smokeObj = Join-Path $Destination 'CameraSourceSmoke.obj'
    $testArgs = @('/nologo','/std:c++17','/MT','/EHsc','/O2',"/Fo$smokeObj","/Fe$smokeExe",
        "/I$($msvc.FullName)\include", "/I$include\ucrt", "/I$include\shared", "/I$include\um", "/I$include\winrt",
        (Join-Path $PSScriptRoot 'CameraSourceSmoke.cpp'),'/link',
        "/LIBPATH:$($msvc.FullName)\lib\x64","/LIBPATH:$lib\um\x64","/LIBPATH:$lib\ucrt\x64",
        'ole32.lib','mfplat.lib','mfuuid.lib','mf.lib','mfreadwrite.lib')
    & $compiler @testArgs
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    & $smokeExe $dll
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
