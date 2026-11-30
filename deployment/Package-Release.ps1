#requires -Version 7
param([ValidatePattern('^[0-9]+\.[0-9]+\.[0-9]+(?:-rc\.[0-9]+(?:\.[0-9]+)?)?$')][string]$Version='2.1.0-rc.4.1',
      [string]$ServerPublishDirectory='artifacts/rc4.1/server-linux-x64')
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
$root=Split-Path $PSScriptRoot
Push-Location $root
try {
    $artifacts=Join-Path $root 'artifacts'
    $output=Join-Path $artifacts "release-$Version"
    $null=New-Item -ItemType Directory -Force -Path $output
    $server=(Resolve-Path -LiteralPath $ServerPublishDirectory).Path
    $desktop=(Resolve-Path 'artifacts/rc4.1/desktop-win-x64').Path
    $commit=(git rev-parse HEAD).Trim()
    $toolsVersion=([xml](Get-Content modules/Printers/collector/PrinterCollector.csproj -Raw)).Project.PropertyGroup.Version
    $toolsFile="AdminCore-PrinterCollector-$toolsVersion-win-x64.zip"
    $packages=foreach($folder in 'Notes','Tasks','Printers','Notifications'){
        $manifest=Get-Content "modules/$folder/manifest.json" -Raw | ConvertFrom-Json
        "$folder-$($manifest.version).acmod"
    }
    $packages+= @('ReferenceFixture-1.1.0.acmod','ShellFixture-1.0.0.acmod')
    foreach($dir in @($server,$desktop)){
        if(!(Test-Path (Join-Path $dir 'AdminCore.Server.dll')) -and !(Test-Path (Join-Path $dir 'AdminCore.Desktop.exe'))){throw "Missing publish output in $dir"}
    }
    $serverFile="AdminCore-Server-$Version-linux-x64.tar.gz"
    $desktopFile="AdminCore-Desktop-$Version-win-x64.zip"
    $kit="AdminCore-Deployment-$Version.zip"
    tar -czf "$output/$serverFile" -C $server .
    tar -acf "$output/$desktopFile" -C $desktop .
    $tracked=@('README.md','deployment','docs','tests','qa/windows',
        'src/AdminCore.Contracts/ReferenceProviders.md','modules/Notes/README.md','modules/Tasks/README.md','modules/Printers/README.md','modules/Printers/COLLECTOR-FIELD-GUIDE.md','modules/Printers/collector/fleet.local.json',
        'modules/Printers/collector/fleet.oci.json','modules/Printers/collector/ipp.example.json','modules/Printers/collector/simulator.local.json','modules/Printers/collector/simulator.oci.json')
    git archive --format=zip "--output=$output/$kit" $commit -- @tracked
    Copy-Item -LiteralPath "$artifacts/rc4.1/$toolsFile" -Destination "$output/$toolsFile" -Force
    foreach($name in $packages){Copy-Item -LiteralPath "$artifacts/rc4.1/modules/$name" -Destination "$output/$name" -Force}
    $names=@($serverFile,$desktopFile,$toolsFile)+$packages+@($kit)
    $sums=foreach($name in $names){
        $contents=tar -tf "$output/$name"
        if($contents -match '(?i)(^|[\\/])(credentials\.txt|test-admin\.xml|qa-vm\.json|qa-runner-answer\d+\.xml|[^/\\]+\.credential\.xml|(?:oci|local)-(admin|user|collector|db)\.xml|backup\.agekey|cluster\.sql|\.env|[^/\\]+\.(age|pem|dump|pfx|vhdx?|avhdx?|iso|vmrs|vmcx))$'){
            throw "Private file found in $name"
        }
        '{0}  {1}' -f (Get-FileHash -Algorithm SHA256 -LiteralPath "$output/$name").Hash.ToLowerInvariant(),$name
    }
    [IO.File]::WriteAllText("$output/SHA256SUMS.txt",(($sums -join [char]10)+[char]10),[Text.UTF8Encoding]::new($false))
    Write-Output "Packaged $($names.Count) archives and SHA256SUMS.txt from $commit in $output"
} finally {Pop-Location}

