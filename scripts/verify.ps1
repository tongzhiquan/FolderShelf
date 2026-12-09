$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot
try {
    $buildArtifacts = Join-Path $repoRoot 'artifacts/verify-build'
    dotnet build FolderShelf.slnx -c Release --nologo -p:UseArtifactsOutput=true "-p:ArtifactsPath=$buildArtifacts"
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
    & (Join-Path $buildArtifacts 'bin/FolderShelf.Tests/release/FolderShelf.Tests.exe')
    if ($LASTEXITCODE -ne 0) { throw 'Core tests failed.' }
    & (Join-Path $buildArtifacts 'bin/FolderShelf.UiTests/release/FolderShelf.UiTests.exe') (Join-Path $repoRoot 'artifacts/screenshots') $repoRoot
    if ($LASTEXITCODE -ne 0) { throw 'UI tests failed.' }
}
finally { Pop-Location }
