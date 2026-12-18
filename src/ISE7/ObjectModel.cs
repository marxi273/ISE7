// Copyright (c) 2026 Marcel Baumann-Marx (marxi273)
// SPDX-License-Identifier: GPL-3.0-or-later
// ISE7 – https://github.com/marxi273/ISE7

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management.Automation;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Ise7;

// Das ISE-Skriptobjektmodell ($psISE) – gleiche Namen wie in der Windows PowerShell ISE, damit Profile und Add-Ons funktionieren.
// Alle Zugriffe kommen vom Engine-Thread und werden auf den UI-Thread gebracht.

static class Ui
{
    public static T Run<T>(Func<T> f)
    {
        var d = Application.Current.Dispatcher;
        return d.CheckAccess() ? f() : d.Invoke(f);
    }
    public static void Run(Action a)
    {
        var d = Application.Current.Dispatcher;
        if (d.CheckAccess()) a(); else d.Invoke(a);
    }
}

/// <summary>$psISE</summary>
public sealed class ISEObjectModel
{
    readonly MainWindow mw;
    readonly PsTab owner;
    internal ISEObjectModel(MainWindow mw, PsTab owner) { this.mw = mw; this.owner = owner; }

    public PowerShellTab CurrentPowerShellTab => Ui.Run(() => owner.Obj);
    public ISEFile? CurrentFile => Ui.Run(() => owner.Current?.Obj);
    public PowerShellTabCollection PowerShellTabs => mw.TabsObj;
    public ISEOptions Options => mw.OptionsObj;
    public ISEAddOnTool? CurrentVisibleHorizontalTool => Ui.Run(() => mw.HorizontalTools.SelectedAddOnTool);
    public ISEAddOnTool? CurrentVisibleVerticalTool => Ui.Run(() => mw.VerticalTools.SelectedAddOnTool);

    // ---- ISE7-Erweiterungen (werden von Out-GridView, Show-Command, Get-Help -ShowWindow und psedit benutzt) ----

    /// <summary>Rückgabe: Indizes der ausgewählten Zeilen (oder null).</summary>
    public int[]? ShowGridView(string[] headers, object?[] rows, string title, string mode, bool wait)
    {
        var values = rows.Select(r => (r is PSObject p ? p.BaseObject : r) is IEnumerable e and not string
            ? e.Cast<object?>().Select(GridViewWindow.Unwrap).ToArray() : new[] { GridViewWindow.Unwrap(r) }).ToList();
        if (mode is "Single" or "Multiple" || wait)
        {
            var idx = Ui.Run(() =>
            {
                var w = new GridViewWindow(title, headers, values, mode) { Owner = mw };
                w.ShowDialog();
                return w.Result;
            });
            return idx?.ToArray();
        }
        Application.Current.Dispatcher.BeginInvoke(() => new GridViewWindow(title, headers, values, mode) { Owner = mw }.Show());
        return null;
    }

    public string? ShowCommand(object?[] meta, double width, double height, bool noCommonParameter, bool passThru)
    {
        var m = CmdMeta.From(meta.Select(o => o as PSObject ?? new PSObject(o)).ToList());
        return Ui.Run(() =>
        {
            if (m == null) { mw.ShowCommandsPane(null); return null; }
            return ShowCommandDialog.Show(mw, m, width, height, noCommonParameter, passThru);
        });
    }

    public void ShowHelp(string title, string text) => Application.Current.Dispatcher.BeginInvoke(() => mw.ShowHelpWindow(title, text));

    public void OpenFiles(string[] paths) => Ui.Run(() => { foreach (var p in paths) owner.OpenFile(p); });

    public override string ToString() => "Microsoft.PowerShell.Host.ISE.ObjectModelRoot (ISE7)";
}

