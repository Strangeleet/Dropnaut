<#
.SYNOPSIS
    Publishes the app as a native executable (NativeAOT) to the "dist" folder and packs it for a
    release.

.DESCRIPTION
    Runs "dotnet publish src/Dropnaut.App -c Release -o dist", puts the license and the notices of
    the libraries the app is built with next to it, and then zips the result as
    "artifacts\release\Dropnaut-<version>-win-x64.zip", the file the app's updater looks for in a
    GitHub release. It first adds the Visual Studio Installer folder to PATH: on some setups the
    C++ linker fails with "'vswhere.exe' is not recognized" when it is missing.

.PARAMETER Output
    Output folder. Defaults to "dist" next to this script.

.PARAMETER NoPackage
    Publish only; do not create the release zip.
#>
param(
    [string]$Output = (Join-Path $PSScriptRoot 'dist'),
    [switch]$NoPackage
)

$ErrorActionPreference = 'Stop'

$installer = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer'
if ((Test-Path $installer) -and -not (Get-Command 'vswhere.exe' -ErrorAction SilentlyContinue)) {
    $env:PATH = "$installer;$env:PATH"
}

$project = Join-Path $PSScriptRoot 'src\Dropnaut.App'
dotnet publish $project -c Release -o $Output -nologo
if ($LASTEXITCODE -ne 0) {
    throw "Publish failed (exit code $LASTEXITCODE)."
}

# The licenses travel with the app: its own, and those of everything it is built with.
Copy-Item -Path (Join-Path $PSScriptRoot 'LICENSE') -Destination (Join-Path $Output 'LICENSE.txt') -Force
& (Join-Path $PSScriptRoot 'tools\make-notices.ps1') -Output (Join-Path $Output 'THIRD-PARTY-NOTICES.txt')

$executable = Get-ChildItem -Path $Output -Filter '*.exe' | Select-Object -First 1
$size = (Get-ChildItem -Path $Output -File | Measure-Object -Property Length -Sum).Sum / 1MB
Write-Host ''
Write-Host ("Published to {0} ({1:N1} MB total)." -f $Output, $size)
Write-Host ("Executable: {0}" -f $executable.FullName)

if (-not $NoPackage) {
    # The version comes from the same place the build takes it from.
    [xml]$properties = Get-Content (Join-Path $PSScriptRoot 'Directory.Build.props')
    $version = ($properties.Project.PropertyGroup | ForEach-Object { $_.AppVersion } | Where-Object { $_ } | Select-Object -First 1).Trim()
    $releaseDirectory = Join-Path $PSScriptRoot 'artifacts\release'
    New-Item -ItemType Directory -Force $releaseDirectory | Out-Null
    $package = Join-Path $releaseDirectory ("{0}-{1}-win-x64.zip" -f $executable.BaseName, $version)
    if (Test-Path $package) {
        Remove-Item $package -Force -Confirm:$false
    }

    # Files go at the root of the zip. Debug symbols stay out: nobody needs them to run the app.
    $files = Get-ChildItem -Path $Output -Exclude '*.pdb'
    Compress-Archive -Path $files.FullName -DestinationPath $package -CompressionLevel Optimal
    $hash = (Get-FileHash -Path $package -Algorithm SHA256).Hash.ToLowerInvariant()
    Write-Host ("Release package: {0} ({1:N1} MB)" -f $package, ((Get-Item $package).Length / 1MB))
    Write-Host ("SHA-256: {0}" -f $hash)
    Write-Host ("To scan it on VirusTotal: .\tools\virustotal.ps1 -UpdateReadme")
    Write-Host ("To publish it: gh release create v{0} `"{1}`" --title `"v{0}`" --generate-notes" -f $version, $package)
    Write-Host ("Once it is published, to propose it to WinGet: .\tools\winget.ps1 -Submit")
}
