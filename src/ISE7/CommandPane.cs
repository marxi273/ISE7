// Copyright (c) 2026 Marcel Baumann-Marx (marxi273)
// SPDX-License-Identifier: GPL-3.0-or-later
// ISE7 – https://github.com/marxi273/ISE7

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Management.Automation;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Ise7.Core;

namespace Ise7;

public sealed record ParamMeta(string Name, string Type, bool Mandatory, int Position, bool Switch, string[] Values, string Help, bool Common);
public sealed record SetMeta(string Name, bool IsDefault, List<ParamMeta> Params);
public sealed record CmdMeta(string Name, List<SetMeta> Sets)
{
    /// <summary>PowerShell-Skript, das die Parameter eines Befehls als einfache Objekte liefert (auch remote nutzbar).</summary>
    public const string Script = """
        param($n)
        $c = Get-Command -Name $n -ErrorAction Stop | Select-Object -First 1
        if ($c.CommandType -eq 'Alias') { $c = $c.ResolvedCommand }
        $common = 'Verbose','Debug','ErrorAction','WarningAction','InformationAction','ProgressAction','ErrorVariable','WarningVariable','InformationVariable','OutVariable','OutBuffer','PipelineVariable'
        foreach ($s in $c.ParameterSets) {
            [pscustomobject]@{
                Command = $c.Name; Set = $s.Name; Default = $s.IsDefault
                Params = @(foreach ($p in $s.Parameters) {
                    [pscustomobject]@{
                        Name = $p.Name; Type = $p.ParameterType.Name; Mandatory = $p.IsMandatory; Position = $p.Position
                        Switch = ($p.ParameterType -eq [System.Management.Automation.SwitchParameter])
                        Values = @($p.Attributes | Where-Object { $_ -is [System.Management.Automation.ValidateSetAttribute] } | ForEach-Object { $_.ValidValues })
                        Help = [string]$p.HelpMessage; Common = ($common -contains $p.Name)
                    }
                })
            }
        }
        """;

    static object? P(PSObject o, string n) => o.Properties[n]?.Value is PSObject { BaseObject: var b } ? b : o.Properties[n]?.Value;
    static IEnumerable<PSObject> L(object? v) => v is IEnumerable e and not string ? e.Cast<object>().Select(x => x as PSObject ?? new PSObject(x)) : Enumerable.Empty<PSObject>();

    public static CmdMeta? From(IList<PSObject> r)
    {
        if (r.Count == 0) return null;
        var sets = new List<SetMeta>();
        foreach (var s in r)
        {
            var ps = L(P(s, "Params")).Select(p => new ParamMeta(
                P(p, "Name")?.ToString() ?? "", P(p, "Type")?.ToString() ?? "", P(p, "Mandatory") is true,
                P(p, "Position") is int pos ? pos : int.MinValue, P(p, "Switch") is true,
                L(P(p, "Values")).Select(v => v.ToString()).ToArray(), P(p, "Help")?.ToString() ?? "", P(p, "Common") is true)).ToList();
            sets.Add(new SetMeta(P(s, "Set")?.ToString() ?? "", P(s, "Default") is true, ps));
        }
        return new CmdMeta(P(r[0], "Command")?.ToString() ?? "", sets);
    }
}

/// <summary>Parameterformular eines Befehls (Befehls-Add-On und Show-Command).</summary>
public sealed class CommandForm : DockPanel
{
    readonly CmdMeta meta;
    readonly TabControl setTabs = new();
    readonly List<(SetMeta Set, List<(ParamMeta P, FrameworkElement Input)> Inputs)> sets = new();
    readonly List<(ParamMeta P, FrameworkElement Input)> common = new();

    public CmdMeta Meta => meta;

    public CommandForm(CmdMeta meta, bool showCommon = true)
    {
        this.meta = meta;
        var title = new TextBlock { Text = "Parameter für „" + meta.Name + "“:", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) };
        SetDock(title, Dock.Top);
        Children.Add(title);