/// <summary>$psISE.PowerShellTabs</summary>
public sealed class PowerShellTabCollection : IEnumerable<PowerShellTab>
{
    readonly MainWindow mw;
    internal PowerShellTabCollection(MainWindow mw) => this.mw = mw;
    public int Count => Ui.Run(() => mw.Tabs.Count);
    public PowerShellTab this[int i] => Ui.Run(() => mw.Tabs[i].Obj);
    public PowerShellTab SelectedPowerShellTab => Ui.Run(() => mw.Cur.Obj);
    public PowerShellTab Add() => Ui.Run(() => mw.NewPsTab().Obj);
    public void Remove(PowerShellTab tab) => Ui.Run(() => { mw.ClosePsTab(tab.Tab); });
    public void SetSelectedPowerShellTab(PowerShellTab tab) => Ui.Run(() => mw.SelectPsTab(tab.Tab));
    public IEnumerator<PowerShellTab> GetEnumerator() => Ui.Run(() => mw.Tabs.Select(t => t.Obj).ToList()).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>Eine PowerShell-Registerkarte ($psISE.CurrentPowerShellTab).</summary>
public sealed class PowerShellTab
{
    internal readonly PsTab Tab;
    readonly MainWindow mw;
    internal PowerShellTab(MainWindow mw, PsTab tab) { this.mw = mw; Tab = tab; Files = new ISEFileCollection(tab); ConsolePane = new ConsoleEditor(tab); AddOnsMenu = new ISEMenuItem("Add-Ons", null, null, mw.RefreshAddOnsMenu); Snippets = new ISESnippetCollection(); }

    public string DisplayName { get => Ui.Run(() => Tab.DisplayName); set => Ui.Run(() => Tab.DisplayName = value); }
    public ISEFileCollection Files { get; }
    public ISEMenuItem AddOnsMenu { get; }
    public ConsoleEditor ConsolePane { get; }
    public ConsoleEditor Output => ConsolePane;
    public ISESnippetCollection Snippets { get; }
    public bool CanInvoke => Tab.Engine.State == Ise7.Core.EngineState.Idle;
    public string Prompt => Tab.Engine.Prompt;
    public string StatusText => Ui.Run(() => mw.StatusFor(Tab));
    public bool ExpandedScript { get => Ui.Run(() => mw.Settings.ShowScriptPane); set => Ui.Run(() => mw.SetScriptPaneVisible(value)); }
    public bool ShowCommands { get => Ui.Run(() => mw.Settings.ShowCommands); set => Ui.Run(() => mw.SetShowCommands(value)); }
    public ISEAddOnToolCollection VerticalAddOnTools => mw.VerticalTools;
    public ISEAddOnToolCollection HorizontalAddOnTools => mw.HorizontalTools;
    public bool VerticalAddOnToolsPaneOpened { get => Ui.Run(() => mw.Settings.ShowCommands); set => Ui.Run(() => mw.SetShowCommands(value)); }
    public bool HorizontalAddOnToolsPaneOpened { get => Ui.Run(() => mw.HorizontalPaneOpen); set => Ui.Run(() => mw.HorizontalPaneOpen = value); }
    /// <summary>ISE7: Name des Remote-Rechners (Enter-PSSession) oder leer.</summary>
    public string? RemoteComputerName => Tab.Engine.RemoteName;

    /// <summary>Befehl in dieser Registerkarte ausführen (wie eingetippt).</summary>
    public void Invoke(object script)
    {
        var s = script is ScriptBlock sb ? sb.ToString() : script?.ToString() ?? "";
        Tab.Engine.Execute(s, s.Trim());
    }

    public void InvokeSynchronous(object script, bool useNewScope = true, int millisecondsTimeout = 500)
    {
        var s = script is ScriptBlock sb ? sb.ToString() : script?.ToString() ?? "";
        if (useNewScope) s = "& {" + s + "\n}";
        if (!Tab.Engine.ExecuteAndWait(s, null, millisecondsTimeout))
            throw new TimeoutException("Der Befehl wurde nicht innerhalb von " + millisecondsTimeout + " ms beendet.");
    }

