#requires -Version 7
param([Parameter(Mandatory)][uri]$Server,[Parameter(Mandatory)][int]$PgPort,[Parameter(Mandatory)][pscredential]$Admin)
$ErrorActionPreference='Stop'
if(!$Server.IsLoopback -or $PgPort -lt 1024){throw 'Use an isolated loopback platform and its own PostgreSQL test port.'}
$origin=$Server.GetLeftPart([UriPartial]::Authority)+'/api'
$h=@{'X-AdminCore-Api'='2'}
$session=Invoke-RestMethod "$origin/auth/login" -Method Post -Headers $h -ContentType application/json -MaximumRedirection 0 -Body (
    @{username=$Admin.UserName;password=$Admin.GetNetworkCredential().Password}|ConvertTo-Json)
$h.Authorization='Bearer '+$session.token
function Enabled($flag){$null=Invoke-RestMethod "$origin/admin/modules/reference-fixture/enabled" -Method Put -Headers $h -ContentType application/json -Body (@{enabled=$flag}|ConvertTo-Json)}
function Search{Invoke-RestMethod "$origin/modules/tasks/actions/references" -Method Post -Headers $h -ContentType application/json -Body '{"query":""}'}
try {
    $modules=Invoke-RestMethod "$origin/admin/modules" -Headers $h
    $fixture=$modules|Where-Object id -ceq 'reference-fixture'
    if(!$fixture){throw 'Install the isolated reference fixture first.'}
    $h['X-AdminCore-Module-Version']=($modules|Where-Object id -ceq 'tasks').version
    if(!$fixture.enabled){Enabled $true}
    if('reference-fixture' -notin (Search).moduleId){throw 'Provider missing before lock'}
    $key=wsl.exe -d Ubuntu -u postgres -- psql -XAt -p $PgPort -d admincore -c "SELECT replace(install_key::text,'-','') FROM ac_installations WHERE module_id='reference-fixture' AND NOT preparing"
    if($LASTEXITCODE -or $key -cnotmatch '^[a-f0-9]{32}$'){throw 'Test fixture database missing from the specified cluster'}
    $start=[Diagnostics.ProcessStartInfo]::new('wsl.exe')
    foreach($arg in '-d','Ubuntu','-u','postgres','--','psql','-XAt','-p',"$PgPort",'-d',"acdb_$key",'-v','ON_ERROR_STOP=1'){$start.ArgumentList.Add($arg)}
    $start.UseShellExecute=$false
    $start.CreateNoWindow=$true
    $start.RedirectStandardInput=$true
    $start.RedirectStandardOutput=$true
    $lock=[Diagnostics.Process]::Start($start)
    try{
        $lock.StandardInput.WriteLine("BEGIN; SET LOCAL idle_in_transaction_session_timeout='15s'; LOCK TABLE rooms IN ACCESS EXCLUSIVE MODE;")
        $lock.StandardInput.WriteLine('\echo READY')
        $lock.StandardInput.Flush()
        do{$line=$lock.StandardOutput.ReadLine();if($null -eq $line){throw 'Could not lock the fixture table'}}while($line -cne 'READY')
        $rows=Search
        if('printers' -notin $rows.moduleId -or 'reference-fixture' -in $rows.moduleId){throw 'Independent search failed during provider timeout'}
    }finally{
        if(!$lock.HasExited){$lock.StandardInput.WriteLine('ROLLBACK;');$lock.StandardInput.Close();$lock.WaitForExit()}
        $lock.Dispose()
    }
    if('reference-fixture' -notin (Search).moduleId){throw 'Provider did not recover after rollback'}
    Write-Output 'PASS real provider timeout: printer results remained available; room search recovered after lock release'
}finally{
    if($fixture -and !$fixture.enabled){Enabled $false}
    $null=Invoke-RestMethod "$origin/auth/logout" -Method Post -Headers $h
}