        var commonParams = meta.Sets.SelectMany(s => s.Params).Where(p => p.Common).DistinctBy(p => p.Name).ToList();
        if (showCommon && commonParams.Count > 0)
        {
            var sp = new StackPanel();
            foreach (var p in commonParams) sp.Children.Add(Row(p, common));
            var ex = new Expander { Header = "Allgemeine Parameter", Content = new ScrollViewer { Content = sp, MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, Margin = new Thickness(0, 6, 0, 0) };
            SetDock(ex, Dock.Bottom);
            Children.Add(ex);
        }

        foreach (var s in meta.Sets)
        {
            var inputs = new List<(ParamMeta, FrameworkElement)>();
            var sp = new StackPanel { Margin = new Thickness(4) };
            foreach (var p in s.Params.Where(p => !p.Common).OrderBy(p => p.Mandatory ? 0 : 1).ThenBy(p => p.Position < 0 ? int.MaxValue : p.Position))
                sp.Children.Add(Row(p, inputs));
            if (sp.Children.Count == 0) sp.Children.Add(new TextBlock { Text = "(keine Parameter)", Foreground = Brushes.Gray });
            sets.Add((s, inputs));
            var sv = new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            setTabs.Items.Add(new TabItem { Header = s.Name == "__AllParameterSets" ? "Alle" : s.Name, Content = sv, Tag = s });
        }
        var def = meta.Sets.FindIndex(s => s.IsDefault);
        setTabs.SelectedIndex = Math.Max(0, def);
        if (meta.Sets.Count <= 1)
        {   // nur ein Parametersatz: ohne Reiter
            var only = (TabItem)setTabs.Items[0];
            var content = only.Content;
            only.Content = null;
            Children.Add((UIElement)content);
        }
        else Children.Add(setTabs);
    }

    static FrameworkElement Row(ParamMeta p, List<(ParamMeta, FrameworkElement)> list)
    {
        var g = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var tip = $"[{p.Type}]" + (p.Position >= 0 ? $" · Position {p.Position}" : "") + (p.Mandatory ? " · Pflicht" : "") + (p.Help.Length > 0 ? "\n" + p.Help : "");
        var label = new TextBlock { Text = p.Name + (p.Mandatory ? " *" : ""), FontWeight = p.Mandatory ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center, ToolTip = tip, TextTrimming = TextTrimming.CharacterEllipsis };
        g.Children.Add(label);
        FrameworkElement input = p.Switch ? new CheckBox { VerticalAlignment = VerticalAlignment.Center }
            : p.Values.Length > 0 ? new ComboBox { IsEditable = true, ItemsSource = p.Values }
            : new TextBox { Padding = new Thickness(2) };
        input.ToolTip = tip;
        Grid.SetColumn(input, 1);
        g.Children.Add(input);
        list.Add((p, input));
        return g;
    }

    static string? Value(FrameworkElement e) => e switch
    {
        CheckBox c => c.IsChecked == true ? "" : null,
        ComboBox cb => string.IsNullOrWhiteSpace(cb.Text) ? null : cb.Text.Trim(),
        TextBox t => string.IsNullOrWhiteSpace(t.Text) ? null : t.Text.Trim(),
        _ => null
    };

    static string QuoteValue(string v)
    {
        if (v.Length == 0) return "''";
        if ("$('\"@{[".Contains(v[0]) || double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _)) return v;
        if (v.Contains(',') && !v.Contains(' ')) return v;   // Liste a,b,c
        if (v.Any(c => char.IsWhiteSpace(c) || ";|&<>`#".Contains(c))) return "'" + v.Replace("'", "''") + "'";
        return v;
    }

    /// <summary>Befehlszeile aus den Eingaben. missing = fehlende Pflichtparameter.</summary>
    public string Build(out List<string> missing)
    {
        missing = new();
        var idx = meta.Sets.Count <= 1 ? 0 : Math.Max(0, setTabs.SelectedIndex);
        var sb = new StringBuilder(meta.Name);
        if (sets.Count == 0) return sb.ToString();
        foreach (var (p, input) in sets[idx].Inputs.Concat(common))
        {
            var v = Value(input);
            if (v == null) { if (p.Mandatory) missing.Add(p.Name); continue; }
            sb.Append(" -").Append(p.Name);
            if (!p.Switch) sb.Append(' ').Append(QuoteValue(v));
        }
        return sb.ToString();
    }
}

