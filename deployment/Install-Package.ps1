#requires -Version 7
param([Parameter(Mandatory)][uri]$Server,[Parameter(Mandatory)][pscredential]$Admin,
      [Parameter(Mandatory)][string[]]$Package)
$ErrorActionPreference='Stop'
if ($Server.Scheme -ne 'https' -and !($Server.Scheme -eq 'http' -and $Server.IsLoopback)){throw 'HTTPS required.'}
$origin=$Server.GetLeftPart([UriPartial]::Authority)
$headers=@{'X-AdminCore-Api'='2'}
$session=Invoke-RestMethod "$origin/api/auth/login" -Method Post -Headers $headers -MaximumRedirection 0 -ContentType application/json -Body (
    @{username=$Admin.UserName;password=$Admin.GetNetworkCredential().Password}|ConvertTo-Json)
$headers.Authorization="Bearer $($session.token)"
try {
    foreach($path in $Package){
        $resolved=(Resolve-Path -LiteralPath $path).Path
        $zip=[IO.Compression.ZipFile]::OpenRead($resolved)
        try {
            $reader=[IO.StreamReader]::new($zip.GetEntry('manifest.json').Open())
            try{$manifest=$reader.ReadToEnd()|ConvertFrom-Json}finally{$reader.Dispose()}
        }finally{$zip.Dispose()}
        $all=Invoke-RestMethod "$origin/api/admin/modules" -Headers $headers -MaximumRedirection 0
        $old=$all | Where-Object id -CEQ $manifest.id
        if($old -and $old.version -ceq $manifest.version){
            Write-Output "$($old.id) $($old.version) already installed.";continue
        }
        $uploadHeaders=$headers.Clone()
        if($old){
            $uploadHeaders['X-AdminCore-Module-Version']=$old.version
            $url="$origin/api/admin/modules/$([uri]::EscapeDataString($old.id))/package"; $method='Put'
        }else{$url="$origin/api/admin/modules/import";$method='Post'}
        $result=Invoke-RestMethod $url -Method $method -Headers $uploadHeaders -InFile $resolved -ContentType application/octet-stream -MaximumRedirection 0
        if($result.version -cne $manifest.version -or $result.id -cne $manifest.id){throw 'Unexpected package version returned.'}
        Write-Output "$($result.id) $($result.version) installed, enabled=$($result.enabled)."
    }
}finally{$null=Invoke-RestMethod "$origin/api/auth/logout" -Method Post -Headers $headers -MaximumRedirection 0}
