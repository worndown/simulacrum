[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PackagePath,
    [string]$ExpectedPackageVersion,
    [string]$ExpectedCommit
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$assemblies = @('Simulacrum.AI', 'Simulacrum.AI.Abstractions', 'Simulacrum.AI.Core', 'Simulacrum.AI.Tools', 'Simulacrum.AI.Providers', 'Simulacrum.AI.Clients')
$zip = [System.IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $PackagePath))
try {
    $entries = @($zip.Entries.FullName)
    foreach ($entry in @('LICENSE', 'README.md', 'docs/packages.md', 'docs/conversations.md',
        'docs/storage-sqlite.md', 'docs/tool-execution-journal.md', 'docs/llama.md', 'docs/embeddings.md',
        'docs/reranking.md') + $assemblies.ForEach({ "lib/net10.0/$_.dll" })) {
        if ($entry -notin $entries) { throw "Missing package entry: $entry" }
    }
    if (@($entries | Where-Object { $_ -match '^(content/|contentFiles/|runtimes/)' }).Count) {
        throw 'Native dependency content was repacked. Preserve the native dependencies and their runtime layouts.'
    }
    if (@($entries | Where-Object { $_ -match '(runtimeconfig\.json$|\.deps\.json$|JournalCrashHarness|EntityFrameworkCore\.Design)' }).Count) {
        throw 'Runtime configuration or test/design assembly leaked into unified package.'
    }
    $reader = [System.IO.StreamReader]::new($zip.GetEntry('Simulacrum.AI.nuspec').Open())
    try { [xml]$nuspec = $reader.ReadToEnd() } finally { $reader.Dispose() }
    & "$PSScriptRoot/Test-PackageAssemblyVersions.ps1" -PackageArchive $zip `
        -PackageVersion $nuspec.SelectSingleNode('//*[local-name()="version"]').InnerText `
        -AssemblyNames $assemblies -ExpectedPackageVersion $ExpectedPackageVersion -ExpectedCommit $ExpectedCommit
    $dependencies = @($nuspec.SelectNodes('//*[local-name()="dependency"]'))
    if (@($dependencies | Where-Object { $_.id -like 'Simulacrum.AI*' }).Count) { throw 'Unified package has internal package dependencies.' }
    # Keep the validator aligned with the existing explicit dependency packaging scheme.
    [xml]$project = Get-Content (Join-Path $PSScriptRoot '../src/AI/AI.csproj') -Raw
    [xml]$versions = Get-Content (Join-Path $PSScriptRoot '../Directory.Packages.props') -Raw
    foreach ($reference in $project.Project.ItemGroup.PackageReference) {
        if (-not $reference.Include) { continue }
        $dependency = @($dependencies | Where-Object { $_.id -eq $reference.Include })
        $version = ($versions.Project.ItemGroup.PackageVersion | Where-Object { $_.Include -eq $reference.Include }).Version
        if ($dependency.Count -ne 1 -or $dependency[0].version -ne $version) {
            throw "Missing or incorrect NuGet dependency: $($reference.Include) $version"
        }
    }
    $backend = $dependencies | Where-Object { $_.id -eq 'LLamaSharp.Backend.Cuda13' }
    if ($backend.exclude -match '(^|,)Build(,|$)') { throw 'Backend build assets must flow to package consumers.' }
    if ($nuspec.SelectSingleNode('//*[local-name()="readme"]').InnerText -ne 'README.md') { throw 'NuGet README metadata missing.' }
} finally { $zip.Dispose() }
$symbols = [System.IO.Compression.ZipFile]::OpenRead([System.IO.Path]::ChangeExtension((Resolve-Path -LiteralPath $PackagePath), '.snupkg'))
try {
    foreach ($assembly in $assemblies) {
        if ("lib/net10.0/$assembly.pdb" -notin $symbols.Entries.FullName) { throw "Missing symbols: $assembly" }
    }
} finally { $symbols.Dispose() }
Write-Output 'Package assemblies, symbols, documentation, and dependency versions passed.'
