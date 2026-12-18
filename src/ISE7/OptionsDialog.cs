// Copyright (c) 2026 Marcel Baumann-Marx (marxi273)
// SPDX-License-Identifier: GPL-3.0-or-later
// ISE7 – https://github.com/marxi273/ISE7

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management.Automation;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Ise7;

/// <summary>Tools → Optionen: Farben und Schriftarten, allgemeine Einstellungen (wie in der ISE).</summary>
sealed class OptionsDialog : Window
{
    readonly Settings s;
    static readonly string[] ColorNames = typeof(Colors).GetProperties(BindingFlags.Public | BindingFlags.Static).Select(p => p.Name).OrderBy(n => n).ToArray();

    public Settings Result => s;

    public OptionsDialog(Window owner, Settings current)
    {
        s = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(current))!;
        Owner = owner; Title = "Optionen"; Width = 720; Height = 620; FontSize = 13;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false; ResizeMode = ResizeMode.CanResizeWithGrip;
        var tabs = new TabControl { Margin = new Thickness(10, 10, 10, 0) };
        tabs.Items.Add(new TabItem { Header = "Farben und Schriftarten", Content = Colors_() });
        tabs.Items.Add(new TabItem { Header = "Allgemeine Einstellungen", Content = General() });
        var dp = new DockPanel();
        var bp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(10) };
        var reset = new Button { Content = "Standardwerte wiederherstellen", Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 24, 0) };
        reset.Click += (_, _) =>
        {
            var d = new Settings { RecentFiles = s.RecentFiles, OpenFiles = s.OpenFiles, Left = s.Left, Top = s.Top, Width = s.Width, Height = s.Height, Maximized = s.Maximized };
            foreach (var p in typeof(Settings).GetProperties().Where(p => p.CanWrite)) p.SetValue(s, p.GetValue(d));
            DialogResult = true;
        };
        var ok = new Button { Content = "OK", MinWidth = 90, IsDefault = true, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(6, 0, 0, 0) };
        ok.Click += (_, _) => DialogResult = true;
        var cancel = new Button { Content = "Abbrechen", MinWidth = 90, IsCancel = true, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(6, 0, 0, 0) };
        bp.Children.Add(reset); bp.Children.Add(ok); bp.Children.Add(cancel);
        DockPanel.SetDock(bp, Dock.Bottom);
        dp.Children.Add(bp);
        dp.Children.Add(tabs);
        Content = dp;
    }

    // ------------------------------------------------------------------ Farben und Schriftarten
    FrameworkElement Colors_()
    {
        var sp = new StackPanel { Margin = new Thickness(12) };
        var themes = new ComboBox { Width = 300, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var p in Theme.Presets) themes.Items.Add(p.Name);
        themes.SelectedItem = Theme.Presets.Any(p => p.Name == s.ThemeName) ? s.ThemeName : null;
        var rebuild = new ContentControl();
        themes.SelectionChanged += (_, _) =>
        {
            var p = Theme.Presets.FirstOrDefault(x => x.Name == themes.SelectedItem as string);
            if (p == null) return;
            s.ThemeName = p.Name;
            s.ScriptBack = p.ScriptBack; s.ScriptFore = p.ScriptFore; s.ConsoleBack = p.ConsoleBack; s.ConsoleFore = p.ConsoleFore;
            s.TokenColors = p.Tokens == Theme.DefaultTokenColors || p.Tokens == Theme.DarkTokenColors ? new() : p.Tokens.ToDictionary(k => k.Key.ToString(), k => k.Value);
            s.ConsoleTokenColors = p.ConsoleTokens == Theme.DefaultConsoleTokenColors || p.ConsoleTokens == Theme.DefaultTokenColors ? new() : p.ConsoleTokens.ToDictionary(k => k.Key.ToString(), k => k.Value);
            if (p.EditorSize is { } e) s.EditorFontSize = e; else if (p.Name == "Standard") s.EditorFontSize = 12;
            if (p.ConsoleSize is { } c) s.ConsoleFontSize = c; else if (p.Name == "Standard") s.ConsoleFontSize = 12;
            rebuild.Content = Details();
        };
        sp.Children.Add(Label("Design:"));
        sp.Children.Add(themes);
        rebuild.Content = Details();
        sp.Children.Add(rebuild);
        return new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    FrameworkElement Details()
    {
        var sp = new StackPanel();
        // Schrift
        sp.Children.Add(Label("Schriftart:", 12));
        var fonts = new ComboBox { IsEditable = true, Width = 300, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var f in Fonts.SystemFontFamilies.Select(f => f.Source).OrderBy(x => x)) fonts.Items.Add(f);
        fonts.Text = s.FontFamily;
        fonts.LostFocus += (_, _) => s.FontFamily = fonts.Text;
        fonts.SelectionChanged += (_, _) => { if (fonts.SelectedItem is string f) s.FontFamily = f; };
        sp.Children.Add(fonts);
        var sizes = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        sizes.Children.Add(Num("Schriftgröße Skript:", s.EditorFontSize, v => s.EditorFontSize = v));
        sizes.Children.Add(Num("Schriftgröße Konsole:", s.ConsoleFontSize, v => s.ConsoleFontSize = v));
        sizes.Children.Add(Num("Zoom (%):", s.Zoom, v => s.Zoom = (int)v));
        sp.Children.Add(sizes);

        // Bereiche
        sp.Children.Add(Label("Bereichsfarben:", 14));
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        void Row(string text, Func<string> get, Action<string> set)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
            var c = ColorBox(get(), set);
            Grid.SetRow(l, g.RowDefinitions.Count - 1); Grid.SetRow(c, g.RowDefinitions.Count - 1); Grid.SetColumn(c, 1);
            g.Children.Add(l); g.Children.Add(c);
        }
        Row("Skriptbereich – Hintergrund", () => s.ScriptBack, v => s.ScriptBack = v);
        Row("Skriptbereich – Text", () => s.ScriptFore, v => s.ScriptFore = v);
        Row("Konsolenbereich – Hintergrund", () => s.ConsoleBack, v => s.ConsoleBack = v);
        Row("Konsolenbereich – Text", () => s.ConsoleFore, v => s.ConsoleFore = v);
        sp.Children.Add(g);

        // Token
        sp.Children.Add(Label("Token-Farben:", 14));
        var which = new ComboBox { Width = 300, HorizontalAlignment = HorizontalAlignment.Left, Items = { "Skriptbereich-Token", "Konsolenbereich-Token" }, SelectedIndex = 0 };
        sp.Children.Add(which);
        var tokens = new ContentControl();
        void Fill()
        {
            bool console = which.SelectedIndex == 1;
            var store = console ? s.ConsoleTokenColors : s.TokenColors;
            var dark = Theme.ParseColor(console ? s.ConsoleBack : s.ScriptBack);
            bool isDark = 0.299 * dark.R + 0.587 * dark.G + 0.114 * dark.B < 128;
            var defaults = console ? (isDark ? Theme.DefaultConsoleTokenColors : Theme.DefaultTokenColors) : (isDark ? Theme.DarkTokenColors : Theme.DefaultTokenColors);
            var tg = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            tg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
            tg.ColumnDefinitions.Add(new ColumnDefinition());
            foreach (var t in Enum.GetValues<PSTokenType>().Where(t => t is not (PSTokenType.NewLine or PSTokenType.Position)))
            {
                tg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var l = new TextBlock { Text = t.ToString(), VerticalAlignment = VerticalAlignment.Center };
                var key = t.ToString();
                var c = ColorBox(store.TryGetValue(key, out var h) ? h : defaults.TryGetValue(t, out var d) ? d : "#000000", v => store[key] = v);
                Grid.SetRow(l, tg.RowDefinitions.Count - 1); Grid.SetRow(c, tg.RowDefinitions.Count - 1); Grid.SetColumn(c, 1);
                tg.Children.Add(l); tg.Children.Add(c);
            }
            var resetTok = new Button { Content = "Token-Farben zurücksetzen", HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 6, 0, 0) };
            resetTok.Click += (_, _) => { store.Clear(); Fill(); };
            var sp2 = new StackPanel();
            sp2.Children.Add(tg); sp2.Children.Add(resetTok);
            tokens.Content = sp2;
        }
        which.SelectionChanged += (_, _) => Fill();
        Fill();
        sp.Children.Add(tokens);
        return sp;
    }

    static TextBlock Label(string t, double top = 0) => new() { Text = t, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, top, 0, 4) };

    static FrameworkElement Num(string label, double value, Action<double> set)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 18, 4) };
        sp.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        var tb = new TextBox { Text = value.ToString(System.Globalization.CultureInfo.CurrentCulture), Width = 56, Padding = new Thickness(2) };
        tb.TextChanged += (_, _) => { if (double.TryParse(tb.Text, out var v) && v > 0) set(v); };
        sp.Children.Add(tb);
        return sp;
    }

    /// <summary>Farbfeld + Farbname oder #RRGGBB.</summary>
    static FrameworkElement ColorBox(string value, Action<string> set)
    {
        var dp = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
        var swatch = new Border { Width = 34, Height = 20, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 6, 0) };
        var cb = new ComboBox { IsEditable = true, Width = 200, HorizontalAlignment = HorizontalAlignment.Left, ItemsSource = ColorNames, Text = value };
        void Update()
        {
            try
            {
                var c = (Color)ColorConverter.ConvertFromString(cb.Text.Trim());
                swatch.Background = new SolidColorBrush(c);
                set(Theme.Hex(c));
            }
            catch { swatch.Background = Brushes.Transparent; }
        }
        cb.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => Update()));
        cb.SelectionChanged += (_, _) => cb.Dispatcher.BeginInvoke(Update, DispatcherPriority.Background);
        DockPanel.SetDock(swatch, Dock.Left);
        dp.Children.Add(swatch);
        dp.Children.Add(cb);
        try { swatch.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value)); } catch { }
        return dp;
    }

    // ------------------------------------------------------------------ Allgemein
    FrameworkElement General()
    {
        var sp = new StackPanel { Margin = new Thickness(12) };
        CheckBox C(string text, bool v, Action<bool> set)
        {
            var c = new CheckBox { Content = text, IsChecked = v, Margin = new Thickness(0, 3, 0, 3) };
            c.Checked += (_, _) => set(true); c.Unchecked += (_, _) => set(false);
            sp.Children.Add(c);
            return c;
        }
        sp.Children.Add(Label("Einstellungen speichern:"));
        var w = new WrapPanel();
        w.Children.Add(Num("Anzahl zuletzt verwendeter Dateien:", s.MruCount, v => s.MruCount = Math.Clamp((int)v, 1, 32)));
        w.Children.Add(Num("Automatisch speichern alle (Minuten):", s.AutoSaveMinutes, v => s.AutoSaveMinutes = Math.Clamp((int)v, 1, 60)));
        sp.Children.Add(w);
        sp.Children.Add(Label("Verhalten des Skriptbereichs:", 12));
        C("Warnung anzeigen, wenn dieselbe Datei in mehreren PowerShell-Registerkarten geöffnet wird", s.ShowWarningForDuplicateFiles, v => s.ShowWarningForDuplicateFiles = v);
        C("Vor dem Speichern beim Ausführen (F5) nachfragen", s.ShowWarningBeforeSavingOnRun, v => s.ShowWarningBeforeSavingOnRun = v);
        C("Zeilennummern anzeigen", s.ShowLineNumbers, v => s.ShowLineNumbers = v);
        C("Gliederung anzeigen", s.ShowOutlining, v => s.ShowOutlining = v);
        C("Aktuelle Zeile hervorheben", s.HighlightCurrentLine, v => s.HighlightCurrentLine = v);
        C("Tab-Taste vervollständigt im Skriptbereich (direkt hinter einem Wort)", s.TabCompletionInScript, v => s.TabCompletionInScript = v);
        sp.Children.Add(Label("IntelliSense:", 12));
        C("IntelliSense im Skriptbereich anzeigen", s.IntellisenseScript, v => s.IntellisenseScript = v);
        C("IntelliSense im Konsolenbereich anzeigen", s.IntellisenseConsole, v => s.IntellisenseConsole = v);
        sp.Children.Add(Label("Sonstiges:", 12));
        C("Symbolleiste anzeigen", s.ShowToolBar, v => s.ShowToolBar = v);
        C("Konsole: lange Zeilen umbrechen", s.ConsoleWordWrap, v => s.ConsoleWordWrap = v);
        C("Konsole: bei neuer Ausgabe immer ans Ende springen", s.ConsoleAutoScroll, v => s.ConsoleAutoScroll = v);
        C("Profile beim Start laden (gilt ab der nächsten PowerShell-Registerkarte)", s.LoadProfiles, v => s.LoadProfiles = v);
        C("Lokale Hilfe statt Online-Hilfe verwenden (F1)", s.UseLocalHelp, v => s.UseLocalHelp = v);
        sp.Children.Add(Label("PowerShell-Prozesse (gilt ab der nächsten PowerShell-Registerkarte):", 12));
        C("Jede PowerShell-Registerkarte in einem eigenen Prozess (empfohlen)", s.SeparateProcesses, v => s.SeparateProcesses = v);
        C("Neueste Microsoft-Anmeldebibliothek (MSAL) beim Start vorab laden (nur für ältere Module mit MSAL-Konflikten nötig)", s.PreloadIdentity, v => s.PreloadIdentity = v);
        C("Skripte, die Windows PowerShell 5.1 brauchen (#Requires -PSEdition Desktop, Connect-PnPOnline -UseWebLogin), bei F5/F8 automatisch in einer 5.1-Registerkarte ausführen", s.AutoWindowsPowerShell, v => s.AutoWindowsPowerShell = v);
        C("Abbrechen (Strg+Pause): reagiert der Befehl nicht innerhalb von 3 Sekunden, die PowerShell der Registerkarte ohne Rückfrage neu starten", s.AutoKillHung, v => s.AutoKillHung = v);
        return new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }
}

