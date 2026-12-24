#Requires -Version 7
<#
.SYNOPSIS
Builds the Information Box installer and portable packages into Artefacts/Packages.
.PARAMETER SkipInstaller
Builds only the portable packages.
.PARAMETER Plan
Shows what would be built without building it.
.EXAMPLE
./Build/Build-Project.ps1
#>
[CmdletBinding()]
param(
    [switch] $SkipInstaller,
    [switch] $Plan
)
$ErrorActionPreference = 'Stop'
Import-Module PSPublishModule -MinimumVersion 3.0.214

$result = Invoke-DotNetPublish -ConfigPath (Join-Path $PSScriptRoot 'powerforge.dotnetpublish.json') -SkipInstallers:$SkipInstaller -Plan:$Plan -NoInteractive
$result
if (-not $Plan -and -not $result.Succeeded) { throw 'The packages were not built.' }