    public override string ToString() => DisplayName;
}

/// <summary>$psISE.CurrentPowerShellTab.Files</summary>
public sealed class ISEFileCollection : IEnumerable<ISEFile>
{
    readonly PsTab tab;
    internal ISEFileCollection(PsTab tab) => this.tab = tab;
    public int Count => Ui.Run(() => tab.AllFiles.Count());
    public ISEFile this[int i] => Ui.Run(() => tab.AllFiles.ElementAt(i).Obj);
    public ISEFile? SelectedFile => Ui.Run(() => tab.Current?.Obj);
    public ISEFile Add() => Ui.Run(() => tab.NewFile().Obj);
    public ISEFile Add(string fullPath) => Ui.Run(() =>
    {
        var p = Path.GetFullPath(fullPath);
        if (!File.Exists(p)) throw new FileNotFoundException("Datei nicht gefunden", p);
        return (tab.OpenFile(p) ?? throw new IOException("Datei konnte nicht geöffnet werden: " + p)).Obj;
    });
    public void Remove(ISEFile file) => Remove(file, false);
    public void Remove(ISEFile file, bool force) => Ui.Run(() =>
    {
        if (!force && file.Script.Dirty) throw new InvalidOperationException("Die Datei hat ungespeicherte Änderungen. Remove($file, $true) schließt trotzdem.");
        tab.CloseFile(file.Script, true);
    });
    public void SetSelectedFile(ISEFile file) => Ui.Run(() => tab.SelectFile(file.Script));
    public IEnumerator<ISEFile> GetEnumerator() => Ui.Run(() => tab.AllFiles.Select(f => f.Obj).ToList()).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>Eine Datei im Skriptbereich ($psISE.CurrentFile).</summary>
public sealed class ISEFile
{
    internal readonly ScriptTab Script;
    readonly PsTab tab;
    internal ISEFile(PsTab tab, ScriptTab s) { this.tab = tab; Script = s; Editor = new ISEEditor(s); }
    public string DisplayName => Ui.Run(() => Script.Title + (Script.Dirty ? "*" : ""));
    public string FullPath => Ui.Run(() => Script.FilePath ?? Path.Combine(Environment.CurrentDirectory, Script.Title));
    public bool IsUntitled => Ui.Run(() => Script.IsUntitled);
    public bool IsSaved => Ui.Run(() => !Script.Dirty);
    public bool IsRecovered => Ui.Run(() => Script.IsRecovered);
    public Encoding Encoding => Ui.Run(() => Script.FileEncoding);
    public ISEEditor Editor { get; }
    public void Save() => Ui.Run(() => { if (!tab.SaveFile(Script)) throw new IOException("Speichern fehlgeschlagen oder abgebrochen."); });
    public void Save(Encoding saveEncoding) => Ui.Run(() => { Script.FileEncoding = saveEncoding; Save(); });
    public void SaveAs(string filename) => Ui.Run(() => { if (!tab.SaveFileAs(Script, Path.GetFullPath(filename))) throw new IOException("Speichern fehlgeschlagen."); });
    public void SaveAs(string filename, Encoding saveEncoding) => Ui.Run(() => { Script.FileEncoding = saveEncoding; SaveAs(filename); });
    public override string ToString() => DisplayName;
}

/// <summary>$psISE.CurrentFile.Editor</summary>
public sealed class ISEEditor
{
    readonly ScriptTab s;
    internal ISEEditor(ScriptTab s) => this.s = s;
    ICSharpCode.AvalonEdit.TextEditor E => s.Editor;

    public string Text { get => Ui.Run(() => E.Text); set => Ui.Run(() => { E.Document.Text = value ?? ""; }); }
    public string SelectedText => Ui.Run(() => E.SelectedText);
    public int CaretLine => Ui.Run(() => E.TextArea.Caret.Line);
    public int CaretColumn => Ui.Run(() => E.TextArea.Caret.Column);
    public string CaretLineText => Ui.Run(() => E.Document.GetText(E.Document.GetLineByNumber(E.TextArea.Caret.Line)));
    public int LineCount => Ui.Run(() => E.Document.LineCount);
    public bool CanGoToMatch => true;
    public void Clear() => Ui.Run(() => E.Document.Text = "");
    public void EnsureVisible(int lineNumber) => Ui.Run(() => { Check(lineNumber); E.ScrollToLine(lineNumber); });
    public void Focus() => Ui.Run(() => E.TextArea.Focus());
    public int GetLineLength(int lineNumber) => Ui.Run(() => { Check(lineNumber); return E.Document.GetLineByNumber(lineNumber).Length; });
    public void InsertText(string text) => Ui.Run(() =>
    {
        if (E.SelectionLength > 0) E.SelectedText = text;
        else E.Document.Insert(E.CaretOffset, text);
    });
    public void Select(int startLine, int startColumn, int endLine, int endColumn) => Ui.Run(() =>
    {
        int a = Offset(startLine, startColumn), b = Offset(endLine, endColumn);
        E.Select(Math.Min(a, b), Math.Abs(b - a));
        E.TextArea.Caret.Offset = b;
        E.ScrollToLine(endLine);
    });
    public void SelectCaretLine() => Ui.Run(() => { var l = E.Document.GetLineByNumber(E.TextArea.Caret.Line); E.Select(l.Offset, l.Length); });
    public void SetCaretPosition(int lineNumber, int columnNumber) => Ui.Run(() => { E.CaretOffset = Offset(lineNumber, columnNumber); E.ScrollToLine(lineNumber); });
    public void ToggleOutliningExpansion() => Ui.Run(() => s.ToggleAllFolds());
    public void GoToMatch() => Ui.Run(() => s.GoToMatch());

