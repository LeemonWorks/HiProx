param([string]$CorePath='vendor/mihomo.exe',[string]$GeoPath='vendor/Country.mmdb',[string]$VpkPath='',[string]$PackageSource='',[string]$NsisPath='makensis.exe',[string]$WebBootstrapper='',[switch]$StageOnly,[string]$ResumeStage='')
$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try{
 foreach($entry in Get-Content INPUTS.sha256){
  $hash,$name=$entry -split '  ',2
  $inputFile=switch($name){'vendor/mihomo.exe'{$CorePath} 'vendor/Country.mmdb'{$GeoPath} default{$name}}
  if((Get-FileHash -LiteralPath $inputFile -Algorithm SHA256).Hash -ne $hash){throw "Input mismatch: $name"}
 }
 $version=([xml](Get-Content HiProx.csproj -Raw)).Project.PropertyGroup.Version
 if($version -ne ([xml](Get-Content installer/Setup.csproj -Raw)).Project.PropertyGroup.Version){throw 'Version mismatch'}
 $restore=@()
 if($PackageSource){$restore=@('--source',$PackageSource)}
 if(!$ResumeStage){
  $work=(New-Item -ItemType Directory -Path ('obj/pack/'+[guid]::NewGuid().ToString('N'))).FullName
  Write-Output $work
  if(!$VpkPath){
   $VpkPath=Join-Path $PSScriptRoot 'obj\tools\vpk.exe'
   if(!(Test-Path $VpkPath)){
    dotnet tool install vpk --version 1.2.161 --tool-path obj/tools
    if($LASTEXITCODE){throw 'vpk installation failed'}
   }
  }
  node bundle.cjs
  if($LASTEXITCODE){throw 'bundle'}
  node --test view-test.cjs udp-risk-test.cjs rules-test.cjs
  if($LASTEXITCODE){throw 'UI tests'}
  foreach($profile in 'modern','legacy'){
   $flag="-p:Legacy=$($profile -eq 'legacy')"
   dotnet restore HiProx.csproj $flag --locked-mode @restore
   if($LASTEXITCODE){throw 'restore'}
   dotnet publish HiProx.csproj $flag -c Release --no-restore "-p:CorePath=$((Resolve-Path $CorePath).Path)" "-p:GeoPath=$((Resolve-Path $GeoPath).Path)" -o "$work/$profile"
   if($LASTEXITCODE){throw 'publish'}
  }
  & $VpkPath pack --packId HiProx --packVersion $version --packDir "$work/modern" --packTitle HiProx --packAuthors LeemonWorks --mainExe HiProx.exe --icon brand/app.ico --channel win --runtime win-x64 --shortcuts None --outputDir "$work/releases" --exclude '.*\.xml$' --delta None --yes
  if($LASTEXITCODE){throw 'Velopack'}
  if($StageOnly){return}
 }else{$work=(Resolve-Path -LiteralPath $ResumeStage).Path}
 & ./installer/pack.ps1 -Work $work -Version $version -NsisPath $NsisPath -WebBootstrapper $WebBootstrapper -PackageSource $PackageSource
}finally{Pop-Location}
