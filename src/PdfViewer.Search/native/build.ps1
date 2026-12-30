# SPDX-License-Identifier: GPL-3.0-only
[CmdletBinding()] param([Parameter(Mandatory)][string]$OutputDir)
$ErrorActionPreference='Stop'
$out=[IO.Directory]::CreateDirectory($OutputDir).FullName
Set-Location -LiteralPath $PSScriptRoot
$vswhere=Join-Path ([Environment]::GetEnvironmentVariable('ProgramFiles(x86)')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs=& $vswhere -latest -nologo -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if(-not $vs){throw 'Requires MSVC x64 and Windows SDK.'}
$vc=(Get-ChildItem -LiteralPath (Join-Path $vs 'VC/Tools/MSVC') -Directory |
    Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'bin/Hostx64/x64/link.exe') } |
    Sort-Object {[version]$_.Name} -Descending|Select-Object -First 1).FullName
$kits=(Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots').KitsRoot10
$sdk=(Get-ChildItem -LiteralPath (Join-Path $kits 'Lib') -Directory |
    Where-Object { (Test-Path -LiteralPath (Join-Path $_.FullName 'um/x64/kernel32.lib')) -and
                   (Test-Path -LiteralPath (Join-Path $_.FullName 'ucrt/x64/ucrt.lib')) } |
    Sort-Object {[version]$_.Name} -Descending|Select-Object -First 1).FullName
if(-not $vc -or -not $sdk){throw 'Requires MSVC x64 and Windows SDK.'}
$env:Path="$vc\bin\Hostx64\x64;"+$env:Path
$env:LIB="$vc\lib\x64;$sdk\um\x64;$sdk\ucrt\x64"
$inc=Join-Path $kits ('Include\'+[IO.Path]::GetFileName($sdk))
$env:INCLUDE="$vc\include;$inc\ucrt;$inc\um;$inc\shared"
Write-Output "MSVC $([IO.Path]::GetFileName($vc)), Windows SDK $([IO.Path]::GetFileName($sdk))"
& "$vc\bin\Hostx64\x64\cl.exe" /nologo /TC /std:c17 /O2 /W4 /WX /MT /utf-8 /GS /LD pdf_index.c "/Fo$out\pdf_index.obj" "/Fe$out\LYPDF.Search.Native.dll" /link Normaliz.lib /DEF:pdf_index.def "/IMPLIB:$out\pdf_index.lib" /INCREMENTAL:NO /DYNAMICBASE /NXCOMPAT /Brepro
if($LASTEXITCODE){throw 'C17 search build failed'}
