// Copyright (c) 2026 Marcel Baumann-Marx (marxi273)
// SPDX-License-Identifier: GPL-3.0-or-later
// ISE7 – https://github.com/marxi273/ISE7

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Editing;
using Ise7.Core;

namespace Ise7;

public sealed class MainWindow : Window
{
    public Settings Settings { get; } = Settings.Load();
    readonly List<PsTab> tabs = new();
    PsTab cur = null!;
    int psTabCounter;
    string psVersion = "7";
    string? tempStatus;
    readonly System.Windows.Threading.DispatcherTimer busyTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    readonly Dictionary<PsTab, string> hostTitles = new();

    // Layout
    readonly WrapPanel tabStrip = new() { Background = Chrome.Strip };
    readonly Grid tabHost = new();
    readonly Grid mainGrid = new(), centerGrid = new();
    readonly ColumnDefinition verticalCol = new();
    readonly RowDefinition horizontalRow = new();
    readonly GridSplitter verticalSplitter = new() { Width = 5, HorizontalAlignment = HorizontalAlignment.Stretch, ResizeDirection = GridResizeDirection.Columns, Background = Chrome.Splitter };
    readonly GridSplitter horizontalSplitter = new() { Height = 5, HorizontalAlignment = HorizontalAlignment.Stretch, ResizeDirection = GridResizeDirection.Rows, Background = Chrome.Splitter };
    readonly TabControl verticalHost = new() { Background = Chrome.Pane };
    readonly TabControl horizontalHost = new();
    readonly CommandPane commandPane;
    readonly ToolBarTray tray = new() { Background = Chrome.Bar };
    readonly ToolBar debugBar = new() { Visibility = Visibility.Collapsed, Background = Chrome.DebugBar };
    readonly List<UIElement> runButtons = new(), stopButtons = new();
    readonly List<System.Windows.Shapes.Rectangle> stopRects = new();
    static readonly SolidColorBrush stopBrush = new(Color.FromRgb(0xC5, 0x0F, 0x1F));

