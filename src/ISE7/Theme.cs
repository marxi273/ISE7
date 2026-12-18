// Copyright (c) 2026 Marcel Baumann-Marx (marxi273)
// SPDX-License-Identifier: GPL-3.0-or-later
// ISE7 – https://github.com/marxi273/ISE7

using System;
using System.Collections.Generic;
using System.Linq;
using System.Management.Automation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Ise7;

/// <summary>Farben: Skript-/Konsolenbereich, Token-Farben (wie $psISE.Options.TokenColors), Konsolen-Palette.</summary>
static class Theme
{
    public static Brush ScriptBack { get; private set; } = Brushes.White;
    public static Brush ScriptFore { get; private set; } = Brushes.Black;
    public static Brush ConsoleBack { get; private set; } = Freeze(new SolidColorBrush(Color.FromRgb(0x01, 0x24, 0x56)));
    public static Brush ConsoleFore { get; private set; } = Freeze(new SolidColorBrush(Color.FromRgb(0xF5, 0xF5, 0xF5)));
    public static bool ConsoleIsDark { get; private set; } = true;
    public static bool ScriptIsDark { get; private set; }
    public static readonly Brush BreakpointBack = Freeze(new SolidColorBrush(Color.FromArgb(0x50, 0xE5, 0x14, 0x00)));
    public static readonly Brush BreakpointDot = Freeze(new SolidColorBrush(Color.FromRgb(0xC5, 0x0F, 0x1F)));
    public static readonly Brush DebugLineBack = Freeze(new SolidColorBrush(Color.FromArgb(0xA0, 0xFF, 0xEB, 0x3B)));
    public static readonly Brush ExecutedBack = Freeze(new SolidColorBrush(Color.FromArgb(0x70, 0x99, 0xC9, 0xFF)));
    public static readonly Brush BraceBack = Freeze(new SolidColorBrush(Color.FromArgb(0x60, 0x90, 0x90, 0x90)));
    public static readonly Pen ErrorPen = FreezePen(new Pen(new SolidColorBrush(Color.FromRgb(0xE0, 0x10, 0x10)), 1));

    public static readonly Dictionary<PSTokenType, Brush> TokenBrushes = new();
    public static readonly Dictionary<PSTokenType, Brush> ConsoleTokenBrushes = new();
    public static event Action? Changed;

    // Standardfarben der Windows PowerShell ISE (Skriptbereich hell)
    public static readonly IReadOnlyDictionary<PSTokenType, string> DefaultTokenColors = new Dictionary<PSTokenType, string>
    {
        [PSTokenType.Attribute] = "#00BFFF", [PSTokenType.Command] = "#0000FF", [PSTokenType.CommandArgument] = "#8A2BE2",
        [PSTokenType.CommandParameter] = "#000080", [PSTokenType.Comment] = "#006400", [PSTokenType.GroupEnd] = "#000000",
        [PSTokenType.GroupStart] = "#000000", [PSTokenType.Keyword] = "#00008B", [PSTokenType.LineContinuation] = "#000000",
        [PSTokenType.LoopLabel] = "#00008B", [PSTokenType.Member] = "#000000", [PSTokenType.NewLine] = "#000000",
        [PSTokenType.Number] = "#800080", [PSTokenType.Operator] = "#A9A9A9", [PSTokenType.Position] = "#000000",
        [PSTokenType.StatementSeparator] = "#000000", [PSTokenType.String] = "#8B0000", [PSTokenType.Type] = "#008080",
        [PSTokenType.Unknown] = "#000000", [PSTokenType.Variable] = "#FF4500",
    };

    // Standardfarben der ISE-Konsole (dunkelblau)
    public static readonly IReadOnlyDictionary<PSTokenType, string> DefaultConsoleTokenColors = new Dictionary<PSTokenType, string>
    {
        [PSTokenType.Attribute] = "#B0C4DE", [PSTokenType.Command] = "#E0FFFF", [PSTokenType.CommandArgument] = "#EE82EE",
        [PSTokenType.CommandParameter] = "#FFE4B5", [PSTokenType.Comment] = "#98FB98", [PSTokenType.GroupEnd] = "#F5F5F5",
        [PSTokenType.GroupStart] = "#F5F5F5", [PSTokenType.Keyword] = "#E0FFFF", [PSTokenType.LineContinuation] = "#F5F5F5",
        [PSTokenType.LoopLabel] = "#E0FFFF", [PSTokenType.Member] = "#F5F5F5", [PSTokenType.NewLine] = "#F5F5F5",
        [PSTokenType.Number] = "#FFE4C4", [PSTokenType.Operator] = "#D3D3D3", [PSTokenType.Position] = "#F5F5F5",
        [PSTokenType.StatementSeparator] = "#F5F5F5", [PSTokenType.String] = "#DB7093", [PSTokenType.Type] = "#F0E68C",
        [PSTokenType.Unknown] = "#F5F5F5", [PSTokenType.Variable] = "#FF4500",
    };

