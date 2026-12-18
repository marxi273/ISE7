// Copyright (c) 2026 Marcel Baumann-Marx (marxi273)
// SPDX-License-Identifier: GPL-3.0-or-later
// ISE7 – https://github.com/marxi273/ISE7

namespace Ise7.Core;

/// <summary>Funktionen, die jede ISE7-Sitzung beim Start bekommt (wie die ISE: psedit, Snippets, Out-GridView, Show-Command …).</summary>
public static class IseFunctions
{
    public const string Script = """
        # --- Konsolenprogramme, die in der ISE nicht interaktiv laufen können (wie $psUnsupportedConsoleApplications der ISE)
        $global:psUnsupportedConsoleApplications = [System.Collections.Generic.List[string]]@(
            'cmd', 'cmd.exe', 'diskpart', 'diskpart.exe', 'edit.com', 'netsh', 'netsh.exe', 'nslookup', 'nslookup.exe',
            'powershell', 'powershell.exe', 'pwsh', 'pwsh.exe', 'wmic', 'wmic.exe', 'python', 'python.exe', 'ftp', 'ftp.exe', 'telnet', 'telnet.exe')

        function global:psedit {
            <#
            .SYNOPSIS
            Öffnet Dateien im Skriptbereich von ISE7 (in einer Remotesitzung: Dateien auf dem Remote-Rechner).
            #>
            [CmdletBinding()]
            param([Parameter(Mandatory, ValueFromPipeline, ValueFromPipelineByPropertyName, Position = 0)][Alias('FullName', 'Path')][string[]]$FileNames)
            process {
                foreach ($f in $FileNames) {
                    $paths = @(Resolve-Path -Path $f -ErrorAction Stop | Where-Object { Test-Path -LiteralPath $_.ProviderPath -PathType Leaf } | ForEach-Object ProviderPath)
                    if ($paths.Count) { $psISE.OpenFiles([string[]]$paths) }
                }
            }
        }
        Set-Alias -Name ise -Value psedit -Scope Global -Option AllScope -Force

        function global:Out-GridView {
            <#
            .SYNOPSIS
            Zeigt Objekte in einer Tabelle mit Filter und Sortierung an (ISE7-Ersatz für Out-GridView).
            #>
            [CmdletBinding(DefaultParameterSetName = 'PassThru')]
            param(
                [Parameter(ValueFromPipeline)][psobject]$InputObject,
                [ValidateNotNullOrEmpty()][string]$Title,
                [Parameter(ParameterSetName = 'Wait')][switch]$Wait,
                [Parameter(ParameterSetName = 'OutputMode')][ValidateSet('None', 'Single', 'Multiple')][string]$OutputMode = 'None',
                [Parameter(ParameterSetName = 'PassThru')][switch]$PassThru
            )
            begin { $items = [System.Collections.Generic.List[object]]::new() }
            process { if ($null -ne $InputObject) { $items.Add($InputObject) } }
            end {
                if ($PassThru) { $OutputMode = 'Multiple' }
                if (-not $Title) { $Title = $MyInvocation.Line.Trim(); if (-not $Title) { $Title = 'Out-GridView' } }
                $cols = @(if ($items.Count) { __ISE7_GridColumns $items[0] } else { [pscustomobject]@{ Label = 'Wert'; Name = $null; Script = $null } })
                $rows = [System.Collections.Generic.List[object]]::new()
                foreach ($it in $items) {
                    $r = [object[]]::new($cols.Count)
                    for ($i = 0; $i -lt $cols.Count; $i++) {
                        $c = $cols[$i]
                        try {
                            $v = if ($c.Script) { $it | ForEach-Object -Process $c.Script } elseif ($c.Name) { $it.($c.Name) } else { $it }
                            if ($v -is [System.Collections.IEnumerable] -and $v -isnot [string]) { $v = (@($v) | Select-Object -First 20) -join ', ' }
                            $r[$i] = $v
                        } catch { $r[$i] = $null }
                    }
                    $rows.Add($r)
                }
                $sel = $psISE.ShowGridView([string[]]@($cols | ForEach-Object Label), $rows.ToArray(), $Title, $OutputMode, [bool]$Wait)
                if ($null -ne $sel) { foreach ($i in $sel) { $items[[int]$i] } }
            }
        }

        function global:__ISE7_GridColumns($o) {
            $b = if ($o -is [psobject]) { $o.psobject.BaseObject } else { $o }
            if ($b -is [string] -or $b -is [ValueType] -or $b -is [enum]) { return [pscustomobject]@{ Label = $b.GetType().Name; Name = $null; Script = $null } }
            foreach ($tn in $o.PSObject.TypeNames) {
                $fd = Get-FormatData -TypeName $tn -ErrorAction Ignore | Select-Object -First 1
                $tv = $fd.FormatViewDefinition | Where-Object { $_.Control -is [System.Management.Automation.TableControl] } | Select-Object -First 1
                if (-not $tv) { continue }
                $h = $tv.Control.Headers; $r = $tv.Control.Rows[0].Columns
                for ($i = 0; $i -lt $r.Count; $i++) {
                    $e = $r[$i].DisplayEntry
                    $label = if ($i -lt $h.Count -and $h[$i].Label) { $h[$i].Label } else { $e.Value }
                    if ("$($e.ValueType)" -eq 'ScriptBlock') { [pscustomobject]@{ Label = $label; Name = $null; Script = [scriptblock]::Create($e.Value) } }
                    else { [pscustomobject]@{ Label = $label; Name = $e.Value; Script = $null } }
                }
                return
            }
            $names = $o.PSStandardMembers.DefaultDisplayPropertySet.ReferencedPropertyNames
            if (-not $names) { $names = $o.PSObject.Properties | Where-Object { $_.IsGettable -and $_.MemberType -ne 'AliasProperty' -or $_.MemberType -eq 'NoteProperty' } | ForEach-Object Name | Select-Object -First 40 }
            foreach ($n in $names) { [pscustomobject]@{ Label = $n; Name = $n; Script = $null } }
        }

        function global:Show-Command {
            <#
            .SYNOPSIS
            Zeigt ein Formular für die Parameter eines Befehls (ISE7-Ersatz für Show-Command).
            #>
            [CmdletBinding()]
            param(
                [Parameter(Position = 0)][Alias('CommandName')][string]$Name,
                [double]$Height, [double]$Width,
                [switch]$NoCommonParameter, [switch]$ErrorPopup, [switch]$PassThru
            )
            $meta = if ($Name) { @(& ([scriptblock]::Create($__ISE7_CmdMetaScript)) $Name) } else { @() }
            $cmd = $psISE.ShowCommand([object[]]$meta, $Width, $Height, [bool]$NoCommonParameter, [bool]$PassThru)
            if (-not $cmd) { return }
            if ($PassThru) { return $cmd }
            $psISE.CurrentPowerShellTab.ConsolePane.InputText = ''
            $psISE.CurrentPowerShellTab.Invoke($cmd)
        }

        # --- Snippets (Modul „ISE“ der Windows PowerShell ISE)
        function global:New-IseSnippet {
            [CmdletBinding()]
            param(
                [Parameter(Mandatory, Position = 0)][string]$Title,
                [Parameter(Mandatory, Position = 1)][string]$Description,
                [Parameter(Mandatory, Position = 2)][string]$Text,
                [string]$Author = '',
                [int]$CaretOffset = 0,
                [switch]$Force
            )
            $dir = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'WindowsPowerShell\Snippets'
            if (-not (Test-Path $dir)) { $null = New-Item -ItemType Directory -Path $dir -Force }
            $file = Join-Path $dir ($Title + '.snippets.ps1xml')
            if ((Test-Path $file) -and -not $Force) { throw "Das Snippet $Title existiert bereits. -Force überschreibt." }
            $x = [System.Security.SecurityElement]
            $xml = @"
        <?xml version='1.0' encoding='utf-8' ?>
            <Snippets  xmlns='http://schemas.microsoft.com/PowerShell/Snippets'>
                <Snippet Version='1.0.0'>
                    <Header>
                        <Title>$($x::Escape($Title))</Title>
                        <Description>$($x::Escape($Description))</Description>
                        <Author>$($x::Escape($Author))</Author>
                        <SnippetTypes>
                            <SnippetType>Expansion</SnippetType>
                        </SnippetTypes>
                    </Header>
                    <Code>
                        <Script Language='PowerShell' CaretOffset='$CaretOffset'>
                            <![CDATA[$($Text.Replace(']]>', ']]]]><![CDATA[>'))]]>
                        </Script>
                    </Code>
            </Snippet>
        </Snippets>
        "@
            [System.IO.File]::WriteAllText($file, $xml, [System.Text.UTF8Encoding]::new($true))
        }

        function global:Get-IseSnippet {
            [CmdletBinding()] param()
            $dir = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'WindowsPowerShell\Snippets'
            if (Test-Path $dir) { Get-ChildItem -Path $dir -Filter '*.snippets.ps1xml' }
        }

        function global:Import-IseSnippet {
            [CmdletBinding(DefaultParameterSetName = 'FromFolder')]
            param(
                [Parameter(Mandatory, Position = 0, ParameterSetName = 'FromFolder', ValueFromPipelineByPropertyName)][Alias('FullName')][string]$Path,
                [Parameter(Mandatory, ParameterSetName = 'FromModule')][string]$Module,
                [string]$ListAvailable,
                [switch]$Recurse
            )
            process {
                if ($Module) {
                    $m = Get-Module -ListAvailable -Name $Module | Select-Object -First 1
                    if (-not $m) { throw "Modul $Module nicht gefunden." }
                    $Path = Join-Path $m.ModuleBase 'Snippets'
                }
                $files = if (Test-Path -LiteralPath $Path -PathType Leaf) { Get-Item -LiteralPath $Path }
                         else { Get-ChildItem -LiteralPath $Path -Filter '*.snippets.ps1xml' -Recurse:$Recurse }
                foreach ($f in $files) { $psISE.CurrentPowerShellTab.Snippets.Load($f.FullName) }
            }
        }

        # --- Get-Help -ShowWindow (braucht in PowerShell 7 sonst eine fehlende Komponente) → ISE7-Hilfefenster
        if ($IsWindows -and (Get-Command Microsoft.PowerShell.Core\Get-Help).Parameters.ContainsKey('ShowWindow')) {
            try {
                $__md = [System.Management.Automation.CommandMetadata]::new((Get-Command Microsoft.PowerShell.Core\Get-Help -CommandType Cmdlet))
                $__cb = [System.Management.Automation.ProxyCommand]::GetCmdletBindingAttribute($__md)
                $__pb = [System.Management.Automation.ProxyCommand]::GetParamBlock($__md)
                $__body = $__cb + "`nparam(" + $__pb + ")`n" + @'
        begin {
            $__ise7skip = $false
            if ($ShowWindow) {
                $null = $PSBoundParameters.Remove('ShowWindow')
                $__t = Microsoft.PowerShell.Core\Get-Help @PSBoundParameters -Full | Out-String -Width 110
                $psISE.ShowHelp([string]$Name, $__t)
                $__ise7skip = $true
                return
            }
            $__wrapped = $ExecutionContext.InvokeCommand.GetCommand('Microsoft.PowerShell.Core\Get-Help', [System.Management.Automation.CommandTypes]::Cmdlet)
            $__sp = { & $__wrapped @PSBoundParameters }.GetSteppablePipeline($MyInvocation.CommandOrigin)
            $__sp.Begin($PSCmdlet)
        }
        process { if (-not $__ise7skip) { $__sp.Process($_) } }
        end { if (-not $__ise7skip) { $__sp.End() } }
        '@
                Set-Item -Path function:global:Get-Help -Value ([scriptblock]::Create($__body))
            } catch { }
            Remove-Variable __md, __cb, __pb, __body -ErrorAction Ignore
        }
        """;

    /// <summary>Wird zusätzlich als Variable $__ISE7_CmdMetaScript angelegt (Show-Command nutzt sie).</summary>
    public const string CmdMetaVariable = "__ISE7_CmdMetaScript";
}