    void Check(int line) { if (line < 1 || line > E.Document.LineCount) throw new ArgumentOutOfRangeException(nameof(line), $"Zeile muss zwischen 1 und {E.Document.LineCount} liegen."); }
    int Offset(int line, int col)
    {
        Check(line);
        var l = E.Document.GetLineByNumber(line);
        if (col < 1 || col > l.Length + 1) throw new ArgumentOutOfRangeException(nameof(col), $"Spalte muss zwischen 1 und {l.Length + 1} liegen.");
        return l.Offset + col - 1;
    }
    public override string ToString() => "ISEEditor";
}

/// <summary>$psISE.CurrentPowerShellTab.ConsolePane</summary>
public sealed class ConsoleEditor
{
    readonly PsTab tab;
    internal ConsoleEditor(PsTab tab) => this.tab = tab;
    public string Text => Ui.Run(() => tab.Console.Text);
    public string InputText { get => Ui.Run(() => tab.Console.Input.Text); set => Ui.Run(() => tab.Console.Input.Text = value ?? ""); }
    public void Clear() => tab.Console.Clear();
    public void Focus() => Ui.Run(() => tab.Console.FocusInput());
    public override string ToString() => "ConsoleEditor";
}

/// <summary>Menüeintrag im Add-Ons-Menü ($psISE.CurrentPowerShellTab.AddOnsMenu).</summary>
public sealed class ISEMenuItem
{
    internal readonly Action Changed;
    internal ISEMenuItem(string name, ScriptBlock? action, KeyGesture? shortcut, Action changed)
    {
        DisplayName = name; Action = action; Shortcut = shortcut; Changed = changed;
        Submenus = new ISEMenuItemCollection(changed);
    }
    public string DisplayName { get; }
    public ScriptBlock? Action { get; }
    public KeyGesture? Shortcut { get; }
    public ISEMenuItemCollection Submenus { get; }
    public override string ToString() => DisplayName;
}

public sealed class ISEMenuItemCollection : IEnumerable<ISEMenuItem>
{
    readonly List<ISEMenuItem> items = new();
    readonly Action changed;
    internal ISEMenuItemCollection(Action changed) => this.changed = changed;
    public int Count { get { lock (items) return items.Count; } }
    public ISEMenuItem this[int i] { get { lock (items) return items[i]; } }