/// <summary>Befehls-Add-On (rechts): Befehlsliste mit Filter, Modulauswahl und Parameterformular.</summary>
public sealed class CommandPane : DockPanel
{
    readonly Func<IEngine?> engine;
    readonly Action<string> run, insert, help;
    readonly TextBox filter = new() { Padding = new Thickness(3) };
    readonly ComboBox module = new() { Margin = new Thickness(0, 4, 0, 4) };
    readonly ListBox list = new();
    readonly Border formHost = new() { Margin = new Thickness(0, 6, 0, 0) };
    readonly TextBlock status = new() { Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap };
    List<(string Name, string Module, string Type)> all = new();
    CommandForm? form;

    public CommandPane(Func<IEngine?> engine, Action<string> run, Action<string> insert, Action<string> help)
    {
        this.engine = engine; this.run = run; this.insert = insert; this.help = help;
        Margin = new Thickness(8);
        var top = new StackPanel();
        var head = new DockPanel();
        var refresh = new Button { Content = "↻", ToolTip = "Liste aktualisieren (z. B. nach Import-Module)", Padding = new Thickness(6, 0, 6, 0) };
        refresh.Click += (_, _) => Load();
        SetDock(refresh, Dock.Right);
        head.Children.Add(refresh);
        head.Children.Add(new TextBlock { Text = "Befehle", FontWeight = FontWeights.SemiBold, FontSize = 14 });
        top.Children.Add(head);
        var grid = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.RowDefinitions.Add(new RowDefinition()); grid.RowDefinitions.Add(new RowDefinition());
        var l1 = new TextBlock { Text = "Module:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        var l2 = new TextBlock { Text = "Name:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        Grid.SetRow(l2, 1); Grid.SetColumn(module, 1); Grid.SetRow(filter, 1); Grid.SetColumn(filter, 1);
        grid.Children.Add(l1); grid.Children.Add(module); grid.Children.Add(l2); grid.Children.Add(filter);
        top.Children.Add(grid);
        SetDock(top, Dock.Top);
        Children.Add(top);

        var outer = new Grid();
        outer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 60 });
        outer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        outer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.3, GridUnitType.Star), MinHeight = 60 });
        VirtualizingPanel.SetIsVirtualizing(list, true);
        Grid.SetRow(list, 0);
        outer.Children.Add(list);
        var split = new GridSplitter { Height = 5, HorizontalAlignment = HorizontalAlignment.Stretch, ResizeDirection = GridResizeDirection.Rows, Background = Brushes.Transparent };
        Grid.SetRow(split, 1);
        outer.Children.Add(split);

        var lower = new DockPanel();
        var bp = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) };
        Button B(string t, string tip, Action a) { var b = new Button { Content = t, ToolTip = tip, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(4, 0, 0, 4) }; b.Click += (_, _) => a(); bp.Children.Add(b); return b; }
        B("Ausführen", "Befehl mit diesen Parametern in der Konsole ausführen", () => Act(run));
        B("Einfügen", "In die Konsolenzeile einfügen", () => Act(insert, false));
        B("Kopieren", "In die Zwischenablage kopieren", () => Act(s => Clipboard.SetText(s), false));
        B("?", "Hilfe zum Befehl", () => { if (Selected is { } c) help(c); });
        SetDock(bp, Dock.Bottom);
        lower.Children.Add(bp);
        SetDock(status, Dock.Bottom);
        lower.Children.Add(status);
        lower.Children.Add(formHost);
        Grid.SetRow(lower, 2);
        outer.Children.Add(lower);
        Children.Add(outer);

        filter.TextChanged += (_, _) => Filter();
        module.SelectionChanged += (_, _) => Filter();
        list.SelectionChanged += (_, _) => ShowForm();
        list.MouseDoubleClick += (_, _) => Act(insert, false);
    }

    public string? Selected => (list.SelectedItem as ListBoxItem)?.Tag as string;

    void Act(Action<string> a, bool checkMandatory = true)
    {
        if (form == null) { if (Selected is { } c) a(c); return; }
        var cmd = form.Build(out var missing);
        if (checkMandatory && missing.Count > 0) { status.Text = "Pflichtparameter fehlen: " + string.Join(", ", missing); return; }
        status.Text = "";
        a(cmd);
    }

    public void Load()
    {
        var en = engine();
        if (en == null || en.State == EngineState.Starting) return;
        en.Query("Get-Command -CommandType Cmdlet, Function, Alias -ErrorAction SilentlyContinue | Sort-Object Name -Unique | ForEach-Object { '{0}|{1}|{2}' -f $_.Name, $_.ModuleName, $_.CommandType }", r =>
        {
            var l = r.Select(o => o.ToString().Split('|')).Where(p => p.Length == 3).Select(p => (Name: p[0], Module: p[1], Type: p[2])).ToList();
            Dispatcher.BeginInvoke(() =>
            {
                all = l;
                var sel = module.SelectedItem as string;
                module.Items.Clear();
                module.Items.Add("Alle");
                foreach (var mo in l.Select(c => c.Module).Where(x => x.Length > 0).Distinct().OrderBy(x => x)) module.Items.Add(mo);
                module.SelectedItem = sel != null && module.Items.Contains(sel) ? sel : "Alle";
                Filter();
            });
        });
    }

    void Filter()
    {
        var f = filter.Text.Trim();
        var mo = module.SelectedItem as string;
        list.Items.Clear();
        foreach (var c in all)
        {
            if (f.Length > 0 && c.Name.IndexOf(f, StringComparison.OrdinalIgnoreCase) < 0) continue;
            if (mo != null && mo != "Alle" && c.Module != mo) continue;
            list.Items.Add(new ListBoxItem { Content = c.Name, Tag = c.Name, ToolTip = $"{c.Type} · {(c.Module.Length > 0 ? c.Module : "global")}" });
        }
    }

    /// <summary>Show-Command ohne Namen / Ansicht: Befehl auswählen.</summary>
    public void Select(string name)
    {
        filter.Text = name;
        foreach (ListBoxItem i in list.Items) if (string.Equals(i.Tag as string, name, StringComparison.OrdinalIgnoreCase)) { list.SelectedItem = i; list.ScrollIntoView(i); break; }
    }

    void ShowForm()
    {
        status.Text = "";
        form = null;
        formHost.Child = null;
        if (Selected is not { } c || engine() is not { } en) return;
        formHost.Child = new TextBlock { Text = "Parameter werden geladen …", Foreground = Brushes.Gray };
        en.Query(CmdMeta.Script, r =>
        {
            var meta = CmdMeta.From(r);
            Dispatcher.BeginInvoke(() =>
            {
                if (Selected != c) return;
                if (meta == null) { formHost.Child = new TextBlock { Text = "Keine Parameterinformationen.", Foreground = Brushes.Gray }; return; }
                form = new CommandForm(meta);
                formHost.Child = form;
            });
        }, false, c);
    }
}

