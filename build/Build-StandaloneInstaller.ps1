#Requires -Version 5.1
<#
.SYNOPSIS
Publish Orbs and build a single, self-contained Windows x64 MSI with Advanced Installer.
.EXAMPLE
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build\Build-StandaloneInstaller.ps1
#>
[CmdletBinding()]
param(
    [string]$Version,
    [string]$OutputDirectory,
    [string]$AdvancedInstallerPath,
    [string]$CertificateThumbprint,
    [string]$TimestampUrl = 'http://timestamp.digicert.com'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path $PSScriptRoot -Parent
[xml]$project = Get-Content (Join-Path $repo 'SWTORCombatParser.csproj') -Raw
if (!$Version) { $Version = $project.SelectSingleNode('/Project/PropertyGroup/VersionPrefix').InnerText }
if ($Version -notmatch '^\d+\.\d+\.0(?:\.[1-9]\d{0,4})?$') { throw 'Use a Windows version such as 2.7.0 or 2.7.0.1.' }
$parsed = [version]$Version
if ($parsed.Major -lt 1 -or $parsed.Major -gt 255 -or $parsed.Minor -gt 255 -or $parsed.Revision -gt 65534 -or $parsed.ToString() -ne $Version) {
    throw 'Use a canonical version with major 1-255, minor 0-255, and optional standalone revision 1-65534.'
}
$platformVersion = $parsed.ToString(3)
$revision = [Math]::Max(0, $parsed.Revision)

if (!$AdvancedInstallerPath) {
    $command = Get-Command AdvancedInstaller.com -ErrorAction SilentlyContinue
    if ($command) { $AdvancedInstallerPath = $command.Source }
    else {
        $candidates = @(Get-ChildItem "${env:ProgramFiles(x86)}\Caphyon\Advanced Installer *\bin\x86\AdvancedInstaller.com" -ErrorAction SilentlyContinue |
            Sort-Object { [version]$_.VersionInfo.FileVersion } -Descending)
        if ($candidates.Count) { $AdvancedInstallerPath = $candidates[0].FullName }
    }
}
if (!$AdvancedInstallerPath -or !(Test-Path -LiteralPath $AdvancedInstallerPath)) {
    throw 'Install Advanced Installer (22.3 or newer), or pass -AdvancedInstallerPath to AdvancedInstaller.com.'
}
if (!(Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'Install a .NET SDK supporting net8.0.' }

$signTool = $null
if ($CertificateThumbprint) {
    $CertificateThumbprint = $CertificateThumbprint -replace '\s', ''
    $certificate = Get-Item "Cert:\CurrentUser\My\$CertificateThumbprint"
    if (!$certificate.HasPrivateKey -or $certificate.NotAfter -le (Get-Date) -or $certificate.NotBefore -gt (Get-Date) -or
        !($certificate.EnhancedKeyUsageList | Where-Object { [string]$_.ObjectId -eq '1.3.6.1.5.5.7.3.3' })) {
        throw 'The certificate must be valid, allow code signing, and have a private key.'
    }
    $signTools = @(Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue |
        Sort-Object { [version]$_.Directory.Parent.Name } -Descending)
    if (!$signTools.Count) { throw 'Install the Windows SDK signing tools.' }
    $signTool = $signTools[0].FullName
}

if (!$OutputDirectory) { $OutputDirectory = Join-Path $repo ".standalone-packages\$Version-$(Get-Date -Format yyyyMMdd-HHmmss)" }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
if ((Test-Path -LiteralPath $OutputDirectory) -and @(Get-ChildItem -LiteralPath $OutputDirectory -Force).Count) {
    throw 'Choose an empty output directory; existing artifacts are never overwritten.'
}
$payload = Join-Path $OutputDirectory 'publish'
$release = Join-Path $OutputDirectory 'release'
New-Item -ItemType Directory -Path $payload, $release -Force | Out-Null
$publishLog = Join-Path $OutputDirectory 'publish.log'
$installerLog = Join-Path $OutputDirectory 'installer.log'
Write-Host "Publishing Orbs $Version for Windows x64 (log: $publishLog)..."
$oldResolver = $env:MSBuildEnableWorkloadResolver
try {
    # This desktop app does not use SDK workloads; avoid querying their installer service.
    $env:MSBuildEnableWorkloadResolver = 'false'
    & dotnet publish (Join-Path $repo 'SWTORCombatParser.csproj') -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=false -p:PublishTrimmed=false -p:DebugType=None -p:DebugSymbols=false `
        "-p:Version=$platformVersion" "-p:OrbsStandaloneRevision=$revision" -o $payload *> $publishLog
    if ($LASTEXITCODE -ne 0) { Get-Content $publishLog -Tail 25 | Write-Host; throw 'dotnet publish failed.' }
}
finally { $env:MSBuildEnableWorkloadResolver = $oldResolver }

# VideoLAN's package copies both CPUs even for a RID-specific publish. Only x64 is used.
$unusedVlc = [IO.Path]::GetFullPath((Join-Path $payload 'libvlc\win-x86'))
if (!$unusedVlc.StartsWith($payload.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Invalid staging path.' }
if (Test-Path -LiteralPath $unusedVlc) { Remove-Item -LiteralPath $unusedVlc -Recurse -Force }
Copy-Item -LiteralPath (Join-Path $repo 'LICENSE') -Destination (Join-Path $payload 'LICENSE.txt')
$required = @('Orbs.exe', 'Orbs.dll', 'Orbs.runtimeconfig.json', 'coreclr.dll', 'hostfxr.dll', 'hostpolicy.dll',
    'libSkiaSharp.dll', 'libHarfBuzzSharp.dll', 'libvlc\win-x64\libvlc.dll', 'libvlc\win-x64\libvlccore.dll',
    'resources\packagedIcons.zip', 'DataStructures\ClassInfos\Classes.json')
foreach ($file in $required) { if (!(Test-Path -LiteralPath (Join-Path $payload $file))) { throw "Missing published dependency: $file" } }
$runtime = Get-Content (Join-Path $payload 'Orbs.runtimeconfig.json') -Raw | ConvertFrom-Json
if (!$runtime.runtimeOptions.PSObject.Properties['includedFrameworks']) { throw 'The .NET runtime must be bundled.' }
if ([Reflection.AssemblyName]::GetAssemblyName((Join-Path $payload 'Orbs.dll')).Version.ToString() -ne "$platformVersion.$revision") {
    throw 'Published app version differs from installer version.'
}

function Sign-Artifact([string]$Path) {
    & $signTool sign /fd SHA256 /sha1 $CertificateThumbprint /tr $TimestampUrl /td SHA256 $Path >> $installerLog 2>&1
    if ($LASTEXITCODE -ne 0) { throw "Signing failed: $Path" }
    & $signTool verify /pa $Path >> $installerLog 2>&1
    if ($LASTEXITCODE -ne 0) { throw "Signature verification failed: $Path" }
}
if ($signTool) { Sign-Artifact (Join-Path $payload 'Orbs.exe') }

$aip = Join-Path $OutputDirectory 'OrbsStandalone.aip'
Copy-Item -LiteralPath (Join-Path $repo 'Installer Project\OrbsStandalone.aip') -Destination $aip
# Stable per-version identity prevents duplicate installations of a rebuilt version.
# Upgrades to a NEW version receive a different ProductCode and the same UpgradeCode.
$sha = [Security.Cryptography.SHA256]::Create()
try { $identity = $sha.ComputeHash([Text.Encoding]::UTF8.GetBytes("Orbs:80800124-4453-4786-91FB-F71AA5158404:win-x64:$Version")) }
finally { $sha.Dispose() }
$productCode = ([guid]::new([byte[]]$identity[0..15])).ToString('B').ToUpperInvariant()
$icon = Join-Path $repo 'OrbsIcon.ico'
$assetName = "Orbs-$Version-windows-x64.msi"
$commands = @(
    ';aic', "SetVersion $Version", "SetProductCode -langid 1033 -guid $productCode",
    "SetOutputLocation -buildname DefaultBuild -path `"$release`"",
    "SetPackageName $assetName", "SetIcon -icon `"$icon`"",
    "AddFolder APPDIR `"$payload`" -install_in_parent_folder",
    # AddFolder retains a logical 'publish' folder even though its contents install in APPDIR.
    "NewShortcut -name Orbs -dir SHORTCUTDIR -target APPDIR\publish\Orbs.exe -wkdir APPDIR -icon `"$icon`"",
    "NewShortcut -name Orbs -dir DesktopFolder -target APPDIR\publish\Orbs.exe -wkdir APPDIR -icon `"$icon`"", 'Save', 'Rebuild'
)
$commandFile = Join-Path $OutputDirectory 'build.aic'
$commands | Set-Content -LiteralPath $commandFile -Encoding UTF8
Write-Host "Building Advanced Installer MSI (log: $installerLog)..."
& $AdvancedInstallerPath /execute $aip $commandFile >> $installerLog 2>&1
if ($LASTEXITCODE -ne 0) { Get-Content $installerLog -Tail 30 | Write-Host; throw 'Advanced Installer failed.' }
$msi = Join-Path $release $assetName
if (!(Test-Path -LiteralPath $msi)) { throw 'Advanced Installer did not generate the MSI.' }
if (Select-String -LiteralPath $installerLog -Pattern '(?i)trial|evaluation|unlicensed') { throw 'Do not distribute a trial installer. Check installer.log.' }
if ($signTool) { Sign-Artifact $msi }

$verification = & (Join-Path $PSScriptRoot 'Test-StandaloneInstaller.ps1') -PackagePath $msi -PublishDirectory $payload -Version $Version
$hash = (Get-FileHash -LiteralPath $msi -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  $assetName" | Set-Content -LiteralPath (Join-Path $release "$assetName.sha256") -Encoding ASCII
$verification | Add-Member NoteProperty SHA256 $hash
$verification | Add-Member NoteProperty SignatureStatus ([string](Get-AuthenticodeSignature -LiteralPath $msi).Status)
$verification | Add-Member NoteProperty AdvancedInstallerVersion ((Get-Item -LiteralPath $AdvancedInstallerPath).VersionInfo.FileVersion)
$verification | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $OutputDirectory 'verification.json') -Encoding UTF8
Write-Host "Installer: $msi"
Write-Host "SHA256: $hash"
Write-Host "Signature: $($verification.SignatureStatus)"
Write-Host 'Upload the two files in release to GitHub Releases. See STANDALONE-INSTALLER.txt for testing and the website link.'
