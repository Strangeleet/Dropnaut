<#
.SYNOPSIS
    Writes the WinGet manifests of a published release and, with -Submit, proposes them to
    microsoft/winget-pkgs in a pull request.

.DESCRIPTION
    Reads the release from GitHub: the address of its package, the package's SHA-256 and the date
    it was published. When the package is also in "artifacts\release", its hash has to be the
    published one. The manifests are written to "artifacts\winget\<version>", in the folder layout
    of winget-pkgs, and checked with "winget validate" when WinGet is installed.

    The package is a zip whose executable loads native libraries from its own folder, so WinGet is
    told to put that folder on PATH (ArchiveBinariesDependOnPath) instead of linking the
    executable from elsewhere. After installing, "dropnaut" starts the app.

    With -Submit the manifests are proposed to microsoft/winget-pkgs: the script makes sure your fork
    of it exists and is up to date, commits the manifests to a new branch of the fork in one commit
    made through the GitHub API (the repository is far too big to clone), and opens the pull request.
    It uses the GitHub CLI signed in to github.com, and the commit identity of this repository.

    The first pull request asks for Microsoft's Contributor License Agreement: the owner of the
    GitHub account signs it, following the instructions the bot leaves in the pull request.

.PARAMETER Version
    Version to describe. Defaults to AppVersion in Directory.Build.props. Its release must be
    published on GitHub.

.PARAMETER Submit
    Propose the manifests to microsoft/winget-pkgs in a pull request.

.EXAMPLE
    .\tools\winget.ps1

.EXAMPLE
    .\tools\winget.ps1 -Submit
#>
[CmdletBinding()]
param(
    [string]$Version,
    [switch]$Submit
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$env:GH_HOST = 'github.com'

$upstream = 'microsoft/winget-pkgs'
$schema = '1.28.0'

# ------------------------------- Helpers -------------------------------

<#
    Runs the GitHub CLI and returns what it printed. Throws with its message when it fails.
    Windows PowerShell turns any line on stderr into an error, so stderr goes to a file instead.
#>
function Invoke-Gh {
    param([string[]]$Arguments, [switch]$AllowFailure)

    $errors = [System.IO.Path]::GetTempFileName()
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = & gh @Arguments 2> $errors
        $code = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previous
    }

    $message = (Get-Content -LiteralPath $errors -Raw)
    Remove-Item -LiteralPath $errors -ErrorAction SilentlyContinue
    if ($code -ne 0) {
        if ($AllowFailure) {
            return $null
        }
        throw ('gh {0} failed: {1}' -f $Arguments[0], "$message".Trim())
    }
    return (($output | ForEach-Object { "$_" }) -join "`n").Trim()
}

<# Sends a JSON body to the GitHub API, from a UTF-8 file so no shell can change its characters. #>
function Invoke-GhPost {
    param([string]$Endpoint, [object]$Body, [string]$Query)

    $file = [System.IO.Path]::GetTempFileName()
    try {
        $json = $Body | ConvertTo-Json -Depth 10 -Compress
        [System.IO.File]::WriteAllText($file, $json, [System.Text.UTF8Encoding]::new($false))
        return Invoke-Gh @('api', '-X', 'POST', $Endpoint, '--input', $file, '--jq', $Query)
    }
    finally {
        Remove-Item -LiteralPath $file -ErrorAction SilentlyContinue
    }
}

<# A YAML scalar on one line, quoted when YAML would read it as something else. #>
function Format-Scalar {
    param([string]$Text)

    if ($Text -match '(:\s|\s#|^[\s\-?:,\[\]{}#&*!|>''"%@`]|\s$)') {
        return "'" + $Text.Replace("'", "''") + "'"
    }
    return $Text
}

<# A YAML block scalar: "|-" and the text indented below it. #>
function Format-Block {
    param([string]$Text)

    $lines = ($Text -split "`r?`n") | ForEach-Object { if ($_.Trim()) { '  ' + $_.TrimEnd() } else { '' } }
    return "|-`r`n" + ($lines -join "`r`n")
}

<# The release notes without Markdown emphasis and headings, as plain text. #>
function ConvertTo-PlainText {
    param([string]$Markdown)

    $lines = ($Markdown -split "`r?`n") | ForEach-Object {
        $line = $_ -replace '^#{1,6}\s+', ''
        $line = $line -replace '\*\*([^*]+)\*\*', '$1'
        $line = $line -replace '(?<![\w*])\*([^*\s][^*]*)\*(?![\w*])', '$1'
        $line.TrimEnd()
    }
    return (($lines -join "`n") -replace "`n{3,}", "`n`n").Trim()
}

