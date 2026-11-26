#requires -Version 7
param(
    [Parameter(Mandatory)][uri]$Server,
    [Parameter(Mandatory)][ValidateSet('local','oci')][string]$Profile,
    [string]$DeviceId='demo-lab-01',
    [switch]$ExpectStale,
    [switch]$ExpectTasksUnavailable,
    [switch]$ExerciseLifecycle
)
$ErrorActionPreference='Stop'
if ($Server.Scheme -ne 'https' -and !($Server.Scheme -eq 'http' -and $Server.IsLoopback)) { throw 'HTTPS required.' }
$base=$Server.GetLeftPart([UriPartial]::Authority)
$store=Join-Path $env:LOCALAPPDATA 'AdminCore/operator'
$sessions=@{}
function Login([string]$role) {
    $cred=Import-Clixml (Join-Path $store "$Profile-$role.xml")
    $h=@{'X-AdminCore-Api'='2'}
    $login=Invoke-RestMethod "$base/api/auth/login" -Method Post -Headers $h -ContentType application/json -MaximumRedirection 0 -Body (@{username=$cred.UserName;password=$cred.GetNetworkCredential().Password}|ConvertTo-Json)
    $h.Authorization="Bearer $($login.token)"
    $sessions[$role]=$h
    $catalog=Invoke-RestMethod "$base/api/modules" -Headers $h
    $version=($catalog|Where-Object id -eq printers).version
    if (!$version) { throw "Missing Printers module in $role catalog." }
    $h['X-AdminCore-Module-Version']=$version
}
function Request([string]$role,[string]$path,$body,[int]$expected=200) {
    $h=$sessions[$role] ?? @{'X-AdminCore-Api'='2'}
    $response=Invoke-WebRequest "$base/api/$path" -Method Post -Headers $h -ContentType application/json -Body ($body|ConvertTo-Json -Depth 8) -MaximumRedirection 0 -SkipHttpErrorCheck
    if ([int]$response.StatusCode -ne $expected) { throw "$role $path expected HTTP $expected, got $($response.StatusCode)." }
    if ($expected -eq 200) { return $response.Content|ConvertFrom-Json }
}
function Detail { Request user 'modules/printers/actions/detail' @{id=$DeviceId} }
function Assert($ok,[string]$label) { if (!$ok) { throw $label }; Write-Output "PASS $label" }
$route='modules/printers/actions'
try {
    Login admin; Login user; Login collector
    $before=Detail
    Assert ($before.source -eq 'simulator') 'Test device is explicitly a simulator'
    $lookup=Request user 'broker/printers/printers.lookup' @{id=$DeviceId}
    $matches=@(Request user 'broker/printers/printers.search' @{query=$DeviceId})
    Assert ($lookup.id -eq $DeviceId -and $matches.id -contains $DeviceId) 'Search and lookup use one stable device ID'
    if ($ExpectStale) {
        Assert ($before.freshness -eq 'stale' -and $before.reachability -eq 'unknown') 'Silent collector yields stale data and unknown current reachability'
    }
    if ($ExpectTasksUnavailable) {
        Request user "$route/report-problem" @{id=$DeviceId} 503
        Write-Output 'PASS Unavailable Tasks returns 503 through the broker, printer detail is available'
    }
    $sample=@{deviceId=$DeviceId;source='simulator';outcome='unreachable';observedAt=[DateTimeOffset]::UtcNow.ToString('o')}
    Request anonymous "$route/ingest" $sample 401
    Request user "$route/ingest" $sample 403
    Request collector "$route/set-state" @{id=$DeviceId;state='in_service'} 403
    Request collector "$route/register" @{id='unused';name='unused';source='simulator'} 403
    Request collector "$route/report-problem" @{id=$DeviceId} 403
    $wrongSource=$sample.Clone()
    $wrongSource.source='ipp'
    Request collector "$route/ingest" $wrongSource 400
    Write-Output 'PASS Anonymous writes, collector overreach, user telemetry writes and wrong-source reports denied'
    if ($ExerciseLifecycle) {
        if ($before.administrativeState -ne 'in_service') { throw 'Lifecycle test requires an in-service demonstration simulator.' }
        if ($before.outcome -ne 'observed' -or !$before.measurements) {throw 'Lifecycle test requires a simulator with baseline measurements.'}
        $collector=Import-Clixml (Join-Path $store "$Profile-collector.xml")
        try {
            foreach ($state in 'planned_downtime','unplanned_downtime','in_repair') {
                $null=Request admin "$route/set-state" @{id=$DeviceId;state=$state;reason='Навчальна перевірка стану';expectedReturnAt=[DateTimeOffset]::UtcNow.AddHours(1).ToString('o')}
                $view=Detail
                $log=Request admin "$route/history" @{id=$DeviceId}
                Request user "$route/history" @{id=$DeviceId} 403
                Assert ($view.administrativeState -eq $state -and $view.reason -and $view.expectedReturnAt -and !$view.PSObject.Properties['history'] -and $log.items[0].state -eq $state -and $view.lastSuccessAt -eq $before.lastSuccessAt) "Manual $state visible, with history restricted to management and unchanged measurements"
            }
            $sample.observedAt=[DateTimeOffset]::UtcNow.ToString('o')
            $accepted=Request collector "$route/ingest" $sample
            $view=Detail
            Assert ($accepted.accepted -and $view.reachability -eq 'unreachable' -and $view.administrativeState -eq 'in_repair') 'Explicit failed poll distinct from administrative repair'
            $sample.observedAt=[DateTimeOffset]::UtcNow.AddMinutes(-10).ToString('o')
            $late=Request collector "$route/ingest" $sample
            Assert (!$late.accepted) 'Out-of-order telemetry ignored'
        } finally {
            $null=Request admin "$route/set-state" @{id=$DeviceId;state=$before.administrativeState;reason=$before.reason;expectedReturnAt=$before.expectedReturnAt}
            $tempFile=New-TemporaryFile
            $priorUser=$env:ADMINCORE_COLLECTOR_USER; $priorPassword=$env:ADMINCORE_COLLECTOR_PASSWORD
            try {
                $metrics=$before.measurements
                $fixtureDevice=@{id=$DeviceId;name=$metrics.deviceName;location=$metrics.location;model=$metrics.model;
                    pages=$metrics.pagesCompleted;toner=$metrics.supplies[0].level;scenario='ready'}
                if($metrics.reasons -contains 'media-jam-error'){$fixtureDevice.scenario='jam'}
                elseif($metrics.reasons -contains 'media-empty-error'){$fixtureDevice.scenario='paper_out'}
                elseif($metrics.reasons -contains 'toner-low-warning'){$fixtureDevice.scenario='low_toner'}
                elseif($metrics.printerState -eq 'processing'){$fixtureDevice.scenario='printing';$fixtureDevice.pages=[Math]::Max(0,$fixtureDevice.pages-1)}
                @{server=$base;intervalSeconds=60;devices=@($fixtureDevice)} | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $tempFile.FullName
                $env:ADMINCORE_COLLECTOR_USER=$collector.UserName
                $env:ADMINCORE_COLLECTOR_PASSWORD=$collector.GetNetworkCredential().Password
                $dll=Join-Path $PSScriptRoot '../modules/Printers/collector/bin/Release/net10.0/AdminCore.PrinterCollector.dll'
                dotnet $dll simulate $tempFile.FullName --once
                if ($LASTEXITCODE -ne 0) {throw 'Simulator failed to restore current measurements.'}
            } finally {
                $env:ADMINCORE_COLLECTOR_USER=$priorUser; $env:ADMINCORE_COLLECTOR_PASSWORD=$priorPassword
                Remove-Item -LiteralPath $tempFile.FullName
            }
        }
        $view=Detail
        Assert ($view.freshness -eq 'fresh' -and $view.reachability -eq 'reachable' -and $view.administrativeState -eq $before.administrativeState) 'Real simulator CLI restored a fresh observation and baseline service state'
    }
} finally {
    foreach ($h in $sessions.Values) { $null=Invoke-RestMethod "$base/api/auth/logout" -Method Post -Headers $h -MaximumRedirection 0 }
}
