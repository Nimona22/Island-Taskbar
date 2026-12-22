[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',

    [switch]$Unregister
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$packageName = 'IslandTaskbar.External'
$publisher = 'CN=IslandTaskbarDev'
$applicationId = 'IslandTaskbar'
$tempRoot = Join-Path ([IO.Path]::GetTempPath()) 'IslandTaskbar.SparsePkg'
$statePath = Join-Path $tempRoot 'state.json'
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$binDir = Join-Path $repoRoot "src\IslandTaskbar\bin\x64\$Configuration\net10.0-windows10.0.26100.0"
$manifestPath = Join-Path $PSScriptRoot 'AppxManifest.xml'
$logoPath = Join-Path $PSScriptRoot 'Assets\StoreLogo.png'

if ([IO.Path]::GetFullPath($tempRoot).StartsWith($repoRoot.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'TEMP must be outside the repository; package and certificate artifacts may not be generated in the checkout.'
}
if (Get-Process -Name IslandTaskbar -ErrorAction SilentlyContinue) {
    throw 'Close IslandTaskbar before changing sparse-package registration.'
}

function Test-IsAdministrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = [Security.Principal.WindowsPrincipal]::new($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Invoke-ElevatedPowerShell([string]$Command, [string]$FailureMessage) {
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($Command))
    try {
        $process = Start-Process -FilePath 'powershell.exe' `
            -Verb RunAs `
            -WindowStyle Hidden `
            -ArgumentList @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-EncodedCommand', $encoded) `
            -PassThru -Wait -ErrorAction Stop
    }
    catch {
        throw "$FailureMessage Elevation was cancelled or failed: $($_.Exception.Message)"
    }

    if ($process.ExitCode -ne 0) {
        throw "$FailureMessage Elevated helper exited with code $($process.ExitCode)."
    }
}

function Get-DevPackages {
    @(Get-AppxPackage -Name $packageName -ErrorAction SilentlyContinue |
        Where-Object { $_.Publisher -eq $publisher })
}

function Remove-DevPackages {
    foreach ($package in Get-DevPackages) {
        Write-Host "Removing registered package $($package.PackageFullName)..."
        Remove-AppxPackage -Package $package.PackageFullName -ErrorAction Stop
    }
}

function Get-SavedThumbprint {
    if (-not (Test-Path -LiteralPath $statePath)) {
        return $null
    }

    try {
        $state = Get-Content -Raw -LiteralPath $statePath | ConvertFrom-Json
        if ($null -ne $state -and $state.PSObject.Properties.Name -contains 'Thumbprint') {
            return [string]$state.Thumbprint
        }
    }
    catch {
        Write-Warning "Ignoring unreadable sparse-package state at $statePath."
    }

    return $null
}

function Remove-UserDevCertificates([string]$thumbprint) {
    if (-not $thumbprint) { return }
    $stores = @(
        'Cert:\CurrentUser\My'
    )

    foreach ($store in $stores) {
        if (-not (Test-Path -LiteralPath $store)) {
            continue
        }

        $certificates = @(Get-ChildItem -LiteralPath $store -ErrorAction SilentlyContinue | Where-Object {
            $_.Thumbprint -eq $thumbprint -and $_.Subject -eq $publisher
        })

        foreach ($certificate in $certificates) {
            Remove-Item -LiteralPath $certificate.PSPath -DeleteKey -Force -ErrorAction Stop
        }
    }
}

function Add-MachineTrustedCertificate([string]$cerPath) {
    if (Test-IsAdministrator) {
        Import-Certificate -FilePath $cerPath -CertStoreLocation 'Cert:\LocalMachine\TrustedPeople' | Out-Null
        return
    }

    $escapedCer = $cerPath.Replace("'", "''")
    $command = "`$ErrorActionPreference = 'Stop'; Import-Certificate -FilePath '$escapedCer' -CertStoreLocation 'Cert:\LocalMachine\TrustedPeople' | Out-Null"
    Invoke-ElevatedPowerShell -Command $command -FailureMessage 'Could not trust the development signing certificate in Cert:\LocalMachine\TrustedPeople.'
}

function Remove-MachineTrustedCertificates([string]$thumbprint) {
    if (-not $thumbprint) { return }
    if ($thumbprint -notmatch '^[0-9A-Fa-f]{40}$') { throw 'Invalid saved certificate thumbprint.' }
    $matching = @(Get-ChildItem -LiteralPath 'Cert:\LocalMachine\TrustedPeople' -ErrorAction SilentlyContinue | Where-Object {
        $_.Thumbprint -eq $thumbprint -and $_.Subject -eq $publisher
    })
    if ($matching.Count -eq 0) {
        return
    }

    if (Test-IsAdministrator) {
        foreach ($certificate in $matching) {
            Remove-Item -LiteralPath $certificate.PSPath -Force
        }
        return
    }

    $command = "`$ErrorActionPreference = 'Stop'; Remove-Item -LiteralPath 'Cert:\LocalMachine\TrustedPeople\$thumbprint' -Force"
    Invoke-ElevatedPowerShell -Command $command -FailureMessage 'Could not remove the development signing certificate from Cert:\LocalMachine\TrustedPeople.'
}

function Get-WindowsSdkTool([string]$toolName) {
    $command = Get-Command $toolName -ErrorAction SilentlyContinue
    if ($null -ne $command) {
        return $command.Source
    }

    $programFilesX86 = [Environment]::GetEnvironmentVariable('ProgramFiles(x86)')
    $kitsBin = Join-Path $programFilesX86 'Windows Kits\10\bin'
    if (-not (Test-Path -LiteralPath $kitsBin)) {
        throw "Windows SDK bin directory was not found at $kitsBin. Install the Windows 10/11 SDK."
    }

    $versions = Get-ChildItem -LiteralPath $kitsBin -Directory |
        Where-Object { $_.Name -match '^\d+\.\d+\.\d+\.\d+$' } |
        Sort-Object { [version]$_.Name } -Descending

    foreach ($version in $versions) {
        $candidate = Join-Path $version.FullName "x64\$toolName"
        if (Test-Path -LiteralPath $candidate) {
            return $candidate
        }
    }

    throw "Could not find x64 $toolName in the installed Windows SDK under $kitsBin."
}

function Remove-TempRoot {
    if (-not (Test-Path -LiteralPath $tempRoot)) {
        return
    }

    $resolved = (Resolve-Path -LiteralPath $tempRoot).Path
    $tempBase = [IO.Path]::GetTempPath().TrimEnd('\')
    if (-not $resolved.StartsWith($tempBase + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to remove unexpected path '$resolved'."
    }

    Remove-Item -LiteralPath $resolved -Recurse -Force
}

if ($Unregister) {
    Remove-DevPackages
    $savedThumbprint = Get-SavedThumbprint
    Remove-UserDevCertificates $savedThumbprint
    Remove-MachineTrustedCertificates $savedThumbprint
    Remove-TempRoot
    Write-Host "Unregistered $packageName and removed development signing state."
    Write-Host 'The unpackaged build remains untouched; launch it normally to restore the RequiresPackageIdentity baseline.'
    exit 0
}

if (-not (Test-Path -LiteralPath $manifestPath)) {
    throw "Package manifest is missing: $manifestPath"
}

if (-not (Test-Path -LiteralPath $logoPath)) {
    throw "Package logo is missing: $logoPath"
}

$exePath = Join-Path $binDir 'IslandTaskbar.exe'
if (-not (Test-Path -LiteralPath $exePath)) {
    throw "IslandTaskbar.exe was not found at $exePath. Build the $Configuration|x64 configuration first."
}

$makeAppx = Get-WindowsSdkTool 'makeappx.exe'
$signTool = Get-WindowsSdkTool 'signtool.exe'

Remove-DevPackages
$oldThumbprint = Get-SavedThumbprint
Remove-UserDevCertificates $oldThumbprint
Remove-MachineTrustedCertificates $oldThumbprint
Remove-TempRoot

$stageDir = Join-Path $tempRoot 'stage'
$stageAssets = Join-Path $stageDir 'Assets'
$msixPath = Join-Path $tempRoot 'IslandTaskbar.External.msix'
$cerPath = Join-Path $tempRoot 'IslandTaskbarDev.cer'
$certificate = $null
$packageRegistered = $false
$machineCertificateAdded = $false

try {
    New-Item -ItemType Directory -Path $stageAssets -Force | Out-Null
    Copy-Item -LiteralPath $manifestPath -Destination (Join-Path $stageDir 'AppxManifest.xml') -Force
    Copy-Item -LiteralPath $logoPath -Destination (Join-Path $stageAssets 'StoreLogo.png') -Force

    Write-Host "Packing sparse package from $stageDir..."
    # /nv is required for sparse packages: Executable resolves from -ExternalLocation, not the MSIX payload.
    & $makeAppx pack /d $stageDir /p $msixPath /o /nv
    if ($LASTEXITCODE -ne 0) {
        throw "makeappx.exe failed with exit code $LASTEXITCODE."
    }

    $certificate = New-SelfSignedCertificate `
        -Type Custom `
        -Subject $publisher `
        -FriendlyName 'IslandTaskbar dev sparse package' `
        -KeyUsage DigitalSignature `
        -KeyExportPolicy NonExportable `
        -CertStoreLocation 'Cert:\CurrentUser\My' `
        -TextExtension @('2.5.29.19={text}', '2.5.29.37={text}1.3.6.1.5.5.7.3.3') `
        -NotAfter (Get-Date).AddDays(14)

    if ($certificate.Subject -ne $publisher) {
        throw "Generated certificate subject '$($certificate.Subject)' does not match '$publisher'."
    }

    $basicConstraints = $certificate.Extensions |
        Where-Object { $_.Oid.Value -eq '2.5.29.19' } |
        Select-Object -First 1
    if (-not ($basicConstraints -is [System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]) -or
        $basicConstraints.CertificateAuthority) {
        throw 'Generated development certificate must be an end-entity code-signing certificate.'
    }

    $enhancedKeyUsage = $certificate.Extensions |
        Where-Object { $_.Oid.Value -eq '2.5.29.37' } |
        Select-Object -First 1
    $hasCodeSigningUsage = $false
    if ($enhancedKeyUsage -is [System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]) {
        $hasCodeSigningUsage = @($enhancedKeyUsage.EnhancedKeyUsages | Where-Object {
            $_.Value -eq '1.3.6.1.5.5.7.3.3'
        }).Count -gt 0
    }
    if (-not $hasCodeSigningUsage) {
        throw 'Generated certificate does not include the Code Signing enhanced key usage.'
    }

    Export-Certificate -Cert $certificate -FilePath $cerPath -Force | Out-Null
    @{ Thumbprint = $certificate.Thumbprint } | ConvertTo-Json |
        Set-Content -LiteralPath $statePath -Encoding utf8

    Write-Host 'Trusting development signing certificate in Cert:\LocalMachine\TrustedPeople...'
    Add-MachineTrustedCertificate $cerPath
    $machineCertificateAdded = $true

    Write-Host "Signing sparse package with $signTool..."
    & $signTool sign /fd SHA256 /s My /sha1 $certificate.Thumbprint $msixPath
    if ($LASTEXITCODE -ne 0) {
        throw "signtool.exe failed with exit code $LASTEXITCODE."
    }
    & $signTool verify /pa $msixPath
    if ($LASTEXITCODE -ne 0) {
        throw "signtool.exe verification failed with exit code $LASTEXITCODE."
    }

    Write-Host "Registering $packageName with external location $binDir..."
    Add-AppxPackage -Path $msixPath -ExternalLocation $binDir -ErrorAction Stop
    $packageRegistered = $true

    $package = Get-DevPackages | Sort-Object Version -Descending | Select-Object -First 1
    if ($null -eq $package) {
        throw "Registration completed but $packageName was not returned by Get-AppxPackage."
    }

    $state = [ordered]@{
        Configuration = $Configuration
        PackageName = $packageName
        PackageFullName = $package.PackageFullName
        PackageFamilyName = $package.PackageFamilyName
        ApplicationId = $applicationId
        Aumid = "$($package.PackageFamilyName)!$applicationId"
        ExternalLocation = $binDir
        Thumbprint = $certificate.Thumbprint
        GeneratedAt = [DateTimeOffset]::Now.ToString('o')
    }
    $state | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $statePath -Encoding utf8

    Write-Host "Registered $($package.PackageFullName)"
    Write-Host "External location: $binDir"
    Write-Host "AUMID: $($state.Aumid)"
    Write-Host "Development signing certificate: $($certificate.Thumbprint) (trusted in Cert:\LocalMachine\TrustedPeople)"
    Write-Host "Temporary artifacts: $tempRoot"
}
catch {
    if ($packageRegistered) {
        try { Remove-DevPackages } catch { Write-Warning "Could not remove partially registered package: $($_.Exception.Message)" }
    }
    if ($machineCertificateAdded) {
        try { Remove-MachineTrustedCertificates $certificate.Thumbprint } catch { Write-Warning "Could not remove generated machine certificate: $($_.Exception.Message)" }
    }
    if ($null -ne $certificate) {
        try { Remove-UserDevCertificates $certificate.Thumbprint } catch { Write-Warning "Could not remove generated user certificate: $($_.Exception.Message)" }
    }
    throw
}
finally {
    if ($null -ne $certificate) {
        Remove-UserDevCertificates $certificate.Thumbprint
    }
}
