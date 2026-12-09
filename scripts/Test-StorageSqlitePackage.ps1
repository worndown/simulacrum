[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PackagePath,
    [Parameter(Mandatory)][string]$AiVersion,
    [string]$ExpectedPackageVersion,
    [string]$ExpectedCommit
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [System.IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $PackagePath))
try {
    $entries = @($zip.Entries.FullName)
    foreach ($entry in @('LICENSE', 'docs/packages.md', 'docs/conversations.md', 'docs/storage-sqlite.md',
        'docs/tool-execution-journal.md', 'docs/llama.md', 'docs/embeddings.md', 'docs/reranking.md',
        'lib/net10.0/Simulacrum.AI.Storage.Sqlite.dll')) {
        if ($entry -notin $entries) { throw "Missing package entry: $entry" }
    }
    $dlls = @($entries | Where-Object { $_ -match '^lib/.*\.dll$' })
    if ($dlls.Count -ne 1) { throw "SQLite package bundled unexpected assemblies: $dlls" }
    if (@($entries | Where-Object { $_ -match '(^content/|^contentFiles/|^runtimes/|runtimeconfig\.json$|\.deps\.json$)' }).Count) {
        throw 'Runtime configuration or dependency native content leaked into SQLite package.'
    }
    $reader = [System.IO.StreamReader]::new($zip.GetEntry('Simulacrum.AI.Storage.Sqlite.nuspec').Open())
    try { [xml]$nuspec = $reader.ReadToEnd() } finally { $reader.Dispose() }
    if ($nuspec.SelectSingleNode('//*[local-name()="readme"]').InnerText -ne 'docs/storage-sqlite.md') {
        throw 'SQLite NuGet README metadata missing.'
    }
    & "$PSScriptRoot/Test-PackageAssemblyVersions.ps1" -PackageArchive $zip `
        -PackageVersion $nuspec.SelectSingleNode('//*[local-name()="version"]').InnerText `
        -AssemblyNames @('Simulacrum.AI.Storage.Sqlite') -ExpectedPackageVersion $ExpectedPackageVersion -ExpectedCommit $ExpectedCommit
    $dependencies = @($nuspec.SelectNodes('//*[local-name()="dependency"]'))
    $ai = @($dependencies | Where-Object { $_.id -eq 'Simulacrum.AI' })
    if ($ai.Count -ne 1 -or $ai[0].version -ne $AiVersion) { throw "Incorrect AI lower-bound dependency: expected $AiVersion" }
    foreach ($required in @('Microsoft.EntityFrameworkCore.Sqlite', 'SQLitePCLRaw.bundle_e_sqlite3')) {
        if ($required -notin $dependencies.id) { throw "Missing dependency: $required" }
    }
    if (@($dependencies | Where-Object { $_.id -like 'Simulacrum.AI.*' -or $_.id -eq 'Microsoft.EntityFrameworkCore.Design' }).Count) {
        throw 'Internal assembly or EF design dependency leaked.'
    }
} finally { $zip.Dispose() }
$symbols = [System.IO.Compression.ZipFile]::OpenRead([System.IO.Path]::ChangeExtension((Resolve-Path -LiteralPath $PackagePath), '.snupkg'))
try {
    if ('lib/net10.0/Simulacrum.AI.Storage.Sqlite.pdb' -notin $symbols.Entries.FullName) { throw 'Missing SQLite symbols.' }
} finally { $symbols.Dispose() }
Write-Output 'SQLite package assembly, symbols, documentation, minimum AI dependency, and private/native asset boundaries passed.'
