param([string]$Work,[string]$Version,[string]$NsisPath,[string]$WebBootstrapper,[string]$PackageSource,[switch]$Verify)
$ErrorActionPreference='Stop'
$rel="$Work/releases"
$base=(Resolve-Path "$Work/legacy").Path
if(!$WebBootstrapper){throw 'Supply the Microsoft-signed Evergreen WebView2 bootstrapper via -WebBootstrapper'}
$sig=Get-AuthenticodeSignature -LiteralPath $WebBootstrapper
if($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch '^CN=Microsoft Corporation,'){throw 'Microsoft signature required'}
$webHash=(Get-FileHash $WebBootstrapper).Hash
$hash=(Get-FileHash "$rel/HiProx-win-Setup.exe").Hash
$list=Get-ChildItem -LiteralPath $base -File -Recurse|Where-Object {$_.Extension -notin '.pdb','.xml'}|ForEach-Object {
 $name=$_.FullName.Substring($base.Length+1)
 if($name -notmatch '^[A-Za-z0-9._\\-]+$'){throw "Unexpected name $name"}
 (Get-FileHash $_.FullName).Hash+' '+$name
}
$list|Set-Content -Encoding ascii "$rel/legacy.txt"
$restore=@()
if($PackageSource){$restore=@('--source',$PackageSource)}
dotnet restore installer/Setup.csproj @restore
if($LASTEXITCODE){throw 'wizard restore'}
$dest=if($Verify){"$Work/verify"}else{(Join-Path $Work "wizard")}
dotnet publish installer/Setup.csproj --no-restore -c Release "-p:EnableChecks=$($Verify.IsPresent)" "-p:ReleaseDir=$rel" "-p:WebHash=$webHash" "-p:PayloadHash=$hash" -o $dest
if($LASTEXITCODE){throw 'wizard publish'}
Copy-Item $WebBootstrapper "$dest/MicrosoftEdgeWebview2Setup.exe" -Force
foreach($line in $list){
 $name=$line.Substring(65)
 if($name -in 'mihomo.exe','Country.mmdb'){continue}
 $target=Join-Path $dest $name
 if(!(Test-Path -LiteralPath $target)){
  New-Item -ItemType Directory -Force -Path (Split-Path $target -Parent)|Out-Null
  Copy-Item -LiteralPath "$base/$name" -Destination $target
 }
 if((Get-FileHash $target).Hash -ne $line.Substring(0,64)){throw "Conflicting runtime $name"}
}
if($Verify){return}
$include=(Join-Path $Work "uninstall.nsh")
$list|ForEach-Object {'Delete "$INSTDIR\current\'+$_.Substring(65)+'"'}|Set-Content $include -Encoding ascii
Get-ChildItem -LiteralPath $base -Directory -Recurse|Sort-Object FullName -Descending|ForEach-Object {'RMDir "$INSTDIR\current\'+$_.FullName.Substring($base.Length+1)+'"'}|Add-Content $include -Encoding ascii
$dist=(New-Item -ItemType Directory -Force dist).FullName
& $NsisPath /V2 /INPUTCHARSET UTF8 "/DAPP=$dest" "/DOUTPUT=$dist\HiProx-Setup.exe" "/DVER=$Version" "/DFILES=$include" installer/Universal.nsi
if($LASTEXITCODE){throw 'NSIS failed'}
Copy-Item "$rel/HiProx-$Version-full.nupkg","$rel/releases.win.json" -Destination $dist -Force
Get-Item "$dist/HiProx-Setup.exe","$dist/HiProx-$Version-full.nupkg","$dist/releases.win.json"|ForEach-Object {(Get-FileHash $_.FullName).Hash+'  '+$_.Name}|Set-Content -Encoding ASCII "$dist/SHA256SUMS"
