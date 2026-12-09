param(
    [switch]$SelfContained,
    [ValidateSet('win-x64', 'win-arm64')][string]$Runtime = 'win-x64',
    [string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$edition = if ($SelfContained) { 'standalone' } else { 'lite' }
$destination = Join-Path $repoRoot "artifacts/FolderShelf-$Runtime-$edition"
if ($OutputDirectory) {
    $destination = if ([IO.Path]::IsPathRooted($OutputDirectory)) { [IO.Path]::GetFullPath($OutputDirectory) } else { [IO.Path]::GetFullPath((Join-Path $repoRoot $OutputDirectory)) }
}
$project = Join-Path $repoRoot 'src/FolderShelf.App/FolderShelf.App.csproj'
# Separate intermediate outputs from an in-use development build.
$buildArtifacts = Join-Path $repoRoot "artifacts/publish-build-$Runtime-$edition"
dotnet publish $project -c Release -r $Runtime --self-contained ($SelfContained.IsPresent.ToString().ToLowerInvariant()) `
    -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false `
    -p:IncludeNativeLibrariesForSelfExtract=true -p:UseArtifactsOutput=true "-p:ArtifactsPath=$buildArtifacts" -o $destination --nologo
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
Copy-Item -LiteralPath (Join-Path $repoRoot 'README.md') -Destination (Join-Path $destination 'README.md') -Force
Copy-Item -LiteralPath (Join-Path $repoRoot 'LICENSE') -Destination (Join-Path $destination 'LICENSE') -Force
$archive = "$destination.zip"
Compress-Archive -Path (Join-Path $destination '*') -DestinationPath $archive -Force
Get-Item -LiteralPath (Join-Path $destination 'FolderShelf.exe'), $archive | Select-Object FullName, Length
