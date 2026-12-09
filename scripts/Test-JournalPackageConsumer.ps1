[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$repository = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$runId = [Guid]::NewGuid().ToString('N')
$artifacts = Join-Path $repository "artifacts/journal-package-consumer/$runId"
$packDirectory = Join-Path $artifacts 'pack'
# Unique local-only versions exercise the deliberate release-time dependency override without publishing.
$aiVersion = "1.6.0-acceptance-$runId"
$storageVersion = "1.4.0-acceptance-$runId"
$buildVersionProperties = @("/p:SimulacrumAiVersion=$aiVersion", "/p:StoragePackageVersion=$storageVersion")
function Invoke-Dotnet([string[]]$Arguments) {
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($Arguments -join ' ') failed ($LASTEXITCODE)." }
}
Push-Location -LiteralPath $repository
try {
    New-Item -ItemType Directory -Path $packDirectory -Force | Out-Null
    # Building SQLite also builds the AI projects with the same version properties.
    Invoke-Dotnet -Arguments (@('pack', 'src/Storage/Sqlite/Sqlite.csproj', '-c', 'Release', '-o', $packDirectory) + $buildVersionProperties)
    Invoke-Dotnet -Arguments (@('pack', 'src/AI/AI.csproj', '-c', 'Release', '--no-build', '-o', $packDirectory) + $buildVersionProperties)
    & "$PSScriptRoot/Test-StorageSqlitePackage.ps1" -PackagePath "$packDirectory/Simulacrum.AI.Storage.Sqlite.$storageVersion.nupkg" -AiVersion $aiVersion -ExpectedPackageVersion $storageVersion
    $consumer = 'tests/JournalPackageConsumer/JournalPackageConsumer.csproj'
    $versionProperties = @("/p:JournalAiVersion=$aiVersion", "/p:JournalStorageVersion=$storageVersion")
    $configuration = Join-Path $artifacts 'NuGet.Config'
    $escapedFeed = [System.Security.SecurityElement]::Escape($packDirectory)
    "<configuration><packageSources><clear /><add key='acceptance' value='$escapedFeed' /><add key='nuget' value='https://api.nuget.org/v3/index.json' /></packageSources></configuration>" |
        Set-Content -LiteralPath $configuration -Encoding utf8
    Invoke-Dotnet -Arguments (@('restore', $consumer, '--configfile', $configuration) + $versionProperties)
    & "$PSScriptRoot/Test-Package.ps1" -PackagePath "$packDirectory/Simulacrum.AI.$aiVersion.nupkg" -ExpectedPackageVersion $aiVersion -AssetsFile 'tests/JournalPackageConsumer/obj/project.assets.json'
    Invoke-Dotnet -Arguments (@('run', '--project', $consumer, '-c', 'Release', '--no-restore') + $versionProperties)
    & "$PSScriptRoot/Test-EmbeddingPackageConsumer.ps1" -PackagePath "$packDirectory/Simulacrum.AI.$aiVersion.nupkg" -ExpectedPackageVersion $aiVersion
    Write-Output "Fresh journal, Markdown backup, embedding, and reranking package consumers passed. Evidence: $artifacts"
} finally { Pop-Location }
