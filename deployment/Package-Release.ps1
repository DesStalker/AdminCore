#requires -Version 7
param([ValidateSet('2.1.1','2.1.0','2.1.0-rc.4.1')][string]$Version='2.1.1',
      [string]$ServerPublishDirectory)
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
$root=Split-Path $PSScriptRoot
Push-Location $root
try {
    $artifacts=Join-Path $root 'artifacts'
    $patch=$Version -eq '2.1.1'
    $stable=$patch -or $Version -eq '2.1.0'
    $build=Join-Path $artifacts $(if($patch){'patch211'}elseif($stable){'final'}else{'rc4.1'})
    $previous=Join-Path $artifacts 'release-2.1.0'
    if(!$ServerPublishDirectory){
        $ServerPublishDirectory=Join-Path $build $(if($stable){'native-server'}else{'server-linux-x64'})
    }
    $output=Join-Path $artifacts "release-$Version"
    $null=New-Item -ItemType Directory -Force -Path $output
    $server=(Resolve-Path -LiteralPath $ServerPublishDirectory).Path
    $commit=(git rev-parse HEAD).Trim()
    $toolsVersion=([xml](Get-Content modules/Printers/collector/PrinterCollector.csproj -Raw)).Project.PropertyGroup.Version
    $toolsFile="AdminCore-PrinterCollector-$toolsVersion-win-x64.zip"
    $packages=foreach($folder in 'Notes','Tasks','Printers','Notifications'){
        $manifest=Get-Content "modules/$folder/manifest.json" -Raw | ConvertFrom-Json
        "$folder-$($manifest.version).acmod"
    }
    $packages+= @('ReferenceFixture-1.1.0.acmod','ShellFixture-1.0.0.acmod')
    if(!(Test-Path (Join-Path $server 'AdminCore.Server.dll'))){throw "Missing published server in $server"}
    $serverFile="AdminCore-Server-$Version-linux-x64.tar.gz"
    $desktopVersion=if($patch){'2.1.0'}else{$Version}
    $desktopFile="AdminCore-Desktop-$desktopVersion-win-x64.zip"
    $kit="AdminCore-Deployment-$Version.zip"
    tar -czf "$output/$serverFile" -C $server .
    if($patch){
        Copy-Item -LiteralPath "$previous/$desktopFile" -Destination "$output/$desktopFile" -Force
    }else{
        $desktop=(Resolve-Path (Join-Path $build 'desktop-win-x64')).Path
        if(!(Test-Path (Join-Path $desktop 'AdminCore.Desktop.exe'))){throw "Missing Windows publish in $desktop"}
        tar -acf "$output/$desktopFile" -C $desktop .
    }
    $tracked=@('README.md','deployment','docs','tests','qa/windows',
        'src/AdminCore.Contracts/ReferenceProviders.md','modules/Notes/README.md','modules/Tasks/README.md','modules/Printers/README.md','modules/Printers/COLLECTOR-FIELD-GUIDE.md','modules/Printers/collector/fleet.local.json',
        'modules/Printers/collector/fleet.oci.json','modules/Printers/collector/ipp.example.json','modules/Printers/collector/simulator.local.json','modules/Printers/collector/simulator.oci.json')
    git archive --format=zip "--output=$output/$kit" $commit -- @tracked
    $clientAssets=if($patch){$previous}else{$build}
    $moduleAssets=if($patch){$previous}else{Join-Path $build 'modules'}
    Copy-Item -LiteralPath "$clientAssets/$toolsFile" -Destination "$output/$toolsFile" -Force
    foreach($name in $packages){Copy-Item -LiteralPath "$moduleAssets/$name" -Destination "$output/$name" -Force}
    $names=@($serverFile,$desktopFile,$toolsFile)+$packages+@($kit)
    if($stable) {
        $setupName="AdminCore-Desktop-$desktopVersion-win-x64-Setup.exe"
        Copy-Item -LiteralPath "$clientAssets/$setupName" -Destination "$output/$setupName" -Force
        $names+=$setupName
        $extra=@("AdminCore-Docker-$Version-linux-x64.tar.gz","AdminCore-Technical-$Version.zip")
        foreach($name in $extra){Copy-Item -LiteralPath "$build/$name" -Destination "$output/$name" -Force}
        $names+=$extra
    }
    $sums=foreach($name in $names){
        $contents=if(!$name.EndsWith('.exe')){tar -tf "$output/$name"}
        if($contents -match '(?i)(^|[\\/])(credentials\.txt|test-admin\.xml|qa-vm\.json|qa-runner-answer\d+\.xml|[^/\\]+\.credential\.xml|(?:oci|local)-(admin|user|collector|db)\.xml|backup\.agekey|cluster\.sql|\.env|[^/\\]+\.(age|pem|dump|pfx|vhdx?|avhdx?|iso|vmrs|vmcx))$'){
            throw "Private file found in $name"
        }
        '{0}  {1}' -f (Get-FileHash -Algorithm SHA256 -LiteralPath "$output/$name").Hash.ToLowerInvariant(),$name
    }
    [IO.File]::WriteAllText("$output/SHA256SUMS.txt",(($sums -join [char]10)+[char]10),[Text.UTF8Encoding]::new($false))
    Write-Output "Packaged $($names.Count) distribution files and SHA256SUMS.txt from $commit in $output"
} finally {Pop-Location}