    public ISEMenuItem Add(string displayName, ScriptBlock? action, KeyGesture? shortcut)
    {
        if (string.IsNullOrWhiteSpace(displayName)) throw new ArgumentException("DisplayName darf nicht leer sein.");
        var m = new ISEMenuItem(displayName, action, shortcut, changed);
        lock (items)
        {
            if (shortcut != null && items.Any(x => x.Shortcut is { } k && k.Key == shortcut.Key && k.Modifiers == shortcut.Modifiers))
                throw new InvalidOperationException($"Die Tastenkombination {shortcut.GetDisplayStringForCulture(System.Globalization.CultureInfo.CurrentCulture)} ist bereits vergeben.");
            items.Add(m);
        }
        changed();
        return m;
    }
    public void Remove(ISEMenuItem item) { lock (items) items.Remove(item); changed(); }
    public void Clear() { lock (items) items.Clear(); changed(); }
    public IEnumerator<ISEMenuItem> GetEnumerator() { lock (items) return items.ToList().GetEnumerator(); }
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>Add-On-Werkzeug (WPF-Steuerelement in einem Seitenbereich).</summary>
public sealed class ISEAddOnTool
{
    internal ISEAddOnTool(string name, FrameworkElement control, ISEAddOnToolCollection owner) { Name = name; Control = control; this.owner = owner; }
    readonly ISEAddOnToolCollection owner;
    public string Name { get; }
    public FrameworkElement Control { get; }
    public bool IsVisible { get => Ui.Run(() => owner.IsShown(this)); set => Ui.Run(() => owner.SetShown(this, value)); }
    public override string ToString() => Name;
}

/// <summary>$psISE.CurrentPowerShellTab.VerticalAddOnTools / HorizontalAddOnTools</summary>
public sealed class ISEAddOnToolCollection : IEnumerable<ISEAddOnTool>
{
    readonly List<ISEAddOnTool> tools = new();
    readonly System.Windows.Controls.TabControl host;
    readonly Action<bool> showPane;
    readonly Func<object> hostObject;
    internal ISEAddOnToolCollection(System.Windows.Controls.TabControl host, Action<bool> showPane, Func<object> hostObject)
    { this.host = host; this.showPane = showPane; this.hostObject = hostObject; }

    public int Count => Ui.Run(() => tools.Count);
    public ISEAddOnTool this[int i] => Ui.Run(() => tools[i]);
    public ISEAddOnTool? SelectedAddOnTool => Ui.Run(() => tools.FirstOrDefault(t => host.SelectedItem is System.Windows.Controls.TabItem ti && ti.Content == t.Control));

    public ISEAddOnTool Add(string name, Type controlType, bool isVisible) => Ui.Run(() =>
    {
        if (!typeof(FrameworkElement).IsAssignableFrom(controlType)) throw new ArgumentException("Der Typ muss ein WPF-Steuerelement (z. B. UserControl) sein.");
        var c = (FrameworkElement)Activator.CreateInstance(controlType)!;
        // wie IAddOnToolHostObject: Eigenschaft HostObject bekommt $psISE
        var hp = controlType.GetProperty("HostObject");
        if (hp != null && hp.CanWrite) try { hp.SetValue(c, hostObject()); } catch { }
        var t = new ISEAddOnTool(name, c, this);
        tools.Add(t);
        host.Items.Add(new System.Windows.Controls.TabItem { Header = name, Content = c, Tag = t });
        if (isVisible) SetShown(t, true);
        return t;
    });

    public void Remove(ISEAddOnTool tool) => Ui.Run(() =>
    {
        tools.Remove(tool);
        foreach (var ti in host.Items.OfType<System.Windows.Controls.TabItem>().Where(x => x.Tag == tool).ToList()) host.Items.Remove(ti);
    });

    public void SetSelectedAddOnTool(ISEAddOnTool tool) => SetShown(tool, true);

    internal bool IsShown(ISEAddOnTool t) => host.IsVisible && host.SelectedItem is System.Windows.Controls.TabItem ti && ti.Tag == t;
    internal void SetShown(ISEAddOnTool t, bool on)
    {
        var ti = host.Items.OfType<System.Windows.Controls.TabItem>().FirstOrDefault(x => x.Tag == t);
        if (ti == null) return;
        if (on) { host.SelectedItem = ti; showPane(true); }
        else if (host.SelectedItem == ti) showPane(false);
    }

    public IEnumerator<ISEAddOnTool> GetEnumerator() => Ui.Run(() => tools.ToList()).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>$psISE.CurrentPowerShellTab.Snippets</summary>
public sealed class ISESnippetCollection : IEnumerable<ISESnippet>
{
    public int Count => Snippets.All().Count;
    public ISESnippet this[int i] => new(Snippets.All()[i]);
    public void Load(string filePathName)
    {
        var p = Path.GetFullPath(filePathName);
        if (!File.Exists(p)) throw new FileNotFoundException("Snippet-Datei nicht gefunden", p);
        Snippets.Import(p);
    }
    public IEnumerator<ISESnippet> GetEnumerator() => Snippets.All().Select(s => new ISESnippet(s)).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

public sealed class ISESnippet
{
    internal ISESnippet(Snippets.Snippet s) { DisplayTitle = s.Title; Description = s.Description; CodeFragment = s.Code; IsDefault = s.Source == null; FullPath = s.Source; }
    public string DisplayTitle { get; }
    public string Description { get; }
    public string CodeFragment { get; }
    public string Author => "";
    public string Shortcut => "";
    public bool IsDefault { get; }
    public string? FullPath { get; }
    public override string ToString() => DisplayTitle;
}

/// <summary>Token-Farben ($psISE.Options.TokenColors['Command'] = 'Red').</summary>
public sealed class TokenColorMap : IEnumerable<KeyValuePair<PSTokenType, Color>>
{
    readonly Func<Dictionary<string, string>> store;
    readonly Func<IReadOnlyDictionary<PSTokenType, string>> defaults;
    readonly Action apply;
    internal TokenColorMap(Func<Dictionary<string, string>> store, Func<IReadOnlyDictionary<PSTokenType, string>> defaults, Action apply)
    { this.store = store; this.defaults = defaults; this.apply = apply; }