function Write-Manifest {
    param([string]$Path, [string[]]$Lines)

    $text = ($Lines -join "`r`n") + "`r`n"
    [System.IO.File]::WriteAllText($Path, $text, [System.Text.UTF8Encoding]::new($false))
}

# ------------------------------- The release -------------------------------

[xml]$properties = Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw
$groups = $properties.Project.PropertyGroup
$appName = ($groups | ForEach-Object { $_.AppName } | Where-Object { $_ } | Select-Object -First 1).Trim()
if (-not $Version) {
    $Version = ($groups | ForEach-Object { $_.AppVersion } | Where-Object { $_ } | Select-Object -First 1).Trim()
}

$origin = (& git -C $root remote get-url origin).Trim()
if ($origin -notmatch 'github\.com[:/](?<owner>[^/]+)/(?<name>[^/]+?)(\.git)?$') {
    throw "The origin remote is not a GitHub repository: $origin"
}
$owner = $Matches.owner
$repository = '{0}/{1}' -f $owner, $Matches.name
$identifier = '{0}.{1}' -f $owner, $appName
$packageName = '{0}-{1}-win-x64.zip' -f $appName, $Version
$tag = 'v' + $Version

$published = Invoke-Gh @('api', "repos/$repository/releases/tags/$tag", '--jq', '[.published_at, .html_url] | @tsv') -AllowFailure
if (-not $published) {
    throw "Release $tag is not published on GitHub. Publish it first: WinGet installs from it."
}
$publishedAt, $releaseUrl = $published -split "`t", 2
$releaseDate = [DateTimeOffset]::Parse($publishedAt, [Globalization.CultureInfo]::InvariantCulture).UtcDateTime.ToString('yyyy-MM-dd')
$notes = ConvertTo-PlainText (Invoke-Gh @('api', "repos/$repository/releases/tags/$tag", '--jq', '.body'))

$assets = Invoke-Gh @('api', "repos/$repository/releases/tags/$tag", '--jq', '.assets[] | [.name, .browser_download_url, .digest] | @tsv')
$asset = $assets -split "`n" | Where-Object { $_.StartsWith($packageName + "`t") } | Select-Object -First 1
if (-not $asset) {
    throw "Release $tag has no $packageName."
}
$null, $packageUrl, $digest = $asset -split "`t", 3

if ($digest -match '^sha256:(?<hash>[0-9a-fA-F]{64})$') {
    $sha256 = $Matches.hash.ToUpperInvariant()
}
else {
    Write-Host "GitHub gives no digest for $packageName; downloading it to hash it."
    $download = Join-Path ([System.IO.Path]::GetTempPath()) $packageName
    Invoke-WebRequest -Uri $packageUrl -OutFile $download -UseBasicParsing
    $sha256 = (Get-FileHash -LiteralPath $download -Algorithm SHA256).Hash
    Remove-Item -LiteralPath $download
}

$local = Join-Path $root "artifacts\release\$packageName"
if (Test-Path -LiteralPath $local) {
    $localHash = (Get-FileHash -LiteralPath $local -Algorithm SHA256).Hash
    if ($localHash -ne $sha256) {
        throw "The published $packageName is not the one in artifacts\release (SHA-256 $sha256 against $localHash)."
    }
}

# ------------------------------- The manifests -------------------------------

