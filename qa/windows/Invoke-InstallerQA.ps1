#requires -Version 5.1
# Run inside Windows PowerShell 5.1 as the QA host administrator. The Docker QA API is bound to localhost.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$DesktopDist,
    [Parameter(Mandatory)][string]$SetupFile,
    [Parameter(Mandatory)][string]$PreviousSetupFile,
    [ValidateRange(1024,65535)][int]$LocalApiPort,
    [pscredential]$TestAdmin,
    [string]$OutputDirectory='artifacts/final/qa/installer'
)
$ErrorActionPreference='Stop'
if([bool]$LocalApiPort -ne [bool]$TestAdmin){throw 'Use a local disposable API port with its QA administrator, or omit both.'}
$launch=@{DesktopDist=$DesktopDist;SetupFile=$SetupFile;PreviousSetupFile=$PreviousSetupFile;
    RestoreReady=$true;OutputDirectory=$OutputDirectory;TestTimeoutSeconds=540}
$relay=$null
$rule=$null
try {
    if($LocalApiPort){
        if($TestAdmin.UserName -notmatch '^qa-[a-z0-9._-]+$'){throw 'Use an account for the disposable test installation.'}
        $health=Invoke-RestMethod "http://127.0.0.1:$LocalApiPort/healthz" -TimeoutSec 10
        if($health.status -ne 'ok'){throw 'The local QA API is not ready.'}
        $alias='vEthernet ('+(Get-VMSwitch -Id 'c08cb7b8-9b3c-408e-8e30-5e16a3aeb444').Name+')'
        $ip=Get-NetIPAddress -InterfaceAlias $alias -AddressFamily IPv4 -AddressState Preferred | Select-Object -First 1
        Add-Type -Path "$PSScriptRoot/guest/QAApiRelay.cs"
        $relay=[QaApiRelay]::new([ipaddress]$ip.IPAddress,[ipaddress]::Loopback,$LocalApiPort)
        $endpoint=[uri]$relay.Origin
        # Allow only the VM subnet and only this short-lived listener on the Default Switch.
        $rule=New-NetFirewallRule -DisplayName 'AdminCore QA · installer acceptance' -Name ('AdminCore-QA-'+[guid]::NewGuid()) -Direction Inbound -Action Allow -Protocol TCP -LocalAddress $ip.IPAddress -RemoteAddress "$($ip.IPAddress)/$($ip.PrefixLength)" -LocalPort $endpoint.Port -InterfaceAlias $alias
        $launch.TestServer=$endpoint
        $launch.TestAdmin=$TestAdmin
    }
    & "$PSScriptRoot/Invoke-DesktopQA.ps1" @launch
} finally {
    if($rule){Remove-NetFirewallRule -InputObject $rule}
    if($relay){$relay.Dispose()}
}