    public Color this[PSTokenType t]
    {
        get => Ui.Run(() => Theme.ParseColor(store().TryGetValue(t.ToString(), out var h) ? h : defaults().TryGetValue(t, out var d) ? d : "#000000"));
        set => Ui.Run(() => { store()[t.ToString()] = Theme.Hex(value); apply(); });
    }
    public int Count => Enum.GetValues<PSTokenType>().Length;
    public IEnumerable<PSTokenType> Keys => Enum.GetValues<PSTokenType>();
    public IEnumerator<KeyValuePair<PSTokenType, Color>> GetEnumerator() =>
        Enum.GetValues<PSTokenType>().Select(t => new KeyValuePair<PSTokenType, Color>(t, this[t])).ToList().GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>$psISE.Options</summary>
public sealed class ISEOptions
{
    readonly MainWindow? mw;
    readonly Settings s;
    internal ISEOptions(MainWindow? mw, Settings s)
    {
        this.mw = mw; this.s = s;
        TokenColors = new TokenColorMap(() => s.TokenColors, () => Theme.ScriptIsDark ? Theme.DarkTokenColors : Theme.DefaultTokenColors, Apply);
        ConsoleTokenColors = new TokenColorMap(() => s.ConsoleTokenColors, () => Theme.ConsoleIsDark ? Theme.DefaultConsoleTokenColors : Theme.DefaultTokenColors, Apply);
        XmlTokenColors = new TokenColorMap(() => s.TokenColors, () => Theme.DefaultTokenColors, Apply);
    }

    void Apply() { if (mw != null) Ui.Run(() => mw.ApplySettings()); }
    T Get<T>(Func<T> f) => Ui.Run(f);
    void Set(Action a) => Ui.Run(() => { a(); Apply(); });

    public ISEOptions DefaultOptions => new(null, new Settings());

