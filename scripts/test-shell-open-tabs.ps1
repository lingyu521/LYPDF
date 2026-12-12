#Requires -Version 7.4
param(
    [Parameter(Mandatory)][string]$CandidateDirectory,
    [Parameter(Mandatory)][string]$SamplePdf,
    [Parameter(Mandatory)][string]$EvidenceDirectory
)

$ErrorActionPreference = 'Stop'
$candidate = (Resolve-Path -LiteralPath $CandidateDirectory).Path
$exe = Join-Path $candidate 'LYPDF.WinUI.exe'
$source = (Resolve-Path -LiteralPath $SamplePdf).Path
$evidence = [IO.Path]::GetFullPath($EvidenceDirectory)
if (Test-Path -LiteralPath $evidence) { throw 'Choose a fresh evidence directory.' }

[void][Reflection.Assembly]::LoadFrom((Join-Path $candidate 'PdfViewer.Services.dll'))
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

public static class PdfShellTabTest
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ExecuteInfo
    {
        public int Size;
        public uint Mask;
        public IntPtr Window;
        public string Verb, File, Parameters, Directory;
        public int Show;
        public IntPtr Instance, Item;
        public string ClassName;
        public IntPtr ClassKey;
        public uint HotKey;
        public IntPtr Icon, Process;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ShellExecuteEx(ref ExecuteInfo execute);
    [DllImport("kernel32.dll")]
    private static extern int GetProcessId(IntPtr process);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();

    public static int Open(string file, SafeRegistryHandle key)
    {
        var execute = new ExecuteInfo {
            Size = Marshal.SizeOf<ExecuteInfo>(), Mask = 0x3 | 0x40 | 0x100,
            Verb = "open", File = file, Show = 1, ClassKey = key.DangerousGetHandle()
        };
        if (!ShellExecuteEx(ref execute))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        if (execute.Process == IntPtr.Zero)
            return 0;
        try { return GetProcessId(execute.Process); }
        finally { CloseHandle(execute.Process); }
    }
}
'@

function Check($Condition, [string]$Message) {
    if (!$Condition) { throw $Message }
}
function CandidateProcesses {
    Get-Process -Name 'LYPDF.WinUI' -ErrorAction SilentlyContinue | Where-Object { $_.Path -ieq $exe }
}
function TabButtons($Window) {
    if ($Window.MainWindowHandle -eq 0) { return }
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($Window.MainWindowHandle)
    $condition = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'TabClose')
    $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition) | ForEach-Object { $_.Current.Name }
}
function WaitForWindow([string[]]$Files, [string]$ActiveFile, [int]$PidExpected = 0, [int]$Windows = 1) {
    $names = @($Files | ForEach-Object { [IO.Path]::GetFileName($_) })
    $until = [DateTime]::UtcNow.AddSeconds(16)
    do {
        $running = @(CandidateProcesses)
        $process = $running | Where-Object { $_.MainWindowHandle -ne 0 -and (!$PidExpected -or $_.Id -eq $PidExpected) -and
            (!$ActiveFile -or $_.MainWindowTitle.EndsWith([IO.Path]::GetFileName($ActiveFile),[StringComparison]::Ordinal)) } | Select-Object -First 1
        if ($running.Count -eq $Windows -and $process) {
            try {
                $buttons = @(TabButtons $process)
                if ($buttons.Count -eq $names.Count -and @($names | Where-Object {
                    $name = $_
                    !($buttons | Where-Object { $_.EndsWith(' ' + $name,[StringComparison]::Ordinal) })
                }).Count -eq 0) { return $process }
            } catch [System.Windows.Automation.ElementNotAvailableException] {}
        }
        Start-Sleep -Milliseconds 120
    } until ([DateTime]::UtcNow -gt $until)
    throw "Unexpected tab state for '$ActiveFile' in expected PID $PidExpected. Windows: $($running.MainWindowTitle -join ' | '); tab buttons: $($buttons -join ' | ')"
}
function ReadRegistrationCommand($Scope, [string]$Path) {
    $key = $Scope.OpenSubKey($Path)
    if ($key) {
        try { return $key.GetValue('') }
        finally { $key.Dispose() }
    }
}
function CloseReader($Window) {
    [void]$Window.CloseMainWindow()
    Check ($Window.WaitForExit(8000)) "Test window $($Window.Id) did not close"
}

