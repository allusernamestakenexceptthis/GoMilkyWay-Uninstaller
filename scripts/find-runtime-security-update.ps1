[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $PortableZip,
    [Parameter(Mandatory)]
    [string] $ReleaseMetadata
)

$ErrorActionPreference = 'Stop'
$zip = [IO.Compression.ZipFile]::OpenRead($PortableZip)
try {
    $entry = $zip.GetEntry('GoMilkyWay.Uninstaller.deps.json')
    if (-not $entry -or $entry.Length -gt 4MB) {
        throw 'The published portable ZIP is missing a valid dependency manifest.'
    }
    $reader = [IO.StreamReader]::new($entry.Open())
    try {
        $dependencies = $reader.ReadToEnd() | ConvertFrom-Json -AsHashtable
    }
    finally {
        $reader.Dispose()
    }
}
finally {
    $zip.Dispose()
}

$shippedVersions = @(foreach ($framework in @('NETCore', 'WindowsDesktop')) {
    $prefix = "runtimepack.Microsoft.$framework.App.Runtime.win-x64/"
    $library = @($dependencies.libraries.Keys | Where-Object { $_.StartsWith($prefix) })
    if ($library.Count -ne 1) {
        throw "Could not identify the shipped $framework runtime."
    }
    [version] $library[0].Substring($prefix.Length)
})
if ($shippedVersions.Where({ $_.Major -ne 10 -or $_.Minor -ne 0 -or $_.Revision -ne -1 })) {
    throw 'The shipped app uses a different .NET release channel. Review the security workflow manually.'
}

$metadata = Get-Content -LiteralPath $ReleaseMetadata -Raw | ConvertFrom-Json
if ($metadata.'channel-version' -ne '10.0') {
    throw 'Expected Microsoft release metadata for .NET 10.0.'
}
$securityRelease = $metadata.releases |
    Where-Object { $_.security -eq $true -and $_.'release-version' -match '^10\.0\.[0-9]+$' } |
    Sort-Object { [version] $_.runtime.version } -Descending |
    Select-Object -First 1
if ($null -eq $securityRelease) {
    throw 'No security releases were found in the Microsoft release metadata.'
}
$latest = [version] $securityRelease.runtime.version
if ($latest.ToString() -ne $securityRelease.'release-version' -or
    $latest.ToString() -ne $securityRelease.windowsdesktop.version) {
    throw 'Review the .NET and Windows Desktop security patch versions manually.'
}
if ($shippedVersions.Where({ $_ -lt $latest })) {
    if ($shippedVersions.Where({ $_ -gt $latest })) {
        throw 'The security candidate would downgrade a shipped runtime pack. Review it manually.'
    }
    $latest.ToString()
}
