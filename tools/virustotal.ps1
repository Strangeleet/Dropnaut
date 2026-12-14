<#
.SYNOPSIS
    Scans a release on VirusTotal: the package and the executable inside it.

.DESCRIPTION
    Looks each file up on VirusTotal by its SHA-256, uploads the ones VirusTotal has not seen, waits
    for the engines to finish, and prints how many of them flagged each file, and which. The result
    of a release scan is also saved as "artifacts\release\virustotal-<version>.json".

    With -UpdateReadme, and only when no engine flagged anything, the FAQ entry "Has it been
    scanned for malware?" is rewritten with the new result in README.md and README.es.md.

    It needs a VirusTotal API key; the free one that comes with a VirusTotal Community account is
    enough. Save it once with -SetKey: it is checked, then kept encrypted for the current Windows
    user (DPAPI) in "%USERPROFILE%\.dropnaut\virustotal.key". VT_API_KEY in the environment, when
    set, is used instead. The key is sent only to www.virustotal.com and is never printed.

    The free API takes four requests a minute and 500 a day, so the requests are spaced out and a
    scan takes a few minutes. What is uploaded joins VirusTotal's collection, where anyone can look
    it up: that is fine for files that are published anyway, but never point it at anything private.

.PARAMETER Version
    Version whose package is scanned: "artifacts\release\<app>-<version>-win-x64.zip" and the
    executable in it. Defaults to AppVersion in Directory.Build.props.

.PARAMETER Path
    Files to scan instead of a release package.

.PARAMETER Rescan
    Ask for a fresh analysis of files VirusTotal already has, instead of reading their last one.

.PARAMETER UpdateReadme
    Write the result in the FAQ of both READMEs, when no engine flagged a file.

.PARAMETER FromSaved
    Do not scan: take the result saved by the last scan of this version (to use with -UpdateReadme).

.PARAMETER SetKey
    Ask for the API key, check it with VirusTotal and save it.

.PARAMETER ForgetKey
    Delete the saved key.

.EXAMPLE
    .\tools\virustotal.ps1 -SetKey

.EXAMPLE
    .\tools\virustotal.ps1 -UpdateReadme
