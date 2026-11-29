[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$repository = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$runId = [Guid]::NewGuid().ToString('N')
$artifacts = Join-Path $repository "artifacts/phase08/$runId"
$packDirectory = Join-Path $artifacts 'pack'
$resultsDirectory = Join-Path $artifacts 'results'
# Unique local-only versions exercise the deliberate release-time dependency override without publishing.
$aiVersion = "1.5.0-phase08-$runId"
$storageVersion = "1.3.0-phase08-$runId"
$buildVersionProperties = @("/p:SimulacrumAiVersion=$aiVersion", "/p:StoragePackageVersion=$storageVersion")
function Invoke-Dotnet([string[]]$Arguments) {
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($Arguments -join ' ') failed ($LASTEXITCODE)." }
}
Push-Location -LiteralPath $repository
try {
    New-Item -ItemType Directory -Path $packDirectory, $resultsDirectory -Force | Out-Null
    Invoke-Dotnet -Arguments (@('build', 'Simulacrum.slnx', '-c', 'Release') + $buildVersionProperties)
    foreach ($suite in @('Core.Tests', 'AI.Tests', 'Storage.Sqlite.Tests', 'Chat.Tests')) {
        Invoke-Dotnet -Arguments (@('test', "tests/$suite/$suite.csproj", '-c', 'Release', '--no-build',
            '--results-directory', $resultsDirectory, '--logger', "trx;LogFileName=$suite.trx") + $buildVersionProperties)
    }
    $passing = @{}
    foreach ($trx in Get-ChildItem -LiteralPath $resultsDirectory -Filter '*.trx') {
        [xml]$report = Get-Content -LiteralPath $trx.FullName -Raw
        foreach ($definition in $report.TestRun.TestDefinitions.UnitTest) {
            $result = @($report.TestRun.Results.UnitTestResult | Where-Object { $_.testId -eq $definition.id })
            if (@($result | Where-Object { $_.outcome -ne 'Passed' }).Count -or !$result.Count) {
                throw "Release verification did not pass: $($definition.name)"
            }
            $class = ($definition.TestMethod.className -split '\.')[-1]
            $passing["$class.$($definition.TestMethod.name)"] = $true
        }
    }
    $map = Get-Content -LiteralPath 'tests/journal-verification-map.json' -Raw | ConvertFrom-Json -AsHashtable
    if ($map.Count -ne 51) { throw 'Verification map must contain exactly V01-V51.' }
    foreach ($number in 1..51) {
        $id = 'V{0:D2}' -f $number
        if (!$map.ContainsKey($id) -or !$map[$id].Count) { throw "Missing verification mapping: $id" }
        foreach ($test in $map[$id]) {
            if (!$passing.ContainsKey($test)) { throw "$id has no passing named assertion: $test" }
        }
    }
    Invoke-Dotnet -Arguments (@('pack', 'src/AI/AI.csproj', '-c', 'Release', '--no-build', '-o', $packDirectory) + $buildVersionProperties)
    Invoke-Dotnet -Arguments (@('pack', 'src/Storage/Sqlite/Sqlite.csproj', '-c', 'Release', '--no-build', '-o', $packDirectory) + $buildVersionProperties)
    & "$PSScriptRoot/Test-Package.ps1" -PackagePath "$packDirectory/Simulacrum.AI.$aiVersion.nupkg" -ExpectedPackageVersion $aiVersion
    & "$PSScriptRoot/Test-StorageSqlitePackage.ps1" -PackagePath "$packDirectory/Simulacrum.AI.Storage.Sqlite.$storageVersion.nupkg" -AiVersion $aiVersion -ExpectedPackageVersion $storageVersion
    $consumer = 'tests/JournalPackageConsumer/JournalPackageConsumer.csproj'
    $versionProperties = @("/p:JournalAiVersion=$aiVersion", "/p:JournalStorageVersion=$storageVersion")
    $configuration = Join-Path $artifacts 'NuGet.Config'
    $escapedFeed = [System.Security.SecurityElement]::Escape($packDirectory)
    "<configuration><packageSources><clear /><add key='phase08' value='$escapedFeed' /><add key='nuget' value='https://api.nuget.org/v3/index.json' /></packageSources></configuration>" |
        Set-Content -LiteralPath $configuration -Encoding utf8
    Invoke-Dotnet -Arguments (@('restore', $consumer, '--configfile', $configuration) + $versionProperties)
    Invoke-Dotnet -Arguments (@('run', '--project', $consumer, '-c', 'Release', '--no-restore') + $versionProperties)
    & "$PSScriptRoot/Test-Package.ps1" -PackagePath "$packDirectory/Simulacrum.AI.$aiVersion.nupkg" -AssetsFile 'tests/JournalPackageConsumer/obj/project.assets.json'
    Write-Output "Phase 08 exit gate passed: V01-V51, crash/restart, full offline suites and packed public consumer. Evidence: $artifacts"
} finally { Pop-Location }