    public string FontName { get => Get(() => s.FontFamily.Split(',')[0].Trim()); set => Set(() => s.FontFamily = value); }
    public int FontSize { get => Get(() => (int)s.EditorFontSize); set => Set(() => { s.EditorFontSize = Math.Clamp(value, 6, 72); s.ConsoleFontSize = Math.Clamp(value - 1, 6, 72); }); }
    public int Zoom { get => Get(() => s.Zoom); set => Set(() => s.Zoom = Math.Clamp(value, 20, 400)); }
    public Color ScriptPaneBackgroundColor { get => Get(() => Theme.ParseColor(s.ScriptBack)); set => Set(() => s.ScriptBack = Theme.Hex(value)); }
    public Color ScriptPaneForegroundColor { get => Get(() => Theme.ParseColor(s.ScriptFore)); set => Set(() => s.ScriptFore = Theme.Hex(value)); }
    public Color ConsolePaneBackgroundColor { get => Get(() => Theme.ParseColor(s.ConsoleBack)); set => Set(() => s.ConsoleBack = Theme.Hex(value)); }
    public Color ConsolePaneTextBackgroundColor { get => ConsolePaneBackgroundColor; set => ConsolePaneBackgroundColor = value; }
    public Color ConsolePaneForegroundColor { get => Get(() => Theme.ParseColor(s.ConsoleFore)); set => Set(() => s.ConsoleFore = Theme.Hex(value)); }
    public Color ErrorForegroundColor { get => Stream("ErrorForegroundColor"); set => Stream("ErrorForegroundColor", value); }
    public Color ErrorBackgroundColor { get => Stream("ErrorBackgroundColor"); set => Stream("ErrorBackgroundColor", value); }
    public Color WarningForegroundColor { get => Stream("WarningForegroundColor"); set => Stream("WarningForegroundColor", value); }
    public Color WarningBackgroundColor { get => Stream("WarningBackgroundColor"); set => Stream("WarningBackgroundColor", value); }
    public Color VerboseForegroundColor { get => Stream("VerboseForegroundColor"); set => Stream("VerboseForegroundColor", value); }
    public Color VerboseBackgroundColor { get => Stream("VerboseBackgroundColor"); set => Stream("VerboseBackgroundColor", value); }
    public Color DebugForegroundColor { get => Stream("DebugForegroundColor"); set => Stream("DebugForegroundColor", value); }
    public Color DebugBackgroundColor { get => Stream("DebugBackgroundColor"); set => Stream("DebugBackgroundColor", value); }
    public TokenColorMap TokenColors { get; }
    public TokenColorMap ConsoleTokenColors { get; }
    public TokenColorMap XmlTokenColors { get; }
    public bool ShowLineNumbers { get => Get(() => s.ShowLineNumbers); set => Set(() => s.ShowLineNumbers = value); }
    public bool ShowOutlining { get => Get(() => s.ShowOutlining); set => Set(() => s.ShowOutlining = value); }
    public bool ShowToolBar { get => Get(() => s.ShowToolBar); set => Set(() => s.ShowToolBar = value); }
    public bool ShowIntellisenseInScriptPane { get => Get(() => s.IntellisenseScript); set => Set(() => s.IntellisenseScript = value); }
    public bool ShowIntellisenseInConsolePane { get => Get(() => s.IntellisenseConsole); set => Set(() => s.IntellisenseConsole = value); }
    public bool UseEnterToSelectInScriptPaneIntellisense { get; set; } = true;
    public bool UseEnterToSelectInConsolePaneIntellisense { get; set; } = true;
    public int IntellisenseTimeoutInSeconds { get; set; } = 3;
    public bool ShowWarningForDuplicateFiles { get => Get(() => s.ShowWarningForDuplicateFiles); set => Set(() => s.ShowWarningForDuplicateFiles = value); }
    public bool ShowWarningBeforeSavingOnRun { get => Get(() => s.ShowWarningBeforeSavingOnRun); set => Set(() => s.ShowWarningBeforeSavingOnRun = value); }
    public bool ShowDefaultSnippets { get; set; } = true;
    public bool UseLocalHelp { get => Get(() => s.UseLocalHelp); set => Set(() => s.UseLocalHelp = value); }
    public int AutoSaveMinuteInterval { get => Get(() => s.AutoSaveMinutes); set => Set(() => s.AutoSaveMinutes = Math.Clamp(value, 1, 60)); }
    public int MruCount { get => Get(() => s.MruCount); set => Set(() => s.MruCount = Math.Clamp(value, 1, 32)); }
    public string SelectedScriptPaneState { get => Get(() => s.ScriptPaneState); set => Ui.Run(() => mw?.SetScriptPaneState(value)); }
    public bool ShowToolTipsForCommands { get; set; } = true;

    public void RestoreDefaultTokenColors() => Set(() => s.TokenColors.Clear());
    public void RestoreDefaultConsoleTokenColors() => Set(() => s.ConsoleTokenColors.Clear());
    public void RestoreDefaultXmlTokenColors() { }
    public void RestoreDefaults() => Ui.Run(() =>
    {
        var p = Theme.Presets[0];
        Theme.ApplyPreset(s, p);
        s.ShowLineNumbers = s.ShowOutlining = s.ShowToolBar = s.IntellisenseScript = s.IntellisenseConsole = true;
        s.FontFamily = new Settings().FontFamily;
        s.Zoom = 100;
        if (mw != null) { mw.ResetStreamColors(); mw.ApplySettings(); }
    });

    Color Stream(string name) => Ui.Run(() => mw?.GetStreamColor(name) ?? Colors.Black);
    void Stream(string name, Color c) => Ui.Run(() => mw?.SetStreamColor(name, c));
    public override string ToString() => "ISEOptions";
}