#>
[CmdletBinding(DefaultParameterSetName = 'Scan')]
param(
    [Parameter(ParameterSetName = 'Scan')]
    [string]$Version,

    [Parameter(ParameterSetName = 'Scan')]
    [string[]]$Path,

    [Parameter(ParameterSetName = 'Scan')]
    [switch]$Rescan,

    [Parameter(ParameterSetName = 'Scan')]
    [switch]$UpdateReadme,

    [Parameter(ParameterSetName = 'Scan')]
    [switch]$FromSaved,

    [Parameter(ParameterSetName = 'SetKey', Mandatory = $true)]
    [switch]$SetKey,

    [Parameter(ParameterSetName = 'ForgetKey', Mandatory = $true)]
    [switch]$ForgetKey
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Net.Http
Add-Type -AssemblyName System.IO.Compression.FileSystem

$root = Split-Path -Parent $PSScriptRoot
$api = 'https://www.virustotal.com/api/v3'
$keyFile = Join-Path $HOME '.dropnaut\virustotal.key'

# The free API takes four requests a minute: one every 15 seconds, and a little more.
$spacing = [TimeSpan]::FromSeconds(15.5)
$script:lastRequest = [DateTime]::MinValue
$script:key = $null
$script:client = $null

# ------------------------------- VirusTotal -------------------------------

<#
    Sends one request and returns its answer, read from JSON; $null when VirusTotal does not have
    what was asked for. Waits out the rate limit and retries when VirusTotal is busy.
#>
function Invoke-VirusTotal {
    param(
        [string]$Method,
        [string]$Uri,
        [string]$File
    )

    if (-not $script:client) {
        $script:client = [System.Net.Http.HttpClient]::new()
        $script:client.Timeout = [TimeSpan]::FromMinutes(15)
    }

    for ($attempt = 1; ; $attempt++) {
        $wait = $script:lastRequest + $spacing - [DateTime]::UtcNow
        if ($wait -gt [TimeSpan]::Zero) {
            Start-Sleep -Milliseconds ([int][Math]::Ceiling($wait.TotalMilliseconds))
        }

        $request = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::new($Method), $Uri)
        $request.Headers.Add('x-apikey', $script:key)
        $stream = $null
        if ($File) {
            $stream = [System.IO.File]::OpenRead($File)
            $content = [System.Net.Http.StreamContent]::new($stream)
            $content.Headers.ContentType = [System.Net.Http.Headers.MediaTypeHeaderValue]::new('application/octet-stream')
            $form = [System.Net.Http.MultipartFormDataContent]::new()
            $form.Add($content, 'file', [System.IO.Path]::GetFileName($File))
            $request.Content = $form
        }

        try {
            $response = $script:client.SendAsync($request).GetAwaiter().GetResult()
            $body = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        }
        catch {
            if ($attempt -ge 5) {
                throw
            }

            Write-Host ('  Could not reach VirusTotal ({0}); trying again in 30 s.' -f $_.Exception.Message)
            Start-Sleep -Seconds 30
            continue
        }
        finally {
            $script:lastRequest = [DateTime]::UtcNow
            $request.Dispose()
            if ($stream) {
                $stream.Dispose()
            }
        }

        $status = [int]$response.StatusCode
        $answer = $null
        if ($body) {
            try {
                $answer = $body | ConvertFrom-Json
            }
            catch {
                $answer = $null
            }
        }

        if ($status -lt 300) {
            return $answer
        }

        if ($status -eq 404) {
            return $null
        }

        $code = 'HTTP {0}' -f $status
        $message = $body
        if ($answer -and $answer.error) {
            $code = $answer.error.code
            $message = $answer.error.message
        }

        if (($status -eq 429 -or $status -ge 500) -and $attempt -lt 6) {
            $pause = if ($status -eq 429) { 65 } else { 30 }
            Write-Host ('  VirusTotal answered {0}; trying again in {1} s.' -f $code, $pause)
            Start-Sleep -Seconds $pause
            continue
        }

        if ($status -eq 401) {
            throw ('VirusTotal did not take the API key ({0}: {1}). Save the right one with: .\tools\virustotal.ps1 -SetKey' -f $code, $message)
        }

        throw ('VirusTotal answered {0} ({1}): {2}' -f $status, $code, $message)
    }
}

function Get-ApiKey {
    if ($env:VT_API_KEY) {
        return $env:VT_API_KEY.Trim()
    }

    if (-not (Test-Path -LiteralPath $keyFile)) {
        throw 'There is no VirusTotal API key. Save yours once with: .\tools\virustotal.ps1 -SetKey'
    }

    $secure = (Get-Content -LiteralPath $keyFile -Raw).Trim() | ConvertTo-SecureString
    return [System.Net.NetworkCredential]::new('', $secure).Password
}

<# What one analysis says about one file, in the shape that is printed, saved and put in the FAQ. #>
function New-Summary {
    param($Name, $Hash, $Date, $Stats, $Results)

    $flagged = [int]$Stats.malicious + [int]$Stats.suspicious
    $detections = @()
    if ($Results) {
        $detections = @($Results.PSObject.Properties |
            Where-Object { $_.Value.category -eq 'malicious' -or $_.Value.category -eq 'suspicious' } |
            ForEach-Object { [pscustomobject]@{ Engine = $_.Name; Category = $_.Value.category; Result = $_.Value.result } })
    }

    [pscustomobject]@{
        File       = $Name
        Sha256     = $Hash
        Date       = [DateTimeOffset]::FromUnixTimeSeconds([long]$Date).ToLocalTime().ToString('yyyy-MM-dd')
        Flagged    = $flagged
        # As VirusTotal's page counts them: engines that gave a verdict, not those that could not
        # read the file or ran out of time.
        Engines    = $flagged + [int]$Stats.undetected + [int]$Stats.harmless
        Report     = 'https://www.virustotal.com/gui/file/{0}' -f $Hash
        Detections = $detections
    }
}

# ------------------------------- README -------------------------------

<#
    Rewrites the FAQ entry of one README: the version and date in its opening paragraph, and the
    table under it. Leaves the file alone, and says so, when the paragraph does not read as it
    should: a result with detections is explained by hand.
