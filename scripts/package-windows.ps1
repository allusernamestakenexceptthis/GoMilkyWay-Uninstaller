[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateSet('win-x64', 'win-arm64')]
    [string] $Runtime,

    [ValidatePattern('^[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z]+(?:[.-][0-9A-Za-z]+)*)?$')]
    [string] $Version = '0.1.0',

    [string] $Destination,

    [switch] $WithInstaller,

    [string] $InstallerCompiler
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
if (-not $Destination) {
    $Destination = Join-Path $repo 'artifacts/release'
}
$Destination = (New-Item -ItemType Directory -Path $Destination -Force).FullName
$work = (New-Item -ItemType Directory -Path (Join-Path $Destination ".package-$([Guid]::NewGuid().ToString('N'))")).FullName
$publish = Join-Path $work 'app'
$stem = "gomilkyway-uninstaller-$Version-$Runtime"

try {
    if ($WithInstaller -and -not $InstallerCompiler) {
        $InstallerCompiler = Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6/ISCC.exe'
    }
    if ($WithInstaller -and -not (Test-Path -LiteralPath $InstallerCompiler -PathType Leaf)) {
        throw 'Inno Setup 6 is required for -WithInstaller. Install it or pass -InstallerCompiler with the path to ISCC.exe.'
    }

    dotnet publish (Join-Path $repo 'src/Desktop/Desktop.csproj') -c Release -r $Runtime --self-contained true `
        --artifacts-path (Join-Path $work 'build') --output $publish -p:Version=$Version
    if ($LASTEXITCODE -ne 0) {
        throw "Windows publish failed for $Runtime (exit code $LASTEXITCODE)."
    }

    $executable = Join-Path $publish 'GoMilkyWay.Uninstaller.exe'
    if (-not (Test-Path -LiteralPath $executable -PathType Leaf)) {
        throw 'The published app executable is missing.'
    }

    $dependencies = Get-Content -LiteralPath (Join-Path $publish 'GoMilkyWay.Uninstaller.deps.json') -Raw |
        ConvertFrom-Json -AsHashtable
    $runtimeVersions = @{}
    foreach ($framework in @('NETCore', 'WindowsDesktop')) {
        $prefix = "runtimepack.Microsoft.$framework.App.Runtime.$Runtime/"
        $pack = @($dependencies.libraries.Keys | Where-Object { $_.StartsWith($prefix) })
        if ($pack.Count -ne 1) {
            throw "Could not identify the published $framework runtime pack."
        }
        $runtimeVersions[$framework] = $pack[0].Substring($prefix.Length)
    }

    Copy-Item -LiteralPath (Join-Path $repo 'LICENSE'), (Join-Path $repo 'THIRD-PARTY.md') -Destination $publish
    $licenses = (New-Item -ItemType Directory -Path (Join-Path $publish 'licenses')).FullName
    $notices = @{
        'dotnet-runtime-LICENSE.txt' = "https://raw.githubusercontent.com/dotnet/runtime/v$($runtimeVersions.NETCore)/LICENSE.TXT"
        'dotnet-runtime-THIRD-PARTY-NOTICES.txt' = "https://raw.githubusercontent.com/dotnet/runtime/v$($runtimeVersions.NETCore)/THIRD-PARTY-NOTICES.TXT"
        'wpf-LICENSE.txt' = "https://raw.githubusercontent.com/dotnet/wpf/v$($runtimeVersions.WindowsDesktop)/LICENSE.TXT"
        'wpf-THIRD-PARTY-NOTICES.txt' = "https://raw.githubusercontent.com/dotnet/wpf/v$($runtimeVersions.WindowsDesktop)/THIRD-PARTY-NOTICES.TXT"
        'dotnet-library-license.html' = 'https://dotnet.microsoft.com/dotnet_library_license.htm'
        'windows-sdk-license.rtf' = 'https://aka.ms/WinSDKLicenseURL'
        'cswinrt-LICENSE.txt' = 'https://raw.githubusercontent.com/microsoft/CsWinRT/master/LICENSE'
    }
    foreach ($notice in $notices.GetEnumerator()) {
        $target = Join-Path $licenses $notice.Key
        Invoke-WebRequest -Uri $notice.Value -OutFile $target -TimeoutSec 60
        if ((Get-Item -LiteralPath $target).Length -eq 0) {
            throw "The license file $($notice.Key) is empty."
        }
    }

    $packages = @("$stem.zip")
    if ($WithInstaller) {
        $innoLicense = Join-Path (Split-Path -Parent $InstallerCompiler) 'license.txt'
        Copy-Item -LiteralPath $innoLicense -Destination (Join-Path $licenses 'inno-setup-LICENSE.txt')
        $architecture = if ($Runtime -eq 'win-arm64') { 'arm64' } else { 'x64os' }
        $setupName = "$stem-setup"
        $numericVersion = $Version.Split('-', 2)[0]
        & $InstallerCompiler /Qp "/O$work" "/F$setupName" "/DAppVersion=$Version" "/DNumericVersion=$numericVersion" `
            "/DTargetArchitecture=$architecture" "/DPayloadDir=$publish" (Join-Path $repo 'installer/GoMilkyWay.Uninstaller.iss')
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath (Join-Path $work "$setupName.exe") -PathType Leaf)) {
            throw "Inno Setup could not compile the $Runtime installer (exit code $LASTEXITCODE)."
        }
        $packages += "$setupName.exe"
    }

    $temporaryZip = Join-Path $work "$stem.zip"
    [IO.Compression.ZipFile]::CreateFromDirectory($publish, $temporaryZip)
    foreach ($name in $packages) {
        $package = Join-Path $Destination $name
        Move-Item -LiteralPath (Join-Path $work $name) -Destination $package -Force
        $hash = (Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash.ToLowerInvariant()
        Set-Content -LiteralPath "$package.sha256" -Value "$hash  $name" -Encoding ascii
        Write-Output "Created $package"
    }
}
finally {
    $resolved = (Resolve-Path -LiteralPath $work).Path
    if ([IO.Path]::GetDirectoryName($resolved) -eq $Destination -and
        [IO.Path]::GetFileName($resolved) -match '^\.package-[0-9a-f]{32}$' -and
        -not (Get-Item -LiteralPath $resolved).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
