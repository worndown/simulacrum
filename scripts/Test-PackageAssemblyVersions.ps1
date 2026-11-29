[CmdletBinding()]
param(
    [Parameter(Mandatory)][System.IO.Compression.ZipArchive]$PackageArchive,
    [Parameter(Mandatory)][string]$PackageVersion,
    [Parameter(Mandatory)][string[]]$AssemblyNames,
    [string]$ExpectedPackageVersion,
    [string]$ExpectedCommit
)
$ErrorActionPreference = 'Stop'
if ($ExpectedPackageVersion -and $PackageVersion -cne $ExpectedPackageVersion) {
    throw "NuGet version is '$PackageVersion', expected '$ExpectedPackageVersion'."
}
if ($PackageVersion -notmatch '^(\d+)\.(\d+)\.(\d+)(?:[-+]|$)') {
    throw "Cannot derive a numeric DLL version from NuGet version '$PackageVersion'."
}
$numericVersion = [System.Version]::new([int]$Matches[1], [int]$Matches[2], [int]$Matches[3], 0).ToString()
# The SDK appends the commit to existing build metadata with a dot, otherwise with a plus.
$commitSeparator = if ($PackageVersion.Contains('+')) { '.' } else { '+' }
$productPattern = '^' + [regex]::Escape($PackageVersion) + '(?:' + [regex]::Escape($commitSeparator) + '[0-9a-fA-F]{40,64})?$'
$temporaryDirectory = Join-Path ([System.IO.Path]::GetTempPath()) "simulacrum-versions-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Path $temporaryDirectory | Out-Null
try {
    foreach ($assembly in $AssemblyNames) {
        $entry = $PackageArchive.GetEntry("lib/net10.0/$assembly.dll")
        if ($null -eq $entry) { throw "Missing packaged assembly: $assembly" }
        $path = Join-Path $temporaryDirectory "$assembly.dll"
        [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $path)
        # Read metadata only: loading an assembly would resolve dependencies and lock the DLL.
        $assemblyVersion = [System.Reflection.AssemblyName]::GetAssemblyName($path).Version.ToString()
        $fileInfo = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($path)
        if ($assemblyVersion -cne $numericVersion) {
            throw "$assembly AssemblyVersion is '$assemblyVersion', expected '$numericVersion'."
        }
        if ($fileInfo.FileVersion -cne $numericVersion) {
            throw "$assembly FileVersion is '$($fileInfo.FileVersion)', expected '$numericVersion'."
        }
        if ($ExpectedCommit) {
            $expectedProduct = "$PackageVersion$commitSeparator$ExpectedCommit"
            if ($fileInfo.ProductVersion -cne $expectedProduct) {
                throw "$assembly ProductVersion is '$($fileInfo.ProductVersion)', expected '$expectedProduct'."
            }
        } elseif ($fileInfo.ProductVersion -cnotmatch $productPattern) {
            throw "$assembly ProductVersion is '$($fileInfo.ProductVersion)', expected '$PackageVersion' with an optional Git commit suffix."
        }
    }
} finally {
    # Only flat DLL files were extracted; no recursive deletion is needed.
    Get-ChildItem -LiteralPath $temporaryDirectory -File | Remove-Item -Force
    Remove-Item -LiteralPath $temporaryDirectory -Force
}
Write-Output "Packaged DLL assembly, file, and product versions match NuGet $PackageVersion."