#>
function Update-Faq {
    param(
        [string]$File,
        [string]$Lead,
        [string]$Clean,
        [string[]]$Header,
        [string]$Result,
        [object[]]$Summaries
    )

    $text = [System.IO.File]::ReadAllText($File)
    $newline = if ($text.Contains("`r`n")) { "`r`n" } else { "`n" }
    $lines = [System.Collections.Generic.List[string]]::new([string[]]($text -split "`r?`n"))

    $start = -1
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match $Lead) {
            $start = $i
            break
        }
    }

    if ($start -lt 0) {
        throw ('The FAQ entry was not found in {0}: update it by hand.' -f $File)
    }

    $end = $start
    while ($end -lt $lines.Count -and $lines[$end].Trim()) {
        $end++
    }

    $paragraph = $lines.GetRange($start, $end - $start) -join "`n"
    if ($paragraph -notmatch $Clean) {
        throw ('The FAQ entry in {0} does not say the files came out clean: update it by hand.' -f $File)
    }

    $date = ($Summaries | ForEach-Object { $_.Date } | Sort-Object | Select-Object -Last 1)
    $paragraph = [regex]::new('\d+\.\d+\.\d+').Replace($paragraph, $Version, 1)
    $paragraph = [regex]::new('\d{4}-\d{2}-\d{2}').Replace($paragraph, $date, 1)

    $tableStart = $end
    while ($tableStart -lt $lines.Count -and -not $lines[$tableStart].Trim()) {
        $tableStart++
    }

    if ($tableStart -ge $lines.Count -or -not $lines[$tableStart].StartsWith('|')) {
        throw ('There is no table under the FAQ entry in {0}: update it by hand.' -f $File)
    }

    $tableEnd = $tableStart
    while ($tableEnd -lt $lines.Count -and $lines[$tableEnd].StartsWith('|')) {
        $tableEnd++
    }

    $rows = @($Summaries | ForEach-Object {
        , @(('`{0}`' -f $_.File), ($Result -f $_.Flagged, $_.Engines), ('[VirusTotal]({0})' -f $_.Report))
    })
    $first = [Math]::Max($Header[0].Length, ($rows | ForEach-Object { $_[0].Length } | Measure-Object -Maximum).Maximum)
    $second = [Math]::Max($Header[1].Length, ($rows | ForEach-Object { $_[1].Length } | Measure-Object -Maximum).Maximum)
    $table = @(
        ('| {0} | {1} | {2} |' -f $Header[0].PadRight($first), $Header[1].PadRight($second), $Header[2])
        ('|{0}|{1}|{2}|' -f ('-' * ($first + 2)), ('-' * ($second + 2)), ('-' * ($Header[2].Length + 2)))
    )
    $table += @($rows | ForEach-Object { '| {0} | {1} | {2} |' -f $_[0].PadRight($first), $_[1].PadRight($second), $_[2] })

    $updated = [System.Collections.Generic.List[string]]::new()
    $updated.AddRange($lines.GetRange(0, $start))
    $updated.AddRange([string[]]($paragraph -split "`n"))
    $updated.AddRange($lines.GetRange($end, $tableStart - $end))
    $updated.AddRange([string[]]$table)
    $updated.AddRange($lines.GetRange($tableEnd, $lines.Count - $tableEnd))

    $result = $updated -join $newline
    if ($result -ne $text) {
        [System.IO.File]::WriteAllText($File, $result, [System.Text.UTF8Encoding]::new($false))
        Write-Host ('Updated the FAQ in {0}.' -f (Split-Path $File -Leaf))
    }
    else {
        Write-Host ('The FAQ in {0} already shows this result.' -f (Split-Path $File -Leaf))
    }
}

# ------------------------------- The key -------------------------------

if ($ForgetKey) {
    if (Test-Path -LiteralPath $keyFile) {
        Remove-Item -LiteralPath $keyFile -Force -Confirm:$false
        Write-Host 'The saved VirusTotal API key was deleted.'
    }
    else {
        Write-Host 'There was no saved VirusTotal API key.'
    }

    return
}

