#requires -Version 5.1
# Called after Test-Desktop has verified the dedicated interactive Hyper-V guest.
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
if ($env:COMPUTERNAME -cne 'AC-QA-W11' -or
    [Security.Principal.WindowsIdentity]::GetCurrent().Name -ine 'AC-QA-W11\qa-runner' -or
    [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'A limited interactive token in the QA VM is required.'
}
Assert-Session
$regKey='HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\AdminCore.Desktop_is1'
$profilePath=Join-Path $env:LOCALAPPDATA 'AdminCore\Desktop'
$loginFile=Join-Path $profilePath 'login.json'
$themeFile=Join-Path $profilePath 'appearance.txt'
$startLink=Join-Path ([Environment]::GetFolderPath('Programs')) 'AdminCore\AdminCore Desktop.lnk'
$desktopLink=Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'AdminCore Desktop.lnk'
$installDir=Join-Path $env:LOCALAPPDATA 'Programs\AdminCore Desktop'
$target=Join-Path $installDir 'AdminCore.Desktop.exe'
if ((Test-Path $regKey) -or (Test-Path $target) -or (Test-Path $loginFile) -or (Test-Path $startLink) -or (Test-Path $desktopLink)){
    throw 'The clean QA checkpoint must not contain an existing Desktop installation or login preference.'
}
$shellLinks=New-Object -ComObject WScript.Shell
$relay=$null
$app=$null
$origin='https://qa.example.test'
$record.installer=[ordered]@{setupSha256=(Get-FileHash "$PSScriptRoot/setup.exe").Hash.ToLowerInvariant();
    priorFixture='2.0.99 (accepted RC.4.1 portable payload)';elevated=$false;authenticated=$false}
function Run-Package([string]$file,[string[]]$options) {
    Assert-Session
    $p=Start-Process -FilePath $file -ArgumentList (@('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-')+$options) -WindowStyle Hidden -Wait -PassThru
    if($p.ExitCode -ne 0){throw "Package process returned $($p.ExitCode) for $([IO.Path]::GetFileName($file))."}
}
function Require-Install([string]$version,[bool]$withDesktop) {
    $row=Get-ItemProperty -LiteralPath $regKey
    if($row.DisplayName -notlike 'AdminCore Desktop*' -or $row.DisplayVersion -cne $version -or
        $row.InstallLocation.TrimEnd('\') -ine $installDir -or (Test-Path -LiteralPath $desktopLink) -ne $withDesktop -or
        !(Test-Path $target) -or !(Test-Path $startLink) -or (Test-Path 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\AdminCore.Desktop_is1')){
        throw "Installation registration or shortcuts differ at $version."
    }
    $links=@($startLink)
    if($withDesktop){$links+=@($desktopLink)}
    foreach($link in $links){
        $shortcut=$shellLinks.CreateShortcut($link)
        if($shortcut.TargetPath -ine $target -or $shortcut.Arguments){throw 'Unexpected shortcut target or forced address.'}
    }
}
function Launch-Shortcut([string]$link) {
    Assert-Session
    $null=$shellLinks.Run(('"{0}"' -f $link),1,$false)
    $deadline=[DateTime]::UtcNow.AddSeconds(100)
    do {
        Assert-Session
        $p=@(Get-Process 'AdminCore.Desktop' -ErrorAction SilentlyContinue|Where-Object {$_.SessionId -eq $sessionId -and $_.Path -ieq $target -and $_.MainWindowHandle -ne [IntPtr]::Zero})
        if($p.Count -eq 1){return $p[0]}
        Start-Sleep -Milliseconds 180
    }while([DateTime]::UtcNow -lt $deadline)
    throw 'Start menu or Desktop shortcut failed to launch the installed application.'
}
function Stop-Client {
    Assert-Session
    if($app -and !$app.HasExited){$null=$app.CloseMainWindow(); if(!$app.WaitForExit(8000)){throw 'Installed Desktop did not close gracefully.'}}
}
function Remove-Installation {
    $uninstall=(Get-ItemProperty -LiteralPath $regKey).UninstallString.Trim('"')
    if((Split-Path $uninstall -Parent) -ine $installDir -or (Split-Path $uninstall -Leaf) -notmatch '^unins\d{3}\.exe$'){throw 'Unexpected uninstaller target.'}
    Run-Package $uninstall @()
    if((Test-Path $regKey) -or (Test-Path $startLink) -or (Test-Path $desktopLink) -or (Test-Path $target)){throw 'Uninstall left a registered program or launch target.'}
}
try {
    if(Test-Path "$PSScriptRoot/test-server.txt"){
        $remote=[uri][IO.File]::ReadAllText("$PSScriptRoot/test-server.txt")
        $gateways=[Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces()|ForEach-Object {$_.GetIPProperties().GatewayAddresses}|ForEach-Object {$_.Address.ToString()}
        if($remote.Host -notin $gateways -or $remote.Scheme -ne 'http' -or $remote.Port -lt 1024){throw 'Unexpected QA gateway.'}
        Add-Type -Path "$PSScriptRoot/QAApiRelay.cs"
        $relay=[QaApiRelay]::new($remote.Host,$remote.Port)
        $origin=$relay.Origin
    }
    Run-Package "$PSScriptRoot/setup.exe" @("/SERVER=$origin",'/TASKS=!desktopicon')
    Require-Install '2.1.0' $false
    $record.installer.applicationFileVersion=(Get-Item $target).VersionInfo.FileVersion
    if((Get-FileHash $target).Hash -ne $record.executableSha256 -or
       (Get-FileHash "$installDir/AdminCore.Desktop.dll").Hash -ne $record.desktopAssemblySha256){throw 'Installed final binaries differ from the accepted build.'}
    $app=Launch-Shortcut $startLink
    $windowHandle=$app.MainWindowHandle
    $window=[Windows.Automation.AutomationElement]::FromHandle($windowHandle)
    if((Find-Control Server).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -cne $origin){throw 'The initial address did not reach the sign-in form.'}
    Invoke-Control Theme
    $null=Wait-Until 'saving appearance' { (Test-Path $themeFile) -and [IO.File]::ReadAllText($themeFile) -eq 'dark' }
    [GuestDesktopProbe]::CaptureVisible($windowHandle,$app.Id,$sessionId,(Join-Path $output 'setup-login.png'))
    $record.screenshots+=@('setup-login.png')
    Stop-Client
    Record-Check 'per-user-install' 'passed' 'A limited token installed the final standalone binaries, registered one per-user app and launched the Start menu shortcut with the chosen server; desktop shortcut opt-out honored.'
    $loginHash=(Get-FileHash $loginFile).Hash
    $themeHash=(Get-FileHash $themeFile).Hash
    Remove-Installation
    Run-Package "$PSScriptRoot/previous.exe" @('/SERVER=https://prior.example.test','/TASKS=desktopicon')
    Require-Install '2.0.99' $true
    $previous=(Get-FileHash "$installDir/AdminCore.Desktop.dll").Hash
    $record.installer.previousApplicationFileVersion=(Get-Item $target).VersionInfo.FileVersion
    if($previous -eq $record.desktopAssemblySha256){throw 'The upgrade must replace an actual different build.'}
    Run-Package "$PSScriptRoot/setup.exe" @('/SERVER=https://replacement.example.test','/TASKS=desktopicon')
    Require-Install '2.1.0' $true
    if((Get-FileHash "$installDir/AdminCore.Desktop.dll").Hash -ne $record.desktopAssemblySha256 -or
        (Get-FileHash $themeFile).Hash -ne $themeHash -or (Get-FileHash $loginFile).Hash -ne $loginHash){throw 'In-place upgrade lost settings or failed to replace the prior assembly.'}
    Record-Check 'in-place-upgrade' 'passed' 'The earlier QA fixture was upgraded under the same AppId and directory; final binary digest matched, selected server and real app theme remained byte-identical.'
    $app=Launch-Shortcut $desktopLink
    $windowHandle=$app.MainWindowHandle
    $window=[Windows.Automation.AutomationElement]::FromHandle($windowHandle)
    if((Find-Control Server).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -cne $origin){throw 'A shortcut overrode the retained user address.'}
    Record-Check 'desktop-shortcut' 'passed' 'Opt-in desktop shortcut launched the updated installed executable with the retained server.'
    if($relay){
        $cred=Import-Clixml "$PSScriptRoot/test-admin.xml"
        if($cred.UserName -notlike 'qa-*'){throw 'Expected an isolated QA credential.'}
        Set-Field Username $cred.UserName
        # Password UI Automation providers must not expose the value for readback.
        (Find-Control Password).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($cred.GetNetworkCredential().Password)
        Invoke-Control Login
        $null=Wait-Until 'authenticated Compose workspace' {
            $app.Refresh()
            $h=$app.MainWindowHandle
            if($h -eq [IntPtr]::Zero){return $false}
            $top=[Windows.Automation.AutomationElement]::FromHandle($h)
            $filter=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,'Module-tasks')
            $top.FindFirst([Windows.Automation.TreeScope]::Descendants,$filter)
        } 60
        $app.Refresh()
        [GuestDesktopProbe]::CaptureVisible($app.MainWindowHandle,$app.Id,$sessionId,(Join-Path $output 'setup-workspace.png'))
        $record.screenshots+=@('setup-workspace.png')
        $record.installer.authenticated=$true
        Record-Check 'compose-login' 'passed' 'Authenticated via the guest loopback relay into the real isolated deployment, which returned the Task Manager module to the installed native Desktop.'
    }
    Stop-Client
    $loginHash=(Get-FileHash $loginFile).Hash
    Remove-Installation
    if((Get-FileHash $loginFile).Hash -ne $loginHash -or (Get-FileHash $themeFile).Hash -ne $themeHash){throw 'Uninstall removed user settings.'}
    Record-Check 'uninstall' 'passed' 'Standard registered uninstaller removed the executable, per-user program entry and both shortcuts; existing profile was preserved.'
} finally {
    if($app -and !$app.HasExited){$app.Kill();$null=$app.WaitForExit(5000)}
    if($relay){$relay.Dispose()}
}