/// <summary>Show-Command -Name …: modales Fenster mit Parameterformular.</summary>
static class ShowCommandDialog
{
    /// <summary>Rückgabe: Befehlszeile oder null (abgebrochen).</summary>
    public static string? Show(Window owner, CmdMeta meta, double width, double height, bool noCommon, bool passThru)
    {
        var w = new Window
        {
            Title = "Befehl: " + meta.Name, Owner = owner, Width = width > 0 ? width : 520, Height = height > 0 ? height : 600,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, FontSize = 13,
        };
        var dp = new DockPanel { Margin = new Thickness(12) };
        var form = new CommandForm(meta, !noCommon);
        var status = new TextBlock { Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap };
        var bp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        string? result = null;
        Button B(string t, bool def, bool cancel) { var b = new Button { Content = t, MinWidth = 90, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(6, 0, 0, 0), IsDefault = def, IsCancel = cancel }; bp.Children.Add(b); return b; }
        var ok = B(passThru ? "OK" : "Ausführen", true, false);
        var copy = B("Kopieren", false, false);
        B("Abbrechen", false, true);
        ok.Click += (_, _) =>
        {
            var c = form.Build(out var missing);
            if (missing.Count > 0) { status.Text = "Pflichtparameter fehlen: " + string.Join(", ", missing); return; }
            result = c; w.DialogResult = true;
        };
        copy.Click += (_, _) => { Clipboard.SetText(form.Build(out _)); status.Text = "In die Zwischenablage kopiert."; };
        DockPanel.SetDock(bp, Dock.Bottom); dp.Children.Add(bp);
        DockPanel.SetDock(status, Dock.Bottom); dp.Children.Add(status);
        dp.Children.Add(form);
        w.Content = dp;
        w.ShowDialog();
        return result;
    }
}