/// <summary>Automatische Sicherung ungespeicherter Dateien (%APPDATA%\ISE7\AutoSave) und Wiederherstellung nach Absturz.</summary>
public sealed class AutoSave
{
    readonly MainWindow mw;
    readonly DispatcherTimer timer = new();
    static string Dir => Path.Combine(Settings.Dir, "AutoSave");
    sealed record Meta(string? Path, string Title, string? Remote);

    public AutoSave(MainWindow mw)
    {
        this.mw = mw;
        timer.Tick += (_, _) => SaveAll();
    }

    public void Restart(int minutes)
    {
        timer.Stop();
        timer.Interval = TimeSpan.FromMinutes(Math.Clamp(minutes, 1, 60));
        timer.Start();
    }

    void SaveAll()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            foreach (var tab in mw.Tabs)
                foreach (var f in tab.AllFiles)
                {
                    if (!f.Dirty) { Forget(f); continue; }
                    File.WriteAllText(Path.Combine(Dir, f.AutoSaveId + ".ps1"), f.Editor.Text, new System.Text.UTF8Encoding(true));
                    File.WriteAllText(Path.Combine(Dir, f.AutoSaveId + ".json"), JsonSerializer.Serialize(new Meta(f.FilePath, f.Title, f.RemoteComputer)));
                }
        }
        catch { }
    }

    public void Forget(ScriptTab t)
    {
        try
        {
            File.Delete(Path.Combine(Dir, t.AutoSaveId + ".ps1"));
            File.Delete(Path.Combine(Dir, t.AutoSaveId + ".json"));
        }
        catch { }
    }

    public void ClearAll()
    {
        try
        {
            if (!Directory.Exists(Dir)) return;
            foreach (var f in Directory.GetFiles(Dir)) if (f.EndsWith(".ps1") || f.EndsWith(".json")) File.Delete(f);
        }
        catch { }
    }

    /// <summary>Beim Start: übriggebliebene Sicherungen (Absturz) wiederherstellen.</summary>
    public List<(string Text, string? Path, string Title)> Recover()
    {
        var list = new List<(string, string?, string)>();
        try
        {
            if (!Directory.Exists(Dir)) return list;
            foreach (var j in Directory.GetFiles(Dir, "*.json"))
            {
                var ps1 = Path.ChangeExtension(j, ".ps1");
                if (!File.Exists(ps1)) continue;
                var m = JsonSerializer.Deserialize<Meta>(File.ReadAllText(j));
                if (m == null) continue;
                list.Add((File.ReadAllText(ps1), m.Remote == null ? m.Path : null, m.Remote != null ? $"[{m.Remote}] {m.Title}" : m.Title));
            }
            ClearAll();
        }
        catch { }
        return list;
    }
}