    // dunkler Skriptbereich
    public static readonly IReadOnlyDictionary<PSTokenType, string> DarkTokenColors = new Dictionary<PSTokenType, string>
    {
        [PSTokenType.Attribute] = "#4EC9B0", [PSTokenType.Command] = "#DCDCAA", [PSTokenType.CommandArgument] = "#D7BA7D",
        [PSTokenType.CommandParameter] = "#9CDCFE", [PSTokenType.Comment] = "#6A9955", [PSTokenType.GroupEnd] = "#DCDCDC",
        [PSTokenType.GroupStart] = "#DCDCDC", [PSTokenType.Keyword] = "#569CD6", [PSTokenType.LineContinuation] = "#DCDCDC",
        [PSTokenType.LoopLabel] = "#569CD6", [PSTokenType.Member] = "#DCDCDC", [PSTokenType.NewLine] = "#DCDCDC",
        [PSTokenType.Number] = "#B5CEA8", [PSTokenType.Operator] = "#B4B4B4", [PSTokenType.Position] = "#DCDCDC",
        [PSTokenType.StatementSeparator] = "#DCDCDC", [PSTokenType.String] = "#CE9178", [PSTokenType.Type] = "#4EC9B0",
        [PSTokenType.Unknown] = "#DCDCDC", [PSTokenType.Variable] = "#FF8C5A",
    };

    public sealed record Preset(string Name, string ScriptBack, string ScriptFore, string ConsoleBack, string ConsoleFore,
        IReadOnlyDictionary<PSTokenType, string> Tokens, IReadOnlyDictionary<PSTokenType, string> ConsoleTokens, double? EditorSize = null, double? ConsoleSize = null);

    public static readonly Preset[] Presets =
    {
        new("Standard", "#FFFFFF", "#000000", "#012456", "#F5F5F5", DefaultTokenColors, DefaultConsoleTokenColors),
        new("Dunkle Konsole, dunkler Editor", "#1E1E1E", "#DCDCDC", "#1E1E1E", "#F5F5F5", DarkTokenColors, DefaultConsoleTokenColors),
        new("Helle Konsole, heller Editor", "#FFFFFF", "#000000", "#FFFFFF", "#000000", DefaultTokenColors, DefaultTokenColors),
        new("Präsentation", "#FFFFFF", "#000000", "#012456", "#F5F5F5", DefaultTokenColors, DefaultConsoleTokenColors, 20, 18),
        new("Hoher Kontrast", "#000000", "#FFFFFF", "#000000", "#FFFFFF", new Dictionary<PSTokenType, string>
        {
            [PSTokenType.Command] = "#FFFF00", [PSTokenType.CommandParameter] = "#00FFFF", [PSTokenType.String] = "#00FF00",
            [PSTokenType.Variable] = "#FF80FF", [PSTokenType.Comment] = "#C0C0C0", [PSTokenType.Keyword] = "#80C0FF",
            [PSTokenType.Type] = "#FFC080", [PSTokenType.Number] = "#FFFFFF", [PSTokenType.Attribute] = "#FFC080",
        }, DefaultConsoleTokenColors),
    };

    static readonly Brush[] darkPalette = Palette("#0C0C0C", "#5A8CFF", "#3FBF3F", "#3AB7C8", "#E05858", "#C875D0", "#D7BA4E", "#CCCCCC",
        "#9A9A9A", "#82AAFF", "#6BE06B", "#7FE7F0", "#FF7070", "#F08CF8", "#FFF07A", "#FFFFFF");
    static readonly Brush[] lightPalette = Palette("#000000", "#00008B", "#006400", "#008B8B", "#8B0000", "#8B008B", "#8B6508", "#606060",
        "#505050", "#0000FF", "#008000", "#007C8C", "#D00000", "#B000B0", "#9A7400", "#303030");