if ($SetKey) {
    $typed = Read-Host -AsSecureString -Prompt 'VirusTotal API key (it is not shown as you type or paste it)'
    $script:key = [System.Net.NetworkCredential]::new('', $typed).Password.Trim()
    if (-not $script:key) {
        throw 'No key was given; nothing was saved.'
    }

    # Looking up the empty file, which VirusTotal has, tells whether the key is taken.
    $null = Invoke-VirusTotal -Method GET -Uri "$api/files/e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"
    New-Item -ItemType Directory -Force (Split-Path $keyFile) | Out-Null
    ConvertTo-SecureString -String $script:key -AsPlainText -Force | ConvertFrom-SecureString | Set-Content -LiteralPath $keyFile -Encoding ascii
    Write-Host ('VirusTotal took the key. It is saved, encrypted for this Windows user, in {0}.' -f $keyFile)
    return
}

# ------------------------------- The files -------------------------------

$release = -not $Path
if ($release) {
    [xml]$properties = Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw
    $groups = $properties.Project.PropertyGroup
    $appName = ($groups | ForEach-Object { $_.AppName } | Where-Object { $_ } | Select-Object -First 1).Trim()
    if (-not $Version) {
        $Version = ($groups | ForEach-Object { $_.AppVersion } | Where-Object { $_ } | Select-Object -First 1).Trim()
    }

    $package = Join-Path $root ('artifacts\release\{0}-{1}-win-x64.zip' -f $appName, $Version)
    $saved = Join-Path $root ('artifacts\release\virustotal-{0}.json' -f $Version)
}
elseif ($UpdateReadme -or $FromSaved) {
    throw '-UpdateReadme and -FromSaved are for a release package, not for files given with -Path.'
}

if ($FromSaved) {
    if (-not (Test-Path -LiteralPath $saved)) {
        throw ('There is no saved result for version {0}: scan it first.' -f $Version)
    }

    $loaded = Get-Content -LiteralPath $saved -Raw | ConvertFrom-Json
    $summaries = @($loaded | ForEach-Object { $_ })
}
else {
    if ($release) {
        if (-not (Test-Path -LiteralPath $package)) {
            throw ('There is no package of version {0} ({1}). Make it with .\publish.ps1 first.' -f $Version, $package)
        }

        # The executable is taken out of the package itself: what is scanned is what people get.
        $folder = Join-Path $root ('artifacts\virustotal\{0}' -f $Version)
        New-Item -ItemType Directory -Force $folder | Out-Null
        $executable = Join-Path $folder ('{0}.exe' -f $appName)
        $zip = [System.IO.Compression.ZipFile]::OpenRead($package)
        try {
            $entry = $zip.GetEntry(('{0}.exe' -f $appName))
            if (-not $entry) {
                throw ('{0}.exe is not in {1}.' -f $appName, $package)
            }

            [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $executable, $true)
        }
        finally {
            $zip.Dispose()
        }

        $files = @($package, $executable)
    }
    else {
        $files = @($Path | ForEach-Object { (Resolve-Path -LiteralPath $_).Path })
    }

    $script:key = Get-ApiKey

    $items = @(foreach ($file in $files) {
        [pscustomobject]@{
            Path       = $file
            Name       = Split-Path $file -Leaf
            Hash       = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
            AnalysisId = $null
            Summary    = $null
        }
    })

    # Every file first, so that the engines work on all of them at once.
    foreach ($item in $items) {
        Write-Host ('{0}  {1}' -f $item.Name, $item.Hash)
        $report = Invoke-VirusTotal -Method GET -Uri ('{0}/files/{1}' -f $api, $item.Hash)
        $known = $null -ne $report
        if ($known -and -not $Rescan) {
            $attributes = $report.data.attributes
            if ($attributes.last_analysis_date) {
                Write-Host '  VirusTotal already has it: reading its last analysis.'
                $item.Summary = New-Summary $item.Name $item.Hash $attributes.last_analysis_date $attributes.last_analysis_stats $attributes.last_analysis_results
            }
            else {
                Write-Host '  VirusTotal has it and is still analysing it.'
            }
        }
        elseif ($known) {
            Write-Host '  Asking for a fresh analysis.'
            $item.AnalysisId = (Invoke-VirusTotal -Method POST -Uri ('{0}/files/{1}/analyse' -f $api, $item.Hash)).data.id
        }
        else {
            $size = (Get-Item -LiteralPath $item.Path).Length
            $target = '{0}/files' -f $api
            if ($size -gt 32MB) {
                # Larger files go to an address of their own, good for one upload.
                $target = (Invoke-VirusTotal -Method GET -Uri ('{0}/files/upload_url' -f $api)).data
            }

            Write-Host ('  Uploading it ({0:N1} MB)...' -f ($size / 1MB))
            $item.AnalysisId = (Invoke-VirusTotal -Method POST -Uri $target -File $item.Path).data.id
        }
    }

    $deadline = [DateTime]::UtcNow.AddMinutes(30)
    while (($pending = @($items | Where-Object { -not $_.Summary })).Count -gt 0) {
        if ([DateTime]::UtcNow -gt $deadline) {
            throw 'VirusTotal has not finished after half an hour. Run this again later: it reads the analyses VirusTotal already has.'
        }

        Start-Sleep -Seconds 30
        foreach ($item in $pending) {
            if ($item.AnalysisId) {
                $analysis = (Invoke-VirusTotal -Method GET -Uri ('{0}/analyses/{1}' -f $api, $item.AnalysisId)).data.attributes
                if ($analysis.status -eq 'completed') {
                    $item.Summary = New-Summary $item.Name $item.Hash $analysis.date $analysis.stats $analysis.results
                }
                else {
                    $count = if ($analysis.results) { @($analysis.results.PSObject.Properties).Count } else { 0 }
                    Write-Host ('  {0}: {1}, {2} engines so far.' -f $item.Name, $analysis.status, $count)
                }
            }
            else {
                $attributes = (Invoke-VirusTotal -Method GET -Uri ('{0}/files/{1}' -f $api, $item.Hash)).data.attributes
                if ($attributes.last_analysis_date) {
                    $item.Summary = New-Summary $item.Name $item.Hash $attributes.last_analysis_date $attributes.last_analysis_stats $attributes.last_analysis_results
                }
                else {
                    Write-Host ('  {0}: still being analysed.' -f $item.Name)
                }
            }
        }
    }

    $summaries = @($items | ForEach-Object { $_.Summary })
    if ($release) {
        ConvertTo-Json -InputObject $summaries -Depth 5 | Set-Content -LiteralPath $saved -Encoding utf8
    }
}

