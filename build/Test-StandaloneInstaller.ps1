#Requires -Version 5.1
<# Verify the built MSI database against the complete published payload without installing it. #>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PackagePath,
    [Parameter(Mandatory)][string]$PublishDirectory,
    [Parameter(Mandatory)][string]$Version
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$PackagePath = (Resolve-Path -LiteralPath $PackagePath).Path
$PublishDirectory = (Resolve-Path -LiteralPath $PublishDirectory).Path.TrimEnd('\')
$installer = New-Object -ComObject WindowsInstaller.Installer
$database = $installer.OpenDatabase($PackagePath, 0)
function Read-MsiTable([string]$Query, [string[]]$Columns) {
    $view = $database.OpenView($Query)
    try {
        [void]$view.Execute()
        while ($record = $view.Fetch()) {
            try {
                $row = @{}
                for ($i = 0; $i -lt $Columns.Count; $i++) { $row[$Columns[$i]] = $record.StringData($i + 1) }
                [pscustomobject]$row
            }
            finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($record) }
        }
    }
    finally { [void]$view.Close(); [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($view) }
}
try {
    $properties = @{}
    Read-MsiTable 'SELECT `Property`, `Value` FROM `Property`' @('Name', 'Value') | ForEach-Object { $properties[$_.Name] = $_.Value }
    if ($properties.ProductVersion -ne $Version -or $properties.UpgradeCode -ne '{80800124-4453-4786-91FB-F71AA5158404}' -or $properties.ALLUSERS -ne '1') {
        throw 'MSI version, upgrade identity, or installation scope is incorrect.'
    }
    $summary = $database.SummaryInformation(0)
    try { if ($summary.Property(7) -notlike 'x64;*') { throw 'MSI must target x64.' } }
    finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($summary) }
    $media = @(Read-MsiTable 'SELECT `Cabinet` FROM `Media`' @('Cabinet'))
    $streams = @(Read-MsiTable 'SELECT `Name` FROM `_Streams`' @('Name'))
    if (!$media.Count) { throw 'MSI contains no media.' }
    foreach ($cab in $media) {
        if (!$cab.Cabinet.StartsWith('#') -or $cab.Cabinet.Substring(1) -notin $streams.Name) { throw 'Every cabinet must be embedded in the MSI.' }
    }
    $directories = @{}
    Read-MsiTable 'SELECT `Directory`, `Directory_Parent`, `DefaultDir` FROM `Directory`' @('Id', 'Parent', 'Name') | ForEach-Object { $directories[$_.Id] = $_ }
    function Get-PayloadDirectory([string]$Id) {
        if ($Id -eq 'APPDIR') { return '' }
        if (!$directories.ContainsKey($Id) -or !$directories[$Id].Parent) { throw "Payload is outside APPDIR: $Id" }
        $dir = $directories[$Id]
        $name = ($dir.Name -split ':')[0] -replace '^.*\|', ''
        $parent = Get-PayloadDirectory $dir.Parent
        if ($name -eq '.') { return $parent }
        return "$parent$name\"
    }
    $components = @{}
    Read-MsiTable 'SELECT `Component`, `Directory_` FROM `Component`' @('Id', 'Directory') | ForEach-Object { $components[$_.Id] = $_.Directory }
    $files = @(Read-MsiTable 'SELECT `File`, `Component_`, `FileName`, `FileSize` FROM `File`' @('Id', 'Component', 'Name', 'Size'))
    $actual = @{}
    foreach ($file in $files) {
        $relative = (Get-PayloadDirectory $components[$file.Component]) + ($file.Name -replace '^.*\|', '')
        if ($actual.ContainsKey($relative)) { throw "Duplicate destination: $relative" }
        $actual[$relative] = [long]$file.Size
    }
    $source = @(Get-ChildItem -LiteralPath $PublishDirectory -Recurse -File)
    if ($source.Count -ne $actual.Count) { throw "MSI has $($actual.Count) files; publish has $($source.Count)." }
    $hashes = [ordered]@{}
    foreach ($file in ($source | Sort-Object FullName)) {
        $relative = $file.FullName.Substring($PublishDirectory.Length + 1)
        if (!$actual.ContainsKey($relative) -or $actual[$relative] -ne $file.Length) { throw "Missing or incorrect MSI payload: $relative" }
        $hashes[$relative] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    }
    $shortcuts = @(Read-MsiTable 'SELECT `Directory_`, `Target`, `WkDir` FROM `Shortcut`' @('Directory', 'Target', 'WorkingDirectory'))
    foreach ($destination in @('SHORTCUTDIR', 'DesktopFolder')) {
        if (!@($shortcuts | Where-Object { $_.Directory -eq $destination -and $_.Target -eq '[#Orbs.exe]' -and $_.WorkingDirectory -eq 'APPDIR' }).Count) {
            throw "Missing Orbs shortcut: $destination"
        }
    }
    $upgrades = @(Read-MsiTable 'SELECT `UpgradeCode`, `ActionProperty` FROM `Upgrade`' @('Code', 'Action'))
    foreach ($action in @('OLDPRODUCTS', 'AI_NEWERPRODUCTFOUND')) {
        if (!@($upgrades | Where-Object { $_.Code -eq $properties.UpgradeCode -and $_.Action -eq $action }).Count) { throw "Missing upgrade rule: $action" }
    }
    [pscustomobject][ordered]@{
        Version = $Version; Package = $PackagePath; ProductCode = $properties.ProductCode
        UpgradeCode = $properties.UpgradeCode; Architecture = 'x64'; SelfContained = $true
        FileCount = $files.Count; EmbeddedCabinets = $media.Count; PayloadHashes = $hashes
    }
}
finally {
    [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($database)
    [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($installer)
}
