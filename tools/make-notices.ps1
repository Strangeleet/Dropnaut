<#
.SYNOPSIS
    Writes THIRD-PARTY-NOTICES.txt: the licenses of everything the published app is built with.

.DESCRIPTION
    The packages and their versions come from the build itself (project.assets.json) and the
    license texts from the packages as they were downloaded, so the file cannot fall behind the
    code. A package that has no entry below stops the script: a new dependency has to be given
    its notice before a release can be made.

.PARAMETER Output
    The file to write.

.PARAMETER Assets
    The build's package manifest. Defaults to the app project's.
#>
param(
    [Parameter(Mandatory)]
    [string]$Output,
    [string]$Assets = (Join-Path $PSScriptRoot '..\artifacts\obj\Dropnaut.App\project.assets.json')
)

$ErrorActionPreference = 'Stop'

# What the app is built with. A package belongs to the first entry whose Match fits its name.
#   Copyright  the line to print; when absent it is taken from the package named in From.
#   Text       a text kept in tools\notices, printed after the copyright line.
#   Files      files copied as they are from a package: @{ From = <package>; Path = <file> }.
#   Unversioned  the part has a version of its own, which is not the package's: none is printed.
$components = @(
    @{
        Name = '.NET runtime and libraries'
        Match = '^(Microsoft\.DotNet\.ILCompiler|runtime\..+\.Microsoft\.DotNet\.ILCompiler|Microsoft\.NET\.ILLink\.Tasks|System\..+)$'
        From = 'Microsoft.DotNet.ILCompiler'
        Url = 'https://github.com/dotnet/runtime'
        License = 'MIT License'
        Copyright = 'Copyright (c) .NET Foundation and Contributors'
        Text = 'MIT.txt'
        Files = @(@{ From = 'Microsoft.DotNet.ILCompiler'; Path = 'THIRD-PARTY-NOTICES.TXT' })
    },
    @{
        Name = 'ANGLE'
        Match = '^Avalonia\.Angle\.Windows\.Natives$'
        From = 'Avalonia.Angle.Windows.Natives'
        Url = 'https://chromium.googlesource.com/angle/angle'
        License = 'BSD 3-Clause License'
        Files = @(@{ From = 'Avalonia.Angle.Windows.Natives'; Path = 'LICENSE' })
    },
    @{
        Name = 'Inter typeface'
        Match = '^Avalonia\.Fonts\.Inter$'
        From = 'Avalonia.Fonts.Inter'
        Url = 'https://github.com/rsms/inter'
        License = 'SIL Open Font License 1.1'
        Unversioned = $true
        Note = 'The typeface is carried by the Avalonia.Fonts.Inter package, whose own code is part of Avalonia.'
        Copyright = ''
        Text = 'Inter-OFL.txt'
    },
    @{
        Name = 'Avalonia'
        Match = '^Avalonia(\..+)?$'
        From = 'Avalonia'
        Url = 'https://github.com/AvaloniaUI/Avalonia'
        License = 'MIT License'
        Text = 'MIT.txt'
    },
    @{
        Name = 'SkiaSharp, with Skia and the libraries inside it'
        Match = '^SkiaSharp(\..+)?$'
        From = 'SkiaSharp'
        Url = 'https://github.com/mono/SkiaSharp'
        License = 'MIT License (SkiaSharp); BSD 3-Clause License (Skia); others as listed'
        Files = @(
            @{ From = 'SkiaSharp'; Path = 'LICENSE.txt' },
            @{ From = 'SkiaSharp.NativeAssets.Win32'; Path = 'THIRD-PARTY-NOTICES.txt' }
        )
    },
    @{
        Name = 'HarfBuzzSharp, with HarfBuzz'
        Match = '^HarfBuzzSharp(\..+)?$'
        From = 'HarfBuzzSharp'
        Url = 'https://github.com/mono/SkiaSharp'
        License = 'MIT License (HarfBuzzSharp); HarfBuzz under its own license, as listed'
        Files = @(
            @{ From = 'HarfBuzzSharp'; Path = 'LICENSE.txt' },
            @{ From = 'HarfBuzzSharp.NativeAssets.Win32'; Path = 'THIRD-PARTY-NOTICES.txt' }
        )
    },
    @{
        Name = 'CommunityToolkit.Mvvm'
        Match = '^CommunityToolkit\.Mvvm$'
        From = 'CommunityToolkit.Mvvm'
        Url = 'https://github.com/CommunityToolkit/dotnet'
        License = 'MIT License'
        Files = @(
            @{ From = 'CommunityToolkit.Mvvm'; Path = 'License.md' },
            @{ From = 'CommunityToolkit.Mvvm'; Path = 'ThirdPartyNotices.txt' }
        )
    },
    @{
        Name = 'MicroCom'
        Match = '^MicroCom\.Runtime$'
        From = 'MicroCom.Runtime'
        Url = 'https://github.com/kekekeks/MicroCom'
        License = 'MIT License'
        Text = 'MIT.txt'
    },
    @{
        Name = 'Tmds.DBus'
        Match = '^Tmds\.DBus\.Protocol$'
        From = 'Tmds.DBus.Protocol'
        Url = 'https://github.com/tmds/Tmds.DBus'
        License = 'MIT License'
        Text = 'MIT.txt'
    }
)

if (-not (Test-Path $Assets)) {
    throw "The build's package manifest was not found at '$Assets'. Build or publish the app first."
}

