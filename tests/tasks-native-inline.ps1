#requires -Version 5.1
param([Parameter(Mandatory)][uri]$Server,[Parameter(Mandatory)][string]$Executable,
    [Parameter(Mandatory)][pscredential]$Credential,[string]$EvidenceDirectory,[switch]$LongRoom)
$ErrorActionPreference='Stop'
if(!$Server.IsLoopback){throw 'This fixture creates a ticket; use a local acceptance server.'}
. "$PSScriptRoot/printers-ui-automation.ps1"
Add-Type -AssemblyName System.Windows.Forms
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class InlineInput {
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h,uint msg,IntPtr w,IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out uint pid);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint id,uint other,bool attach);
    [DllImport("user32.dll")] static extern bool GetKeyboardState(byte[] keys);
    [DllImport("user32.dll")] static extern bool SetKeyboardState(byte[] keys);
    public static void Type(IntPtr h,string s){foreach(char c in s)SendMessage(h,0x102,(IntPtr)c,(IntPtr)1);}
    public static void Key(IntPtr h,int key,int modifier){
        uint pid,own=GetCurrentThreadId(),target=GetWindowThreadProcessId(h,out pid);
        var original=new byte[256];bool attached=false;
        try{
            if(modifier!=0){
                attached=AttachThreadInput(own,target,true);
                if(!attached||!GetKeyboardState(original))throw new Exception("Native keyboard state unavailable");
                var state=(byte[])original.Clone();state[modifier]=0x80;state[modifier==16?160:162]=0x80;
                if(!SetKeyboardState(state))throw new Exception("Could not apply modifier");
            }
            SendMessage(h,0x100,(IntPtr)key,(IntPtr)1);SendMessage(h,0x101,(IntPtr)key,(IntPtr)0xc0000001L);
        }finally{if(attached){SetKeyboardState(original);AttachThreadInput(own,target,false);}}
    }
}
'@
function Key($key,$mod=0){[InlineInput]::Key($hwnd,$key,$mod)}
function TypeText($text){[InlineInput]::Type($hwnd,$text)}
function TextValue {(Control TasksDescription).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value}
function Assert($condition,$message){if(!$condition){throw $message}}
function TokenCount {
    @($window.FindAll($desc,[Windows.Automation.Condition]::TrueCondition) |
        Where-Object {$_.Current.AutomationId -like 'TasksSelectedReference-*'}).Count
}
function Tokens($n){$null=Wait-For {((TokenCount) -eq $n)} "Expected $n inline tokens, found $(TokenCount): $(TextValue)"}
function PickPrinter {
    $option=Control TasksMention-printers-demo-lab-01
    $option.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
}
function AuthRequest($path,$data,$headers){
    Invoke-RestMethod -Method Post -Uri ($Server.GetLeftPart([UriPartial]::Authority)+$path) -Headers $headers -ContentType application/json -Body (
        [Text.Encoding]::UTF8.GetBytes(($data|ConvertTo-Json -Depth 8 -Compress)))
}
$env:ADMINCORE_DESKTOP_DATA=Join-Path $env:TEMP ('ac-inline-ui-'+[guid]::NewGuid().ToString('N'))
$process=Start-Process (Resolve-Path $Executable) -ArgumentList '--server',$Server.GetLeftPart([UriPartial]::Authority) -WindowStyle Hidden -PassThru
$clipChanged=$false
try{
    $window=Wait-WindowWithControl Login
    Fill Username $Credential.UserName;Fill Password $Credential.GetNetworkCredential().Password;Click Login
    $window=Wait-WindowWithControl Module-printers;$hwnd=[IntPtr]$window.Current.NativeWindowHandle
    Click Module-printers;Click PrinterDevice-demo-lab-01;Click PrinterReport
    $chip=Control TasksSelectedReference-printers-demo-lab-01
    $printer=$chip.Current.Name;$label='@'+$printer
    Assert ((TextValue) -ceq $label) 'Prefill was not inline plain text'
    (Control TasksDescription).SetFocus();Key 0x23;Key 8
    $null=Control TasksMention-printers-demo-lab-01;Tokens 0
    Assert ((TextValue) -ceq $label) 'Backspace altered the restored search text'
    Capture 'native-inline-reopened'
    PickPrinter;Tokens 1
    Click TasksSelectedReference-printers-demo-lab-01;$null=Control TasksMention-printers-demo-lab-01;Tokens 0
    Key 0x1b
    if($LongRoom){
        Fill TasksDescription '';(Control TasksDescription).SetFocus();TypeText '@inline-long-200'
        Click TasksMention-reference-fixture-inline-long-200;Tokens 1
        $longLabel=TextValue
        Assert ($longLabel.Length -eq 201 -and $longLabel.LastIndexOf('@') -gt 0) 'Expected a 200-unit provider name containing an inner @'
        Key 8;$null=Control TasksMention-reference-fixture-inline-long-200;Tokens 0
        Assert ((TextValue) -ceq $longLabel) 'Long search text was truncated in the editor'
        Key 13;Tokens 1;Key 0x25 16;Key 0x2e;Tokens 0
        Assert ((TextValue) -eq '') 'Final removal left room text or a hidden token'
        Write-Output 'PASS 200-unit provider name, inner @, surrogate at search boundary and permanent deletion'
    }
    $prefix='Перевірка друку 🧰 №'+[guid]::NewGuid().ToString('N').Substring(0,6)+': '
    Fill TasksDescription $prefix;(Control TasksDescription).SetFocus();Key 0x23
    TypeText '@';Click TasksCategory-printers-printer;TypeText 'demo-lab';$null=Control TasksMention-printers-demo-lab-01;Key 13;Tokens 1
    TypeText '. ';TypeText '@demo-lab';PickPrinter;Tokens 2
    Assert ((TextValue) -ceq ($prefix+$label+'. '+$label)) 'Duplicate occurrences not represented exactly'
    Key 0x25 16;TypeText 'Назва у звіті:';Tokens 1
    Assert ((TextValue) -ceq ($prefix+$label+'. Назва у звіті:')) 'Shift+Left did not select one complete token'
    TypeText ' ';TypeText '@demo-lab';PickPrinter;Tokens 2
    $before=TextValue
    Key 0x25 16
    $previous=[Windows.Forms.Clipboard]::GetDataObject()
    [Windows.Forms.Clipboard]::SetText($label);$clipChanged=$true
    Key 0x56 17;Tokens 1
    Assert ((TextValue) -ceq $before) 'Pasting literal text changed visible description'
    Key 0x5a 17;Tokens 2
    Key 0x59 17;Tokens 1
    Assert ((TextValue) -ceq $before) 'Plain-text paste/redo changed visible bytes'
    Key 0x23;TypeText '. Обладнання: ';TypeText '@demo-lab';PickPrinter;Tokens 2
    Key 0x24 17;TypeText 'Тема: '
    Key 0x23 17;Key 13;TypeText 'Повторити після обслуговування.'
    $plain=TextValue
    Click TasksPriority-high;Click TasksBack;Click TasksNew;Tokens 2
    Assert ((TextValue) -ceq $plain) 'Plain text, paragraph or reference lost on reopening draft'
    Click RefreshModules;Tokens 2
    Capture 'native-inline-draft'
    Click TasksSubmit
    $null=Wait-For {$ticket=Get-Control $ae::AutomationIdProperty TasksTicketDescription; $ticket -and $ticket.Current.Name -ceq $plain} 'Saved description differs from editor'
    Capture 'native-inline-saved'
    $headers=@{'X-AdminCore-Api'='2'}
    $auth=AuthRequest '/api/auth/login' @{username=$Credential.UserName;password=$Credential.GetNetworkCredential().Password} $headers
    $headers.Authorization='Bearer '+$auth.token
    try{
        $modules=Invoke-RestMethod ($Server.GetLeftPart([UriPartial]::Authority)+'/api/modules') -Headers $headers
        $headers['X-AdminCore-Module-Version']=($modules | Where-Object id -eq 'tasks').version
        $page=AuthRequest '/api/modules/tasks/actions/list' @{query=$prefix.Trim();limit=20} $headers
        $saved=@($page.items | Where-Object description -ceq $plain)[0]
        Assert ($saved.id -gt 0) 'Ticket missing in common API'
        $saved=(AuthRequest '/api/modules/tasks/actions/get' @{id=$saved.id} $headers).ticket
        Assert ($saved.references.Count -eq 1 -and $saved.mentions.Count -eq 2 -and $saved.references[0].entityId -eq 'demo-lab-01') 'Wrong structured reference set'
        $all=[regex]::Matches($plain,[regex]::Escape($label));Assert ($all.Count -eq 3) 'Expected third unlinked literal occurrence'
        Assert ($saved.mentions[0].start -eq $all[0].Index -and $saved.mentions[1].start -eq $all[2].Index) 'Persisted UTF-16 spans include pasted literal or miss a linked occurrence'
        Write-Output "PASS actual native ticket #$($saved.id): printer prefill, selection, token-to-search, atomic keyboard selection, literal paste and undo/redo, duplicate occurrences, emoji/multiline and restored draft. API verified 2 spans, 1 reference."
    }finally{$null=AuthRequest '/api/auth/logout' @{} $headers}
}finally{
    if($clipChanged){if($previous){[Windows.Forms.Clipboard]::SetDataObject($previous,$true)}else{[Windows.Forms.Clipboard]::Clear()}}
    if(!$process.HasExited){$process.Refresh();$null=$process.CloseMainWindow();if(!$process.WaitForExit(3500)){$process.Kill()}}
    $process.Dispose()
}
