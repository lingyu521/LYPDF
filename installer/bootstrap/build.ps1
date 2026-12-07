#Requires -Version 7.4
[CmdletBinding(DefaultParameterSetName = 'Reader')]
param(
    [Parameter(Mandatory)][string]$BuildDirectory,
    [Parameter(Mandatory)][string]$OutputFile,
    [Parameter(Mandatory, ParameterSetName = 'Reader')][switch]$ReaderLauncher,
    [Parameter(Mandatory, ParameterSetName = 'Setup')][string]$InnerInstaller,
    [Parameter(Mandatory, ParameterSetName = 'Setup')][string]$Icon,
    [Parameter(Mandatory, ParameterSetName = 'Setup')]
    [ValidatePattern('^\d+\.\d+\.\d+\.\d+$')][string]$FileVersion,
    [Parameter(Mandatory, ParameterSetName = 'Setup')]
    [ValidatePattern('^[A-Za-z0-9.-]+$')][string]$ProductVersion
)

$ErrorActionPreference = 'Stop'
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
if (!(Test-Path -LiteralPath $vswhere -PathType Leaf)) {
    throw 'Packaging requires Visual Studio C++ x64 Build Tools and a Windows 10 or 11 SDK.'
}
$visualStudio = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$visualStudio) { throw 'Could not find the Visual Studio C++ x64 tools.' }
$vcVersion = (Get-Content -LiteralPath (Join-Path $visualStudio 'VC/Auxiliary/Build/Microsoft.VCToolsVersion.default.txt') -Raw).Trim()
$vc = Join-Path $visualStudio "VC/Tools/MSVC/$vcVersion"
$cl = Join-Path $vc 'bin/Hostx64/x64/cl.exe'
$linkTools = Join-Path $vc 'bin/Hostx64/x64'
$kit = (Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots' -Name KitsRoot10).KitsRoot10
$sdkVersion = Get-ChildItem -LiteralPath (Join-Path $kit 'bin') -Directory |
    Where-Object { $_.Name -match '^10\.\d+\.\d+\.\d+$' -and
        (Test-Path -LiteralPath (Join-Path $_.FullName 'x64/rc.exe') -PathType Leaf) -and
        (Test-Path -LiteralPath (Join-Path $kit "Lib/$($_.Name)/um/x64/kernel32.lib") -PathType Leaf) -and
        (Test-Path -LiteralPath (Join-Path $kit "Include/$($_.Name)/ucrt/stdio.h") -PathType Leaf) } |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1 -ExpandProperty Name
if (!$sdkVersion -or !(Test-Path -LiteralPath $cl -PathType Leaf)) { throw 'The x64 compiler or Windows SDK is incomplete.' }
$rc = Join-Path $kit "bin/$sdkVersion/x64/rc.exe"
$includes = @((Join-Path $vc 'include')) + @('ucrt','shared','um','winrt' | ForEach-Object { Join-Path $kit "Include/$sdkVersion/$_" })
$libraries = @((Join-Path $vc 'lib/x64')) + @('ucrt','um' | ForEach-Object { Join-Path $kit "Lib/$sdkVersion/$_/x64" })

$build = [IO.Path]::GetFullPath($BuildDirectory)
$output = [IO.Path]::GetFullPath($OutputFile)
[void][IO.Directory]::CreateDirectory($build)
[void][IO.Directory]::CreateDirectory((Split-Path -Parent $output))
if (Test-Path -LiteralPath $output) { throw "Native setup output already exists: $output" }

function Get-ResourcePath([string]$Path) {
    return (Resolve-Path -LiteralPath $Path).Path.Replace('\', '\\')
}

$name = if ($ReaderLauncher) { 'launch-reader' } else { 'setup-bootstrap' }
$cpp = Join-Path $PSScriptRoot "$name.cpp"
$rcFile = Join-Path $build "$name.rc"
$resFile = Join-Path $build "$name.res"
$objFile = Join-Path $build "$name.obj"
$log = Join-Path $build "$name.log"
$manifest = Get-ResourcePath (Join-Path $PSScriptRoot 'bootstrap.manifest')
$scriptText = "1 24 `"$manifest`""
if (!$ReaderLauncher) {
    $binary = Get-ResourcePath $InnerInstaller
    $iconFile = Get-ResourcePath $Icon
    $numericVersion = $FileVersion.Replace('.', ',')
    $scriptText += @"

1 ICON "$iconFile"
201 RCDATA "$binary"
1 VERSIONINFO
FILEVERSION $numericVersion
PRODUCTVERSION $numericVersion
FILEOS 0x00040004
FILETYPE 1
BEGIN
  BLOCK "StringFileInfo"
  BEGIN
    BLOCK "040904B0"
    BEGIN
      VALUE "FileDescription", "LYPDF Setup\0"
      VALUE "FileVersion", "$FileVersion\0"
      VALUE "ProductName", "LYPDF\0"
      VALUE "ProductVersion", "$ProductVersion\0"
    END
  END
  BLOCK "VarFileInfo"
  BEGIN
    VALUE "Translation", 0x0409, 1200
  END
END
"@
}
[IO.File]::WriteAllText($rcFile, $scriptText, [Text.UTF8Encoding]::new($true))
$runtime = if ($ReaderLauncher) { 'dynamic-vc-runtime' } else { 'windows-api-only' }
"MSVC $vcVersion, Windows SDK $sdkVersion, x64 $runtime" | Set-Content -LiteralPath $log -Encoding utf8
& $rc /nologo "/fo$resFile" $rcFile 2>&1 | Tee-Object -FilePath $log -Append | Write-Host
if ($LASTEXITCODE -ne 0) { throw "Resource compilation failed. See $log" }

$runtimeCompile = if ($ReaderLauncher) { @('/MD','/EHsc') } else { @('/Zl','/GS-','/GR-','/Ob1') }
$runtimeLink = if (!$ReaderLauncher) { @('/NODEFAULTLIB','/ENTRY:SetupEntry') } else { @() }
$compile = @('/nologo','/std:c++20','/utf-8','/O2','/W4','/WX','/DUNICODE','/D_UNICODE',
    '/DWIN32_LEAN_AND_MEAN','/DNOMINMAX','/D_WIN32_WINNT=0x0A00', "/Fo$objFile", "/Fe$output") +
    $runtimeCompile + @($includes | ForEach-Object { "/I$_" }) + @($cpp, $resFile, '/link',
    '/MANIFEST:NO','/SUBSYSTEM:WINDOWS,6.01','/INCREMENTAL:NO','/Brepro','/DYNAMICBASE','/NXCOMPAT',
    'kernel32.lib','advapi32.lib','bcrypt.lib','shell32.lib','ole32.lib','oleaut32.lib','user32.lib','uuid.lib') +
    $runtimeLink + @($libraries | ForEach-Object { "/LIBPATH:$_" })
$previousPath = $env:PATH
try {
    $env:PATH = "$linkTools;$previousPath"
    & $cl @compile 2>&1 | Tee-Object -FilePath $log -Append | Write-Host
    if ($LASTEXITCODE -ne 0) { throw "Native setup compilation failed. See $log" }
} finally {
    $env:PATH = $previousPath
}
if (!(Test-Path -LiteralPath $output -PathType Leaf)) { throw 'Native setup compilation did not produce an executable.' }
$imports = & (Join-Path $linkTools 'dumpbin.exe') /nologo /dependents $output
if ($LASTEXITCODE -ne 0) { throw "Unable to inspect imports: $output" }
$imports | Add-Content -LiteralPath $log -Encoding utf8
$vcImports = @($imports | Select-String '(?i)^\s+(msvcp140|vcruntime140|ucrtbase|api-ms-win-crt-)')
if (!$ReaderLauncher -and $vcImports.Count -ne 0) { throw 'The setup bootstrap cannot import VC++ runtime components.' }
if ($ReaderLauncher -and $vcImports.Count -eq 0) { throw 'The reader launcher did not dynamically link the VC++ runtime.' }
[ordered]@{ msvc = $vcVersion; windowsSdk = $sdkVersion; runtime = $runtime; sha256 = (Get-FileHash -LiteralPath $output).Hash }
