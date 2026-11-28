#requires -Version 5.1
param([Parameter(Mandatory)][uri]$Server,[Parameter(Mandatory)][string]$Executable,
    [Parameter(Mandatory)][pscredential]$Admin,[Parameter(Mandatory)][string]$DataDirectory,
    [string]$EvidenceDirectory)
$ErrorActionPreference='Stop'
if(!$Server.IsLoopback){throw 'Use a disposable loopback restore.'}
. "$PSScriptRoot/printers-ui-automation.ps1"
$origin=$Server.GetLeftPart([UriPartial]::Authority)
$h=@{'X-AdminCore-Api'='2'}
function Api($method,$path,$body=$null,$module=$null){
    $headers=$h.Clone()
    if($module){$headers['X-AdminCore-Module-Version']=$versions[$module]}
    $cmd=@{Uri="$origin/api/$path";Method=$method;Headers=$headers;MaximumRedirection=0;UseBasicParsing=$true}
    if($null -ne $body){$cmd.Body=[Text.Encoding]::UTF8.GetBytes(($body|ConvertTo-Json -Depth 8));$cmd.ContentType='application/json; charset=utf-8'}
    Invoke-RestMethod @cmd
}
function Printer($action,$arguments){Api POST "modules/printers/actions/$action" $arguments printers}
function Tasks($action,$arguments){Api POST "modules/tasks/actions/$action" $arguments tasks}
function EditUser($changes){
    $account=(Api GET 'admin/users')|Where-Object username -eq $login
    $changes.revision=$account.revision
    $null=Api PUT "admin/users/$login" $changes
}
function KnownState($state,$reason,$expected=$null){
    $null=Printer 'set-state' @{id=$device;state=$state;reason=$reason;expectedReturnAt=$expected}
}
$data=(New-Item -Force -ItemType Directory $DataDirectory).FullName
$priorDirectory=$env:ADMINCORE_DESKTOP_DATA
$env:ADMINCORE_DESKTOP_DATA=$data
[IO.File]::WriteAllText((Join-Path $data 'appearance.txt'),'dark')
$h.Authorization='Bearer '+(Api POST 'auth/login' @{username=$Admin.UserName;password=$Admin.GetNetworkCredential().Password}).token
$versions=@{};foreach($m in (Api GET 'modules')){$versions[$m.id]=$m.version}
$device='sim-archive-02';$login='monitor-qa-'+[Guid]::NewGuid().ToString('N').Substring(0,8)
$password=[Guid]::NewGuid().ToString('N')+[Guid]::NewGuid().ToString('N')
$baseline=Printer detail @{id=$device}
$ticket=$null;$process=$null
try{
    $null=Api POST 'admin/users' @{username=$login;password=$password;displayName='Перевірка моніторингу';permissions=@('printers.view','tasks.view','tasks.create')}
    KnownState 'in_service' ''
    $ticket=(Tasks create @{description='Локальна перевірка картки принтера в Desktop';priority='normal';
        references=@(@{moduleId='printers';entityType='printer';entityId=$device})}).id
    $count=Printer 'active-summary' @{id=$device}
    $process=Start-Process (Resolve-Path $Executable) -ArgumentList '--server',$origin -PassThru -WindowStyle Hidden
    $window=Wait-WindowWithControl Login
    Fill Username $login;Fill Password $password;Click Login
    $window=Wait-WindowWithControl Home
    $sizing=$window.GetCurrentPattern([Windows.Automation.TransformPattern]::Pattern)
    if($sizing.Current.CanResize){$sizing.Resize(1280,880)}
    Click Module-printers;Click "PrinterDevice-$device"
    $null=Named "Активні заявки: $($count.activeTickets) · Автори: $($count.uniqueAuthors)"
    $null=Named 'Повідомити про іншу проблему'
    if(Get-Control $ae::NameProperty 'Історія експлуатаційного стану'){throw 'History visible without permission'}
    Capture 'printers-native-dark'
    EditUser @{featureVisibility=@{'printers.report-problem'=$false}}
    $null=Wait-For {! (Get-Control $ae::AutomationIdProperty 'PrinterReport')} 'Heartbeat did not hide quick report'
    EditUser @{featureVisibility=@{}}
    $null=Control PrinterReport
    KnownState 'in_repair' 'Заміна ролика подачі.' ([DateTimeOffset]::UtcNow.AddHours(3).ToString('o'))
    $null=Named 'Заміна ролика подачі.'
    if(Get-Control $ae::AutomationIdProperty 'PrinterReport'){throw 'Report remained on known downtime'}
    KnownState 'in_service' ''
    Click RefreshModules
    $null=Control PrinterReport
    Click PrinterReport
    $null=Control "TasksSelectedReference-printers-$device"
    Fill TasksDescription 'Тимчасова перевірка переходу'
    Click Profile
    $window=Wait-WindowWithControl DraftDiscard;Click DraftDiscard
    $window=Wait-WindowWithControl ThemeLight
    (Control ThemeLight).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select();Click Module-printers;Click "PrinterDevice-$device"
    $null=Named "Активні заявки: $($count.activeTickets) · Автори: $($count.uniqueAuthors)"
    Capture 'printers-native-light'
    EditUser @{permissions=@('printers.view','printers.manage','tasks.view','tasks.create')}
    Click Profile;(Control ThemeDark).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select();Click Module-printers;Click "PrinterDevice-$device"
    $box=Control PrinterStateEditor
    $toggle=$box.FindFirst($desc,(New-Object Windows.Automation.PropertyCondition($ae::AutomationIdProperty,'ExpanderHeader')))
    $switch=$toggle.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
    $switch.Toggle()
    Fill PrinterReason 'Чернетка причини простою'
    Click RefreshModules
    $input=Control PrinterReason
    if($input.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -ne 'Чернетка причини простою'){throw 'Refresh lost operator draft'}
    $scroll=(Control PrinterViewport).GetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern)
    if($scroll.Current.VerticallyScrollable){$scroll.SetScrollPercent(-1,36)}
    $input.SetFocus()
    Capture 'printers-native-editor'
    Click Logout;$window=Wait-WindowWithControl Login
    Write-Output 'PASS native aggregate, private history, live feature preferences, known downtime, broker draft and two themes'
}finally{
    if($process -and !$process.HasExited){$null=$process.CloseMainWindow();if(!$process.WaitForExit(4000)){$process.Kill()}}
    if($process){$process.Dispose()}
    if($ticket){$data=Tasks get @{id=$ticket};$null=Tasks update @{id=$ticket;revision=$data.ticket.revision;status='completed';assignee=$null}}
    KnownState $baseline.administrativeState $baseline.reason $baseline.expectedReturnAt
    if($login){EditUser @{active=$false}}
    $null=Api POST 'auth/logout'
    $env:ADMINCORE_DESKTOP_DATA=$priorDirectory
}