    static Brush[] Palette(params string[] hex) => hex.Select(h => (Brush)Freeze(new SolidColorBrush(ParseColor(h)))).ToArray();

    /// <summary>ConsoleColor → gut lesbare Farbe auf dem Konsolenhintergrund.</summary>
    public static Brush For(ConsoleColor c) => (ConsoleIsDark ? darkPalette : lightPalette)[(int)c];

    /// <summary>Nächstliegende ConsoleColor zu einer Farbe (für $psISE.Options.ErrorForegroundColor usw.).</summary>
    public static ConsoleColor Nearest(Color c)
    {
        var pal = ConsoleIsDark ? darkPalette : lightPalette;
        int best = 0; double bd = double.MaxValue;
        for (int i = 0; i < 16; i++)
        {
            var p = ((SolidColorBrush)pal[i]).Color;
            double d = Math.Pow(p.R - c.R, 2) + Math.Pow(p.G - c.G, 2) + Math.Pow(p.B - c.B, 2);
            if (d < bd) { bd = d; best = i; }
        }
        return (ConsoleColor)best;
    }

    public static Color ColorOf(ConsoleColor c) => ((SolidColorBrush)For(c)).Color;

    public static Color ParseColor(string s)
    {
        try { return (Color)ColorConverter.ConvertFromString(s.StartsWith('#') || s.Length == 0 ? s : s); }
        catch { return Colors.Black; }
    }

    public static string Hex(Color c) => c.A == 255 ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";

    static bool IsDark(Color c) => 0.299 * c.R + 0.587 * c.G + 0.114 * c.B < 128;

    /// <summary>Farben aus den Einstellungen übernehmen und alle Ansichten informieren.</summary>
    public static void Apply(Settings s)
    {
        var sb = ParseColor(s.ScriptBack);
        ScriptBack = Freeze(new SolidColorBrush(sb));
        ScriptFore = Freeze(new SolidColorBrush(ParseColor(s.ScriptFore)));
        var cb = ParseColor(s.ConsoleBack);
        ConsoleBack = Freeze(new SolidColorBrush(cb));
        ConsoleFore = Freeze(new SolidColorBrush(ParseColor(s.ConsoleFore)));
        ConsoleIsDark = IsDark(cb);
        ScriptIsDark = IsDark(sb);
        Fill(TokenBrushes, ScriptIsDark ? DarkTokenColors : DefaultTokenColors, s.TokenColors);
        Fill(ConsoleTokenBrushes, ConsoleIsDark ? DefaultConsoleTokenColors : DefaultTokenColors, s.ConsoleTokenColors);
        Changed?.Invoke();
    }

    static void Fill(Dictionary<PSTokenType, Brush> target, IReadOnlyDictionary<PSTokenType, string> defaults, Dictionary<string, string> overrides)
    {
        target.Clear();
        foreach (PSTokenType t in Enum.GetValues<PSTokenType>())
        {
            var hex = overrides.TryGetValue(t.ToString(), out var o) ? o : defaults.TryGetValue(t, out var d) ? d : null;
            if (hex != null) target[t] = Freeze(new SolidColorBrush(ParseColor(hex)));
        }
    }

    public static void ApplyPreset(Settings s, Preset p)
    {
        s.ThemeName = p.Name;
        s.ScriptBack = p.ScriptBack; s.ScriptFore = p.ScriptFore; s.ConsoleBack = p.ConsoleBack; s.ConsoleFore = p.ConsoleFore;
        s.TokenColors = p.Tokens == DefaultTokenColors || p.Tokens == DarkTokenColors ? new() : p.Tokens.ToDictionary(k => k.Key.ToString(), k => k.Value);
        s.ConsoleTokenColors = p.ConsoleTokens == DefaultConsoleTokenColors || p.ConsoleTokens == DefaultTokenColors ? new() : p.ConsoleTokens.ToDictionary(k => k.Key.ToString(), k => k.Value);
        if (p.EditorSize is { } e) { s.EditorFontSize = e; s.Zoom = 100; }
        if (p.ConsoleSize is { } c) s.ConsoleFontSize = c;
        if (p.Name == "Standard") { s.EditorFontSize = 12; s.ConsoleFontSize = 12; s.FontFamily = new Settings().FontFamily; }
        Apply(s);
    }

