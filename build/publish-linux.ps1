param(
    [ValidateSet("linux-x64", "linux-arm64", "linux-musl-x64")]
    [string[]]$Runtimes = @("linux-x64", "linux-arm64", "linux-musl-x64"),
    [string]$Configuration = "Release",
    [string]$Framework = "net10.0",
    [switch]$IncludeSymbols
)

# Native code has to be compiled on Linux, so this builds in Docker and also works from Windows and macOS.
$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$missingLibraries = foreach ($runtime in $Runtimes) {
    $library = Join-Path $repoRoot "build/xmpp-native/$runtime/libhisa-strophe.so"
    if (-not (Test-Path -LiteralPath $library -PathType Leaf)) {
        $library
    }
}
if ($missingLibraries) {
    $paths = $missingLibraries -join "`n"
    throw "Missing native XMPP libraries:`n$paths`nUse the Packages workflow in GitHub Actions, or build the missing native libraries before publishing locally."
}

$projectPath = Join-Path $repoRoot "src/Hisa.App/Hisa.App.csproj"
[xml]$project = Get-Content -LiteralPath $projectPath
$versionNode = $project.SelectSingleNode("/Project/PropertyGroup/Version")
if ($null -eq $versionNode -or [string]::IsNullOrWhiteSpace($versionNode.InnerText)) {
    throw "Project version was not found in: $projectPath"
}
$version = $versionNode.InnerText.Trim()
$releaseRoot = Join-Path $repoRoot "build/releases/linux"

foreach ($runtime in $Runtimes) {
    $publishRoot = Join-Path $releaseRoot $runtime
    $publishDir = Join-Path $publishRoot "publish"
    $archivePath = Join-Path $publishRoot "HISA-$runtime-v$version.tar.gz"

    Write-Host "Publishing HISA for Linux ($runtime)..."

    if (Test-Path $publishDir) {
        Remove-Item -Recurse -Force $publishDir
    }

    if (Test-Path $archivePath) {
        Remove-Item -Force $archivePath
    }

    docker build --platform linux/amd64 --target $runtime -t "hisa-aot:$runtime" (Join-Path $PSScriptRoot "linux-aot")
    if ($LASTEXITCODE -ne 0) { throw "Could not prepare the build image for $runtime." }

    New-Item -ItemType Directory -Force $publishDir | Out-Null
    docker run --rm --platform linux/amd64 `
        -v "${repoRoot}:/repo:ro" -v "${publishDir}:/out" `
        "hisa-aot:$runtime" sh /repo/build/linux-aot/publish.sh $runtime $Configuration $Framework
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $runtime." }
    if (-not (Test-Path $publishDir)) {
        throw "Publish output folder was not created: $publishDir"
    }

    if (-not $IncludeSymbols) {
        Get-ChildItem -Path $publishDir -File | Where-Object Extension -In ".pdb", ".dbg" | Remove-Item -Force
    }

    tar -czf $archivePath -C $publishDir .
    if ($LASTEXITCODE -ne 0) { throw "Could not create the archive for $runtime." }
}

Write-Host ""
Write-Host "Linux publish completed:"
foreach ($runtime in $Runtimes) {
    $publishRoot = Join-Path $releaseRoot $runtime
    $publishDir = Join-Path $publishRoot "publish"
    $archivePath = Join-Path $publishRoot "HISA-$runtime-v$version.tar.gz"
    Write-Host "  [$runtime]"
    Write-Host "    Folder:  $publishDir"
    Write-Host "    Archive: $archivePath"
}
