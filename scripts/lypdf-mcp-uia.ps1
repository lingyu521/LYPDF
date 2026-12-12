param([Parameter(Mandatory)][int]$ProcessId,[switch]$Close)
$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
$process=Get-Process -Id $ProcessId
if($Close){if(!$process.CloseMainWindow()){throw 'Could not close the test window.'};return}
if(!$process.MainWindowHandle){'{}'; return}
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$window=[Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
if($window.Current.ProcessId -ne $ProcessId){throw 'UIAutomation returned a different process.'}
$c=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,'PageJumpBox')
$jump=$window.FindFirst([Windows.Automation.TreeScope]::Descendants,$c)
$page=if($jump){$jump.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value}else{$null}
[ordered]@{pid=$ProcessId;title=$process.MainWindowTitle;page=$page} | ConvertTo-Json -Compress
