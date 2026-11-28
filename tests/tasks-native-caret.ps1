#requires -Version 5.1
param([Parameter(Mandatory)][uri]$Server,[Parameter(Mandatory)][string]$Executable,
    [Parameter(Mandatory)][pscredential]$Credential,[Parameter(Mandatory)][string]$EvidenceDirectory,
    [switch]$Baseline,[switch]$DraftChecks)
$ErrorActionPreference='Stop'
if(!$Server.IsLoopback){throw 'Caret acceptance requires a local server.'}
. "$PSScriptRoot/printers-ui-automation.ps1"
. "$PSScriptRoot/tasks-editor-input.ps1"
$out=New-Item -Force -ItemType Directory $EvidenceDirectory
$env:ADMINCORE_DESKTOP_DATA=Join-Path $env:TEMP ('ac-caret-'+[guid]::NewGuid().ToString('N'))
$process=Start-Process (Resolve-Path $Executable) -ArgumentList '--server',$Server.GetLeftPart([UriPartial]::Authority) -WindowStyle Hidden -PassThru
function Value {(Control TasksDescription).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value}
function Pick {
    $editor=Control TasksDescription;$editor.SetFocus()
    $null=Wait-For {$editor.Current.HasKeyboardFocus} 'The native editor does not have keyboard focus'
    Start-Sleep -Milliseconds 150
    TypeText '@'
    $null=Control TasksMentionMenu
    TypeText 'demo-lab'
    try {$null=Control TasksMention-printers-demo-lab-01}
    catch {Capture 'search-diagnostic';throw ("No printer search result in editor containing ["+(Value)+"]")}
    Key 13;$chip=Control TasksSelectedReference-printers-demo-lab-01
    '@'+$chip.Current.Name
}
function Capture-Blink($case) {
    $chip=Control TasksSelectedReference-printers-demo-lab-01
    $origin=[InlineInput]::WindowOrigin($hwnd);$rect=$chip.Current.BoundingRectangle
    [pscustomobject]@{left=$rect.Left-$origin[0];right=$rect.Right-$origin[0];top=$rect.Top-$origin[1];bottom=$rect.Bottom-$origin[1]} |
        ConvertTo-Json | Set-Content (Join-Path $out.FullName "$case.json") -Encoding UTF8
    for($i=0;$i -lt 10;$i++){
        [AcNativeFrame]::Save($hwnd,(Join-Path $out.FullName "$case-$i.png"))
        Start-Sleep -Milliseconds 120
    }
}
try {
    $window=Wait-WindowWithControl Login;Fill Username $Credential.UserName;Fill Password $Credential.GetNetworkCredential().Password;Click Login
    $window=Wait-WindowWithControl Module-tasks;$hwnd=[IntPtr]$window.Current.NativeWindowHandle
    Click Module-tasks;Click TasksNew
    if($DraftChecks -and (Get-Control $ae::NameProperty 'Чернетка')){throw 'Badge visible on pristine form'}
    (Control TasksDescription).SetFocus()
    $label=Pick
    Capture-Blink 'end'
    TypeText ' · друк';if((Value) -cne ($label+' · друк')){throw 'Text did not enter at logical end of mention'}
    if(!$Baseline){
        Fill TasksDescription 'До після';Key 0x24;Key 0x27;Key 0x27;Key 0x27
        $null=Pick;Capture-Blink 'middle'
        TypeText '!';if((Value) -cne ('До '+$label+'!після')){throw 'Insertion in the middle'}
        Fill TasksDescription 'далі';Key 0x24;$null=Pick;Capture-Blink 'begin'
        Key 0x25;TypeText '+';if((Value) -cne ('+'+$label+'далі')){throw 'Left cross-token navigation'}
        $chip=Control TasksSelectedReference-printers-demo-lab-01;$r=$chip.Current.BoundingRectangle
        [InlineInput]::ClickPoint($hwnd,[int]($r.Right+1),[int]($r.Top+$r.Height/2));TypeText '!'
        if((Value) -cne ('+'+$label+'!далі')){throw 'Mouse hit at right edge'}
        $prefix=('Опис попереднього огляду. '*15)
        Fill TasksDescription $prefix;Key 0x23 17;$null=Pick;Capture-Blink 'wrapped'
        TypeText '!';if((Value) -cne ($prefix+$label+'!')){throw 'Insertion in wrapped text'}
        if($DraftChecks){
            $saved=Value;Click TasksBack;Click Module-notes
            $window=Wait-WindowWithControl DraftStay;Click DraftStay
            $window=Wait-WindowWithControl TasksNew;Click TasksNew
            if((Value) -cne $saved){throw 'Cancelling global navigation lost the module draft'}
            $process.Refresh();$null=$process.CloseMainWindow()
            $window=Wait-WindowWithControl DraftStay;Click DraftStay
            $window=Wait-WindowWithControl TasksDescription
            Click Logout;$window=Wait-WindowWithControl DraftStay;Click DraftStay
            $window=Wait-WindowWithControl TasksDescription
            if((Value) -cne $saved){throw 'Cancelling close/logout lost the description'}
            Click Module-notes;$window=Wait-WindowWithControl DraftDiscard;Click DraftDiscard
            $window=Wait-WindowWithControl NotesList;Click Module-tasks;Click TasksNew
            if((Value).Length -gt 0 -or (Get-Control $ae::NameProperty 'Чернетка')){throw 'Confirmed exit did not clear draft'}
            Click TasksPriority-high;$null=Named 'Чернетка'
            Click TasksPriority-normal
            $null=Wait-For {!(Get-Control $ae::NameProperty 'Чернетка')} 'Priority reset left a draft'
            'PASS draft badge reset, retained draft in list, cancelled navigation/window close/logout, confirmed discard'
        }
    }
    'PASS logical positions and capture of real blinking native caret'
} finally {
    if(!$process.HasExited){$process.CloseMainWindow()|Out-Null;if(!$process.WaitForExit(900)){$process.Kill()}}
    $process.Dispose()
}
