# Copyright (c) 2026 Marcel Baumann-Marx (marxi273)
# SPDX-License-Identifier: GPL-3.0-or-later

# Lädt die Module, die pwsh.exe mitbringt, das PowerShell-SDK aber nicht, nach extra-modules/.
# Beim Veröffentlichen (dotnet publish) kopiert ISE7.csproj sie nach $PSHOME\Modules.
$ziel = Join-Path $PSScriptRoot '..\extra-modules'
New-Item -ItemType Directory -Force -Path $ziel | Out-Null
$module = [ordered]@{
    'Microsoft.PowerShell.Archive'       = '1.2.5'
    'Microsoft.PowerShell.PSResourceGet' = '1.1.1'
    'Microsoft.PowerShell.ThreadJob'     = '2.2.0'
    'PackageManagement'                  = '1.4.8.1'
    'PowerShellGet'                      = '2.2.5'
}
foreach ($m in $module.GetEnumerator()) {
    Save-Module -Name $m.Key -RequiredVersion $m.Value -Path $ziel -Repository PSGallery -Force
}
