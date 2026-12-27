#requires -Version 7.3
[CmdletBinding()]
param(
    [string]$AiPackagePath,
    [string]$StoragePackagePath,
    [string]$ExpectedCommit,
    [string]$ModelsDirectory
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$runId = [guid]::NewGuid().ToString('N')
$work = Join-Path $repo "artifacts/package-consumers/$runId"
$feed = Join-Path $work 'feed'
$packageCache = Join-Path $work 'packages'
$configPath = Join-Path $work 'NuGet.Config'

function Invoke-Dotnet([string[]]$Arguments) {
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($Arguments -join ' ') failed ($LASTEXITCODE)." }
}

function Read-ArchiveEntry([string]$Package, [string]$EntryName) {
    $archive = [System.IO.Compression.ZipFile]::OpenRead($Package)
    try {
        $entry = $archive.GetEntry($EntryName)
        if (-not $entry) { throw "Missing $EntryName in $Package." }
        $reader = [System.IO.StreamReader]::new($entry.Open())
        try { $reader.ReadToEnd() } finally { $reader.Dispose() }
    } finally { $archive.Dispose() }
}

function Copy-ConsumerFiles([string]$Directory, [string[]]$Files) {
    $destination = Join-Path $work $Directory
    New-Item -ItemType Directory -Path $destination -Force | Out-Null
    foreach ($file in $Files) {
        Copy-Item -LiteralPath (Join-Path $repo $file) -Destination $destination
    }
}

function Restore-Consumer([string]$Project, [string[]]$Properties, [string[]]$Options = @()) {
    Invoke-Dotnet (@('restore', $Project, '--configfile', $configPath, '--packages', $packageCache) + $Properties + $Options)
    $assetsPath = Join-Path (Split-Path -Parent $Project) 'obj/project.assets.json'
    $assets = Get-Content -LiteralPath $assetsPath -Raw | ConvertFrom-Json -AsHashtable
    if ($assets.libraries.Values.type -contains 'project') { throw "$Project restored a project reference." }
}

function Add-GuideExample([string]$Package, [string]$Guide, [string]$Class, [string]$Directory, [string]$Parameters = '', [int]$Block = 0) {
    $blocks = [regex]::Matches((Read-ArchiveEntry $Package $Guide), '(?s)\x60{3}csharp\r?\n(.*?)\r?\n\x60{3}')
    if ($blocks.Count -le $Block) { throw "Expected C# example in $Guide." }
    $code = $blocks[$Block].Groups[1].Value
    $namespaceUsings = '(?m)^using [\w.]+;\r?\n'
    $imports = [regex]::Matches($code, $namespaceUsings).Value -join "`n"
    $body = [regex]::Replace($code, $namespaceUsings, '')
    @"
$imports
internal static class $Class
{
    internal static async Task RunAsync($Parameters)
    {
$body
        await Task.CompletedTask;
    }
}
"@ | Set-Content -LiteralPath (Join-Path $Directory "$Class.cs") -Encoding utf8
}
function Test-NativeRestore([hashtable]$assets) {
    $target = $assets.targets['net10.0']
    $runtimeAssets = @($target.Values.ForEach({ if ($_.runtimeTargets) { $_.runtimeTargets.Keys } }))
    foreach ($rid in @('win-x64', 'win-arm64', 'linux-x64', 'linux-arm64', 'osx-x64', 'osx-arm64')) {
        $pdf = if ($rid.StartsWith('win')) { "runtimes/$rid/native/pdfium.dll" }
            elseif ($rid.StartsWith('osx')) { "runtimes/$rid/native/libpdfium.dylib" } else { "runtimes/$rid/native/libpdfium.so" }
        $skia = if ($rid.StartsWith('win')) { "runtimes/$rid/native/libSkiaSharp.dll" }
            elseif ($rid.StartsWith('osx')) { 'runtimes/osx/native/libSkiaSharp.dylib' } else { "runtimes/$rid/native/libSkiaSharp.so" }
        foreach ($file in @($pdf, $skia)) {
            if ($file -notin $runtimeAssets) { throw "Missing transitive native runtime asset: $file" }
            $library = @($assets.libraries.Values | Where-Object { $file -in $_.files })
            if (-not @($assets.packageFolders.Keys | Where-Object { Test-Path -LiteralPath (Join-Path $_ "$($library[0].path)/$file") }).Count) {
                throw "Native asset not restored: $file"
            }
        }
    }
    Write-Output 'Restored PDFium and SkiaSharp assets passed for Windows/Linux/macOS x64 and ARM64.'
    foreach ($rid in @('win-x64', 'linux-x64')) {
        $platform = if ($rid.StartsWith('win')) { 'Windows' } else { 'Linux' }
        $resolved = @($assets.targets['net10.0'].Keys | Where-Object { $_ -like "LLamaSharp.Backend.Cuda13.$platform/*" })
        if ($resolved.Count -ne 1) { throw "Expected one resolved CUDA backend for $platform." }
        $library = $assets.libraries[$resolved[0]]
        foreach ($name in @('llama', 'mtmd', 'ggml-cuda')) {
            $file = "LLamaSharpRuntimes/$rid/native/cuda13/$(if ($rid.StartsWith('win')) { "$name.dll" } else { "lib$name.so" })"
            if ($file -notin $library.files -or -not @($assets.packageFolders.Keys | Where-Object { Test-Path -LiteralPath (Join-Path $_ "$($library.path)/$file") }).Count) {
                throw "Missing restored CUDA/MTMD asset: $file"
            }
        }
    }
    Write-Output 'Restored CUDA/MTMD assets passed for Windows/Linux x64.'
}

function Test-WindowsPublish([string]$PublishDirectory) {
    foreach ($file in @('libSkiaSharp.dll', 'pdfium.dll', 'SkiaSharp.dll', 'PDFtoImage.dll', 'UglyToad.PdfPig.dll',
        'runtimes/win-x64/native/cuda13/llama.dll', 'runtimes/win-x64/native/cuda13/mtmd.dll', 'runtimes/win-x64/native/cuda13/ggml-cuda.dll')) {
        if (-not (Test-Path -LiteralPath (Join-Path $PublishDirectory $file))) { throw "Missing published asset: $file" }
    }
    Write-Output 'Published win-x64 media and CUDA/MTMD assets passed.'
}


if ($AiPackagePath) { $AiPackagePath = (Resolve-Path -LiteralPath $AiPackagePath).Path }
if ($StoragePackagePath) { $StoragePackagePath = (Resolve-Path -LiteralPath $StoragePackagePath).Path }
if ($ModelsDirectory) {
    $ModelsDirectory = (Resolve-Path -LiteralPath $ModelsDirectory).Path
    if ($StoragePackagePath -and -not $AiPackagePath) { throw 'Native inference requires an AI package.' }
}

New-Item -ItemType Directory -Path $feed | Out-Null
if (-not $AiPackagePath -and -not $StoragePackagePath) {
    $aiVersion = "1.7.0-acceptance-$runId"
    $storageVersion = "1.4.0-acceptance-$runId"
    $versions = @("/p:SimulacrumAiVersion=$aiVersion", "/p:StoragePackageVersion=$storageVersion",
        '/p:ContinuousIntegrationBuild=true', '/p:TreatWarningsAsErrors=true')
    # SQLite builds AI and its bundled assemblies with the same version properties.
    Invoke-Dotnet (@('pack', (Join-Path $repo 'src/Storage/Sqlite/Sqlite.csproj'), '-c', 'Release', '-o', $feed) + $versions)
    Invoke-Dotnet (@('pack', (Join-Path $repo 'src/AI/AI.csproj'), '-c', 'Release', '--no-build', '-o', $feed) + $versions)
    $AiPackagePath = Join-Path $feed "Simulacrum.AI.$aiVersion.nupkg"
    $StoragePackagePath = Join-Path $feed "Simulacrum.AI.Storage.Sqlite.$storageVersion.nupkg"
}

$localIds = @()
if ($AiPackagePath) {
    & "$PSScriptRoot/Test-Package.ps1" -PackagePath $AiPackagePath -ExpectedCommit $ExpectedCommit
    [xml]$aiSpec = Read-ArchiveEntry $AiPackagePath 'Simulacrum.AI.nuspec'
    $aiVersion = $aiSpec.package.metadata.version
    $localIds += 'Simulacrum.AI'
    $aiFeedPath = Join-Path $feed "Simulacrum.AI.$aiVersion.nupkg"
    if ($AiPackagePath -ne $aiFeedPath) { Copy-Item -LiteralPath $AiPackagePath -Destination $aiFeedPath }
}
if ($StoragePackagePath) {
    [xml]$storageSpec = Read-ArchiveEntry $StoragePackagePath 'Simulacrum.AI.Storage.Sqlite.nuspec'
    $storageVersion = $storageSpec.package.metadata.version
    $minimumAi = @($storageSpec.SelectNodes('//*[local-name()="dependency" and @id="Simulacrum.AI"]'))
    if ($minimumAi.Count -ne 1 -or $minimumAi[0].version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$') {
        throw 'Expected a single AI minimum version in the SQLite package.'
    }
    $minimumAiVersion = $minimumAi[0].version
    if ($AiPackagePath -and $aiVersion -ne $minimumAiVersion) {
        throw "SQLite requires qualification against its declared AI minimum $minimumAiVersion. Supplied AI package: $aiVersion."
    }
    & "$PSScriptRoot/Test-StorageSqlitePackage.ps1" -PackagePath $StoragePackagePath -AiVersion $minimumAiVersion -ExpectedCommit $ExpectedCommit
    $localIds += 'Simulacrum.AI.Storage.Sqlite'
    $storageFeedPath = Join-Path $feed "Simulacrum.AI.Storage.Sqlite.$storageVersion.nupkg"
    if ($StoragePackagePath -ne $storageFeedPath) { Copy-Item -LiteralPath $StoragePackagePath -Destination $storageFeedPath }
}

# Map the supplied package IDs exclusively to the run's feed. In a SQLite-only run,
# Simulacrum.AI comes from nuget.org at the exact declared minimum.
$localPatterns = ($localIds | ForEach-Object { "<package pattern='$_' />" }) -join ''
$escapedFeed = [System.Security.SecurityElement]::Escape($feed)
@"
<configuration>
  <packageSources>
    <clear />
    <add key="qualification" value="$escapedFeed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="qualification">$localPatterns</packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
  <fallbackPackageFolders><clear /></fallbackPackageFolders>
</configuration>
"@ | Set-Content -LiteralPath $configPath -Encoding utf8

if ($AiPackagePath) {
    $aiProperties = @("/p:SimulacrumPackageVersion=[$aiVersion]")
    $llamaRelative = 'src/Samples/LLamaAcceptance'
    Copy-ConsumerFiles 'llama' @("$llamaRelative/LLamaAcceptance.csproj", "$llamaRelative/Program.cs", "$llamaRelative/AcceptanceScenario.cs")
    $llama = Join-Path $work 'llama/LLamaAcceptance.csproj'
    $published = Join-Path $work 'published-win-x64'
    Restore-Consumer $llama $aiProperties @('-r', 'win-x64', '/p:SelfContained=false')
    Test-NativeRestore (Get-Content -LiteralPath (Join-Path $work 'llama/obj/project.assets.json') -Raw | ConvertFrom-Json -AsHashtable)
    Invoke-Dotnet (@('publish', $llama, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'false', '--no-restore',
        '-o', $published, '/p:TreatWarningsAsErrors=true') + $aiProperties)
    Test-WindowsPublish $published
    if ($ModelsDirectory) {
        Invoke-Dotnet @((Join-Path $published 'LLamaAcceptance.dll'), $ModelsDirectory, (Join-Path $repo 'tests/LLama.Tests/Fixtures'))
    }

    Copy-ConsumerFiles 'cloud' @('tests/OpenAIResponses.Package.Tests/OpenAIResponses.Package.Tests.csproj',
        'tests/OpenAIResponses.Package.Tests/ModelConsumerTests.cs')
    $cloud = Join-Path $work 'cloud/OpenAIResponses.Package.Tests.csproj'
    $cloudProperties = $aiProperties + "/p:ToolResultTestSources=$(Join-Path $repo 'tests/Core.Tests')"
    Restore-Consumer $cloud $cloudProperties
    $archive = [System.IO.Compression.ZipFile]::OpenRead($AiPackagePath)
    try {
        $stream = $archive.GetEntry('lib/net10.0/Simulacrum.AI.Clients.dll').Open()
        try { $clientHash = [Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData($stream)) }
        finally { $stream.Dispose() }
    } finally { $archive.Dispose() }
    $previousHash = $env:SIMULACRUM_CLIENT_SHA256
    try {
        $env:SIMULACRUM_CLIENT_SHA256 = $clientHash
        Invoke-Dotnet (@('test', $cloud, '-c', 'Release', '--no-restore', '/p:TreatWarningsAsErrors=true',
            '--logger', 'trx;LogFileName=CloudToolResultPackage.Tests.trx') + $cloudProperties)
    } finally { $env:SIMULACRUM_CLIENT_SHA256 = $previousHash }
    Write-Output "Qualified Simulacrum.AI $aiVersion; client SHA256: $clientHash"

    Copy-ConsumerFiles 'embedding' @('tests/EmbeddingPackageConsumer/EmbeddingPackageConsumer.csproj',
        'tests/EmbeddingPackageConsumer/Program.cs', 'tests/EmbeddingCompatibilityFixture/LegacyImplementations.cs')
    $embeddingDirectory = Join-Path $work 'embedding'
    Add-GuideExample $AiPackagePath 'README.md' QuickStartExample $embeddingDirectory
    Add-GuideExample $AiPackagePath 'docs/packages.md' DirectClientExample $embeddingDirectory
    Add-GuideExample $AiPackagePath 'docs/packages.md' ModelDiscoveryExample $embeddingDirectory -Block 1
    Add-GuideExample $AiPackagePath 'docs/packages.md' AzureExample $embeddingDirectory -Block 2
    Add-GuideExample $AiPackagePath 'docs/packages.md' MessageBuilderExample $embeddingDirectory -Block 3
    Add-GuideExample $AiPackagePath 'docs/llama.md' LocalChatExample $embeddingDirectory
    Add-GuideExample $AiPackagePath 'docs/embeddings.md' EmbeddingCatalogExample $embeddingDirectory
    Add-GuideExample $AiPackagePath 'docs/embeddings.md' EmbeddingMetadataExample $embeddingDirectory -Block 1
    Add-GuideExample $AiPackagePath 'docs/embeddings.md' EmbeddingDefinitionExample $embeddingDirectory -Block 2 -Parameters 'IModelProvider provider'
    Add-GuideExample $AiPackagePath 'docs/embeddings.md' EmbeddingIdExample $embeddingDirectory -Block 3
    Add-GuideExample $AiPackagePath 'docs/embeddings.md' DualOperationExample $embeddingDirectory -Block 4 -Parameters 'IModelProvider provider'
    Add-GuideExample $AiPackagePath 'docs/reranking.md' RerankingExample $embeddingDirectory
    Add-GuideExample $AiPackagePath 'docs/conversations.md' InMemoryConversationExample $embeddingDirectory -Parameters 'IChatClient client'
    $embedding = Join-Path $embeddingDirectory 'EmbeddingPackageConsumer.csproj'
    Restore-Consumer $embedding $aiProperties
    Invoke-Dotnet (@('build', $embedding, '-c', 'Release', '--no-restore', '/p:TreatWarningsAsErrors=true') + $aiProperties)
    Invoke-Dotnet (@('run', '--project', $embedding, '-c', 'Release', '--no-build', '--no-restore') +
        $aiProperties + @('--', (Join-Path $work 'fixtures')))
}

if ($StoragePackagePath) {
    Copy-ConsumerFiles 'journal/JournalPackageConsumer' @('tests/JournalPackageConsumer/JournalPackageConsumer.csproj',
        'tests/JournalPackageConsumer/Program.cs', 'tests/JournalPackageConsumer/MarkdownBackupAcceptance.cs')
    Copy-ConsumerFiles 'journal/Storage.Sqlite.Tests' @('tests/Storage.Sqlite.Tests/JournalGuideExamples.cs', 'tests/Storage.Sqlite.Tests/PublicHistoryStore.cs')
    Copy-ConsumerFiles 'journal/Fixtures' @('tests/Fixtures/MarkdownConversationFixture.cs')
    Copy-ConsumerFiles 'journal' @('Directory.Packages.props')
    $journalDirectory = Join-Path $work 'journal/JournalPackageConsumer'
    Add-GuideExample $StoragePackagePath 'docs/storage-sqlite.md' SqliteSetupExample $journalDirectory
    Add-GuideExample $StoragePackagePath 'docs/storage-sqlite.md' SqliteFactoryExample $journalDirectory -Block 1
    Add-GuideExample $StoragePackagePath 'docs/conversations.md' RegisterConversationsExample $journalDirectory -Block 1
    $journal = Join-Path $journalDirectory 'JournalPackageConsumer.csproj'
    $storageProperties = @("/p:JournalAiVersion=[$minimumAiVersion]", "/p:JournalStorageVersion=[$storageVersion]")
    Restore-Consumer $journal $storageProperties
    Invoke-Dotnet (@('run', '--project', $journal, '-c', 'Release', '--no-restore', '/p:TreatWarningsAsErrors=true') + $storageProperties)
}

Write-Output "Package consumers passed. Evidence: $work"
