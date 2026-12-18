// Copyright (c) 2026 Marcel Baumann-Marx (marxi273)
// SPDX-License-Identifier: GPL-3.0-or-later
// ISE7 – https://github.com/marxi273/ISE7

using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Management.Automation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace Ise7;

/// <summary>Out-GridView: Tabelle mit Filter, Sortierung per Spaltenkopf und optionaler Auswahl (-PassThru / -OutputMode).</summary>
sealed class GridViewWindow : Window
{
    public sealed class Row
    {
        public required int Index { get; init; }
        public required object?[] V { get; init; }
        public required string[] S { get; init; }
    }

    readonly DataGrid grid = new()
    {
        AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, CanUserDeleteRows = false,
        HeadersVisibility = DataGridHeadersVisibility.Column, GridLinesVisibility = DataGridGridLinesVisibility.Vertical,
        VerticalGridLinesBrush = Chrome.GridLines, AlternatingRowBackground = Chrome.GridAlt,
        EnableRowVirtualization = true, EnableColumnVirtualization = true,
    };
    readonly TextBox filter = new() { Padding = new Thickness(4), Margin = new Thickness(0, 0, 0, 6) };
    readonly TextBlock count = new() { VerticalAlignment = VerticalAlignment.Center, Foreground = Chrome.DimText };
    readonly ListCollectionView view;
    readonly List<Row> rows;
    public List<int>? Result { get; private set; }

    public GridViewWindow(string title, string[] headers, IList<object?[]> values, string mode)
    {
        Title = title; Width = 900; Height = 560; FontSize = 13;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        rows = values.Select((v, i) => new Row { Index = i, V = v, S = v.Select(Format).ToArray() }).ToList();
        view = new ListCollectionView(rows);
        grid.ItemsSource = view;
        for (int i = 0; i < headers.Length; i++)
        {
            var col = new DataGridTextColumn { Header = headers[i], Binding = new Binding($"S[{i}]"), SortMemberPath = i.ToString(CultureInfo.InvariantCulture) };
            if (values.Count > 0 && values.Take(50).All(r => i < r.Length && (r[i] is null || IsNumber(r[i]))))
                col.ElementStyle = new Style(typeof(TextBlock)) { Setters = { new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right) } };
            grid.Columns.Add(col);
        }
        grid.Sorting += OnSorting;
        grid.SelectionMode = mode == "Multiple" ? DataGridSelectionMode.Extended : DataGridSelectionMode.Single;