$folder = 'manifests/{0}/{1}/{2}/{3}' -f $owner.Substring(0, 1).ToLowerInvariant(), $owner, $appName, $Version
$output = Join-Path $root ("artifacts\winget\$Version\" + $folder.Replace('/', '\'))
if (Test-Path -LiteralPath $output) {
    Remove-Item -LiteralPath $output -Recurse -Force
}
New-Item -ItemType Directory -Path $output -Force | Out-Null

$repositoryUrl = "https://github.com/$repository"
$header = '# yaml-language-server: $schema=https://aka.ms/winget-manifest.{0}.' + $schema + '.schema.json'

$english = @{
    Short       = 'Windows desktop app that earns Twitch drops for you.'
    Description = @(
        "$appName picks the highest-priority drop campaign you can earn, finds a live channel that offers it," +
        ' watches it with your Twitch account, shows the progress and claims each drop as soon as it is' +
        ' complete. It keeps a history of the drops awarded to your account, lives in the system tray and is' +
        ' a native executable with nothing else to install. In English and Spanish.'
        "$appName is an independent project, not affiliated with Twitch."
    ) -join "`n`n"
    Notes       = 'Start it with the command dropnaut, from a new terminal or from Run (Win+R).'
}

$spanish = @{
    Short       = 'App de escritorio para Windows que consigue drops de Twitch por ti.'
    Description = @(
        "$appName elige la campaña de mayor prioridad que puedes conseguir, busca un canal en directo que la" +
        ' ofrezca, lo ve con tu cuenta de Twitch, muestra el progreso y reclama cada drop en cuanto se completa.' +
        ' Guarda el historial de los drops que recibe tu cuenta, vive en la bandeja del sistema y es un' +
        ' ejecutable nativo que no necesita instalar nada más. En español e inglés.'
        "$appName es un proyecto independiente, sin relación con Twitch."
    ) -join "`n`n"
    Notes       = 'Ábrela con el comando dropnaut, desde una terminal nueva o desde Ejecutar (Win+R).'
}

$files = [ordered]@{}

$files["$identifier.yaml"] = @(
    ($header -f 'version')
    ''
    "PackageIdentifier: $identifier"
    "PackageVersion: $Version"
    'DefaultLocale: en-US'
    'ManifestType: version'
    "ManifestVersion: $schema"
)

$files["$identifier.installer.yaml"] = @(
    ($header -f 'installer')
    ''
    "PackageIdentifier: $identifier"
    "PackageVersion: $Version"
    'InstallerType: zip'
    'NestedInstallerType: portable'
    'NestedInstallerFiles:'
    "- RelativeFilePath: $appName.exe"
    'ArchiveBinariesDependOnPath: true'
    'Commands:'
    "- $($appName.ToLowerInvariant())"
    "ReleaseDate: $releaseDate"
    'Installers:'
    '- Architecture: x64'
    "  InstallerUrl: $packageUrl"
    "  InstallerSha256: $sha256"
    'ManifestType: installer'
    "ManifestVersion: $schema"
)

$defaultLocale = @(
    ($header -f 'defaultLocale')
    ''
    "PackageIdentifier: $identifier"
    "PackageVersion: $Version"
    'PackageLocale: en-US'
    "Publisher: $owner"
    "PublisherUrl: https://github.com/$owner"
    "PublisherSupportUrl: $repositoryUrl/issues"
    "Author: $owner"
    "PackageName: $appName"
    "PackageUrl: $repositoryUrl"
    'License: MIT'
    "LicenseUrl: $repositoryUrl/blob/main/LICENSE"
    ('ShortDescription: ' + (Format-Scalar $english.Short))
    ('Description: ' + (Format-Block $english.Description))
    "Moniker: $($appName.ToLowerInvariant())"
    'Tags:'
    '- drops'
    '- gaming'
    '- streaming'
    '- tray'
    '- twitch'
    '- twitch-drops'
)
if ($notes) {
    $defaultLocale += ('ReleaseNotes: ' + (Format-Block $notes))
}
$defaultLocale += @(
    "ReleaseNotesUrl: $releaseUrl"
    ('InstallationNotes: ' + (Format-Scalar $english.Notes))
    'ManifestType: defaultLocale'
    "ManifestVersion: $schema"
)
$files["$identifier.locale.en-US.yaml"] = $defaultLocale

$files["$identifier.locale.es-MX.yaml"] = @(
    ($header -f 'locale')
    ''
    "PackageIdentifier: $identifier"
    "PackageVersion: $Version"
    'PackageLocale: es-MX'
    "Publisher: $owner"
    "PackageName: $appName"
    'License: MIT'
    ('ShortDescription: ' + (Format-Scalar $spanish.Short))
    ('Description: ' + (Format-Block $spanish.Description))
    "ReleaseNotesUrl: $releaseUrl"
    ('InstallationNotes: ' + (Format-Scalar $spanish.Notes))
    'ManifestType: locale'
    "ManifestVersion: $schema"
)

foreach ($name in $files.Keys) {
    Write-Manifest -Path (Join-Path $output $name) -Lines $files[$name]
}

Write-Host "Manifests of $identifier $Version in $output"
Write-Host "  Package: $packageUrl"
Write-Host "  SHA-256: $sha256"

$validated = $false
if (Get-Command winget -ErrorAction SilentlyContinue) {
    $ErrorActionPreference = 'Continue'
    $result = & winget validate --manifest $output 2>&1 | ForEach-Object { "$_" }
    $code = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    $text = ($result | Where-Object { $_ -match '\w' }) -join "`n"
    Write-Host $text
    if ($code -ne 0 -and $text -notmatch 'succeeded') {
        throw 'WinGet did not accept the manifests.'
    }
    $validated = $true
}
else {
    Write-Host 'WinGet is not installed here: the manifests were not validated.'
}

if (-not $Submit) {
    Write-Host ''
    Write-Host 'To propose them to microsoft/winget-pkgs: .\tools\winget.ps1 -Submit'
    exit 0
}

# ------------------------------- The pull request -------------------------------

if (-not $validated) {
    throw 'Validate the manifests with WinGet before proposing them.'
}

$existing = Invoke-Gh @('api', "repos/$upstream/contents/$folder", '--jq', 'length') -AllowFailure
if ($existing) {
    throw "$identifier $Version is already in $upstream."
}

$open = Invoke-Gh @('pr', 'list', '--repo', $upstream, '--state', 'open', '--search', "$identifier $Version in:title", '--json', 'url', '--jq', '.[].url')
if ($open) {
    throw "There is already an open pull request for $identifier ${Version}: $open"
}

$isNew = -not (Invoke-Gh @('api', ('repos/{0}/contents/{1}' -f $upstream, ($folder -replace '/[^/]+$', '')), '--jq', 'length') -AllowFailure)
$title = if ($isNew) { "New package: $identifier version $Version" } else { "Update: $identifier to $Version" }

$user = Invoke-Gh @('api', 'user', '--jq', '.login')
$fork = "$user/winget-pkgs"
$parent = Invoke-Gh @('api', "repos/$fork", '--jq', '.parent.full_name // .full_name') -AllowFailure
if ($null -eq $parent) {
    Write-Host "Forking $upstream as $fork..."
    Invoke-Gh @('repo', 'fork', $upstream, '--clone=false', '--default-branch-only') | Out-Null
    for ($i = 0; $i -lt 60 -and -not (Invoke-Gh @('api', "repos/$fork", '--jq', '.full_name') -AllowFailure); $i++) {
        Start-Sleep -Seconds 5
    }
}
elseif ($parent -ne $upstream) {
    throw "$fork exists but is not a fork of $upstream."
}

Write-Host "Bringing $fork up to date..."
Invoke-Gh @('repo', 'sync', $fork, '--branch', 'master') | Out-Null

$branch = "$identifier-$Version"
if (Invoke-Gh @('api', "repos/$fork/git/ref/heads/$branch", '--jq', '.ref') -AllowFailure) {
    throw "Branch $branch already exists in $fork. Delete it there, or finish the pull request that uses it."
}

$base = Invoke-Gh @('api', "repos/$fork/git/ref/heads/master", '--jq', '.object.sha')
$baseTree = Invoke-Gh @('api', "repos/$fork/git/commits/$base", '--jq', '.tree.sha')

$entries = foreach ($name in $files.Keys) {
    @{
        path    = "$folder/$name"
        mode    = '100644'
        type    = 'blob'
        content = [System.IO.File]::ReadAllText((Join-Path $output $name))
    }
}
$tree = Invoke-GhPost "repos/$fork/git/trees" @{ base_tree = $baseTree; tree = @($entries) } '.sha'

$identity = @{
    name  = (& git -C $root config user.name).Trim()
    email = (& git -C $root config user.email).Trim()
}
$commit = Invoke-GhPost "repos/$fork/git/commits" @{
    message   = $title
    tree      = $tree
    parents   = @($base)
    author    = $identity
    committer = $identity
} '.sha'
Invoke-GhPost "repos/$fork/git/refs" @{ ref = "refs/heads/$branch"; sha = $commit } '.ref' | Out-Null

$body = @(
    '## Description'
    ''
    "$title."
    ''
    "$appName is an open-source (MIT) Windows desktop app: $repositoryUrl. The zip holds a self-contained"
    'NativeAOT executable and the native libraries it loads from its own folder, so the manifest sets'
    '`ArchiveBinariesDependOnPath` rather than relying on a link to the executable.'
    ''
    '## Checklist'
    ''
    '- [ ] Signed the [Contributor License Agreement](https://cla.opensource.microsoft.com)'
    '- [ ] Linked to an issue (if applicable)'
    ''
    '## Manifest Checklist'
    ''
    '- [x] Checked that there aren''t other open [pull requests](https://github.com/microsoft/winget-pkgs/pulls) for the same manifest update/change'
    '- [x] This PR only modifies one (1) manifest'
    '- [x] Validated manifest locally with `winget validate --manifest <path>`'
    '- [ ] Tested manifest locally with `winget install --manifest <path>`'
    "- [x] Manifest conforms to the [$($schema -replace '\.0$', '') schema](https://github.com/microsoft/winget-pkgs/tree/master/doc/manifest/schema/$schema)"
) -join "`n"

$bodyFile = [System.IO.Path]::GetTempFileName()
try {
    [System.IO.File]::WriteAllText($bodyFile, $body, [System.Text.UTF8Encoding]::new($false))
    $url = Invoke-Gh @('pr', 'create', '--repo', $upstream, '--base', 'master', '--head', "${user}:$branch", '--title', $title, '--body-file', $bodyFile)
}
finally {
    Remove-Item -LiteralPath $bodyFile -ErrorAction SilentlyContinue
}

Write-Host ''
Write-Host "Pull request: $url"
Write-Host 'Microsoft''s CLA bot may ask the account owner to sign the agreement there; WinGet''s'
Write-Host 'validation then installs the package in a clean machine and labels the result.'