$manifest = Get-Content -Raw -Path $Assets | ConvertFrom-Json
$folders = @($manifest.packageFolders.PSObject.Properties.Name)

# Package name -> version and folder, for every package the build used.
$packages = @{}
foreach ($entry in $manifest.libraries.PSObject.Properties) {
    if ($entry.Value.type -ne 'package') {
        continue
    }

    $name, $version = $entry.Name -split '/', 2
    $folder = $folders | ForEach-Object { Join-Path $_ $entry.Value.path } | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $folder) {
        throw "Package '$($entry.Name)' is not in any package folder."
    }

    $packages[$name] = @{ Version = $version; Folder = $folder }
}

# Every package has to belong somewhere.
$members = @{}
foreach ($name in ($packages.Keys | Sort-Object)) {
    $owner = $components | Where-Object { $name -match $_.Match } | Select-Object -First 1
    if (-not $owner) {
        throw "Package '$name' has no notice. Add it to tools\make-notices.ps1 before releasing."
    }

    if (-not $members.ContainsKey($owner.Name)) {
        $members[$owner.Name] = [System.Collections.Generic.List[string]]::new()
    }

    $members[$owner.Name].Add("$name $($packages[$name].Version)")
}

function Read-NoticeText([string]$path) {
    # Read-NoticeText: the text of a file, without a byte order mark or trailing blank lines.
    return [System.IO.File]::ReadAllText($path).TrimStart([char]0xFEFF).TrimEnd()
}

function Get-PackageCopyright([string]$package) {
    $nuspec = Get-ChildItem -Path $packages[$package].Folder -Filter '*.nuspec' | Select-Object -First 1
    $copyright = ([xml](Get-Content -Raw -Path $nuspec.FullName)).package.metadata.copyright
    if ([string]::IsNullOrWhiteSpace($copyright)) {
        throw "Package '$package' does not state its copyright."
    }

    $copyright = $copyright.Trim()
    if ($copyright -notmatch 'copyright|\(c\)|©') {
        $copyright = "Copyright (c) $copyright"
    }

    return $copyright
}

function Get-Title($component) {
    if ($component.Unversioned) {
        return $component.Name
    }

    return "$($component.Name) $($packages[$component.From].Version)"
}

$used = @($components | Where-Object { $members.ContainsKey($_.Name) })
$rule = '=' * 80
$lines = [System.Collections.Generic.List[string]]::new()
$lines.Add('THIRD-PARTY NOTICES')
$lines.Add('')
$lines.Add('Dropnaut is built with the software listed below. Each part remains under its own')
$lines.Add('license, reproduced here as its authors publish it.')
$lines.Add('')
for ($index = 0; $index -lt $used.Count; $index++) {
    $component = $used[$index]
    $lines.Add(('{0,3}. {1} - {2}' -f ($index + 1), (Get-Title $component), $component.License))
}

$printed = @{}
for ($index = 0; $index -lt $used.Count; $index++) {
    $component = $used[$index]
    $lines.Add('')
    $lines.Add('')
    $lines.Add($rule)
    $lines.Add(('{0}. {1}' -f ($index + 1), (Get-Title $component)))
    $lines.Add($component.Url)
    $lines.Add("License: $($component.License)")
    $lines.Add("Packages: $($members[$component.Name] -join ', ')")
    if ($component.Note) {
        $lines.Add($component.Note)
    }

    $lines.Add($rule)

    if ($component.Text) {
        $lines.Add('')
        $copyright = if ($component.ContainsKey('Copyright')) { $component.Copyright } else { Get-PackageCopyright $component.From }
        if ($copyright) {
            $lines.Add($copyright)
            $lines.Add('')
        }

        $lines.Add((Read-NoticeText (Join-Path $PSScriptRoot "notices\$($component.Text)")))
    }

    foreach ($file in @($component.Files)) {
        if (-not $file) {
            continue
        }

        if (-not $packages.ContainsKey($file.From)) {
            throw "Package '$($file.From)', which carries a notice for '$($component.Name)', is not part of the build."
        }

        $path = Join-Path $packages[$file.From].Folder $file.Path
        if (-not (Test-Path $path)) {
            throw "'$($file.Path)' is missing from package '$($file.From)'."
        }

        $label = "$($file.Path), as distributed with $($file.From) $($packages[$file.From].Version)"
        $text = Read-NoticeText $path
        $sha = [System.Security.Cryptography.SHA256]::Create()
        $hash = [System.BitConverter]::ToString($sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($text)))
        $sha.Dispose()
        $lines.Add('')
        if ($printed.ContainsKey($hash)) {
            # Some packages carry the very same notices; once is enough.
            $lines.Add("--- ${label}: identical to the copy printed above under ""$($printed[$hash])"" ---")
            continue
        }

        $printed[$hash] = $component.Name
        $lines.Add("--- $label ---")
        $lines.Add('')
        $lines.Add($text)
    }
}

$content = (($lines -join "`n") -replace "`r`n", "`n" -replace "`r", "`n" -replace "`n", "`r`n") + "`r`n"
[System.IO.File]::WriteAllText($Output, $content, [System.Text.UTF8Encoding]::new($false))
Write-Host ("Third-party notices: {0} ({1} parts, {2:N0} KB)" -f $Output, $used.Count, ((Get-Item $Output).Length / 1KB))
