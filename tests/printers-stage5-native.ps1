#requires -Version 5.1
param([Parameter(Mandatory)][string]$Server,[Parameter(Mandatory)][string]$Executable,
    [Parameter(Mandatory)][pscredential]$Credential,[string]$EvidenceDirectory)
$ErrorActionPreference='Stop'
. "$PSScriptRoot/printers-ui-automation.ps1"
$preference=Join-Path $env:LOCALAPPDATA 'AdminCore/Desktop/appearance.txt'
function CurrentTheme {if((Test-Path $preference) -and ([IO.File]::ReadAllText($preference).Trim() -eq 'dark')){'dark'}else{'light'}}
function SetTheme($theme){
    if((CurrentTheme) -ne $theme){
        Click Profile
        $pick=if($theme -eq 'dark'){'ThemeDark'}else{'ThemeLight'}
        (Control $pick).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select();$null=Wait-For {(CurrentTheme) -eq $theme} 'Theme change failed'
        Click Module-printers;Click PrinterDevice-sim-archive-02
        $null=Named 'Демонстраційний тонер · 46 %'
    }
}
$initial=CurrentTheme
$process=Start-Process (Resolve-Path $Executable) -ArgumentList '--server',$Server -PassThru -WindowStyle Hidden
try {
    $window=Wait-Window
    Fill Username $Credential.UserName
    Fill Password $Credential.GetNetworkCredential().Password
    Click Login
    $window=Wait-WindowWithControl Home
    $sizing=$window.GetCurrentPattern([Windows.Automation.TransformPattern]::Pattern)
    if($EvidenceDirectory -and $sizing.Current.CanResize){$sizing.Resize(1290,900)}
    Click Module-printers
    Click PrinterDevice-sim-archive-02
    $null=Named 'Демонстраційний тонер · 46 %'
    $null=Named 'Заминання паперу'
    SetTheme light
    Capture native-light
    SetTheme dark
    Capture native-dark
    Fill PrinterSearch '304'
    $null=Control PrinterDevice-sim-color-03
    if(Get-Control $ae::AutomationIdProperty 'PrinterDevice-sim-archive-02'){throw 'Search did not narrow device list'}
    Click PrinterDevice-sim-color-03
    $null=Named 'Демонстраційний тонер · 9 %'
    Fill PrinterSearch ''
    Click PrinterDevice-sim-archive-02
    $null=Named 'Демонстраційний тонер · 46 %'
    Click PrinterDevice-sim-color-03
    $null=Named 'Демонстраційний тонер · 9 %'
    Click PrinterReport
    $draft=Control TasksSelectedReference-printers-sim-color-03
    if(!$draft.Current.Name.Contains('Кольоровий МФП')){throw 'Incorrect printer in the new task'}
    Click Module-printers
    Click PrinterDevice-sim-archive-02
    $null=Named 'Демонстраційний тонер · 46 %'
    Click PrinterReport
    $nextDraft=Control TasksSelectedReference-printers-sim-archive-02
    if(!$nextDraft.Current.Name.Contains('Архів документів')){throw 'Returning to Printers did not produce a fresh linked draft'}
    SetTheme $initial
    Click Logout
    $window=Wait-WindowWithControl Login
    Write-Output 'PASS real native catalog, light/dark, detach, reopen and two unsent broker drafts'
} finally {
    if($window -and !$process.HasExited -and (CurrentTheme) -ne $initial -and (Get-Control $ae::AutomationIdProperty 'Profile')){SetTheme $initial}
    if(!$process.HasExited){$null=$process.CloseMainWindow();if(!$process.WaitForExit(3500)){$process.Kill()}}
    $process.Dispose()
}