Check (!(CandidateProcesses)) 'Choose an isolated executable path with no running reader.'
[void][IO.Directory]::CreateDirectory($evidence)
$files = @(1..6 | ForEach-Object {
    $file = Join-Path $evidence "图纸 $_ - 打开验证.pdf"
    Copy-Item -LiteralPath $source -Destination $file
    $file
})
$hash = (Get-FileHash -LiteralPath $source).Hash
$testRegistryPath = 'Software\LYPDF.ShellOpenTest.' + [Guid]::NewGuid().ToString('N')
$userHive = [Microsoft.Win32.Registry]::CurrentUser
$scope = $userHive.CreateSubKey($testRegistryPath)
$proof = [ordered]@{ Passed = $false; WindowsBuild = [Environment]::OSVersion.Version.ToString() }
$shellClass = $null
try {
    $actual = [PdfViewer.FileAssociation]::Register($scope)
    $keys = @('Software\Classes\LYPDF.Document\shell\open\command',
        'Software\Classes\Applications\LYPDF.WinUI.exe\shell\open\command')
    Check ($actual -eq ('"{0}" "%1"' -f [Environment]::ProcessPath)) 'Registered command must use a quoted file and normal tab opening'
    foreach ($path in $keys) {
        Check ((ReadRegistrationCommand $scope $path) -eq $actual) "Unexpected shell command for $path"
        $key = $scope.OpenSubKey($path, $true)
        try { $key.SetValue('', $actual.Replace(' "%1"', ' --new-window "%1"')) }
        finally { $key.Dispose() }
    }
    [PdfViewer.FileAssociation]::Unregister($scope, $true)
    Check ($null -eq (ReadRegistrationCommand $scope $keys[0])) 'Legacy owned association could not be removed'
    $proof.RegisteredCommands = $keys.Count

    $shellClass = $scope.CreateSubKey('ShellClass')
    $key = $shellClass.CreateSubKey('shell\open\command')
    try {
        $openCommand = [PdfViewer.FileAssociation]::BuildOpenCommand($exe)
        Check ($openCommand -ceq ('"{0}" "%1"' -f $exe)) 'Candidate command is not a tab-opening command'
        # The built-in probe flag isolates recent-file history while following the normal desktop launch path.
        $key.SetValue('', $openCommand.Replace(' "%1"', ' --selftest-foreground-open "%1"'))
    } finally { $key.Dispose() }

    $coldLaunches = @(0..2 | ForEach-Object { [PdfShellTabTest]::Open($files[$_], $shellClass.Handle) })
    # Concurrent starts can arrive in any order. All three tabs must appear in one window.
    $main = WaitForWindow $files[0..2] ''
    $proof.ColdLaunches = $coldLaunches
    $proof.PrimaryPid = $main.Id

    [void][PdfShellTabTest]::ShowWindow($main.MainWindowHandle, 6)
    Check ([PdfShellTabTest]::IsIconic($main.MainWindowHandle)) 'Test window did not minimize'
    [void][PdfShellTabTest]::Open($files[3], $shellClass.Handle)
    $main = WaitForWindow $files[0..3] $files[3] $main.Id
    Check (![PdfShellTabTest]::IsIconic($main.MainWindowHandle)) 'Shell open did not restore the window'
    $proof.RestoredMinimizedWindow = $true
    $proof.ForegroundObserved = [PdfShellTabTest]::GetForegroundWindow() -eq $main.MainWindowHandle
    [void][PdfShellTabTest]::Open($files[0], $shellClass.Handle)
    $main = WaitForWindow $files[0..3] $files[0] $main.Id
    $proof.DuplicateOpenActivatesExistingTab = $true

    $separate = Start-Process -FilePath $exe -WorkingDirectory $candidate -WindowStyle Hidden -PassThru -ArgumentList @(
        '--new-window','--selftest-foreground-open',('"{0}"' -f $files[4]))
    $separate = WaitForWindow @($files[4]) $files[4] $separate.Id 2
    CloseReader $main
    [void][PdfShellTabTest]::Open($files[5], $shellClass.Handle)
    $separate = WaitForWindow $files[4..5] $files[5] $separate.Id
    $proof.ExplicitWindowAndHandoff = $separate.Id
    CloseReader $separate

    $empty = Start-Process -FilePath $exe -WorkingDirectory $candidate -WindowStyle Hidden -PassThru -ArgumentList '--selftest-foreground-open'
    $empty = WaitForWindow @() '' $empty.Id
    [void][PdfShellTabTest]::Open($files[0], $shellClass.Handle)
    $empty = WaitForWindow @($files[0]) $files[0] $empty.Id
    $proof.ExistingEmptyWindow = $empty.Id
    CloseReader $empty

    Check (@($files | Where-Object { (Get-FileHash -LiteralPath $_).Hash -ne $hash }).Count -eq 0) 'Test PDFs changed'
    $proof.Passed = $true
} catch {
    $proof.Error = $_.Exception.Message
    throw
} finally {
    foreach ($process in @(CandidateProcesses)) {
        [void]$process.CloseMainWindow()
        [void]$process.WaitForExit(5000)
    }
    if ($shellClass) { $shellClass.Dispose() }
    $scope.Dispose()
    $userHive.DeleteSubKeyTree($testRegistryPath, $false)
    $proof | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $evidence 'shell-open-tabs.json') -Encoding utf8
}
$proof | ConvertTo-Json -Depth 4
