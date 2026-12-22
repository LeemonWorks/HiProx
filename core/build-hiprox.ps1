param([string]$ToolchainZip,[string]$Output=(Join-Path $PSScriptRoot "dist/mihomo.exe"),[switch]$Test)
$ErrorActionPreference="Stop"
$toolHash="B35D43E1DF1B351B404821565A699F2A37DF2534C224956B947FE1FC2DBD1D77"
$version="HiProx-Core-1.2.2+Mihomo-1.19.33"
$Output=[IO.Path]::GetFullPath($Output,$PWD.Path)
$cache=Join-Path ([IO.Path]::GetTempPath()) ("hiprox-build-"+[guid]::NewGuid().ToString("N"))
$null=New-Item -ItemType Directory $cache
$previous=@{}
foreach($key in "GOROOT","CGO_ENABLED","GOARCH","GOAMD64","GOOS","GOTOOLCHAIN","GOWORK","GOFLAGS"){ $previous[$key]=[Environment]::GetEnvironmentVariable($key) }
try {
 if(!$ToolchainZip){
  $ToolchainZip=Join-Path $cache "go.zip"
  curl.exe -fsSL --retry 2 -o $ToolchainZip https://github.com/MetaCubeX/go/releases/download/build/go1.26.windows-amd64.zip
  if($LASTEXITCODE){throw "Toolchain download failed"}
 }
 if((Get-FileHash -LiteralPath $ToolchainZip).Hash -ne $toolHash){throw "Go toolchain digest mismatch. Supply the archived toolchain using -ToolchainZip."}
 [IO.Compression.ZipFile]::ExtractToDirectory((Resolve-Path $ToolchainZip).Path,$cache)
 $env:GOROOT=Join-Path $cache "go"
 $env:CGO_ENABLED="0";$env:GOARCH="amd64";$env:GOAMD64="v1";$env:GOOS="windows"
 $env:GOTOOLCHAIN="local";$env:GOWORK="off";$env:GOFLAGS=""
 $go=Join-Path $env:GOROOT "bin/go.exe"
 Push-Location $PSScriptRoot
 try{
  & $go mod download
  if($LASTEXITCODE){throw "Dependency download failed"}
  & $go mod verify
  if($LASTEXITCODE){throw "Dependency verification failed"}
  if($Test){
   & $go test -tags with_gvisor -run '^TestHiProx' ./component/dialer ./tunnel ./tunnel/statistic ./dns ./transport/anytls/session ./adapter/outbound ./cmd/hiprox-service
   if($LASTEXITCODE){throw "Core tests failed"}
  }
  $null=New-Item -ItemType Directory -Force (Split-Path $Output -Parent)
  & $go build -mod=readonly -trimpath -buildvcs=false -tags with_gvisor -ldflags "-X github.com/metacubex/mihomo/constant.Version=$version -X github.com/metacubex/mihomo/constant.BuildTime=2026-12-22 -w -s -buildid=" -o $Output .
  if($LASTEXITCODE){throw "Build failed"}
  $hash=(Get-FileHash $Output).Hash
  $helper=Join-Path (Split-Path $Output -Parent) 'HiProxService.exe'
  & $go build -mod=readonly -trimpath -buildvcs=false -ldflags "-s -w -H windowsgui -X main.coreHash=$hash" -o $helper ./cmd/hiprox-service
  if($LASTEXITCODE){throw "Service build failed"}
  Get-FileHash $Output,$helper
 }finally{Pop-Location}
}finally{
 foreach($key in $previous.Keys){[Environment]::SetEnvironmentVariable($key,$previous[$key])}
 if((Split-Path $cache -Leaf) -match '^hiprox-build-[a-f0-9]{32}$' -and !(Get-Item $cache).LinkType){Remove-Item -LiteralPath $cache -Recurse}
}
