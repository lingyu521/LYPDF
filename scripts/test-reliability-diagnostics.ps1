#Requires -Version 7.4
param([Parameter(Mandatory)][string]$CandidateDirectory,[Parameter(Mandatory)][string]$EvidenceDirectory)
$ErrorActionPreference='Stop'
[void][IO.Directory]::CreateDirectory($EvidenceDirectory)
$h=Join-Path $EvidenceDirectory harness
[void][IO.Directory]::CreateDirectory($h)
$s=[Security.SecurityElement]::Escape((Join-Path $CandidateDirectory 'PdfViewer.Services.dll'))
$c=[Security.SecurityElement]::Escape((Join-Path $CandidateDirectory 'PdfViewer.Core.dll'))
@"
<Project Sdk="Microsoft.NET.Sdk">
<PropertyGroup><TargetFramework>net10.0-windows7.0</TargetFramework><OutputType>Exe</OutputType><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>
<ItemGroup><Reference Include="PdfViewer.Services"><HintPath>$s</HintPath></Reference><Reference Include="PdfViewer.Core"><HintPath>$c</HintPath></Reference></ItemGroup>
</Project>
"@ | Set-Content (Join-Path $h probe.csproj)
@'
using PdfViewer;
using System.Diagnostics;
if (args[0] == "denied") return ReliabilityDiagnostics.Start(args[1]) == null ? 0 : 9;
using var session = ReliabilityDiagnostics.Start(args[1]) ?? throw new IOException();
session.SetEngine("LYpdfium 1.0.0");
if (args[0] != "startup") session.MarkReady();
using (var op = ReliabilityDiagnostics.Begin(DiagnosticKind.OpenPdf)) op!.Complete();
if (args[0] == "fatal") {
    session.WriteFatal(DiagnosticKind.UiException, 123);
    Environment.FailFast("Synthetic fatal UI error");
}
if (args[0] == "worker") {
    using var process = Process.Start(new ProcessStartInfo("cmd.exe", "/d /c exit 17") {CreateNoWindow = true, UseShellExecute = false});
    process!.WaitForExit();
    session.Write(DiagnosticKind.CadWorker, DiagnosticResult.Failed, process.ExitCode);
}
if (args[0] is "hold" or "startup") {
    Thread.Sleep(250);
    File.WriteAllText(args[2], "ready");
    Thread.Sleep(Timeout.Infinite);
}
if (args[0] == "inspect") {
    Thread.Sleep(250);
    session.Export(args[2]);
    File.WriteAllText(args[3], $"{session.FoundUncleanExit}/{session.RecentStartupFailures}");
}
return 0;
'@ | Set-Content (Join-Path $h Program.cs)
& dotnet build (Join-Path $h probe.csproj) --nologo -v:q -o (Join-Path $h out)
if($LASTEXITCODE -ne 0){throw 'harness compilation failed'}
$dll=Join-Path $h 'out/probe.dll'
$state=Join-Path $EvidenceDirectory state
function Check($Condition,[string]$Message){if(!$Condition){throw $Message}}
function Run([string]$Mode,[string]$Directory=$state,[string[]]$Arguments=@()){
    & dotnet $dll $Mode $Directory @Arguments
    Check ($LASTEXITCODE -eq 0) "Probe failed: $Mode"
}
function Inspect([string]$Tag){
    $zip=Join-Path $EvidenceDirectory "$Tag.zip"
    $flag=Join-Path $EvidenceDirectory "$Tag.flag"
    Run inspect $state @($zip,$flag)
    $stream=[IO.Compression.ZipFile]::OpenRead($zip)
    try{
        Check ($stream.Entries.Count -eq 1 -and $stream.Entries[0].Name -eq 'diagnostics.json') 'Unexpected files in diagnostic ZIP'
        $reader=[IO.StreamReader]::new($stream.Entries[0].Open())
        try{$json=$reader.ReadToEnd()}finally{$reader.Dispose()}
        Check (!$json.Contains('SensitiveDrawing.pdf')) 'Sensitive path exported'
        return @{Flags=(Get-Content $flag -Raw);Data=($json|ConvertFrom-Json)}
    }finally{$stream.Dispose()}
}
function Hold([string]$Kind){
    $ready=Join-Path $EvidenceDirectory "$Kind.ready"
    $p=Start-Process dotnet -ArgumentList @('"' + $dll + '"',$Kind,'"' + $state + '"','"' + $ready + '"') -WindowStyle Hidden -PassThru
    for($i=0;$i -lt 80 -and !(Test-Path $ready);$i++){Start-Sleep -Milliseconds 100}
    Check ((Test-Path $ready) -and !$p.HasExited) 'Process did not start'
    return $p
}
Run normal
$r=Inspect clean
Check ($r.Flags -eq 'False/0' -and $r.Data.Events.Kind -contains 'Exit') 'Clean exit was not recorded'
$p=Hold hold
try{Check ((Inspect concurrent).Flags -eq 'False/0') 'Concurrent instance misdetected as exit'}
finally{$p.Kill();$p.WaitForExit()}
Check ((Inspect killed).Flags -eq 'True/0') 'Force close was not detected'
$p=Hold startup
$p.Kill()
$p.WaitForExit()
Check ((Inspect startup-exit).Flags -eq 'True/1') 'Startup failure was not counted'
Run worker
$row=@{Time=[DateTimeOffset]::UtcNow; Session=[guid]::NewGuid();Operation=[guid]::NewGuid();Kind=3;Result=2;Milliseconds=4;Code=55;Path='C:\Project\SensitiveDrawing.pdf'} | ConvertTo-Json -Compress
Set-Content (Join-Path $state fixture.jsonl) @($row,'{"incomplete":')
$p=Start-Process dotnet -ArgumentList @('"' + $dll + '"','fatal','"' + $state + '"') -WindowStyle Hidden -PassThru -Wait
Check ($p.ExitCode -ne 0) 'Fatal test did not exit'
$r=Inspect fatal
Check ($r.Data.Events | Where-Object {$_.Kind -eq 'UiException' -and $_.Code -eq 123}) 'Fatal event missing'
Check ($r.Data.Events | Where-Object {$_.Kind -eq 'CadWorker' -and $_.Code -eq 17}) 'Worker status missing'
Check ($r.Data.Events | Where-Object {$_.Kind -eq 'OpenPdf' -and $_.Code -eq 55}) 'Typed event missing'
$denied=Join-Path $EvidenceDirectory blocked
Set-Content $denied fixture
Run denied $denied
@{Passed=$true;ForceClose=$true;CleanExit=$true;Concurrent=$true;StartupFailure=$true;SyntheticFatal=$true;WorkerExit=$true;Redaction=$true;UnwritablePath=$true} | ConvertTo-Json |
    Set-Content (Join-Path $EvidenceDirectory 'diagnostics-proof.json')
'P0 diagnostics PASS'
