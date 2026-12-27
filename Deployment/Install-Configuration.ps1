#Requires -RunAsAdministrator
<#
.SYNOPSIS
Installs a company configuration for every user of this computer.
.DESCRIPTION
Copies the file to C:\ProgramData\InformationBox\config.json and lets only administrators and SYSTEM change it.
Information Box ignores a shared configuration that standard users could edit.
The file is checked first when InformationBox.exe is in the same folder as this script. A file with mistakes is not installed.
.PARAMETER Path
Configuration file to install.
.PARAMETER Force
Installs the file even when the check finds mistakes. Settings with mistakes are ignored by Information Box.
.EXAMPLE
.\Install-Configuration.ps1 -Path .\config.json
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)]
    [string] $Path,
    [switch] $Force
)
$ErrorActionPreference = 'Stop'

# Administrators own both and, with SYSTEM, are the only writers. Users can read.
$folderAccess = 'O:BAG:SYD:PAI(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;BU)'
$fileAccess = 'O:BAG:SYD:PAI(A;;FA;;;SY)(A;;FA;;;BA)(A;;0x1200a9;;;BU)'

$source = (Resolve-Path -LiteralPath $Path).ProviderPath
$content = [IO.File]::ReadAllText($source)
# Windows PowerShell cannot parse comments in JSON, so this only catches files that are not a JSON object at all.
if (-not $content.TrimEnd().EndsWith('}')) { throw "$Path is not a JSON object." }

$app = Join-Path $PSScriptRoot 'InformationBox.exe'
if (Test-Path -LiteralPath $app) {
    $report = & $app --check-config $source | Out-String
    if ($LASTEXITCODE -ne 0 -and -not $Force) { throw "The configuration was not installed. Correct it or use -Force.`n$report" }
    Write-Output $report.TrimEnd()
}

$folder = Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'InformationBox'
$target = Join-Path $folder 'config.json'
if (-not $PSCmdlet.ShouldProcess($target, 'Install configuration')) { return }

$existing = Get-Item -LiteralPath $folder -Force -ErrorAction SilentlyContinue
if ($existing -and ($existing.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "$folder is a link. Remove it first." }
$null = New-Item -ItemType Directory -Path $folder -Force

$acl = New-Object Security.AccessControl.DirectorySecurity
$acl.SetSecurityDescriptorSddlForm($folderAccess)
Set-Acl -LiteralPath $folder -AclObject $acl

# Replace rather than overwrite, so nothing is kept from a file or link someone else created.
if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target -Force }
[IO.File]::WriteAllText($target, $content)
$acl = New-Object Security.AccessControl.FileSecurity
$acl.SetSecurityDescriptorSddlForm($fileAccess)
Set-Acl -LiteralPath $target -AclObject $acl

Write-Output "Installed $target. Information Box reads it the next time it starts."
