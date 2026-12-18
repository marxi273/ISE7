// Copyright (c) 2026 Marcel Baumann-Marx (marxi273)
// SPDX-License-Identifier: GPL-3.0-or-later
// ISE7 – https://github.com/marxi273/ISE7

using System;
using System.Collections.Generic;
using System.Security;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;

namespace Ise7;

static class Dialogs
{
    static Window Make(Window owner, string title, double width)
    {
        return new Window
        {
            Title = title, Owner = owner, Width = width, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, FontSize = 13,
            Background = Chrome.WindowBack,
        };
    }

    static Button Btn(string text, bool isDefault = false, bool isCancel = false) => new()
    {
        Content = text, MinWidth = 90, Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(10, 4, 10, 4), IsDefault = isDefault, IsCancel = isCancel,
    };

    /// <summary>$Host.UI.PromptForChoice – Knöpfe je Auswahl. Rückgabe Index oder -1 (abgebrochen).</summary>
    public static int Choice(Window owner, string caption, string message, IReadOnlyList<(string Label, string Help)> choices, int def)
    {
        var w = Make(owner, string.IsNullOrEmpty(caption) ? "ISE7" : caption, 480);
        var sp = new StackPanel { Margin = new Thickness(16) };
        sp.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14) });
        var wp = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        int result = -1;
        for (int i = 0; i < choices.Count; i++)
        {
            var idx = i;
            var label = choices[i].Label.Replace("_", "__").Replace("&", "_");
            var b = Btn(label, i == def);
            if (!string.IsNullOrEmpty(choices[i].Help)) b.ToolTip = choices[i].Help;
            b.Margin = new Thickness(6, 4, 0, 0);
            b.Click += (_, _) => { result = idx; w.DialogResult = true; };
            wp.Children.Add(b);
        }
        sp.Children.Add(wp);
        w.Content = sp;
        w.ShowDialog();
        return result;
    }

    /// <summary>Get-Credential.</summary>
    public static (string User, SecureString Password)? Credential(Window owner, string caption, string message, string? user)
    {
        var w = Make(owner, string.IsNullOrEmpty(caption) ? "Anmeldeinformationen" : caption, 420);
        var sp = new StackPanel { Margin = new Thickness(16) };
        if (!string.IsNullOrEmpty(message)) sp.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        sp.Children.Add(new TextBlock { Text = "Benutzername:" });
        var u = new TextBox { Text = user ?? "", Margin = new Thickness(0, 2, 0, 8), Padding = new Thickness(3) };
        sp.Children.Add(u);
        sp.Children.Add(new TextBlock { Text = "Kennwort:" });
        var p = new PasswordBox { Margin = new Thickness(0, 2, 0, 14), Padding = new Thickness(3) };
        sp.Children.Add(p);
        var bp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = Btn("OK", true); var cancel = Btn("Abbrechen", isCancel: true);
        ok.Click += (_, _) => w.DialogResult = true;
        bp.Children.Add(ok); bp.Children.Add(cancel);
        sp.Children.Add(bp);
        w.Content = sp;
        w.Loaded += (_, _) => { if (string.IsNullOrEmpty(u.Text)) u.Focus(); else p.Focus(); };
        if (w.ShowDialog() != true) return null;
        return (u.Text, p.SecurePassword);
    }

    public static string? Input(Window owner, string title, string label, string value = "")
    {
        var w = Make(owner, title, 360);
        var sp = new StackPanel { Margin = new Thickness(16) };
        sp.Children.Add(new TextBlock { Text = label });
        var t = new TextBox { Text = value, Margin = new Thickness(0, 4, 0, 14), Padding = new Thickness(3) };
        sp.Children.Add(t);
        var bp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = Btn("OK", true); var cancel = Btn("Abbrechen", isCancel: true);
        ok.Click += (_, _) => w.DialogResult = true;
        bp.Children.Add(ok); bp.Children.Add(cancel);
        sp.Children.Add(bp);
        w.Content = sp;
        w.Loaded += (_, _) => { t.Focus(); t.SelectAll(); };
        return w.ShowDialog() == true ? t.Text : null;
    }

    /// <summary>Datei → Neue Remote-PowerShell-Registerkarte (Strg+Umschalt+R).</summary>
    public static (string Computer, string? User)? RemoteTab(Window owner)
    {
        var w = Make(owner, "Neue Remote-PowerShell-Registerkarte", 400);
        var sp = new StackPanel { Margin = new Thickness(16) };
        sp.Children.Add(new TextBlock { Text = "Computer:" });
        var c = new TextBox { Margin = new Thickness(0, 2, 0, 8), Padding = new Thickness(3) };
        sp.Children.Add(c);
        sp.Children.Add(new TextBlock { Text = "Benutzername (leer = aktuelle Anmeldung):" });
        var u = new TextBox { Margin = new Thickness(0, 2, 0, 14), Padding = new Thickness(3) };
        sp.Children.Add(u);
        var bp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = Btn("Verbinden", true); var cancel = Btn("Abbrechen", isCancel: true);
        ok.Click += (_, _) => { if (c.Text.Trim().Length > 0) w.DialogResult = true; };
        bp.Children.Add(ok); bp.Children.Add(cancel);
        sp.Children.Add(bp);
        w.Content = sp;
        w.Loaded += (_, _) => c.Focus();
        if (w.ShowDialog() != true) return null;
        return (c.Text.Trim(), string.IsNullOrWhiteSpace(u.Text) ? null : u.Text.Trim());
    }

    public static void About(Window owner, string psVersion)
    {
        MessageBox.Show(owner,
            $"ISE7 {typeof(Dialogs).Assembly.GetName().Version?.ToString(3)}\nIntegrated Scripting Environment für PowerShell {psVersion}\n\n" +
            "F5 Skript ausführen · F8 Auswahl ausführen · Strg+Pause Abbrechen\nF9 Haltepunkt · F10/F11 Schritt · Umschalt+F11 Rücksprung\n" +
            "Strg+T neue PowerShell-Registerkarte · Strg+Umschalt+R Remote-Registerkarte\n" +
            "Strg+J Snippets · Strg+Leertaste IntelliSense · Tab vervollständigt\n" +
            "Strg+1/2/3 Skriptbereich oben/rechts/maximiert · Strg+R Skriptbereich ein/aus\n" +
            "Strg+F oder Strg+F7 Suchen · Strg+H Ersetzen · Strg+G Gehe zu Zeile · Strg+] passende Klammer\n\n" +
            "Copyright © 2026 Marcel Baumann-Marx (marxi273)\n" +
            "Lizenz: GNU General Public License v3.0 oder später (GPL-3.0-or-later).\n" +
            "Dieses Programm wird ohne jede Gewährleistung bereitgestellt.\n" +
            "Quellcode und Lizenztext: https://github.com/marxi273/ISE7\n" +
            "Enthält PowerShell, .NET und AvalonEdit (MIT) u. a. – siehe THIRD-PARTY-NOTICES.txt im Programmordner.",
            "Über ISE7", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}

/// <summary>Suchen und Ersetzen (nicht modal).</summary>
sealed class ReplaceWindow : Window
{
    readonly Func<TextEditor?> editor;
    readonly TextBox find = new() { Padding = new Thickness(3), Margin = new Thickness(0, 2, 0, 8) };
    readonly TextBox repl = new() { Padding = new Thickness(3), Margin = new Thickness(0, 2, 0, 8) };
    readonly CheckBox matchCase = new() { Content = "Groß-/Kleinschreibung", Margin = new Thickness(0, 0, 12, 0) };
    readonly CheckBox regex = new() { Content = "Regulärer Ausdruck" };
    readonly TextBlock status = new() { Foreground = Brushes.Gray, Margin = new Thickness(0, 8, 0, 0) };

    public ReplaceWindow(Window owner, Func<TextEditor?> editor)
    {
        this.editor = editor;
        Owner = owner; Title = "Ersetzen"; Width = 420; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false; WindowStartupLocation = WindowStartupLocation.CenterOwner; FontSize = 13;
        var sp = new StackPanel { Margin = new Thickness(14) };
        sp.Children.Add(new TextBlock { Text = "Suchen nach:" }); sp.Children.Add(find);
        sp.Children.Add(new TextBlock { Text = "Ersetzen durch:" }); sp.Children.Add(repl);
        var cp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        cp.Children.Add(matchCase); cp.Children.Add(regex); sp.Children.Add(cp);
        var bp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        Button B(string t, Action a, bool def = false) { var b = new Button { Content = t, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(6, 0, 0, 0), IsDefault = def }; b.Click += (_, _) => a(); bp.Children.Add(b); return b; }
        B("Weitersuchen", () => FindNext(), true);
        B("Ersetzen", ReplaceOne);
        B("Alle ersetzen", ReplaceAll);
        B("Schließen", Close);
        sp.Children.Add(bp); sp.Children.Add(status);
        Content = sp;
        Loaded += (_, _) => { find.Focus(); find.SelectAll(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    public void Prefill(string s) { if (!string.IsNullOrEmpty(s) && !s.Contains('\n')) find.Text = s; }

    Regex? Rx()
    {
        if (find.Text.Length == 0) return null;
        try
        {
            var pattern = regex.IsChecked == true ? find.Text : Regex.Escape(find.Text);
            return new Regex(pattern, (matchCase.IsChecked == true ? RegexOptions.None : RegexOptions.IgnoreCase) | RegexOptions.Multiline);
        }
        catch (ArgumentException ex) { status.Text = ex.Message; return null; }
    }

    bool FindNext()
    {
        var ed = editor(); var rx = Rx();
        if (ed == null || rx == null) return false;
        var m = rx.Match(ed.Text, ed.SelectionStart + ed.SelectionLength);
        if (!m.Success) m = rx.Match(ed.Text, 0);
        if (!m.Success) { status.Text = "Nicht gefunden."; return false; }
        ed.Select(m.Index, m.Length);
        ed.ScrollTo(ed.Document.GetLineByOffset(m.Index).LineNumber, 0);
        status.Text = "";
        return true;
    }

    void ReplaceOne()
    {
        var ed = editor(); var rx = Rx();
        if (ed == null || rx == null) return;
        var m = rx.Match(ed.SelectedText);
        if (ed.SelectionLength > 0 && m.Success && m.Length == ed.SelectionLength)
            ed.Document.Replace(ed.SelectionStart, ed.SelectionLength, regex.IsChecked == true ? m.Result(repl.Text) : repl.Text);
        FindNext();
    }

    void ReplaceAll()
    {
        var ed = editor(); var rx = Rx();
        if (ed == null || rx == null) return;
        int n = 0;
        var result = rx.Replace(ed.Text, m => { n++; return regex.IsChecked == true ? m.Result(repl.Text) : repl.Text; });
        if (n > 0)
        {
            ed.Document.BeginUpdate();
            ed.Document.Replace(0, ed.Document.TextLength, result);
            ed.Document.EndUpdate();
        }
        status.Text = $"{n} Stelle(n) ersetzt.";
    }
}
