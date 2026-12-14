# Publishes self-contained, single-file Windows releases of the messenger.
#
#   pwsh build/publish.ps1                 # win-x64 and win-arm64
#   pwsh build/publish.ps1 -Rids linux-x64 # any RID .NET can publish
#   $env:VERSION = "0.2.0"; pwsh build/publish.ps1
#
# Artifacts land in artifacts\ as zip files.
param(
    [string[]]$Rids = @('win-x64', 'win-arm64')
)

$ErrorActionPreference = 'Stop'

$Root = Split-Path -Parent $PSScriptRoot
$Project = Join-Path $Root 'src/LanMessenger.App/LanMessenger.App.csproj'
$Version = if ($env:VERSION) { $env:VERSION } else { (Get-Content (Join-Path $Root 'VERSION') -Raw).Trim() }
$Work = Join-Path $Root 'build/out'
$Artifacts = Join-Path $Root 'artifacts'
New-Item -ItemType Directory -Force -Path $Artifacts | Out-Null

foreach ($Rid in $Rids) {
    Write-Host "== $Rid"
    $Out = Join-Path $Work $Rid
    if (Test-Path $Out) { Remove-Item -Recurse -Force $Out }

    # A RID restore expands the committed packages.lock.json with per-RID
    # sections; write this one to obj/ instead so publishing never edits it.
    dotnet restore $Project -r $Rid -p:NuGetLockFilePath=obj/publish.lock.json
    if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed for $Rid" }

    dotnet publish $Project `
        -c Release -r $Rid --self-contained true `
        -p:Version=$Version `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true `
        -p:DebugType=embedded `
        --no-restore `
        -o $Out
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $Rid" }

    $Zip = Join-Path $Artifacts "LanMessenger-$Version-$Rid.zip"
    if (Test-Path $Zip) { Remove-Item -Force $Zip }
    Compress-Archive -Path (Join-Path $Out '*') -DestinationPath $Zip
    Write-Host "  $Zip"
}

Write-Host ''
Write-Host "Artifacts in ${Artifacts}:"
Get-ChildItem $Artifacts | ForEach-Object { Write-Host ("  {0} ({1:N1} MB)" -f $_.Name, ($_.Length / 1MB)) }