        var dp = new DockPanel { Margin = new Thickness(10) };
        var top = new DockPanel();
        top.Children.Add(new TextBlock { Text = "Filter:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 6) });
        top.Children.Add(filter);
        DockPanel.SetDock(top, Dock.Top);
        dp.Children.Add(top);
        var bottom = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        if (mode is "Single" or "Multiple")
        {
            var bp = new StackPanel { Orientation = Orientation.Horizontal };
            var ok = new Button { Content = "OK", MinWidth = 90, Padding = new Thickness(10, 4, 10, 4), IsDefault = true, Margin = new Thickness(6, 0, 0, 0) };
            var cancel = new Button { Content = "Abbrechen", MinWidth = 90, Padding = new Thickness(10, 4, 10, 4), IsCancel = true, Margin = new Thickness(6, 0, 0, 0) };
            ok.Click += (_, _) => Accept();
            bp.Children.Add(ok); bp.Children.Add(cancel);
            DockPanel.SetDock(bp, Dock.Right);
            bottom.Children.Add(bp);
            grid.MouseDoubleClick += (_, e) => { if (mode == "Single" && grid.SelectedItem != null) Accept(); };
        }
        bottom.Children.Add(count);
        DockPanel.SetDock(bottom, Dock.Bottom);
        dp.Children.Add(bottom);
        dp.Children.Add(grid);
        Content = dp;

        filter.TextChanged += (_, _) => ApplyFilter();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Loaded += (_, _) => filter.Focus();
        UpdateCount();
    }

    void Accept()
    {
        Result = grid.SelectedItems.OfType<Row>().OrderBy(r => view.IndexOf(r)).Select(r => r.Index).ToList();
        if (Result.Count == 0) Result = null;
        try { DialogResult = true; } catch (InvalidOperationException) { Close(); }
    }

    static bool IsNumber(object? o) => o is byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal;

    static readonly System.Text.RegularExpressions.Regex AnsiRx = new("\x1b\\[[0-9;?]*[A-Za-z]|\x1b\\][^\x07]*\x07", System.Text.RegularExpressions.RegexOptions.Compiled);

    static string Format(object? o) => o switch
    {
        null => "",
        string s => s.Contains('\x1b') ? AnsiRx.Replace(s, "") : s,
        IFormattable f => f.ToString(null, CultureInfo.CurrentCulture),
        IEnumerable e => string.Join(", ", e.Cast<object?>().Take(20).Select(Format)),
        _ => o.ToString() ?? ""
    };

    void ApplyFilter()
    {
        var terms = filter.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        view.Filter = terms.Length == 0 ? null : o =>
        {
            var r = (Row)o;
            return terms.All(t => r.S.Any(s => s.Contains(t, StringComparison.CurrentCultureIgnoreCase)));
        };
        UpdateCount();
    }

    void UpdateCount() => count.Text = view.Filter == null ? $"{rows.Count} Elemente" : $"{view.Count} von {rows.Count} Elementen";

    void OnSorting(object? sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        var i = int.Parse(e.Column.SortMemberPath, CultureInfo.InvariantCulture);
        var dir = e.Column.SortDirection != ListSortDirection.Ascending ? ListSortDirection.Ascending : ListSortDirection.Descending;
        foreach (var c in grid.Columns) if (c != e.Column) c.SortDirection = null;
        e.Column.SortDirection = dir;
        view.CustomSort = new Cmp(i, dir == ListSortDirection.Descending);
    }

    sealed class Cmp : IComparer
    {
        readonly int i; readonly bool desc;
        public Cmp(int i, bool desc) { this.i = i; this.desc = desc; }
        public int Compare(object? x, object? y)
        {
            var a = ((Row)x!).V.ElementAtOrDefault(i); var b = ((Row)y!).V.ElementAtOrDefault(i);
            int r;
            if (a == null || b == null) r = a == null ? (b == null ? 0 : -1) : 1;
            else if (IsNumber(a) && IsNumber(b)) r = Convert.ToDouble(a, CultureInfo.InvariantCulture).CompareTo(Convert.ToDouble(b, CultureInfo.InvariantCulture));
            else if (a is DateTime da && b is DateTime db) r = da.CompareTo(db);
            else if (a is TimeSpan ta && b is TimeSpan tb) r = ta.CompareTo(tb);
            else r = string.Compare(Format(a), Format(b), StringComparison.CurrentCultureIgnoreCase);
            return desc ? -r : r;
        }
    }

    /// <summary>Werte aus PowerShell in einfache .NET-Werte auspacken.</summary>
    public static object? Unwrap(object? o) => o is PSObject p ? (p.BaseObject is PSCustomObject ? p.ToString() : p.BaseObject) : o;
}

/// <summary>Einfaches Hilfefenster (F1, Get-Help -ShowWindow) mit Suche.</summary>
sealed class HelpWindow : Window
{
    readonly TextBox text = new()
    {
        IsReadOnly = true, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 13, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, TextWrapping = TextWrapping.NoWrap, BorderThickness = new Thickness(0), Padding = new Thickness(8),
    };
    readonly TextBox find = new() { Width = 220, Padding = new Thickness(3) };

    public HelpWindow(string title, string content)
    {
        Title = "Hilfe: " + title; Width = 920; Height = 700; FontSize = 13;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        text.Text = content;
        var dp = new DockPanel();
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8), HorizontalAlignment = HorizontalAlignment.Right };
        bar.Children.Add(new TextBlock { Text = "Suchen:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        bar.Children.Add(find);
        var next = new Button { Content = "Weiter", Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(8, 2, 8, 2), IsDefault = true };
        next.Click += (_, _) => FindNext();
        bar.Children.Add(next);
        DockPanel.SetDock(bar, Dock.Top);
        dp.Children.Add(bar);
        dp.Children.Add(text);
        Content = dp;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
            else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { find.Focus(); find.SelectAll(); e.Handled = true; }
            else if (e.Key == Key.F3) { FindNext(); e.Handled = true; }
        };
    }

    void FindNext()
    {
        if (find.Text.Length == 0) return;
        var start = text.SelectionStart + text.SelectionLength;
        var i = text.Text.IndexOf(find.Text, start, StringComparison.CurrentCultureIgnoreCase);
        if (i < 0) i = text.Text.IndexOf(find.Text, 0, StringComparison.CurrentCultureIgnoreCase);
        if (i < 0) return;
        text.Focus();
        text.Select(i, find.Text.Length);
        var line = text.GetLineIndexFromCharacterIndex(i);
        text.ScrollToLine(Math.Max(0, line - 3));
    }
}