    // Status
    readonly TextBlock statusText = new() { Text = "PowerShell wird gestartet …" };
    readonly TextBlock posText = new() { Margin = new Thickness(0, 0, 10, 0) };
    readonly TextBlock versionText = new();
    readonly ProgressBar progress = new() { Width = 160, Height = 14, Visibility = Visibility.Collapsed };
    readonly TextBlock progressText = new() { Margin = new Thickness(6, 0, 0, 0), MaxWidth = 380, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly Slider zoomSlider = new() { Minimum = 20, Maximum = 400, Width = 110, SmallChange = 10, LargeChange = 10, IsSnapToTickEnabled = true, TickFrequency = 10, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock zoomText = new() { Width = 42, TextAlignment = TextAlignment.Right };

    // Menüs
    readonly MenuItem recentMenu = new() { Header = "_Zuletzt verwendet" };
    readonly MenuItem addOnsMenu = new() { Header = "_Add-Ons" };
    readonly MenuItem toolbarMenu = new() { Header = "_Symbolleiste anzeigen", IsCheckable = true };
    readonly MenuItem scriptPaneMenu = new() { Header = "Skript_bereich anzeigen", InputGestureText = "Strg+R", IsCheckable = true };
    readonly MenuItem paneTopMenu = new() { Header = "Skriptbereich _oben anzeigen", InputGestureText = "Strg+1", IsCheckable = true };
    readonly MenuItem paneRightMenu = new() { Header = "Skriptbereich _rechts anzeigen", InputGestureText = "Strg+2", IsCheckable = true };
    readonly MenuItem paneMaxMenu = new() { Header = "Skriptbereich _maximiert anzeigen", InputGestureText = "Strg+3", IsCheckable = true };
    readonly MenuItem commandsMenu = new() { Header = "_Befehls-Add-On anzeigen", IsCheckable = true };
    readonly MenuItem horizontalMenu = new() { Header = "_Horizontalen Add-On-Bereich anzeigen", IsCheckable = true };
    ReplaceWindow? replaceWindow;

    public IReadOnlyList<PsTab> Tabs => tabs;
    public PsTab Cur => cur;
    public PowerShellTabCollection TabsObj { get; }
    public ISEOptions OptionsObj { get; }
    public ISEAddOnToolCollection VerticalTools { get; }
    public ISEAddOnToolCollection HorizontalTools { get; }
    public AutoSave AutoSave { get; }

    public MainWindow(string[] args)
    {
        Title = "ISE7";
        try { Icon = BitmapFrame.Create(new Uri("pack://application:,,,/ise7.ico")); } catch { }
        Width = Settings.Width; Height = Settings.Height;
        if (Settings.Left > -10000 && Settings.Top > -10000) { Left = Settings.Left; Top = Settings.Top; WindowStartupLocation = WindowStartupLocation.Manual; }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (Settings.Maximized) WindowState = WindowState.Maximized;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        Theme.Apply(Settings);
        Chrome.Apply(Chrome.Resolve(Settings.UiTheme));
        // „Wie Windows“: Wechsel in den Windows-Einstellungen sofort übernehmen
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == Microsoft.Win32.UserPreferenceCategory.General && Settings.UiTheme == "System")
                Dispatcher.BeginInvoke(() => { if (Chrome.Resolve("System") != Chrome.IsDark) SetUiTheme("System"); });
        };

        TabsObj = new PowerShellTabCollection(this);
        OptionsObj = new ISEOptions(this, Settings);
        AutoSave = new AutoSave(this);
        commandPane = new CommandPane(() => cur?.Engine, c => RunInConsole(c), c => InsertInConsole(c), ShowHelpFor);
        VerticalTools = new ISEAddOnToolCollection(verticalHost, SetShowCommands, () => cur.IseRoot);
        HorizontalTools = new ISEAddOnToolCollection(horizontalHost, v => HorizontalPaneOpen = v, () => cur.IseRoot);

        BuildLayout();
        PreviewKeyDown += OnKey;
        AllowDrop = true;
        Drop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] files) foreach (var f in files) cur.OpenFile(f); };
        Closing += OnClosing;
        SourceInitialized += (_, _) => HiddenConsole.SetOwner(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        busyTimer.Tick += (_, _) => BusyTick();
        busyTimer.Start();

        var first = NewPsTab(start: false);
        foreach (var (text, path, title) in AutoSave.Recover())
        {
            var t = first.NewFile();
            t.Recover(text, path, title);
        }
        foreach (var f in Settings.OpenFiles.Where(File.Exists)) first.OpenFile(f, false);
        foreach (var a in args.Where(File.Exists)) first.OpenFile(a);
        if (!first.AllFiles.Any()) first.NewFile();
        else if (args.Length == 0)
        {
            var files = first.AllFiles.ToList();
            var cand = files.Where(f => !f.IsUntitled).ElementAtOrDefault(Settings.ActiveTab);
            if (cand != null) first.SelectFile(cand);
        }
        ApplySettings();
        Loaded += (_, _) => { first.Console.FocusInput(); first.Start(); EnsureCimRuntime(); };
    }

    // =====================================================================  PowerShell-Registerkarten
    public PsTab NewPsTab(bool start = true, string? name = null, bool windowsPowerShell = false)
    {
        var t = new PsTab(this, name ?? (windowsPowerShell ? $"PowerShell {++psTabCounter} (5.1)" : $"PowerShell {++psTabCounter}"), windowsPowerShell);
        if (name != null) psTabCounter++;
        t.Changed += OnTabChanged;
        t.EngineReady += OnEngineReady;
        tabs.Add(t);
        tabHost.Children.Add(t.Root);
        t.ApplySettings();
        if (!t.AllFiles.Any()) t.NewFile();
        SelectPsTab(t);
        if (start) t.Start();
        return t;
    }

    public void SelectPsTab(PsTab t)
    {
        if (cur == t) return;
        cur?.RememberRatio();
        cur = t;
        foreach (var x in tabs) x.Root.Visibility = x == t ? Visibility.Visible : Visibility.Collapsed;
        RefreshStrip();
        RefreshAddOnsMenu();
        UpdateState();
        if (t.State != EngineState.Starting) commandPane.Load();
        Dispatcher.BeginInvoke(() => { if (t.Current != null && Settings.ShowScriptPane) t.Current.Editor.TextArea.Focus(); else t.Console.FocusInput(); });
    }

    /// <summary>Strg+W – PowerShell-Registerkarte schließen. false = abgebrochen.</summary>
    public bool ClosePsTab(PsTab t)
    {
        if (tabs.Count == 1) { SetStatus("Die letzte PowerShell-Registerkarte kann nicht geschlossen werden (Datei → Beenden schließt ISE7)."); return false; }
        if (t.State is EngineState.Busy or EngineState.Debugging or EngineState.Input)
        {
            MessageBox.Show(this, $"In „{t.DisplayName}“ läuft noch ein Befehl. Bitte zuerst abbrechen (Strg+Pause).", "ISE7", MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }
        SelectPsTab(t);
        if (!t.ConfirmClose()) return false;
        var idx = tabs.IndexOf(t);
        tabs.Remove(t);
        tabHost.Children.Remove(t.Root);
        hostTitles.Remove(t);
        t.Dispose();
        cur = null!;
        SelectPsTab(tabs[Math.Min(idx, tabs.Count - 1)]);
        return true;
    }

    /// <summary>„exit“ in der Konsole: Registerkarte schließen, bei der letzten das Programm.</summary>
    public void ExitFromTab(PsTab t)
    {
        if (tabs.Count > 1) ClosePsTab(t);
        else Close();
    }

    /// <summary>Neue Registerkarte mit Windows PowerShell 5.1 (für Module/Funktionen, die nur dort laufen).</summary>
    void NewWinPsTab() => NewPsTab(windowsPowerShell: true);

    /// <summary>
    /// Skript (F5) bzw. Auswahl (F8) in Windows PowerShell 5.1 ausführen: freie 5.1-Registerkarte nehmen (sonst neue),
    /// die Datei samt Haltepunkten dorthin verschieben, umschalten und starten.
    /// </summary>
    public void RunInWindowsPowerShell(PsTab source, ScriptTab file, string? selection, string reason)
    {
        if (file.FilePath != null && file.Dirty && !source.SaveFile(file)) return;
        var target = tabs.FirstOrDefault(x => x != source && x.WindowsPowerShell && (x.State == EngineState.Starting || x.State == EngineState.Idle && x.IsWinPs && !x.Engine.InNestedPrompt));
        var fresh = target == null;
        target ??= NewPsTab(start: false, windowsPowerShell: true);

        var bps = file.BreakpointLines.ToList();
        ScriptTab? moved;
        if (file.FilePath != null)
        {
            var path = file.FilePath;
            source.CloseFile(file, true);
            moved = target.OpenFile(path);   // ersetzt dort die leere „Unbenannt“-Datei
        }
        else
        {
            var text = file.Editor.Text;
            source.CloseFile(file, true);
            moved = target.Current is { IsUntitled: true } e && e.Editor.Document.TextLength == 0 ? e : target.NewFile();
            moved.Editor.Text = text;
        }
        if (moved != null)
        {
            foreach (var (l, en) in bps) moved.ApplyEngineBreakpoint(l, en, false);
            target.SelectFile(moved);
        }
        var msg = $"→ Windows PowerShell 5.1 ({reason}): „{moved?.Title ?? file.Title}“ läuft in der Registerkarte „{target.DisplayName}“.\n";
        source.Write(msg, ConsoleColor.DarkGray);
        target.Write(msg, ConsoleColor.DarkGray);
        SelectPsTab(target);

        void Go()
        {
            if (selection != null) target.Engine.Execute(selection, selection.TrimEnd());
            else target.RunScript();
        }
        if (!fresh && target.State == EngineState.Idle) Go();
        else
        {
            void OnReady(PsTab p) { target.EngineReady -= OnReady; Dispatcher.BeginInvoke(Go); }
            target.EngineReady += OnReady;
        }
        if (fresh) target.Start();
    }

    void NewRemoteTab()
    {
        var r = Dialogs.RemoteTab(this);
        if (r == null) return;
        var t = NewPsTab(name: r.Value.Computer);
        var cmd = "Enter-PSSession -ComputerName " + Engine.Quote(r.Value.Computer) + (r.Value.User != null ? " -Credential " + Engine.Quote(r.Value.User) : "");
        t.Engine.Execute(cmd, cmd);
    }

    void OnTabChanged(PsTab t)
    {
        RefreshStrip();
        if (t == cur) UpdateState();
    }

    void OnEngineReady(PsTab t)
    {
        if (t == cur) UpdateState();
        if (psVersion == "7")
            t.Engine.Query("$PSVersionTable.PSVersion.ToString()", r => Dispatcher.BeginInvoke(() =>
            {
                psVersion = r.FirstOrDefault()?.ToString() ?? "7";
                versionText.Text = "PowerShell " + psVersion;
                UpdateTitle();
            }), true);
        if (t == cur) commandPane.Load();
    }

    public void OnRunspaceChanged(PsTab t)
    {
        if (t == cur) { commandPane.Load(); UpdateState(); }
        RefreshStrip();
    }

    public void SetHostTitle(PsTab t, string title) { hostTitles[t] = title; UpdateTitle(); }

    void RefreshStrip()
    {
        tabStrip.Children.Clear();
        tabStrip.Visibility = tabs.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var t in tabs)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            var busy = t.State is EngineState.Busy or EngineState.Debugging or EngineState.Input;
            sp.Children.Add(new TextBlock
            {
                Text = (t.RemoteName != null && !t.IsWinPs ? $"[{t.RemoteName}] " : "") + t.DisplayName + (busy ? " ⏵" : ""),
                FontWeight = t == cur ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center,
            });
            var close = new Button { Content = "✕", FontSize = 10, Padding = new Thickness(3, 0, 3, 0), Margin = new Thickness(8, 0, 0, 0), Background = Brushes.Transparent, BorderThickness = new Thickness(0), ToolTip = "PowerShell-Registerkarte schließen (Strg+W)" };
            var tt = t;
            close.Click += (_, e) => { ClosePsTab(tt); e.Handled = true; };
            sp.Children.Add(close);
            var b = new Border
            {
                Child = sp, Padding = new Thickness(10, 4, 6, 4), Margin = new Thickness(2, 3, 0, 0), Cursor = Cursors.Hand,
                Background = t == cur ? Chrome.TabActive : Chrome.TabInactive,
                BorderBrush = Chrome.TabBorder, BorderThickness = new Thickness(1, 1, 1, 0), CornerRadius = new CornerRadius(3, 3, 0, 0),
                ToolTip = t.IsWinPs ? $"{t.DisplayName} – Windows PowerShell 5.1" : t.RemoteName != null ? $"Remotesitzung mit {t.RemoteName}" : t.DisplayName,
            };
            b.MouseLeftButtonUp += (_, _) => SelectPsTab(tt);
            b.MouseUp += (_, e) => { if (e.ChangedButton == MouseButton.Middle) ClosePsTab(tt); };
            b.MouseRightButtonUp += (_, _) =>
            {
                var n = Dialogs.Input(this, "Registerkarte umbenennen", "Name:", tt.DisplayName);
                if (!string.IsNullOrWhiteSpace(n)) tt.DisplayName = n;
            };
            tabStrip.Children.Add(b);
        }
    }

    // =====================================================================  Layout
    void BuildLayout()
    {
        var root = new DockPanel();
        var menu = BuildMenu();
        DockPanel.SetDock(menu, Dock.Top);
        root.Children.Add(menu);
        tray.ToolBars.Add(BuildToolBar());
        BuildDebugBar();
        tray.ToolBars.Add(debugBar);
        DockPanel.SetDock(tray, Dock.Top);
        root.Children.Add(tray);

        var status = new StatusBar { Background = Chrome.Status };
        var dp = new DockPanel { LastChildFill = true };
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(posText);
        right.Children.Add(new Separator { Margin = new Thickness(0, 0, 8, 0) });
        right.Children.Add(versionText);
        right.Children.Add(new Separator { Margin = new Thickness(8, 0, 8, 0) });
        right.Children.Add(zoomSlider);
        right.Children.Add(zoomText);
        DockPanel.SetDock(right, Dock.Right);
        dp.Children.Add(right);
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(statusText);
        left.Children.Add(new TextBlock { Width = 16 });
        left.Children.Add(progress);
        left.Children.Add(progressText);
        dp.Children.Add(left);
        status.Items.Add(new StatusBarItem { Content = dp, HorizontalContentAlignment = HorizontalAlignment.Stretch });
        status.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        DockPanel.SetDock(status, Dock.Bottom);
        root.Children.Add(status);
        zoomSlider.Value = Settings.Zoom;
        zoomSlider.ValueChanged += (_, e) => { if ((int)e.NewValue != Settings.Zoom) { Settings.Zoom = (int)e.NewValue; ApplyFonts(); } };
        zoomSlider.ToolTip = "Zoom (Strg++ / Strg+- / Strg+Mausrad)";

        // Mitte: PowerShell-Registerkarten + horizontaler Add-On-Bereich
        centerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        centerGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        centerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        centerGrid.RowDefinitions.Add(horizontalRow);
        Grid.SetRow(tabStrip, 0); centerGrid.Children.Add(tabStrip);
        Grid.SetRow(tabHost, 1); centerGrid.Children.Add(tabHost);
        Grid.SetRow(horizontalSplitter, 2); centerGrid.Children.Add(horizontalSplitter);
        Grid.SetRow(horizontalHost, 3); centerGrid.Children.Add(horizontalHost);
        HorizontalPaneOpen = false;

        mainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 200 });
        mainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        mainGrid.ColumnDefinitions.Add(verticalCol);
        mainGrid.Children.Add(centerGrid);
        Grid.SetColumn(verticalSplitter, 1);
        mainGrid.Children.Add(verticalSplitter);
        verticalHost.Items.Add(new TabItem { Header = "Befehle", Content = commandPane });
        Grid.SetColumn(verticalHost, 2);
        mainGrid.Children.Add(verticalHost);
        SetShowCommands(Settings.ShowCommands);
        root.Children.Add(mainGrid);
        Content = root;
    }

    Menu BuildMenu()
    {
        var m = new Menu { Background = Chrome.Bar, Padding = new Thickness(2) };
        MenuItem Top(string h) { var i = new MenuItem { Header = h }; m.Items.Add(i); return i; }
        MenuItem Add(MenuItem p, string h, string? g, Action a) { var i = new MenuItem { Header = h, InputGestureText = g ?? "" }; i.Click += (_, _) => a(); p.Items.Add(i); return i; }
        void Sep(MenuItem p) => p.Items.Add(new Separator());

        var f = Top("_Datei");
        Add(f, "_Neu", "Strg+N", () => cur.NewFile());
        Add(f, "Ö_ffnen …", "Strg+O", () => cur.OpenDialog());
        Add(f, "_Speichern", "Strg+S", () => cur.SaveFile(cur.Current));
        Add(f, "Speichern _unter …", "Strg+Umschalt+S", () => cur.SaveFileAs(cur.Current, null));
        Add(f, "Alle speichern", null, () => { foreach (var t in tabs) foreach (var x in t.AllFiles.Where(x => x.Dirty).ToList()) t.SaveFile(x); });
        Sep(f);
        Add(f, "Aus_führen", "F5", () => cur.RunScript());
        Add(f, "Auswahl ausführen", "F8", () => cur.RunSelection());
        Add(f, "S_chließen", "Strg+F4", () => cur.CloseFile(cur.Current));
        Sep(f);
        Add(f, "Neue _PowerShell-Registerkarte", "Strg+T", () => NewPsTab());
        Add(f, "Neue _Windows-PowerShell-5.1-Registerkarte", "Strg+Umschalt+T", NewWinPsTab);
        Add(f, "PowerShell-Registerkarte schließen", "Strg+W", () => ClosePsTab(cur));
        Add(f, "Neue _Remote-PowerShell-Registerkarte …", "Strg+Umschalt+R", NewRemoteTab);
        Sep(f);
        Add(f, "_Drucken …", "Strg+P", () => cur.Current?.Print());
        Sep(f);
        f.Items.Add(recentMenu);
        f.SubmenuOpened += (_, _) => FillRecent();
        Sep(f);
        Add(f, "_Beenden", "Alt+F4", Close);

        var e = Top("_Bearbeiten");
        Add(e, "_Rückgängig", "Strg+Z", () => Ed()?.Undo());
        Add(e, "_Wiederholen", "Strg+Y", () => Ed()?.Redo());
        Sep(e);
        Add(e, "_Ausschneiden", "Strg+X", () => Ed()?.Cut());
        Add(e, "_Kopieren", "Strg+C", () => Ed()?.Copy());
        Add(e, "_Einfügen", "Strg+V", () => Ed()?.Paste());
        Add(e, "Alles _markieren", "Strg+A", () => Ed()?.SelectAll());
        Sep(e);
        Add(e, "_Suchen …", "Strg+F / Strg+F7", OpenSearch);
        Add(e, "Weitersuchen", "F3", () => FindNext(false));
        Add(e, "Vorheriges suchen", "Umschalt+F3", () => FindNext(true));
        Add(e, "_Ersetzen …", "Strg+H", ShowReplace);
        Add(e, "_Gehe zu Zeile …", "Strg+G", GoToLine);
        Add(e, "Gehe zu Ü_bereinstimmung", "Strg+]", () => cur.Current?.GoToMatch());
        Sep(e);
        Add(e, "Snippets star_ten", "Strg+J", ShowSnippets);
        Sep(e);
        Add(e, "Gliederung _umschalten", "Strg+M", () => cur.Current?.ToggleAllFolds());
        Add(e, "Zeilen aus_kommentieren", "Strg+K", () => Comment(true));
        Add(e, "Kommentar ent_fernen", "Strg+Umschalt+K", () => Comment(false));
        Add(e, "In _Großbuchstaben", "Strg+Umschalt+U", () => ChangeCase(true));
        Add(e, "In _Kleinbuchstaben", "Strg+U", () => ChangeCase(false));

        var v = Top("_Ansicht");
        toolbarMenu.Click += (_, _) => { Settings.ShowToolBar = toolbarMenu.IsChecked; ApplySettings(); };
        v.Items.Add(toolbarMenu);
        Sep(v);
        scriptPaneMenu.Click += (_, _) => SetScriptPaneVisible(scriptPaneMenu.IsChecked);
        v.Items.Add(scriptPaneMenu);
        paneTopMenu.Click += (_, _) => SetScriptPaneState("Top");
        paneRightMenu.Click += (_, _) => SetScriptPaneState("Right");
        paneMaxMenu.Click += (_, _) => SetScriptPaneState("Maximized");
        v.Items.Add(paneTopMenu); v.Items.Add(paneRightMenu); v.Items.Add(paneMaxMenu);
        Sep(v);
        Add(v, "Zum _Skriptbereich", "Strg+I", FocusScript);
        Add(v, "Zur _Konsole", "Strg+D", () => cur.Console.FocusInput());
        Sep(v);
        commandsMenu.Click += (_, _) => SetShowCommands(commandsMenu.IsChecked);
        v.Items.Add(commandsMenu);
        Add(v, "Befehls_fenster anzeigen …", null, () => ShowCommandsPane(commandPane.Selected));
        horizontalMenu.Click += (_, _) => HorizontalPaneOpen = horizontalMenu.IsChecked;
        v.Items.Add(horizontalMenu);
        Sep(v);
        Add(v, "_Vergrößern", "Strg++", () => ZoomStep(10));
        Add(v, "Ver_kleinern", "Strg+-", () => ZoomStep(-10));
        Add(v, "_Normalgröße", "Strg+0", () => { Settings.Zoom = 100; ApplyFonts(); });
        Sep(v);
        Add(v, "Konsole _leeren", null, () => cur.Console.Clear());
        Sep(v);
        var look = new MenuItem { Header = "_Darstellung" };
        foreach (var (mode, text) in new[] { ("Hell", "_Hell"), ("Dunkel", "_Dunkel (Dark Mode)"), ("System", "Wie _Windows") })
        {
            var mi = new MenuItem { Header = text, IsCheckable = true };
            mi.Click += (_, _) => SetUiTheme(mode);
            look.Items.Add(mi);
        }
        look.SubmenuOpened += (_, _) => { int i = 0; foreach (var mode in new[] { "Hell", "Dunkel", "System" }) ((MenuItem)look.Items[i++]).IsChecked = Settings.UiTheme == mode; };
        v.Items.Add(look);

        var d = Top("_Debuggen");
        Add(d, "_Prozedurschritt", "F10", () => cur.Engine.DebugCommand("v"));
        Add(d, "_Einzelschritt", "F11", () => cur.Engine.DebugCommand("s"));
        Add(d, "_Rücksprung", "Umschalt+F11", () => cur.Engine.DebugCommand("o"));
        Add(d, "Ausführen/_Weiter", "F5", () => cur.RunScript());
        Add(d, "Debugger _beenden", "Umschalt+F5", () => cur.Engine.DebugCommand("q"));
        Sep(d);
        Add(d, "_Haltepunkt umschalten", "F9", () => cur.ToggleBreakpoint());
        Add(d, "Alle Haltepunkte _entfernen", "Strg+Umschalt+F9", () => cur.RemoveAllBreakpoints());
        Add(d, "Alle Haltepunkte _aktivieren", null, () => cur.SetAllBreakpointsEnabled(true));
        Add(d, "Alle Haltepunkte _deaktivieren", null, () => cur.SetAllBreakpointsEnabled(false));
        Add(d, "Haltepunkte auf_listen", "Strg+Umschalt+L", () => DebugOrRun("Get-PSBreakpoint"));
        Add(d, "_Aufrufliste anzeigen", "Strg+Umschalt+D", () => DebugOrRun("Get-PSCallStack"));
        Sep(d);
        Add(d, "Befehl abbre_chen", "Strg+Pause", StopCommand);
        Add(d, "PowerShell-Prozess _neu starten", null, () =>
        {
            if (MessageBox.Show(this, $"PowerShell-Prozess von „{cur.DisplayName}“ beenden und neu starten?\nVariablen, importierte Module und Verbindungen (Exchange, Graph …) gehen verloren.",
                    "ISE7", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes) cur.RestartEngine();
        });

        var o = Top("_Tools");
        Add(o, "Neue _Remote-PowerShell-Registerkarte …", "Strg+Umschalt+R", NewRemoteTab);
        Add(o, "Neue _Windows-PowerShell-5.1-Registerkarte", "Strg+Umschalt+T", NewWinPsTab);
        Add(o, "_PowerShell starten", "Strg+Umschalt+P", StartPowerShell);
        Sep(o);
        Add(o, "Profil (ISE7) _bearbeiten", null, () =>
        {
            var p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PowerShell", cur.Engine.ProfileName);
            if (!File.Exists(p)) { Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, "# ISE7-Profil – wird beim Start jeder PowerShell-Registerkarte geladen\n", new System.Text.UTF8Encoding(true)); }
            cur.OpenFile(p);
        });
        Add(o, "Snippet-Ordner öffnen", null, () => OpenFolder(Snippets.UserFolder));
        Add(o, "Einstellungsordner öffnen", null, () => OpenFolder(Settings.Dir));
        Sep(o);
        Add(o, "_Optionen …", null, ShowOptions);

        m.Items.Add(addOnsMenu);

        var h = Top("_Hilfe");
        Add(h, "PowerShell-_Hilfe", "F1", HelpAtCursor);
        Add(h, "Hilfe _aktualisieren (Update-Help)", null, () => RunInConsole("Update-Help -UICulture de-DE, en-US -ErrorAction Continue"));
        Add(h, "Befehls_fenster anzeigen", null, () => ShowCommandsPane(null));
        Sep(h);
        Add(h, "_Über ISE7", null, () => Dialogs.About(this, psVersion));
        return m;
    }

    /// <summary>Add-Ons-Menü aus $psISE.CurrentPowerShellTab.AddOnsMenu neu aufbauen.</summary>
    public void RefreshAddOnsMenu()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(RefreshAddOnsMenu); return; }
        addOnsMenu.Items.Clear();
        if (cur == null) return;
        void Fill(ItemsControl parent, ISEMenuItem item)
        {
            foreach (var sub in item.Submenus)
            {
                var mi = new MenuItem { Header = sub.DisplayName.Replace("_", "__"), InputGestureText = sub.Shortcut?.GetDisplayStringForCulture(System.Globalization.CultureInfo.CurrentCulture) ?? "" };
                if (sub.Action is { } a) { var tab = cur; mi.Click += (_, e) => { if (e.OriginalSource == mi) tab.Engine.ExecuteScriptBlock(a); }; }
                Fill(mi, sub);
                parent.Items.Add(mi);
            }
        }
        Fill(addOnsMenu, cur.Obj.AddOnsMenu);
        if (addOnsMenu.Items.Count > 0) addOnsMenu.Items.Add(new Separator());
        var web = new MenuItem { Header = "Add-On-Tools-Website öffnen (PowerShell Gallery)" };
        web.Click += (_, _) => Process.Start(new ProcessStartInfo("https://www.powershellgallery.com/") { UseShellExecute = true });
        addOnsMenu.Items.Add(web);
    }

    bool TryAddOnShortcut(KeyEventArgs e)
    {
        ISEMenuItem? Find(ISEMenuItem item)
        {
            foreach (var s in item.Submenus)
            {
                if (s.Shortcut != null && s.Action != null && s.Shortcut.Matches(null, e)) return s;
                if (Find(s) is { } r) return r;
            }
            return null;
        }
        var hit = Find(cur.Obj.AddOnsMenu);
        if (hit?.Action == null) return false;
        cur.Engine.ExecuteScriptBlock(hit.Action);
        return true;
    }

    static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    Button ToolButton(string glyph, string tip, Action a, string? label = null, Brush? color = null)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = 15, Foreground = color ?? Chrome.Icon, VerticalAlignment = VerticalAlignment.Center });
        if (label != null) sp.Children.Add(new TextBlock { Text = label, Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        var b = new Button { Content = sp, ToolTip = tip, Padding = new Thickness(5, 3, 5, 3) };
        b.Click += (_, _) => a();
        return b;
    }

    ToolBar BuildToolBar()
    {
        var tb = new ToolBar { Background = Brushes.Transparent };
        var green = new SolidColorBrush(Color.FromRgb(0x10, 0x8A, 0x10));
        tb.Items.Add(ToolButton("", "Neu (Strg+N)", () => cur.NewFile()));
        tb.Items.Add(ToolButton("", "Öffnen (Strg+O)", () => cur.OpenDialog()));
        tb.Items.Add(ToolButton("", "Speichern (Strg+S)", () => cur.SaveFile(cur.Current)));
        tb.Items.Add(new Separator());
        tb.Items.Add(ToolButton("", "Ausschneiden (Strg+X)", () => Ed()?.Cut()));
        tb.Items.Add(ToolButton("", "Kopieren (Strg+C)", () => Ed()?.Copy()));
        tb.Items.Add(ToolButton("", "Einfügen (Strg+V)", () => Ed()?.Paste()));
        tb.Items.Add(ToolButton("", "Konsolenbereich leeren", () => cur.Console.Clear()));
        tb.Items.Add(new Separator());
        tb.Items.Add(ToolButton("", "Rückgängig (Strg+Z)", () => Ed()?.Undo()));
        tb.Items.Add(ToolButton("", "Wiederholen (Strg+Y)", () => Ed()?.Redo()));
        tb.Items.Add(new Separator());
        var run = ToolButton("", "Skript ausführen (F5)", () => cur.RunScript(), "Ausführen", green);
        var sel = ToolButton("", "Auswahl ausführen (F8)", () => cur.RunSelection(), "Auswahl", green);
        // Stopp: gezeichnetes Quadrat – Rahmen im Ruhezustand, ausgefüllt solange ein Befehl läuft (UpdateState)
        var stopRect = new System.Windows.Shapes.Rectangle { Width = 12, Height = 12, Stroke = stopBrush, StrokeThickness = 1.5, Fill = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(1.5) };
        var stop = new Button { Content = stopRect, ToolTip = "Vorgang beenden (Strg+Pause)", Padding = new Thickness(5, 3, 5, 3) };
        stop.Click += (_, _) => StopCommand();
        stopRects.Add(stopRect);
        stop.IsEnabled = false;
        runButtons.Add(run); runButtons.Add(sel); stopButtons.Add(stop);
        tb.Items.Add(run); tb.Items.Add(sel); tb.Items.Add(stop);
        tb.Items.Add(new Separator());
        tb.Items.Add(ToolButton("", "Neue Remote-PowerShell-Registerkarte (Strg+Umschalt+R)", NewRemoteTab));
        tb.Items.Add(ToolButton("\uE756", "Neue Windows-PowerShell-5.1-Registerkarte (Strg+Umschalt+T)", NewWinPsTab, "5.1"));
        tb.Items.Add(ToolButton("", "PowerShell starten (Strg+Umschalt+P)", StartPowerShell));
        tb.Items.Add(new Separator());
        tb.Items.Add(ToolButton("", "Haltepunkt umschalten (F9)", () => cur.ToggleBreakpoint()));
        tb.Items.Add(new Separator());
        tb.Items.Add(ToolButton("", "Skriptbereich oben anzeigen (Strg+1)", () => SetScriptPaneState("Top")));
        tb.Items.Add(ToolButton("", "Skriptbereich rechts anzeigen (Strg+2)", () => SetScriptPaneState("Right")));
        tb.Items.Add(ToolButton("", "Skriptbereich maximiert anzeigen (Strg+3)", () => SetScriptPaneState("Maximized")));
        tb.Items.Add(new Separator());
        tb.Items.Add(ToolButton("", "Befehlsfenster anzeigen", () => ShowCommandsPane(commandPane.Selected)));
        tb.Items.Add(ToolButton("", "Befehls-Add-On ein-/ausblenden", () => SetShowCommands(!Settings.ShowCommands)));
        return tb;
    }

    void BuildDebugBar()
    {
        debugBar.Items.Add(new TextBlock { Text = "Debugger:", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 6, 0) });
        debugBar.Items.Add(ToolButton("", "Weiter (F5)", () => cur.Engine.DebugCommand("c"), "Weiter"));
        debugBar.Items.Add(ToolButton("", "Prozedurschritt (F10)", () => cur.Engine.DebugCommand("v"), "Prozedur"));
        debugBar.Items.Add(ToolButton("", "Einzelschritt (F11)", () => cur.Engine.DebugCommand("s"), "Einzel"));
        debugBar.Items.Add(ToolButton("", "Rücksprung (Umschalt+F11)", () => cur.Engine.DebugCommand("o"), "Rücksprung"));
        debugBar.Items.Add(ToolButton("", "Aufrufliste (Strg+Umschalt+D)", () => cur.Engine.DebugCommand("k"), "Aufrufliste"));
        debugBar.Items.Add(ToolButton("", "Debugger beenden (Umschalt+F5)", () => cur.Engine.DebugCommand("q"), "Beenden", new SolidColorBrush(Color.FromRgb(0xC5, 0x0F, 0x1F))));
    }

    // =====================================================================  Ansicht / Einstellungen
    const string DarkPreset = "Dunkle Konsole, dunkler Editor";

    /// <summary>Ansicht → Darstellung: Oberfläche hell/dunkel; Editor und Konsole wechseln mit (eigene Farbschemata bleiben).</summary>
    public void SetUiTheme(string mode)
    {
        Settings.UiTheme = mode;
        var dark = Chrome.Resolve(mode);
        Chrome.Apply(dark);
        if (dark && Settings.ThemeName == "Standard" && Theme.Presets.FirstOrDefault(p => p.Name == DarkPreset) is { } dp) Theme.ApplyPreset(Settings, dp);
        else if (!dark && Settings.ThemeName == DarkPreset) Theme.ApplyPreset(Settings, Theme.Presets[0]);
        ApplySettings();
        RefreshStrip();
        Settings.Save();
    }

    public void ApplySettings()
    {
        Theme.Apply(Settings);
        foreach (var t in tabs) t.ApplySettings();
        tray.Visibility = Settings.ShowToolBar ? Visibility.Visible : Visibility.Collapsed;
        toolbarMenu.IsChecked = Settings.ShowToolBar;
        zoomSlider.Value = Settings.Zoom;
        zoomText.Text = Settings.Zoom + " %";
        UpdatePaneMenus();
        AutoSave.Restart(Settings.AutoSaveMinutes);
    }

    void ApplyFonts()
    {
        foreach (var t in tabs)
        {
            t.Console.SetFont(Settings.ConsoleSize);
            foreach (var f in t.AllFiles) f.Editor.FontSize = Settings.EditorSize;
        }
        zoomSlider.Value = Settings.Zoom;
        zoomText.Text = Settings.Zoom + " %";
    }

    public void ZoomStep(int delta) { Settings.Zoom = Math.Clamp(Settings.Zoom + delta, 20, 400); ApplyFonts(); }

    void UpdatePaneMenus()
    {
        scriptPaneMenu.IsChecked = Settings.ShowScriptPane;
        paneTopMenu.IsChecked = Settings.ScriptPaneState == "Top";
        paneRightMenu.IsChecked = Settings.ScriptPaneState == "Right";
        paneMaxMenu.IsChecked = Settings.ScriptPaneState == "Maximized";
        commandsMenu.IsChecked = Settings.ShowCommands;
    }

    public void SetScriptPaneState(string state)
    {
        if (state is not ("Top" or "Right" or "Maximized")) throw new ArgumentException("Erlaubt: Top, Right, Maximized");
        cur?.RememberRatio();
        Settings.ScriptPaneState = state;
        Settings.ShowScriptPane = true;
        foreach (var t in tabs) t.ApplyLayout();
        UpdatePaneMenus();
        FocusScript();
    }

    public void SetScriptPaneVisible(bool on)
    {
        cur?.RememberRatio();
        Settings.ShowScriptPane = on;
        foreach (var t in tabs) t.ApplyLayout();
        UpdatePaneMenus();
        if (on) FocusScript(); else cur?.Console.FocusInput();
    }

    void FocusScript()
    {
        if (!Settings.ShowScriptPane) SetScriptPaneVisible(true);
        cur?.Current?.Editor.TextArea.Focus();
    }

    public void SetShowCommands(bool show)
    {
        if (!show && verticalCol.ActualWidth > 50) Settings.CommandsWidth = verticalCol.ActualWidth;
        Settings.ShowCommands = show;
        verticalCol.Width = show ? new GridLength(Math.Max(220, Settings.CommandsWidth)) : new GridLength(0);
        verticalHost.Visibility = verticalSplitter.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        commandsMenu.IsChecked = show;
    }

    bool horizontalOpen;
    public bool HorizontalPaneOpen
    {
        get => horizontalOpen;
        set
        {
            horizontalOpen = value && horizontalHost.Items.Count > 0;
            horizontalRow.Height = horizontalOpen ? new GridLength(220) : new GridLength(0);
            horizontalHost.Visibility = horizontalSplitter.Visibility = horizontalOpen ? Visibility.Visible : Visibility.Collapsed;
            horizontalMenu.IsChecked = horizontalOpen;
        }
    }

    /// <summary>Show-Command ohne Namen / Ansicht → Befehlsfenster: Befehls-Add-On zeigen und Befehl auswählen.</summary>
    public void ShowCommandsPane(string? name)
    {
        SetShowCommands(true);
        verticalHost.SelectedIndex = 0;
        if (name != null) commandPane.Select(name);
    }

    void ShowOptions()
    {
        var d = new OptionsDialog(this, Settings);
        if (d.ShowDialog() != true) return;
        foreach (var p in typeof(Settings).GetProperties().Where(p => p.CanWrite)) p.SetValue(Settings, p.GetValue(d.Result));
        foreach (var t in tabs) t.ApplyLayout();
        SetShowCommands(Settings.ShowCommands);
        ApplySettings();
        Settings.Save();
    }

    public Color GetStreamColor(string name)
    {
        var def = IseHost.DefaultStreamColors.FirstOrDefault(x => x.Name == name).Color;
        return Theme.ColorOf(cur.Engine.GetStreamColor(name, def));
    }

    public void SetStreamColor(string name, Color c)
    {
        var cc = Theme.Nearest(c);
        foreach (var t in tabs) t.Engine.SetStreamColor(name, cc);
    }

    public void ResetStreamColors() { foreach (var t in tabs) t.Engine.ResetStreamColors(); }

    static void OpenFolder(string dir)
    {
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
    }

    // =====================================================================  Status
    void UpdateState()
    {
        if (cur == null) return;
        var state = cur.State;
        bool busy = state is EngineState.Busy or EngineState.Input or EngineState.Debugging;
        foreach (var b in stopButtons) b.IsEnabled = busy;
        foreach (var r in stopRects) r.Fill = busy ? stopBrush : Brushes.Transparent;
        foreach (var b in runButtons) b.IsEnabled = state == EngineState.Idle;
        debugBar.Visibility = state == EngineState.Debugging ? Visibility.Visible : Visibility.Collapsed;
        statusText.Text = tempStatus ?? StatusFor(cur);
        tempStatus = null;
        var pi = cur.ProgressInfo;
        progress.Visibility = pi.Visible ? Visibility.Visible : Visibility.Collapsed;
        progress.IsIndeterminate = pi.Percent < 0;
        if (pi.Percent >= 0) progress.Value = Math.Min(100, pi.Percent);
        progressText.Text = pi.Visible ? pi.Text : "";
        UpdatePos();
        UpdateTitle();
    }

    public string StatusFor(PsTab t) => t.State switch
    {
        EngineState.Starting => "PowerShell wird gestartet …",
        EngineState.Idle => t.Engine.InNestedPrompt ? "Verschachtelte Eingabeaufforderung – „exit“ kehrt zurück" : t.IsWinPs ? "Bereit – Windows PowerShell 5.1" : t.RemoteName != null ? $"Bereit – Remotesitzung mit {t.RemoteName}" : "Bereit",
        EngineState.Busy => "Wird ausgeführt … (Strg+Pause zum Abbrechen)",
        EngineState.Input => "Wartet auf Eingabe in der Konsole",
        EngineState.Debugging => "Angehalten im Debugger – F5 weiter, F10/F11 Schritt, Umschalt+F5 beenden",
        _ => ""
    };

    /// <summary>CIM-Komponente (Get-CimInstance) beim ersten Start von nuget.org nachladen – siehe Ise7.Core.CimRuntime.</summary>
    async void EnsureCimRuntime()
    {
        if (CimRuntime.Present) return;
        SetStatus("Lade CIM-Komponente von Microsoft (einmalig) …");
        var err = await CimRuntime.EnsureAsync(Log.Write);
        SetStatus(err == null ? "CIM-Komponente von Microsoft geladen – Get-CimInstance ist verfügbar."
                              : "CIM-Befehle (Get-CimInstance) noch nicht verfügbar: Download fehlgeschlagen – neuer Versuch beim nächsten Start.");
    }

    public void SetStatus(string text) { tempStatus = null; statusText.Text = text; statusHoldUntil = text.Length > 0 ? DateTime.UtcNow.AddSeconds(4) : DateTime.MinValue; }
    DateTime statusHoldUntil;

    /// <summary>Laufanzeige: Balken, verstrichene Zeit, Zeit seit der letzten Ausgabe.</summary>
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr h);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern int GetWindowText(IntPtr h, System.Text.StringBuilder s, int n);
    readonly HashSet<IntPtr> raisedLogins = new();
    readonly HashSet<IntPtr> seenScriptWindows = new();
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

    /// <summary>Fenster, die ein Skript im PowerShell-Hintergrundprozess öffnet (Windows Forms/WPF), einmal nach vorn holen –
    /// sonst landen sie hinter ISE7, weil der Hintergrundprozess nicht im Vordergrund ist.</summary>
    void RaiseScriptWindows()
    {
        var pids = tabs.Select(t => t.Engine).OfType<EngineProxy>().Where(p => p.ProcessId != 0).Select(p => (uint)p.ProcessId).ToHashSet();
        var skip = tabs.Select(t => t.Engine).OfType<EngineProxy>().Select(p => p.LoginParent).ToHashSet();
        if (pids.Count == 0) return;
        var alive = new HashSet<IntPtr>();
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || skip.Contains(h)) return true;
            GetWindowThreadProcessId(h, out var pid);
            if (!pids.Contains(pid)) return true;
            alive.Add(h);
            if (seenScriptWindows.Add(h))
            {
                var sb = new System.Text.StringBuilder(200);
                GetWindowText(h, sb, 200);
                Log.Write($"Skriptfenster nach vorn: {h} „{sb}“");
                BringWindowToTop(h);
                SetForegroundWindow(h);
            }
            return true;
        }, IntPtr.Zero);
        seenScriptWindows.IntersectWith(alive);
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);

    /// <summary>Vor dem Ausführen: Windows-Anmeldedialoge (anderer Prozess) dürfen sich in den Vordergrund holen.</summary>
    public static void AllowForeground() { try { AllowSetForegroundWindow(-1); } catch { } }

    /// <summary>
    /// Windows-Anmeldedialoge (WAM) des PowerShell-Hintergrundprozesses gehören dessen unsichtbarem Bezugsfenster.
    /// Windows lässt sie nicht von selbst nach vorn (Hintergrundprozess) – ISE7 ist im Vordergrund und darf das.
    /// </summary>
    void RaiseLoginDialogs()
    {
        var parents = tabs.Select(t => t.Engine).OfType<EngineProxy>().Select(p => p.LoginParent).Where(h => h != IntPtr.Zero).ToHashSet();
        if (parents.Count == 0) return;
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h)) return true;
            // Besitzerkette hochlaufen (Anmeldefenster kann auch indirekt zum Bezugsfenster gehören)
            var owner = GetWindow(h, 4);   // GW_OWNER
            bool ours = false;
            for (int i = 0; i < 6 && owner != IntPtr.Zero; i++) { if (parents.Contains(owner)) { ours = true; break; } owner = GetWindow(owner, 4); }
            if (!ours) return true;
            if (raisedLogins.Add(h) || GetForegroundWindow() != h && IsActive)
            {
                var sb = new System.Text.StringBuilder(200);
                GetWindowText(h, sb, 200);
                if (raisedLogins.Count < 200) Log.Write($"Anmeldefenster nach vorn: {h} „{sb}“");
                BringWindowToTop(h);
                SetForegroundWindow(h);
            }
            return true;
        }, IntPtr.Zero);
        raisedLogins.RemoveWhere(h => !IsWindowVisible(h));
    }

    void BusyTick()
    {
        try { RaiseLoginDialogs(); } catch { }
        try { RaiseScriptWindows(); } catch { }
        foreach (var t in tabs)
        {
            if (t.State is EngineState.Busy)
            {
                var el = DateTime.UtcNow - t.BusySince;
                var quiet = DateTime.UtcNow - t.LastOutput;
                t.Console.SetBusy($"⏳ läuft {Fmt(el)}" + (quiet.TotalSeconds >= 5 && el.TotalSeconds >= 5 ? $" · seit {Fmt(quiet)} keine Ausgabe" : "") + "   (Strg+Pause = abbrechen)");
            }
            else t.Console.SetBusy(null);
        }
        if (cur == null || cur.State != EngineState.Busy) return;
        var e = DateTime.UtcNow - cur.BusySince;
        var q = DateTime.UtcNow - cur.LastOutput;
        if (!cur.ProgressInfo.Visible)
        {
            progress.Visibility = Visibility.Visible;
            progress.IsIndeterminate = true;
            progressText.Text = "";
        }
        if (DateTime.UtcNow > statusHoldUntil)
            statusText.Text = $"Wird ausgeführt … {Fmt(e)}" + (q.TotalSeconds >= 5 && e.TotalSeconds >= 5 ? $" – letzte Ausgabe vor {Fmt(q)}" : "") + " (Strg+Pause bricht ab)";
    }

    static string Fmt(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

    public void UpdatePos()
    {
        var ed = cur?.Current?.Editor;
        posText.Text = ed == null ? "" : $"Zl {ed.TextArea.Caret.Line}, Sp {ed.TextArea.Caret.Column}";
    }

    void UpdateTitle()
    {
        var baseTitle = hostTitles.TryGetValue(cur, out var ht) && ht != "ISE7" ? ht : "ISE7 – PowerShell " + psVersion;
        var remote = cur?.RemoteName != null && !cur.IsWinPs ? $"[{cur.RemoteName}] " : "";
        Title = cur?.Current != null ? $"{remote}{cur.Current.Title}{(cur.Current.Dirty ? "*" : "")} – {baseTitle}" : remote + baseTitle;
    }

    void FillRecent()
    {
        recentMenu.Items.Clear();
        int i = 1;
        foreach (var p in Settings.RecentFiles)
        {
            var mi = new MenuItem { Header = $"_{i++} " + p.Replace("_", "__") };
            mi.Click += (_, _) => cur.OpenFile(p);
            recentMenu.Items.Add(mi);
        }
        recentMenu.IsEnabled = recentMenu.Items.Count > 0;
    }

    // =====================================================================  Konsole / Hilfe / Tools
    void RunInConsole(string cmd)
    {
        cur.Engine.Submit(cmd);
        cur.Console.FocusInput();
    }

    void InsertInConsole(string cmd)
    {
        var inp = cur.Console.Input;
        inp.Document.Insert(inp.CaretOffset, cmd);
        cur.Console.FocusInput();
    }

    DateTime firstStop;
    PsTab? stopTab;

    static bool IsRunning(PsTab t) => t.State is EngineState.Busy or EngineState.Debugging or EngineState.Input;

    /// <summary>Strg+Pause / Stopp-Knopf: Befehl abbrechen wie in der ISE 5.1. Reagiert er nicht innerhalb weniger Sekunden
    /// (z. B. blockierender .NET-Aufruf in Exchange/Graph-Cmdlets), wird der PowerShell-Prozess der Registerkarte automatisch
    /// neu gestartet – ohne Rückfrage (Einstellung AutoKillHung). Erneutes Drücken beendet sofort.</summary>
    void StopCommand()
    {
        var t = cur;
        t.Engine.Stop();
        if (!IsRunning(t)) return;
        if (stopTab == t && (DateTime.UtcNow - firstStop).TotalSeconds < 60)
        {   // erneut gedrückt, während der Abbruch noch hängt → sofort beenden
            if ((DateTime.UtcNow - firstStop).TotalSeconds >= 0.7) KillHung(t, ask: false);
            return;
        }
        stopTab = t; firstStop = DateTime.UtcNow;
        SetStatus("Befehl wird abgebrochen …");
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Clamp(Settings.StopTimeoutSeconds, 1, 60)) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (stopTab != t) return;
            if (IsRunning(t)) KillHung(t, ask: !Settings.AutoKillHung);
            else stopTab = null;
        };
        timer.Start();
    }

    void KillHung(PsTab t, bool ask)
    {
        stopTab = null;
        if (!IsRunning(t)) return;
        if (ask && MessageBox.Show(this, "Der Befehl reagiert nicht auf Abbrechen.\n\nPowerShell-Prozess dieser Registerkarte hart beenden und neu starten?\n(Variablen und Verbindungen gehen verloren, die Skripte bleiben offen.)",
                "ISE7 – Befehl hängt", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        t.Write("\n*** Der Befehl hat nicht auf Abbrechen reagiert – PowerShell dieser Registerkarte wird neu gestartet (Variablen und Verbindungen sind danach weg, die Skripte bleiben offen). ***\n", ConsoleColor.Yellow);
        SetStatus("Hängender Befehl beendet – PowerShell wird neu gestartet …");
        t.RestartEngine();
    }

    void DebugOrRun(string cmd)
    {
        if (cur.Engine.IsDebugging) cur.Engine.DebugCommand(cmd);
        else if (cur.Engine.State == EngineState.Idle) cur.Engine.Execute(cmd, cmd);
    }

    void HelpAtCursor()
    {
        string word = "";
        TextEditor? ed = cur.Console.Input.TextArea.IsKeyboardFocusWithin ? cur.Console.Input : cur.Current?.Editor;
        if (ed != null)
        {
            var doc = ed.Document;
            int s = ed.CaretOffset, e = ed.CaretOffset;
            bool W(char c) => char.IsLetterOrDigit(c) || c is '-' or '_';
            while (s > 0 && W(doc.GetCharAt(s - 1))) s--;
            while (e < doc.TextLength && W(doc.GetCharAt(e))) e++;
            word = doc.GetText(s, e - s).Trim('-');
        }
        ShowHelpFor(word.Length > 0 ? word : "about_PowerShell_Editions");
    }

    void ShowHelpFor(string name)
    {
        if (!Settings.UseLocalHelp) { cur.Engine.Query("param($n) Get-Help $n -Online -ErrorAction SilentlyContinue", _ => { }, true, name); return; }
        SetStatus($"Hilfe zu „{name}“ wird geladen …");
        cur.Engine.Query("param($n) Get-Help $n -Full -ErrorAction Stop | Out-String -Width 120", r => Dispatcher.BeginInvoke(() =>
        {
            var text = string.Concat(r.Select(o => o?.ToString())).Trim();
            if (text.Length == 0) text = $"Keine Hilfe zu „{name}“ gefunden.\n\nTipp: Hilfe → Hilfe aktualisieren (Update-Help) lädt die Hilfedateien herunter.";
            ShowHelpWindow(name, text);
            UpdateState();
        }), false, name);
    }

    public void ShowHelpWindow(string title, string text) => new HelpWindow(title, text) { Owner = this }.Show();

    void StartPowerShell()
    {
        cur.Engine.Query("$PWD.ProviderPath", r => Dispatcher.BeginInvoke(() =>
        {
            var dir = r.FirstOrDefault()?.ToString();
            if (dir == null || !Directory.Exists(dir)) dir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var pwsh = new[]
            {
                Path.Combine(AppContext.BaseDirectory, "pwsh.exe"),   // mitgelieferte PowerShell 7 ($PSHOME\pwsh.exe)
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7", "pwsh.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7-preview", "pwsh.exe"),
            }.FirstOrDefault(File.Exists)
                ?? (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';').Select(p => Path.Combine(p.Trim(), "pwsh.exe")).FirstOrDefault(File.Exists)
                ?? "powershell.exe";
            try
            {   // über „start“, damit ein eigenes sichtbares Konsolenfenster entsteht (ISE7 selbst hängt an einer unsichtbaren Konsole)
                Process.Start(new ProcessStartInfo("cmd.exe", $"/c start \"PowerShell\" \"{pwsh}\" -NoExit -NoLogo")
                { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = dir });
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "PowerShell starten", MessageBoxButton.OK, MessageBoxImage.Warning); }
        }), true);
    }

    // =====================================================================  Bearbeiten
    /// <summary>Editor mit Fokus (Konsole oder Skript).</summary>
    TextEditor? Ed()
    {
        if (cur.Console.Input.TextArea.IsKeyboardFocusWithin) return cur.Console.Input;
        if (cur.Console.Output.TextArea.IsKeyboardFocusWithin) return cur.Console.Output;
        return cur.Current?.Editor;
    }

    void OpenSearch()
    {
        var t = cur.Current;
        if (t == null) return;
        if (!Settings.ShowScriptPane) SetScriptPaneVisible(true);
        t.Editor.TextArea.Focus();
        if (t.Editor.SelectionLength > 0 && !t.Editor.SelectedText.Contains('\n')) t.Search.SearchPattern = t.Editor.SelectedText;
        t.Search.Open();
        t.Search.Reactivate();
        // Beim ersten Öffnen ist das Suchfeld noch nicht geladen → Fokus nach dem Layout erneut setzen
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => t.Search.Reactivate());
    }

    void FindNext(bool back)
    {
        var t = cur.Current;
        if (t == null) return;
        if (string.IsNullOrEmpty(t.Search.SearchPattern)) { OpenSearch(); return; }
        if (back) t.Search.FindPrevious(); else t.Search.FindNext();
    }

    void ShowReplace()
    {
        if (replaceWindow == null || !replaceWindow.IsLoaded)
        {
            replaceWindow = new ReplaceWindow(this, () => cur.Current?.Editor);
            replaceWindow.Closed += (_, _) => replaceWindow = null;
        }
        replaceWindow.Prefill(cur.Current?.Editor.SelectedText ?? "");
        replaceWindow.Show();
        replaceWindow.Activate();
    }

    void GoToLine()
    {
        var ed = cur.Current?.Editor;
        if (ed == null) return;
        var r = Dialogs.Input(this, "Gehe zu Zeile", $"Zeilennummer (1–{ed.Document.LineCount}):", ed.TextArea.Caret.Line.ToString());
        if (int.TryParse(r, out var l) && l >= 1 && l <= ed.Document.LineCount)
        {
            ed.TextArea.Caret.Line = l; ed.TextArea.Caret.Column = 1;
            ed.ScrollToLine(l);
            ed.TextArea.Focus();
        }
    }

    void ShowSnippets()
    {
        var t = cur.Current;
        if (t == null) return;
        if (!Settings.ShowScriptPane) SetScriptPaneVisible(true);
        t.Editor.TextArea.Focus();
        Snippets.Show(t);
    }

    void Comment(bool on)
    {
        var ed = cur.Current?.Editor;
        if (ed == null) return;
        var doc = ed.Document;
        int a = doc.GetLineByOffset(ed.SelectionStart).LineNumber;
        int b = doc.GetLineByOffset(ed.SelectionStart + ed.SelectionLength).LineNumber;
        if (ed.SelectionLength > 0 && doc.GetLineByNumber(b).Offset == ed.SelectionStart + ed.SelectionLength && b > a) b--;
        doc.BeginUpdate();
        for (int i = a; i <= b; i++)
        {
            var line = doc.GetLineByNumber(i);
            var text = doc.GetText(line);
            int ind = text.Length - text.TrimStart().Length;
            if (on) { if (text.Trim().Length > 0) doc.Insert(line.Offset + ind, "# "); }
            else if (text.TrimStart().StartsWith("#") && !text.TrimStart().StartsWith("#>"))
                doc.Remove(line.Offset + ind, text.TrimStart().StartsWith("# ") ? 2 : 1);
        }
        doc.EndUpdate();
    }

    void ChangeCase(bool upper)
    {
        var ed = Ed();
        if (ed == null || ed.IsReadOnly) return;
        (upper ? AvalonEditCommands.ConvertToUppercase : AvalonEditCommands.ConvertToLowercase).Execute(null, ed.TextArea);
    }

    // =====================================================================  Tastatur
    void OnKey(object sender, KeyEventArgs e)
    {
        if (cur == null) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var m = Keyboard.Modifiers;
        bool ctrl = m == ModifierKeys.Control, shift = m == ModifierKeys.Shift, none = m == ModifierKeys.None, cs = m == (ModifierKeys.Control | ModifierKeys.Shift);
        bool inConsole = cur.Console.Input.TextArea.IsKeyboardFocusWithin;
        bool inScript = cur.Current?.Editor.TextArea.IsKeyboardFocusWithin == true;
        if (!(none || shift) && TryAddOnShortcut(e)) { e.Handled = true; return; }
        Action? a = key switch
        {
            Key.F5 when none => () => cur.RunScript(),
            Key.F5 when shift => () => cur.Engine.DebugCommand("q"),
            Key.F8 when none => () => cur.RunSelection(),
            Key.F9 when none => () => cur.ToggleBreakpoint(),
            Key.F9 when cs => () => cur.RemoveAllBreakpoints(),
            Key.F10 when none => () => cur.Engine.DebugCommand("v"),
            Key.F11 when none => () => cur.Engine.DebugCommand("s"),
            Key.F11 when shift => () => cur.Engine.DebugCommand("o"),
            Key.F1 when none => HelpAtCursor,
            Key.F7 when ctrl => OpenSearch,   // Strg+F7 = Suchfeld im Skript fokussieren, Enter sucht
            Key.F3 when none && inScript => () => FindNext(false),
            Key.F3 when shift && inScript => () => FindNext(true),
            Key.Cancel => StopCommand,
            Key.Pause when ctrl => StopCommand,
            Key.N when ctrl => () => cur.NewFile(),
            Key.O when ctrl => () => cur.OpenDialog(),
            Key.S when ctrl => () => cur.SaveFile(cur.Current),
            Key.S when cs => () => cur.SaveFileAs(cur.Current, null),
            Key.P when ctrl => () => cur.Current?.Print(),
            Key.P when cs => StartPowerShell,
            Key.F4 when ctrl => () => cur.CloseFile(cur.Current),
            Key.T when ctrl => () => NewPsTab(),
            Key.T when cs => NewWinPsTab,
            Key.W when ctrl => () => ClosePsTab(cur),
            Key.R when cs => NewRemoteTab,
            Key.R when ctrl => () => SetScriptPaneVisible(!Settings.ShowScriptPane),
            Key.D1 or Key.NumPad1 when ctrl => () => SetScriptPaneState("Top"),
            Key.D2 or Key.NumPad2 when ctrl => () => SetScriptPaneState("Right"),
            Key.D3 or Key.NumPad3 when ctrl => () => SetScriptPaneState("Maximized"),
            Key.F when ctrl && !inConsole => OpenSearch,
            Key.H when ctrl => ShowReplace,
            Key.G when ctrl => GoToLine,
            Key.J when ctrl => ShowSnippets,
            Key.Oem6 when ctrl && inScript => () => cur.Current?.GoToMatch(),
            Key.K when ctrl && !inConsole => () => Comment(true),
            Key.K when cs && !inConsole => () => Comment(false),
            Key.U when ctrl => () => ChangeCase(false),
            Key.U when cs => () => ChangeCase(true),
            Key.M when ctrl && !inConsole => () => cur.Current?.ToggleAllFolds(),
            Key.D when ctrl => () => cur.Console.FocusInput(),
            Key.D when cs => () => DebugOrRun("Get-PSCallStack"),
            Key.L when cs => () => DebugOrRun("Get-PSBreakpoint"),
            Key.I when ctrl => FocusScript,
            Key.Tab when ctrl => () => CycleFiles(1),
            Key.Tab when cs => () => CycleFiles(-1),
            Key.OemPlus or Key.Add when ctrl => () => ZoomStep(10),
            Key.OemMinus or Key.Subtract when ctrl => () => ZoomStep(-10),
            Key.D0 or Key.NumPad0 when ctrl => () => { Settings.Zoom = 100; ApplyFonts(); },
            Key.Space when ctrl => () => { if (inConsole) Completion.Show(cur.Console.Input, cur.Engine, true); else if (cur.Current != null) Completion.Show(cur.Current.Editor, cur.Engine, true); },
            _ => null
        };
        if (a == null) return;
        e.Handled = true;
        a();
    }

    void CycleFiles(int dir)
    {
        var n = cur.Files.Items.Count;
        if (n < 2) return;
        cur.Files.SelectedIndex = (cur.Files.SelectedIndex + dir + n) % n;
        cur.Current?.Editor.TextArea.Focus();
    }

    // =====================================================================  Beenden
    void OnClosing(object? sender, CancelEventArgs e)
    {
        foreach (var t in tabs.ToList())
        {
            SelectPsTab(t);
            if (!t.ConfirmClose()) { e.Cancel = true; return; }
        }
        var first = tabs[0];
        Settings.OpenFiles = first.AllFiles.Where(t => t.FilePath != null && !t.IsRemote).Select(t => t.FilePath!).ToList();
        Settings.ActiveTab = Math.Max(0, first.AllFiles.Where(t => t.FilePath != null && !t.IsRemote).ToList().IndexOf(first.Current!));
        Settings.Maximized = WindowState == WindowState.Maximized;
        var b = RestoreBounds;
        if (!b.IsEmpty) { Settings.Left = b.Left; Settings.Top = b.Top; Settings.Width = b.Width; Settings.Height = b.Height; }
        cur.RememberRatio();
        if (Settings.ShowCommands && verticalCol.ActualWidth > 50) Settings.CommandsWidth = verticalCol.ActualWidth;
        Settings.Save();
        AutoSave.ClearAll();
        foreach (var t in tabs) t.Dispose();
    }
}
