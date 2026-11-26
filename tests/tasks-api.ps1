#requires -Version 7
param(
    [Parameter(Mandatory)][uri] $Server,
    [Parameter(Mandatory)][pscredential] $StaffCredential,
    [Parameter(Mandatory)][pscredential] $UserCredential,
    [string] $PrinterId
)
$ErrorActionPreference = 'Stop'
if ($Server.Scheme -ne 'https' -and !($Server.Scheme -eq 'http' -and $Server.IsLoopback)) {
    throw 'Use a validated HTTPS server or loopback HTTP.'
}
$origin = $Server.AbsoluteUri.TrimEnd('/')
$prefix = "$origin/api/modules/tasks/actions"
$sessions = @()
function Login([pscredential] $credential) {
    $body = @{username=$credential.UserName;password=$credential.GetNetworkCredential().Password} | ConvertTo-Json
    $reply = Invoke-RestMethod -Method Post -Uri "$origin/api/auth/login" -Headers @{'X-AdminCore-Api'='2'} -ContentType application/json -Body $body
    $headers=@{Authorization="Bearer $($reply.token)";'X-AdminCore-Api'='2'}
    $catalog=Invoke-RestMethod -Uri "$origin/api/modules" -Headers $headers
    $module=$catalog | Where-Object id -eq 'tasks'
    if (!$module) { throw 'Tasks is absent from the authorized catalog.' }
    $headers['X-AdminCore-Module-Version']=$module.version
    return $headers
}
function Call($headers, [string]$url, $body, [int[]]$allowed=@(200)) {
    $response = Invoke-WebRequest -Method Post -Uri $url -Headers $headers -ContentType application/json -Body ($body | ConvertTo-Json -Depth 12 -Compress) -SkipHttpErrorCheck
    if ($response.StatusCode -notin $allowed) { throw "$url returned HTTP $($response.StatusCode), expected $allowed." }
    if ($response.Content) { return $response.Content | ConvertFrom-Json -Depth 16 }
}
function Check([bool]$ok, [string]$message) {
    if (!$ok) { throw $message }
    Write-Output "PASS $message"
}
try {
    $staff = Login $StaffCredential; $sessions += $staff
    $user = Login $UserCredential; $sessions += $user
    $tag = "Перевірка API " + [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmssfff')
    $profile = Invoke-RestMethod -Uri "$origin/api/profile" -Headers $user
    $ticket = Call $user "$prefix/create" @{description="$tag (власна)";priority='high';author='ignored-fixture'}
    $other = Call $staff "$prefix/create" @{description="$tag (службова)";priority='normal'}
    $detail = Call $user "$prefix/get" @{id=$ticket.id}
    Check ($detail.ticket.author -ceq $profile.username -and $detail.ticket.priority -eq 'high' -and $detail.ticket.status -eq 'new' -and $detail.ticket.references.Count -eq 0 -and $null -eq $detail.ticket.profile -and $detail.history[0].kind -eq 'created') 'Server set the actor, initial status and history; creation without any printer succeeded'
    $mine = Call $user "$prefix/list" @{mine=$false}
    Check ($ticket.id -in $mine.items.id -and $other.id -notin $mine.items.id) 'Ordinary list contains only own tickets'
    $filtered = Call $staff "$prefix/list" @{query=$tag.ToUpperInvariant();status='new';priority='high'}
    Check (@($filtered.items.id).Count -eq 1 -and $filtered.items[0].id -eq $ticket.id) 'Case-insensitive search, status and priority filter intersect'
    $foreign = Call $user "$prefix/list" @{query="#$($other.id)"}
    $literal = Call $staff "$prefix/list" @{query="$tag%_"}
    $null = Call $staff "$prefix/list" @{priority='urgent'} 400
    Check ($foreign.items.Count -eq 0 -and $literal.items.Count -eq 0) 'Number search enforces ownership and search text is literal'
    $null = Call $user "$prefix/get" @{id=$other.id} 404
    $null = Call $user "$prefix/staff" @{} 403
    $null = Call $user "$prefix/update" @{id=$ticket.id;status='completed';assignee=$null;revision=1} 403
    $null = Call $user "$prefix/comment" @{id=$ticket.id;revision=1;text='fixture'} 403
    Check $true 'Foreign detail and staff operations denied'
    $directory = @(Call $staff "$prefix/staff" @{})
    $assignee = $directory | Where-Object username -eq $StaffCredential.UserName | Select-Object -First 1
    Check ($null -ne $assignee) 'Directory provides an eligible responsible account'
    $detail = Call $staff "$prefix/get" @{id=$ticket.id}
    foreach ($field in @('displayName','workplace','contact','notes')) {
        if ($detail.ticket.profile.$field -cne $profile.$field) { throw "Staff author snapshot differs from trusted profile field $field." }
    }
    Check $true 'Staff sees the server-side author profile snapshot'
    $null = Call $staff "$prefix/update" @{id=$ticket.id;status='in_progress';assignee='no-such-eligible-fixture';revision=1} 400
    $null = Call $staff "$prefix/update" @{id=$ticket.id;status='in_progress';assignee=$assignee.username;revision=1}
    $null = Call $staff "$prefix/update" @{id=$ticket.id;status='completed';assignee=$assignee.username;revision=1} 409
    $null = Call $staff "$prefix/comment" @{id=$ticket.id;text="$tag (коментар)";revision=2}
    $null = Call $staff "$prefix/update" @{id=$ticket.id;status='completed';assignee=$assignee.username;revision=3}
    $done = Call $user "$prefix/get" @{id=$ticket.id}
    Check ($done.ticket.revision -eq 4 -and $done.ticket.assignee -ceq $assignee.username -and $done.ticket.status -eq 'completed' -and ($done.history.kind -join ',') -eq 'created,status,assignee,comment,status' -and $done.history[3].after -ceq "$tag (коментар)") 'Assignment, both status changes and staff comment are visible in order; stale update was rejected'
    $null = Call $user "$prefix/create" @{description=$tag;priority='normal';printerId='legacy-device'} 409
    $free = Call $user "$prefix/create" @{description="Електронна пошта help@example.com, @без-вибору";priority='low'}
    Check ((Call $user "$prefix/get" @{id=$free.id}).ticket.references.Count -eq 0) 'Literal at sign did not add any reference'
    if ($PrinterId) {
        $found = @(Call $user "$prefix/references" @{query=$PrinterId})
        $match=$found | Where-Object {$_.entityId -ceq $PrinterId -and $_.moduleId -ceq 'printers'} | Select-Object -First 1
        Check ($null -ne $match) 'Generic reference search discovers the printer provider'
        $key=@{moduleId=$match.moduleId;entityType=$match.entityType;entityId=$match.entityId;displayName='Untrusted label'}
        $previous=(Call $user "$prefix/list" @{}).items[0].id
        $route=Call $user "$origin/api/broker/tasks/tasks.prefill" @{references=@($key)}
        $after=(Call $user "$prefix/list" @{}).items[0].id
        Check ($previous -eq $after -and $route.moduleId -eq 'tasks' -and $route.context.view -eq 'create' -and $route.context.references[0].entityId -ceq $PrinterId) 'Broker returned a validated draft without creating a ticket'
        $linked=Call $user "$prefix/create" @{description="$tag (з посиланням)";priority='normal';references=@($key,$key)}
        $refs=(Call $user "$prefix/get" @{id=$linked.id}).ticket.references
        Check ($refs.Count -eq 1 -and $refs[0].entityId -ceq $PrinterId -and $refs[0].displayName -ceq $match.displayName) 'Server deduplicates identities and persists the authoritative label'
    }
    Write-Output "User ticket #$($ticket.id); staff ticket #$($other.id)"
}
finally {
    foreach($session in $sessions) { Invoke-RestMethod -Method Post -Uri "$origin/api/auth/logout" -Headers $session | Out-Null }
}
