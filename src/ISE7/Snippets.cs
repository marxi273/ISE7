// Copyright (c) 2026 Marcel Baumann-Marx (marxi273)
// SPDX-License-Identifier: GPL-3.0-or-later
// ISE7 – https://github.com/marxi273/ISE7

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml.Linq;
using ICSharpCode.AvalonEdit.CodeCompletion;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;

namespace Ise7;

/// <summary>ISE-Snippets (Strg+J): eingebaute + *.snippets.ps1xml aus Dokumente\WindowsPowerShell\Snippets und Dokumente\PowerShell\Snippets.</summary>
public static class Snippets
{
    public sealed record Snippet(string Title, string Description, string Code, int CaretOffset, string? Source);

    static readonly List<Snippet> imported = new();

    public static string UserFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "WindowsPowerShell", "Snippets");
    static string Ps7Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PowerShell", "Snippets");

    static Snippet B(string title, string desc, string code)
    {
        var i = code.IndexOf('¦');
        return new Snippet(title, desc, code.Replace("¦", ""), i < 0 ? code.Length : i, null);
    }

    public static readonly IReadOnlyList<Snippet> BuiltIn = new[]
    {
        B("Cmdlet (erweiterte Funktion)", "Erweiterte Funktion mit Hilfe und Parametern", """
<#
.Synopsis
   Kurzbeschreibung
.DESCRIPTION
   Ausführliche Beschreibung
.EXAMPLE
   Beispiel für die Verwendung dieses Cmdlets
.EXAMPLE
   Weiteres Beispiel für die Verwendung dieses Cmdlets
#>
function Verb-Nomen¦
{
    [CmdletBinding()]
    [Alias()]
    [OutputType([int])]
    Param
    (
        # Hilfebeschreibung für Parameter 1
        [Parameter(Mandatory=$true,
                   ValueFromPipelineByPropertyName=$true,
                   Position=0)]
        $Param1,

        # Hilfebeschreibung für Parameter 2
        [int]
        $Param2
    )

    Begin
    {
    }
    Process
    {
    }
    End
    {
    }
}
"""),
        B("Cmdlet (erweiterte Funktion) – vollständig", "Erweiterte Funktion mit allen Hilfe-Abschnitten, ShouldProcess und Validierung", """
<#
.Synopsis
   Kurzbeschreibung
.DESCRIPTION
   Ausführliche Beschreibung
.EXAMPLE
   Beispiel für die Verwendung dieses Cmdlets
.EXAMPLE
   Weiteres Beispiel für die Verwendung dieses Cmdlets
.INPUTS
   Eingaben für dieses Cmdlet (sofern vorhanden)
.OUTPUTS
   Ausgabe dieses Cmdlets (sofern vorhanden)
.NOTES
   Allgemeine Hinweise
.COMPONENT
   Die Komponente, zu der dieses Cmdlet gehört
.ROLE
   Die Rolle, zu der dieses Cmdlet gehört
.FUNCTIONALITY
   Die Funktionalität, die dieses Cmdlet am besten beschreibt
#>
function Verb-Nomen¦
{
    [CmdletBinding(DefaultParameterSetName='Parameter Set 1',
                  SupportsShouldProcess=$true,
                  PositionalBinding=$false,
                  HelpUri = 'http://www.microsoft.com/',
                  ConfirmImpact='Medium')]
    [Alias()]
    [OutputType([String])]
    Param
    (
        # Hilfebeschreibung für Parameter 1
        [Parameter(Mandatory=$true,
                   ValueFromPipeline=$true,
                   ValueFromPipelineByPropertyName=$true,
                   ValueFromRemainingArguments=$false,
                   Position=0,
                   ParameterSetName='Parameter Set 1')]
        [ValidateNotNull()]
        [ValidateNotNullOrEmpty()]
        [ValidateCount(0,5)]
        [ValidateSet("sun", "moon", "earth")]
        [Alias("p1")]
        $Param1,

        # Hilfebeschreibung für Parameter 2
        [Parameter(ParameterSetName='Parameter Set 1')]
        [AllowNull()]
        [AllowEmptyCollection()]
        [AllowEmptyString()]
        [ValidateScript({$true})]
        [ValidateRange(0,5)]
        [int]
        $Param2,

        # Hilfebeschreibung für Parameter 3
        [Parameter(ParameterSetName='Another Parameter Set')]
        [ValidatePattern("[a-z]*")]
        [ValidateLength(0,15)]
        [String]
        $Param3
    )

    Begin
    {
    }
    Process
    {
        if ($pscmdlet.ShouldProcess("Target", "Operation"))
        {
        }
    }
    End
    {
    }
}
"""),
        B("Kommentarblock", "Mehrzeiliger Kommentar", "<#\n ¦\n#>"),
        B("DSC-Konfiguration (einfach)", "Einfache Desired State Configuration", """
configuration Name¦
{
    # Ein oder mehrere Knoten-Blöcke
    node ("Node1","Node2","Node3")
    {
        # Eine oder mehrere Ressourcen
        WindowsFeature MyRole
        {
           Ensure = "Present"
           Name   = "Bitlocker"
        }
        File MyFileExample
        {
           Ensure = "Present"
           Type = "Directory"
           Recurse = $true
           SourcePath = $WebsiteFilePath
           DestinationPath = "C:\inetpub\wwwroot"
           DependsOn = "[WindowsFeature]MyRole"
        }
    }
}
"""),
        B("DSC-Ressourcenanbieter (einfach)", "Get-/Set-/Test-TargetResource", """
function Get-TargetResource
{
    param
    (
        [Parameter(Mandatory)]
        $ParameterName¦
    )
    @{ ParameterName = $ParameterName }
}

function Set-TargetResource
{
    param
    (
        [Parameter(Mandatory)]
        $ParameterName
    )
}

function Test-TargetResource
{
    param
    (
        [Parameter(Mandatory)]
        $ParameterName
    )
    $true
}
"""),
        B("do-until", "do-until-Schleife", "do\n{\n    ¦\n}\nuntil ($x -gt 0)"),
        B("do-while", "do-while-Schleife", "do\n{\n    ¦\n}\nwhile ($x -gt 0)"),
        B("else", "else-Block", "else\n{\n    ¦\n}"),
        B("elseif", "elseif-Block", "elseif ($x -gt $y¦)\n{\n    \n}"),
        B("for", "for-Schleife", "for ($i = 1; $i -lt 99; $i++¦)\n{\n    \n}"),
        B("foreach", "foreach-Schleife", "foreach ($item in $collection¦)\n{\n    \n}"),
        B("function", "Einfache Funktion", "function MyFunction¦ ($param1, $param2)\n{\n    \n}"),
        B("function (erweitert)", "Funktion mit CmdletBinding und param()", "function Verb-Noun¦\n{\n    [CmdletBinding()]\n    param\n    (\n        [Parameter(Mandatory)]\n        [string]\n        $Name\n    )\n\n    \n}"),
        B("if", "if-Anweisung", "if ($x -gt $y¦)\n{\n    \n}"),
        B("if-else", "if-else-Anweisung", "if ($x -lt $y¦)\n{\n    \n}\nelse\n{\n    \n}"),
        B("Switch", "switch-Anweisung", "switch ($x¦)\n{\n    'value1' {}\n    {$_ -in 'A','B','C'} {}\n    'value3' {}\n    Default {}\n}"),
        B("try-catch", "try-catch", "try\n{\n    ¦1/0\n}\ncatch [DivideByZeroException]\n{\n    Write-Host \"Division durch null\"\n}"),
        B("try-catch-finally", "try-catch-finally", "try\n{\n    ¦1/0\n}\ncatch [DivideByZeroException]\n{\n    Write-Host \"Division durch null\"\n}\nfinally\n{\n    Write-Host \"Aufräumen …\"\n}"),
        B("try-finally", "try-finally", "try\n{\n    ¦\n}\nfinally\n{\n    \n}"),
        B("while", "while-Schleife", "while ($x -gt 0¦)\n{\n    \n}"),
        B("Klasse", "PowerShell-Klasse mit Eigenschaft, Konstruktor und Methode", "class MyClass¦\n{\n    # Eigenschaft: Name\n    [string] $Name\n\n    # Konstruktor\n    MyClass ([string] $name)\n    {\n        $this.Name = $name\n    }\n\n    # Methode\n    [string] SayHello ()\n    {\n        return \"Hallo $($this.Name)\"\n    }\n}"),
        B("Enum", "Aufzählung", "enum MyEnum¦\n{\n    Wert1\n    Wert2\n}"),
        B("Hashtable", "Hashtabelle", "$hash = @{\n    Schluessel¦ = 'Wert'\n}"),
        B("pscustomobject", "Eigenes Objekt", "[pscustomobject]@{\n    Name¦ = ''\n    Wert = ''\n}"),
        B("ForEach-Object -Parallel", "Parallele Verarbeitung (PowerShell 7)", "$items | ForEach-Object -Parallel {\n    ¦$_\n} -ThrottleLimit 5"),
        B("Parameter", "Parameterdeklaration", "[Parameter(Mandatory)]\n[ValidateNotNullOrEmpty()]\n[string]\n$Name¦"),
        B("#region", "Gliederungsbereich", "#region ¦\n\n#endregion"),
        B("Kommentarbasierte Hilfe", "Hilfe-Kommentar für Skripte und Funktionen", "<#\n.SYNOPSIS\n    ¦\n.DESCRIPTION\n    \n.PARAMETER Name\n    \n.EXAMPLE\n    \n.NOTES\n    \n#>"),
        B("Workflow (einfach)", "Workflow (nur Windows PowerShell 5.1)", "workflow MyWorkflow¦\n{\n    \n}"),
    };

    static IEnumerable<Snippet> FromFolder(string dir)
    {
        if (!Directory.Exists(dir)) yield break;
        foreach (var f in Directory.EnumerateFiles(dir, "*.snippets.ps1xml"))
            foreach (var s in FromFile(f)) yield return s;
    }

    /// <summary>ISE-Snippet-Datei lesen (Format von New-IseSnippet).</summary>
    public static IEnumerable<Snippet> FromFile(string path)
    {
        var list = new List<Snippet>();
        try
        {
            var x = XDocument.Load(path);
            foreach (var sn in x.Descendants().Where(e => e.Name.LocalName == "Snippet"))
            {
                string El(string n) => sn.Descendants().FirstOrDefault(e => e.Name.LocalName == n)?.Value ?? "";
                var script = sn.Descendants().FirstOrDefault(e => e.Name.LocalName == "Script");
                if (script == null) continue;
                int.TryParse(script.Attribute("CaretOffset")?.Value, out var caret);
                list.Add(new Snippet(El("Title"), El("Description"), script.Value, caret, path));
            }
        }
        catch { }
        return list;
    }

    public static void Import(string path) { lock (imported) imported.AddRange(FromFile(path)); }

    public static IReadOnlyList<Snippet> All()
    {
        var l = new List<Snippet>(BuiltIn);
        l.AddRange(FromFolder(UserFolder));
        if (!string.Equals(Ps7Folder, UserFolder, StringComparison.OrdinalIgnoreCase)) l.AddRange(FromFolder(Ps7Folder));
        lock (imported) l.AddRange(imported);
        return l.OrderBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Strg+J: Auswahlliste an der Cursorposition.</summary>
    public static void Show(ScriptTab tab)
    {
        var w = new CompletionWindow(tab.Editor.TextArea) { MinWidth = 320, CloseWhenCaretAtBeginning = false };
        w.ResizeMode = ResizeMode.NoResize;
        foreach (var s in All()) w.CompletionList.CompletionData.Add(new Item(s, tab));
        w.Show();
    }

    sealed class Item : ICompletionData
    {
        readonly Snippet s; readonly ScriptTab tab;
        public Item(Snippet s, ScriptTab tab) { this.s = s; this.tab = tab; }
        public ImageSource? Image => null;
        public string Text => s.Title;
        public object Content => new TextBlock { Text = "✂ " + s.Title };
        public object Description
        {
            get
            {
                var sp = new StackPanel { MaxWidth = 520 };
                if (s.Description.Length > 0) sp.Children.Add(new TextBlock { Text = s.Description, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) });
                var code = s.Code.Length > 900 ? s.Code[..900] + "\n…" : s.Code;
                sp.Children.Add(new TextBlock { Text = code, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 11 });
                return sp;
            }
        }
        public double Priority => 0;
        public void Complete(TextArea textArea, ISegment seg, EventArgs e)
        {
            if (seg.Length > 0) textArea.Document.Remove(seg);
            tab.InsertSnippet(s.Code, s.CaretOffset);
        }
    }
}
