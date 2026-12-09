[CmdletBinding()]
param(
    [string]$PackagePath,
    [string]$ExpectedPackageVersion
)
$ErrorActionPreference = 'Stop'
if ([bool]$PackagePath -ne [bool]$ExpectedPackageVersion) {
    throw 'Supply both PackagePath and ExpectedPackageVersion to consume an existing local package, or neither to pack one.'
}
if ($PackagePath) { $PackagePath = (Resolve-Path -LiteralPath $PackagePath).Path }
$repository = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$runId = [Guid]::NewGuid().ToString('N')
$artifacts = Join-Path $repository "artifacts/embedding-package-consumer/$runId"
$consumerDirectory = Join-Path $artifacts 'consumer'
$packDirectory = Join-Path $artifacts 'pack'
function Invoke-Dotnet([string[]]$Arguments) {
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($Arguments -join ' ') failed ($LASTEXITCODE)." }
}
Push-Location -LiteralPath $repository
try {
    New-Item -ItemType Directory -Path $consumerDirectory -Force | Out-Null
    if (-not $PackagePath) {
        # A unique prerelease avoids stale package resolution. No package is published.
        $ExpectedPackageVersion = "1.6.0-embedding-acceptance-$runId"
        New-Item -ItemType Directory -Path $packDirectory -Force | Out-Null
        Invoke-Dotnet -Arguments @('pack', 'src/AI/AI.csproj', '-c', 'Release', '-o', $packDirectory,
            "/p:SimulacrumAiVersion=$ExpectedPackageVersion", '/p:TreatWarningsAsErrors=true')
        $PackagePath = Join-Path $packDirectory "Simulacrum.AI.$ExpectedPackageVersion.nupkg"
    }
    $feedDirectory = Split-Path -Parent $PackagePath
    Copy-Item -LiteralPath 'tests/EmbeddingPackageConsumer/EmbeddingPackageConsumer.csproj',
        'tests/EmbeddingPackageConsumer/Program.cs', 'tests/EmbeddingCompatibilityFixture/LegacyImplementations.cs' `
        -Destination $consumerDirectory
    # Copy only the recorded pre-change implementation DLL, never its old dependencies.
    $compatibilityDirectory = Join-Path $artifacts 'fixtures/legacy-compatibility'
    New-Item -ItemType Directory -Path $compatibilityDirectory -Force | Out-Null
    Copy-Item -LiteralPath 'tests/Core.Tests/Fixtures/EmbeddingCompatibility/Simulacrum.AI.EmbeddingCompatibilityFixture.dll',
        'tests/Core.Tests/Fixtures/EmbeddingCompatibility/baseline.json' -Destination $compatibilityDirectory
    # Compile the shipped guide's complete first C# example against the same fresh package; do not execute it.
    $archive = [System.IO.Compression.ZipFile]::OpenRead($PackagePath)
    try {
        $entry = $archive.GetEntry('docs/reranking.md')
        if (-not $entry) { throw 'The package must include docs/reranking.md.' }
        $reader = [System.IO.StreamReader]::new($entry.Open())
        try { $guide = $reader.ReadToEnd() } finally { $reader.Dispose() }
    } finally { $archive.Dispose() }
    $example = [regex]::Match($guide, '(?s)```csharp\r?\n(.*?)\r?\n```')
    if (-not $example.Success) { throw 'The reranking guide must contain a complete C# usage example.' }
    $namespaceUsings = '(?m)^using [\w.]+;\r?\n'
    $imports = [regex]::Matches($example.Groups[1].Value, $namespaceUsings).Value -join "`n"
    $body = [regex]::Replace($example.Groups[1].Value, $namespaceUsings, '')
    @"
$imports
internal static class RerankingDocumentationExample
{
    internal static async Task RunAsync()
    {
$body
    }
}
"@ | Set-Content -LiteralPath (Join-Path $consumerDirectory 'RerankingDocumentationExample.cs') -Encoding utf8
    $configuration = Join-Path $consumerDirectory 'NuGet.Config'
    $escapedFeed = [System.Security.SecurityElement]::Escape($feedDirectory)
    "<configuration><packageSources><clear /><add key='acceptance' value='$escapedFeed' /><add key='nuget' value='https://api.nuget.org/v3/index.json' /></packageSources></configuration>" |
        Set-Content -LiteralPath $configuration -Encoding utf8
    $consumer = Join-Path $consumerDirectory 'EmbeddingPackageConsumer.csproj'
    $versionProperty = "/p:SimulacrumPackageVersion=$ExpectedPackageVersion"
    Invoke-Dotnet -Arguments @('restore', $consumer, '--configfile', $configuration, $versionProperty)
    & "$PSScriptRoot/Test-Package.ps1" -PackagePath $PackagePath -ExpectedPackageVersion $ExpectedPackageVersion `
        -AssetsFile (Join-Path $consumerDirectory 'obj/project.assets.json')
    Invoke-Dotnet -Arguments @('build', $consumer, '-c', 'Release', '--no-restore', $versionProperty, '/p:TreatWarningsAsErrors=true')
    Invoke-Dotnet -Arguments @('run', '--project', $consumer, '-c', 'Release', '--no-build', '--no-restore',
        $versionProperty, '--', (Join-Path $artifacts 'fixtures'))
    Write-Output "Fresh embedding and reranking package validation, including the reranking documentation example, passed. Evidence: $artifacts"
} finally { Pop-Location }