    static T Freeze<T>(T b) where T : Freezable { b.Freeze(); return b; }
    static Pen FreezePen(Pen p) { p.Freeze(); return p; }
}

/// <summary>
/// Farben der Programmoberfläche (Menü, Symbolleiste, Registerkarten, Statusleiste …) für Hell und Dunkel.
/// Die Pinsel sind veränderlich: Umschalten ändert nur ihre Farbe, alle Elemente, die sie benutzen, folgen sofort.
/// Dunkel nutzt zusätzlich das Fluent-Design von WPF (ThemeMode.Dark) für Menüs, Bildlaufleisten, Listen, Eingabefelder.
/// </summary>
static class Chrome
{
    public static bool IsDark { get; private set; }
    public static readonly SolidColorBrush Bar = new(), Status = new(), Strip = new(), TabActive = new(), TabInactive = new(), TabBorder = new(),
        Splitter = new(), Pane = new(), DebugBar = new(), Icon = new(), WindowBack = new(), Text = new(), GridLines = new(), GridAlt = new(), DimText = new();

    static Chrome() => Set(false);

    static void Set(bool dark)
    {
        IsDark = dark;
        static Color C(string h) => (Color)ColorConverter.ConvertFromString(h);
        Bar.Color = dark ? C("#2D2D30") : C("#F5F6F7");
        Status.Color = dark ? C("#252526") : C("#EEEEF2");
        Strip.Color = dark ? C("#252526") : C("#E9ECF0");
        TabActive.Color = dark ? C("#1E1E1E") : Colors.White;
        TabInactive.Color = dark ? C("#333337") : C("#DADFE6");
        TabBorder.Color = dark ? C("#3F3F46") : C("#B8C0CC");
        Splitter.Color = dark ? C("#3F3F46") : C("#DDDDDD");
        Pane.Color = dark ? C("#252526") : C("#FAFAFB");
        DebugBar.Color = dark ? C("#4A4220") : C("#FFF4C2");
        Icon.Color = dark ? C("#DCDCDC") : C("#303030");
        WindowBack.Color = dark ? C("#202020") : SystemColors.WindowColor;
        Text.Color = dark ? C("#F0F0F0") : SystemColors.ControlTextColor;
        GridLines.Color = dark ? C("#3F3F46") : C("#E4E4E4");
        GridAlt.Color = dark ? C("#26282E") : C("#F7F9FC");
        DimText.Color = dark ? C("#A0A0A0") : C("#696969");
    }

    /// <summary>"Hell", "Dunkel" oder "System" (wie Windows-Apps) → tatsächlich dunkel?</summary>
    public static bool Resolve(string mode) => mode switch
    {
        "Dunkel" => true,
        "System" => WindowsAppsDark(),
        _ => false,
    };

    static bool WindowsAppsDark()
    {
        try { return Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is int v && v == 0; }
        catch { return false; }
    }

    static bool hooked, applied;

    /// <summary>Oberfläche hell/dunkel schalten (alle offenen und künftigen Fenster).</summary>
    public static void Apply(bool dark)
    {
        if (!hooked)
        {   // jedes Fenster: Hintergrund/Text und Titelleiste passend
            hooked = true;
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, _) => { if (s is Window w) Paint(w); }));
        }
        if (dark == IsDark && applied) return;
        Set(dark);
        if (Application.Current is { } app)
        {
            applied = true;
#pragma warning disable WPF0001
            try { app.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.None; } catch { }
#pragma warning restore WPF0001
            foreach (Window w in app.Windows) Paint(w);
        }
    }

    static void Paint(Window w)
    {
        if (w.AllowsTransparency) return;
        var bg = w.ReadLocalValue(Control.BackgroundProperty);
        if (bg == DependencyProperty.UnsetValue || bg == SystemColors.WindowBrush || bg == WindowBack) w.Background = WindowBack;
        w.Foreground = Text;
        SetDarkTitleBar(w, IsDark);
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public static void SetDarkTitleBar(Window w, bool dark)
    {
        try
        {
            var h = new System.Windows.Interop.WindowInteropHelper(w).Handle;
            if (h == IntPtr.Zero) return;
            int v = dark ? 1 : 0;
            if (DwmSetWindowAttribute(h, 20, ref v, sizeof(int)) != 0) DwmSetWindowAttribute(h, 19, ref v, sizeof(int));   // 19 = ältere Windows-10-Builds
        }
        catch { }
    }
}