# ------------------------------- The result -------------------------------

Write-Host ''
foreach ($summary in $summaries) {
    $line = '{0}: {1} of {2} engines flagged it ({3}).' -f $summary.File, $summary.Flagged, $summary.Engines, $summary.Date
    $colour = if ($summary.Flagged -gt 0) { 'Red' } else { 'Green' }
    Write-Host $line -ForegroundColor $colour
    foreach ($detection in @($summary.Detections)) {
        if ($detection) {
            Write-Host ('    {0} ({1}): {2}' -f $detection.Engine, $detection.Category, $detection.Result) -ForegroundColor Red
        }
    }

    Write-Host ('    {0}' -f $summary.Report)
}

if (@($summaries | Where-Object { $_.Flagged -gt 0 }).Count -gt 0) {
    Write-Host ''
    Write-Host 'Do not publish it yet. When a detection is a false positive, report it to the maker of that engine (Microsoft takes them at https://www.microsoft.com/en-us/wdsi/filesubmission), and explain it in the FAQ by hand.' -ForegroundColor Yellow
    exit 1
}

if ($UpdateReadme) {
    Write-Host ''
    Update-Faq -File (Join-Path $root 'README.md') -Summaries $summaries `
        -Lead '^Yes\. The package of version ' -Clean 'no engine flagged' `
        -Header 'File', 'Result', 'Report' -Result '{0} of {1} engines'
    Update-Faq -File (Join-Path $root 'README.es.md') -Summaries $summaries `
        -Lead '^S\S{1,2}\. El paquete de la versi\S{1,2}n ' -Clean 'ning\S{1,2}n motor marc' `
        -Header 'Archivo', 'Resultado', 'Informe' -Result '{0} de {1} motores'
    Write-Host 'Commit the READMEs once the release is published.'
}
