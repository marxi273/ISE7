// Copyright (c) 2026 Marcel Baumann-Marx (marxi273)
// SPDX-License-Identifier: GPL-3.0-or-later
// ISE7 – https://github.com/marxi273/ISE7

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management.Automation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Ise7.Core;
using Microsoft.Win32;

namespace Ise7;

/// <summary>
/// Eine PowerShell-Registerkarte wie in der ISE: eigener Runspace (Engine), eigene Konsole, eigene Skript-Reiter.
/// Mehrere Registerkarten = mehrere unabhängige Sitzungen (Strg+T, Remote: Strg+Umschalt+R).
/// </summary>
public sealed class PsTab : IFrontend
{
    readonly MainWindow mw;
    string displayName;
    ScriptTab? debugTab;
    bool exitRequested;

    public IEngine Engine { get; private set; } = null!;
    /// <summary>$psISE dieser Registerkarte (Objektmodell der Oberfläche).</summary>
    public ISEObjectModel IseRoot { get; }
    /// <summary>PowerShell ist bereit (auch nach einem Neustart des Prozesses).</summary>
    public event Action<PsTab>? EngineReady;
    bool disposed, restarting, inProcFallback;
    public ConsoleView Console { get; }
    public TabControl Files { get; } = new() { Padding = new Thickness(0) };
    public Grid Root { get; } = new();
    readonly GridSplitter split = new() { Background = Chrome.Splitter };
    public PowerShellTab Obj { get; }
    public EngineState State { get; private set; } = EngineState.Starting;
    public string Prompt { get; private set; } = "PS> ";
    public (bool Visible, int Percent, string Text) ProgressInfo { get; private set; }
    public string? RemoteName { get; private set; }
    public event Action<PsTab>? Changed;

    public string DisplayName
    {
        get => displayName;
        set { displayName = value; Changed?.Invoke(this); }
    }

    Settings S => mw.Settings;

    /// <summary>Registerkarte mit Windows PowerShell 5.1 statt PowerShell 7.</summary>
    public bool WindowsPowerShell { get; }
    /// <summary>Gerade in Windows PowerShell 5.1 (lokale Dateien, kein Remote-Präfix).</summary>
    public bool IsWinPs => RemoteName == Core.Engine.WinPsName;

    public PsTab(MainWindow mw, string displayName, bool windowsPowerShell = false)
    {
        this.mw = mw;
        WindowsPowerShell = windowsPowerShell;
        this.displayName = displayName;
        Console = new ConsoleView(S);
        Obj = new PowerShellTab(mw, this);
        IseRoot = new ISEObjectModel(mw, this);
        CreateEngine();

        Console.Submitted += Submit;
        Console.StopRequested += () => Engine.Stop();
        Console.CompleteFunc = (t, c) => Engine.Complete(t, c);
        Console.TabStatus = s => mw.SetStatus(s);
        Completion.Attach(Console.Input, () => Engine, () => S.IntellisenseConsole);

        Files.SelectionChanged += (_, e) => { if (e.Source == Files) Changed?.Invoke(this); };
        ApplyLayout();
    }

    public void Start()
    {
        if (Engine is EngineProxy p) p.Owner = new System.Windows.Interop.WindowInteropHelper(mw).Handle;
        Engine.Start();
        var en = Engine;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(45) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (Engine != en || State != EngineState.Starting || disposed) return;
            Log.Write($"[{displayName}] PowerShell nach 45 s noch nicht bereit");
            Write("Hinweis: PowerShell startet ungewöhnlich lange (Profil? Modulimport?). Details: %APPDATA%\\ISE7\\ise7.log – notfalls Debuggen → PowerShell-Prozess neu starten.\n", ConsoleColor.Yellow);
        };
        timer.Start();
    }

    /// <summary>Sitzung anlegen: eigener Prozess (Standard) oder im ISE7-Prozess.</summary>
    void CreateEngine()
    {
        if (S.SeparateProcesses && !inProcFallback)
        {
            var broker = new ObjectBroker(IseRoot) { Convert = Convert, EncodeExtra = EncodeExtra };
            var hwnd = new System.Windows.Interop.WindowInteropHelper(mw).Handle;
            var p = new EngineProxy(this, broker, Environment.ProcessPath!, Array.Empty<string>(), S.LoadProfiles, "Microsoft.ISE7_profile.ps1", CmdMeta.Script, hwnd, S.PreloadIdentity) { WindowsPowerShell = WindowsPowerShell };
            p.Exited += reason => mw.Dispatcher.BeginInvoke(() => OnEngineExited(reason));
            p.StartFailed += reason => mw.Dispatcher.BeginInvoke(() =>
            {
                if (disposed) return;
                Log.Write($"[{displayName}] Hintergrundprozess startet nicht ({reason}) → Sitzung im ISE7-Prozess");
                Write("Hinweis: Der eigene PowerShell-Prozess für diese Registerkarte startet nicht – die Sitzung läuft jetzt im ISE7-Prozess. Details: %APPDATA%\\ISE7\\ise7.log\n", ConsoleColor.Yellow);
                inProcFallback = true;
                RestartEngine(false);
            });
            Engine = p;
        }
        else
        {
            var e = new Engine(this) { LoadProfiles = S.LoadProfiles, StartupScript = IseFunctions.Script, PreloadIdentity = S.PreloadIdentity, WindowsPowerShell = WindowsPowerShell };
            e.Variables["psISE"] = IseRoot;
            e.Variables[IseFunctions.CmdMetaVariable] = CmdMeta.Script;
            Engine = e;
        }
        var en = Engine;
        en.Ready += () => mw.Dispatcher.BeginInvoke(() => { if (Engine == en) OnReady(); });
        en.Diagnostic += m => Log.Write($"[{displayName}] {m}");
    }

    static object? Convert(object? v, Type t)
    {
        if (v is string s)
        {
            if (t == typeof(Color)) return Theme.ParseColor(s);
            if (t == typeof(KeyGesture)) return string.IsNullOrWhiteSpace(s) ? null : (KeyGesture?)new KeyGestureConverter().ConvertFromInvariantString(s);
            if (t == typeof(System.Text.Encoding)) return System.Text.Encoding.GetEncoding(s);
        }
        return null;
    }

    static System.Text.Json.Nodes.JsonNode? EncodeExtra(object o) => o switch
    {
        Color c => System.Text.Json.Nodes.JsonValue.Create(Theme.Hex(c)),
        KeyGesture k => System.Text.Json.Nodes.JsonValue.Create(k.GetDisplayStringForCulture(System.Globalization.CultureInfo.InvariantCulture)),
        _ => null
    };

    /// <summary>PowerShell-Prozess ist weg (Absturz oder „Prozess beenden“): neue Sitzung starten.</summary>
    void OnEngineExited(string reason)
    {
        if (disposed) return;
        Write($"\n*** Der PowerShell-Prozess dieser Registerkarte wurde beendet ({reason}). Eine neue Sitzung wird gestartet – Variablen und Verbindungen sind weg. ***\n\n", ConsoleColor.Yellow);
        restarting = false;
        RestartEngine(false);
    }

    /// <summary>Debuggen → PowerShell-Prozess neu starten (oder nach Absturz).</summary>
    public void RestartEngine(bool kill = true)
    {
        if (disposed || restarting) return;
        var old = Engine;
        if (kill && old is EngineProxy ep)
        {   // Exited meldet sich danach und startet neu
            restarting = true;
            Write("\n*** PowerShell-Prozess wird beendet … ***\n", ConsoleColor.Yellow);
            ep.Kill();
            return;
        }
        try { old.Dispose(); } catch { }
        debugTab?.SetDebugLine(null);
        debugTab = null;
        RemoteName = null;
        ((IFrontend)this).StateChanged(EngineState.Starting, "PS> ");
        CreateEngine();
        Start();
    }

    public ScriptTab? Current => (Files.SelectedItem as TabItem)?.Tag as ScriptTab;
    public IEnumerable<ScriptTab> AllFiles => Files.Items.OfType<TabItem>().Select(t => (ScriptTab)t.Tag);

    void OnReady()
    {
        EngineReady?.Invoke(this);
        Log.Write($"[{displayName}] PowerShell bereit");
        // IntelliSense vorwärmen: die erste Befehlssuche über alle Module dauert unter Windows einige Sekunden
        System.Threading.Tasks.Task.Run(() => { var sw = System.Diagnostics.Stopwatch.StartNew(); var r = Engine.Complete("Get-Mod", 7); Log.Write($"[{displayName}] IntelliSense vorgewärmt: {r?.CompletionMatches.Count.ToString() ?? "null"} Treffer, {sw.ElapsedMilliseconds} ms {Engine.LastCompletionError}"); });
        foreach (var t in AllFiles) SyncBreakpoints(t);
        Changed?.Invoke(this);
    }

    /// <summary>Konsoleneingabe – blockiert interaktive Konsolenprogramme wie die ISE.</summary>
    void Submit(string text)
    {
        MainWindow.AllowForeground();
        var t = text.Trim();
        if (Engine.State == EngineState.Idle && (!Engine.IsRemote || IsWinPs) && UnsupportedApps.Contains(t))
        {
            Write(Prompt + text + "\n");
            Write($"„{t}“ ist ein interaktives Konsolenprogramm und kann in ISE7 nicht bedient werden (wie in der ISE). " +
                  "Starten Sie es mit Argumenten (z. B. cmd /c …) oder über „Tools → PowerShell starten“ (Strg+Umschalt+P).\n", ConsoleColor.Red);
            return;
        }
        Engine.Submit(text);
    }

    static readonly HashSet<string> UnsupportedApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd", "cmd.exe", "diskpart", "diskpart.exe", "edit.com", "netsh", "netsh.exe", "nslookup", "nslookup.exe", "powershell", "powershell.exe",
        "pwsh", "pwsh.exe", "wmic", "wmic.exe", "python", "python.exe", "ftp", "ftp.exe", "telnet", "telnet.exe",
    };

    // =====================================================================  Layout
    public void ApplyLayout()
    {
        double ratio = Math.Clamp(S.ScriptPaneRatio, 0.1, 0.9);
        Root.Children.Clear();
        Root.RowDefinitions.Clear();
        Root.ColumnDefinitions.Clear();
        var state = S.ShowScriptPane ? S.ScriptPaneState : "Hidden";
        switch (state)
        {
            case "Right":
                Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - ratio, GridUnitType.Star), MinWidth = 120 });
                Root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ratio, GridUnitType.Star), MinWidth = 120 });
                Grid.SetRow(Console, 0); Grid.SetColumn(Console, 0);
                split.Width = 5; split.Height = double.NaN; split.HorizontalAlignment = HorizontalAlignment.Stretch; split.VerticalAlignment = VerticalAlignment.Stretch;
                split.ResizeDirection = GridResizeDirection.Columns;
                Grid.SetRow(split, 0); Grid.SetColumn(split, 1);
                Grid.SetRow(Files, 0); Grid.SetColumn(Files, 2);
                Root.Children.Add(Console); Root.Children.Add(split); Root.Children.Add(Files);
                break;
            case "Maximized":
                Grid.SetRow(Files, 0); Grid.SetColumn(Files, 0);
                Root.Children.Add(Files);
                break;
            case "Hidden":
                Grid.SetRow(Console, 0); Grid.SetColumn(Console, 0);
                Root.Children.Add(Console);
                break;
            default:
                Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(ratio, GridUnitType.Star), MinHeight = 60 });
                Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1 - ratio, GridUnitType.Star), MinHeight = 60 });
                Grid.SetRow(Files, 0); Grid.SetColumn(Files, 0);
                split.Height = 5; split.Width = double.NaN; split.HorizontalAlignment = HorizontalAlignment.Stretch; split.VerticalAlignment = VerticalAlignment.Stretch;
                split.ResizeDirection = GridResizeDirection.Rows;
                Grid.SetRow(split, 1); Grid.SetColumn(split, 0);
                Grid.SetRow(Console, 2); Grid.SetColumn(Console, 0);
                Root.Children.Add(Files); Root.Children.Add(split); Root.Children.Add(Console);
                break;
        }
    }

    /// <summary>Aktuelles Verhältnis Skript/Konsole merken (vor Layoutwechsel und beim Beenden).</summary>
    public void RememberRatio()
    {
        if (Root.RowDefinitions.Count == 3)
        {
            double a = Root.RowDefinitions[0].ActualHeight, b = Root.RowDefinitions[2].ActualHeight;
            if (a + b > 0) S.ScriptPaneRatio = Math.Clamp(a / (a + b), 0.1, 0.9);
        }
        else if (Root.ColumnDefinitions.Count == 3)
        {
            double a = Root.ColumnDefinitions[2].ActualWidth, b = Root.ColumnDefinitions[0].ActualWidth;
            if (a + b > 0) S.ScriptPaneRatio = Math.Clamp(a / (a + b), 0.1, 0.9);
        }
    }

    public void ApplySettings()
    {
        Console.ApplySettings(S);
        foreach (var t in AllFiles) t.ApplySettings(S);
    }

    // =====================================================================  Dateien
    public ScriptTab NewFile()
    {
        var t = new ScriptTab(S);
        t.Obj = new ISEFile(this, t);
        t.CloseRequested += x => CloseFile(x);
        t.Changed += () => { if (t == Current) Changed?.Invoke(this); };
        t.BreakpointsEdited += SyncBreakpoints;
        t.Editor.TextArea.Caret.PositionChanged += (_, _) => { if (t == Current) mw.UpdatePos(); };
        t.Editor.PreviewMouseWheel += (_, e) => { if (Keyboard.Modifiers == ModifierKeys.Control) { mw.ZoomStep(e.Delta > 0 ? 10 : -10); e.Handled = true; } };
        t.CompleteFunc = (text, caret) => Engine.Complete(text, caret);
        t.TabCompletion.Status = s => mw.SetStatus(s);
        t.HoverEvaluate = (expr, reply) =>
        {
            if (!Engine.IsDebugging) return false;
            Engine.DebugEvaluate(expr, reply);
            return true;
        };
        Completion.Attach(t.Editor, () => Engine, () => S.IntellisenseScript);
        Files.Items.Add(t.Item);
        Files.SelectedItem = t.Item;
        t.Editor.TextArea.Focus();
        return t;
    }

    public void SelectFile(ScriptTab t) { Files.SelectedItem = t.Item; t.Editor.TextArea.Focus(); }

    public ScriptTab? FindFile(string path, bool remote) =>
        AllFiles.FirstOrDefault(x => x.IsRemote == remote && string.Equals(x.FilePath, path, StringComparison.OrdinalIgnoreCase));

    public ScriptTab? OpenFile(string path, bool select = true)
    {
        try
        {
            path = Path.GetFullPath(path);
            var existing = FindFile(path, false);
            if (existing != null) { if (select) SelectFile(existing); return existing; }
            if (S.ShowWarningForDuplicateFiles && mw.Tabs.FirstOrDefault(o => o != this && o.FindFile(path, false) != null) is { } other)
            {
                var r = MessageBox.Show(mw, $"„{Path.GetFileName(path)}“ ist bereits in der Registerkarte „{other.DisplayName}“ geöffnet.\n\nTrotzdem hier öffnen?",
                    "ISE7", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (r != MessageBoxResult.Yes) return null;
            }
            var cur = Current;
            var t = NewFile();
            t.Load(path);
            if (cur != null && cur.IsUntitled && !cur.Dirty && cur.Editor.Document.TextLength == 0) CloseFile(cur, true);
            S.AddRecent(path);
            SelectFile(t);
            SyncBreakpoints(t);
            Changed?.Invoke(this);
            return t;
        }
        catch (Exception ex)
        {
            MessageBox.Show(mw, $"Datei konnte nicht geöffnet werden:\n{path}\n\n{ex.Message}", "ISE7", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
    }

    public void OpenDialog()
    {
        var d = new OpenFileDialog
        {
            Filter = "PowerShell-Dateien (*.ps1;*.psm1;*.psd1;*.ps1xml;*.pssc;*.psrc;*.cdxml)|*.ps1;*.psm1;*.psd1;*.ps1xml;*.pssc;*.psrc;*.cdxml|PowerShell-Skripte (*.ps1)|*.ps1|PowerShell-Module (*.psm1)|*.psm1|PowerShell-Datendateien (*.psd1)|*.psd1|Alle Dateien (*.*)|*.*",
            Multiselect = true,
            InitialDirectory = Current?.FilePath is { } p && !(Current?.IsRemote ?? false) ? Path.GetDirectoryName(p) : null,
        };
        if (d.ShowDialog(mw) == true) foreach (var f in d.FileNames) OpenFile(f);
    }

    public bool SaveFile(ScriptTab? t)
    {
        if (t == null) return false;
        if (t.IsRemote) { SaveRemote(t, null); return true; }
        if (t.FilePath == null || t.IsRecovered && !File.Exists(t.FilePath)) return SaveFileAs(t, null);
        try { t.Save(); mw.AutoSave.Forget(t); Changed?.Invoke(this); return true; }
        catch (Exception ex) { MessageBox.Show(mw, ex.Message, "Speichern fehlgeschlagen", MessageBoxButton.OK, MessageBoxImage.Error); return false; }
    }

    public bool SaveFileAs(ScriptTab? t, string? path)
    {
        if (t == null) return false;
        if (path == null)
        {
            var d = new SaveFileDialog
            {
                Filter = "PowerShell-Skript (*.ps1)|*.ps1|PowerShell-Modul (*.psm1)|*.psm1|PowerShell-Datendatei (*.psd1)|*.psd1|Alle Dateien (*.*)|*.*",
                FileName = t.FilePath != null && !t.IsRemote ? Path.GetFileName(t.FilePath) : t.Title,
                DefaultExt = ".ps1",
                InitialDirectory = t.FilePath != null && !t.IsRemote ? Path.GetDirectoryName(t.FilePath) : null,
            };
            if (d.ShowDialog(mw) != true) return false;
            path = d.FileName;
        }
        try
        {
            if (t.FilePath != null && !t.IsRemote && t.Breakpoints.Count > 0) Engine.SetLineBreakpoints(t.FilePath, Array.Empty<(int, bool)>());
            t.Save(path);
            S.AddRecent(t.FilePath!);
            mw.AutoSave.Forget(t);
            SyncBreakpoints(t);
            Changed?.Invoke(this);
            return true;
        }
        catch (Exception ex) { MessageBox.Show(mw, ex.Message, "Speichern fehlgeschlagen", MessageBoxButton.OK, MessageBoxImage.Error); return false; }
    }

    /// <summary>Remote-Datei über die Sitzung zurückschreiben; danach optional weitermachen (F5).</summary>
    void SaveRemote(ScriptTab t, Action? then)
    {
        if (!Engine.IsRemote || !string.Equals(Engine.RemoteName, t.RemoteComputer, StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(mw, $"Die Remotesitzung mit {t.RemoteComputer} ist nicht mehr aktiv – „{t.Title}“ kann nicht gespeichert werden.\nTipp: Datei → Speichern unter … speichert eine lokale Kopie.",
                "ISE7", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var data = t.GetBytes();
        mw.SetStatus($"„{t.Title}“ wird auf {t.RemoteComputer} gespeichert …");
        Engine.SaveRemoteFile(t.FilePath!, data, err => mw.Dispatcher.BeginInvoke(() =>
        {
            if (err != null) { MessageBox.Show(mw, err, "Speichern auf dem Remote-Rechner fehlgeschlagen", MessageBoxButton.OK, MessageBoxImage.Error); return; }
            t.MarkSaved();
            mw.AutoSave.Forget(t);
            mw.SetStatus($"„{t.Title}“ auf {t.RemoteComputer} gespeichert.");
            Changed?.Invoke(this);
            then?.Invoke();
        }));
    }

    /// <summary>Datei schließen. false = abgebrochen.</summary>
    public bool CloseFile(ScriptTab? t, bool force = false)
    {
        if (t == null) return false;
        if (t.Dirty && !force)
        {
            SelectFile(t);
            var r = MessageBox.Show(mw, $"Änderungen an „{t.Title}“ speichern?", "ISE7", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (r == MessageBoxResult.Cancel) return false;
            if (r == MessageBoxResult.Yes && !SaveFile(t)) return false;
        }
        if (t.FilePath != null && t.Breakpoints.Count > 0) { t.ClearBreakpoints(); SyncBreakpoints(t); }
        mw.AutoSave.Forget(t);
        Files.Items.Remove(t.Item);
        if (Files.Items.Count == 0 && !closing) NewFile();
        Changed?.Invoke(this);
        return true;
    }

    bool closing;
    readonly HashSet<string> askedAnsi = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Alle Dateien schließen (Registerkarte/Programm wird beendet). false = abgebrochen.</summary>
    public bool ConfirmClose()
    {
        foreach (var t in AllFiles.Where(t => t.Dirty).ToList())
        {
            SelectFile(t);
            var r = MessageBox.Show(mw, $"Änderungen an „{t.Title}“ ({DisplayName}) speichern?", "ISE7", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (r == MessageBoxResult.Cancel || (r == MessageBoxResult.Yes && !SaveFile(t))) return false;
        }
        closing = true;
        return true;
    }

    public void Dispose()
    {
        disposed = true;
        foreach (var t in AllFiles) mw.AutoSave.Forget(t);
        try { Engine.Stop(); Engine.Dispose(); } catch { }
    }

    // =====================================================================  Ausführen / Debuggen
    public void RunScript()
    {
        MainWindow.AllowForeground();
        if (Engine.IsDebugging) { Engine.DebugCommand("c"); return; }
        var t = Current;
        if (t == null) return;
        if (Engine.State != EngineState.Idle) { mw.SetStatus("Es läuft bereits ein Befehl (Strg+Pause zum Abbrechen)."); return; }
        if (t.IsRemote)
        {
            void Go() { var q = Core.Engine.Quote(t.FilePath!); Engine.Execute(". " + q, "& " + q); }
            if (!Engine.IsRemote || !string.Equals(Engine.RemoteName, t.RemoteComputer, StringComparison.OrdinalIgnoreCase))
            { mw.SetStatus($"Die Remotesitzung mit {t.RemoteComputer} ist nicht aktiv."); return; }
            SyncBreakpoints(t);
            if (t.Dirty) SaveRemote(t, Go); else Go();
            return;
        }
        foreach (var x in AllFiles) x.ClearExecuted();
        if (t.FilePath != null && !Engine.IsRemote && !WindowsPowerShell && t.FileEncoding.CodePage == 1252 && t.Editor.Text.Any(c => c > 127)
            && !askedAnsi.Contains(t.FilePath))
        {   // PowerShell 7 liest Dateien ohne BOM als UTF-8 → Umlaute aus ANSI-Dateien werden zu „�“
            askedAnsi.Add(t.FilePath);
            var r = MessageBox.Show(mw, $"„{t.Title}“ ist im alten ANSI-Format (Windows-1252) gespeichert.\n\nPowerShell 7 liest solche Dateien als UTF-8 – Umlaute in Texten und Fenstertiteln werden dann falsch angezeigt (�).\n\nJetzt als UTF-8 mit BOM speichern? Das funktioniert in PowerShell 5.1 und 7.",
                "ISE7 – Zeichenkodierung", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (r == MessageBoxResult.Cancel) return;
            if (r == MessageBoxResult.Yes) { t.FileEncoding = new System.Text.UTF8Encoding(true); if (!SaveFile(t)) return; Write($"„{t.Title}“ wurde als UTF-8 mit BOM gespeichert.\n", ConsoleColor.DarkGray); }
        }
        if (SwitchToWindowsPowerShell(t, null)) return;
        if (t.FilePath != null && (!Engine.IsRemote || IsWinPs))
        {
            if (t.Dirty)
            {
                if (S.ShowWarningBeforeSavingOnRun &&
                    MessageBox.Show(mw, $"„{t.Title}“ wird vor dem Ausführen gespeichert. Fortfahren?", "ISE7", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
                if (!SaveFile(t)) return;
            }
            foreach (var x in AllFiles) SyncBreakpoints(x);
            var q = Core.Engine.Quote(t.FilePath);
            Engine.Execute(". " + q, t.FilePath.Contains(' ') ? "& " + q : t.FilePath);
        }
        else
        {
            if (t.IsUntitled && t.Breakpoints.Count > 0) mw.SetStatus("Hinweis: Haltepunkte wirken nur in gespeicherten Skripten.");
            var text = t.Editor.Text;
            if (text.Trim().Length == 0) return;
            Engine.Execute(text, text.TrimEnd());
        }
    }

    /// <summary>
    /// Braucht das Skript Windows PowerShell 5.1? Liefert den Grund oder null. Ausgewertet wird der Syntaxbaum
    /// (Treffer in Kommentaren oder Zeichenketten zählen nicht).
    /// </summary>
    public static string? WindowsPowerShellReason(string text)
    {
        System.Management.Automation.Language.ScriptBlockAst ast;
        try { ast = System.Management.Automation.Language.Parser.ParseInput(text, out _, out _); }
        catch { return null; }
        if (ast.ScriptRequirements?.RequiredPSEditions?.Any(e => string.Equals(e, "Desktop", StringComparison.OrdinalIgnoreCase)) == true)
            return "#Requires -PSEdition Desktop";
        var webLogin = ast.Find(a => a is System.Management.Automation.Language.CommandAst c
            && string.Equals(c.GetCommandName(), "Connect-PnPOnline", StringComparison.OrdinalIgnoreCase)
            && c.CommandElements.OfType<System.Management.Automation.Language.CommandParameterAst>().Any(p => string.Equals(p.ParameterName, "UseWebLogin", StringComparison.OrdinalIgnoreCase)), true);
        if (webLogin != null) return "Connect-PnPOnline -UseWebLogin gibt es nur in PnP.PowerShell 1.x unter Windows PowerShell 5.1";
        return null;
    }

    /// <summary>F5/F8 in einer PowerShell-7-Registerkarte mit einem Skript, das 5.1 braucht → in einer 5.1-Registerkarte ausführen.</summary>
    bool SwitchToWindowsPowerShell(ScriptTab t, string? selection)
    {
        if (WindowsPowerShell || Engine.IsRemote || t.IsRemote || !OperatingSystem.IsWindows()) return false;
        if (WindowsPowerShellReason(t.Editor.Text) is not { } reason) return false;
        if (!S.AutoWindowsPowerShell)
        {
            var r = MessageBox.Show(mw, $"„{t.Title}“ braucht Windows PowerShell 5.1:\n{reason}\n\nIn einer Windows-PowerShell-5.1-Registerkarte ausführen?\n(Automatisch umschalten: Tools → Optionen → Allgemeine Einstellungen)",
                "ISE7", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (r == MessageBoxResult.Cancel) return true;
            if (r == MessageBoxResult.No) return false;
        }
        mw.RunInWindowsPowerShell(this, t, selection, reason);
        return true;
    }

    public void RunSelection()
    {
        MainWindow.AllowForeground();
        var t = Current;
        if (t == null || Engine.IsDebugging) return;
        var ed = t.Editor;
        var line = ed.Document.GetLineByOffset(ed.CaretOffset);
        var (start, len) = ed.SelectionLength > 0 ? (ed.SelectionStart, ed.SelectionLength) : (line.Offset, line.Length);
        var text = ed.Document.GetText(start, len);
        if (text.Trim().Length == 0) return;
        if (SwitchToWindowsPowerShell(t, text)) return;
        foreach (var x in AllFiles) x.ClearExecuted();
        t.MarkExecuted(start, len);
        if (t.FilePath != null && !t.IsRemote) foreach (var x in AllFiles) SyncBreakpoints(x);
        Engine.Execute(text, text.TrimEnd());
    }

    public void ToggleBreakpoint()
    {
        var t = Current;
        if (t == null) return;
        t.ToggleBreakpoint(t.Editor.TextArea.Caret.Line);
        SyncBreakpoints(t);
    }

    public void SyncBreakpoints(ScriptTab t)
    {
        if (t.FilePath == null || Engine.State == EngineState.Starting) return;
        try
        {
            if (t.IsRemote) { if (Engine.IsRemote && !IsWinPs) Engine.SetRemoteLineBreakpoints(t.FilePath, t.BreakpointLines.ToList()); }
            else if (IsWinPs) Engine.SetRemoteLineBreakpoints(t.FilePath, t.BreakpointLines.ToList());   // lokale Datei, Haltepunkt im 5.1-Prozess
            else Engine.SetLineBreakpoints(t.FilePath, t.BreakpointLines.ToList());
        }
        catch { }
    }

    public void RemoveAllBreakpoints()
    {
        foreach (var t in AllFiles) { t.ClearBreakpoints(); SyncBreakpoints(t); }
        if (Engine.State == EngineState.Idle) Engine.Execute("Get-PSBreakpoint | Remove-PSBreakpoint", null);
    }

    public void SetAllBreakpointsEnabled(bool on)
    {
        foreach (var t in AllFiles) { t.SetAllBreakpointsEnabled(on); SyncBreakpoints(t); }
        if (Engine.State == EngineState.Idle) Engine.Execute(on ? "Get-PSBreakpoint | Enable-PSBreakpoint" : "Get-PSBreakpoint | Disable-PSBreakpoint", null);
    }

    // =====================================================================  IFrontend
    public int ConsoleColumns => Console.Columns;
    public void Write(string text, ConsoleColor? fg = null, ConsoleColor? bg = null) { LastOutput = DateTime.UtcNow; Console.Write(text, fg, bg); }
    public DateTime BusySince { get; private set; } = DateTime.UtcNow;
    public DateTime LastOutput { get; private set; } = DateTime.UtcNow;
    public void ClearOutput() => Console.Clear();

    void IFrontend.StateChanged(EngineState state, string prompt) => mw.Dispatcher.BeginInvoke(() =>
    {
        if (state == EngineState.Busy && State is not (EngineState.Busy or EngineState.Input or EngineState.Debugging)) { BusySince = DateTime.UtcNow; LastOutput = DateTime.UtcNow; }
        State = state;
        if (state != EngineState.Busy) Console.SetBusy(null);
        if (state != EngineState.Input) { Prompt = prompt; Console.SetPrompt(prompt); }
        if (state == EngineState.Idle) { ProgressInfo = default; Console.SetSecure(false); }
        if (state == EngineState.Debugging) Console.FocusInput();
        Changed?.Invoke(this);
        if (exitRequested && state == EngineState.Idle) { exitRequested = false; mw.ExitFromTab(this); }
    });

    public void InputRequested(string prompt, bool secure) => mw.Dispatcher.BeginInvoke(() =>
    {
        Console.SetBusy(null);
        Console.SetPrompt(prompt.Length > 0 ? prompt + ":" : ">>");
        Console.SetSecure(secure);
        mw.SelectPsTab(this);
        Console.FocusInput();
    });

    public PSCredential? PromptCredential(string caption, string message, string? userName, string? targetName)
    {
        var r = mw.Dispatcher.Invoke(() => Dialogs.Credential(mw, caption, message, userName));
        if (r == null || string.IsNullOrEmpty(r.Value.User)) return null;
        return new PSCredential(r.Value.User, r.Value.Password);
    }

    public int PromptChoice(string caption, string message, IReadOnlyList<(string Label, string Help)> choices, int defaultChoice)
    {
        var r = mw.Dispatcher.Invoke(() => Dialogs.Choice(mw, caption, message, choices, defaultChoice));
        if (r < 0) throw new PipelineStoppedException();
        return r;
    }

    DateTime lastProgress;
    public void Progress(long sourceId, ProgressRecord record)
    {
        var now = DateTime.UtcNow;
        if (record.RecordType != ProgressRecordType.Completed && (now - lastProgress).TotalMilliseconds < 80) return;
        lastProgress = now;
        mw.Dispatcher.BeginInvoke(() =>
        {
            ProgressInfo = record.RecordType == ProgressRecordType.Completed ? default
                : (true, record.PercentComplete, record.Activity + (string.IsNullOrEmpty(record.StatusDescription) ? "" : " – " + record.StatusDescription));
            Changed?.Invoke(this);
        });
    }

    public void DebugStopped(string? scriptPath, int line, byte[]? remoteContent) => mw.Dispatcher.Invoke(() =>
    {
        ScriptTab? t = null;
        if (!string.IsNullOrEmpty(scriptPath))
        {
            if (remoteContent != null && Engine.RemoteName is { } rn)
            {
                t = FindFile(scriptPath, true);
                if (t == null) { t = NewFile(); t.LoadBytes(remoteContent, scriptPath, rn); }
            }
            else
            {
                t = FindFile(scriptPath, false);
                if (t == null && File.Exists(scriptPath)) t = OpenFile(scriptPath);
            }
        }
        debugTab?.SetDebugLine(null);
        debugTab = t;
        mw.SelectPsTab(this);
        if (t != null)
        {
            Files.SelectedItem = t.Item;
            t.SetDebugLine(line);
        }
        mw.Activate();
    });

    public void DebugResumed() => mw.Dispatcher.BeginInvoke(() => { debugTab?.SetDebugLine(null); debugTab = null; });

    public void SetTitle(string title) => mw.Dispatcher.BeginInvoke(() => mw.SetHostTitle(this, title));

    public void BreakpointUpdated(string script, int line, bool enabled, bool removed) => mw.Dispatcher.BeginInvoke(() =>
    {
        var t = FindFile(script, Engine.IsRemote) ?? FindFile(script, false);
        t?.ApplyEngineBreakpoint(line, enabled, removed);
    });

    public void RunspaceChanged(string? remoteName) => mw.Dispatcher.BeginInvoke(() =>
    {
        RemoteName = remoteName;
        Changed?.Invoke(this);
        mw.OnRunspaceChanged(this);
    });

    public void OpenRemoteFile(string remoteName, string path, byte[] content) => mw.Dispatcher.BeginInvoke(() =>
    {
        var t = FindFile(path, true);
        if (t != null && t.RemoteComputer == remoteName && !t.Dirty) t.LoadBytes(content, path, remoteName);
        else if (t == null) { t = NewFile(); t.LoadBytes(content, path, remoteName); }
        SelectFile(t);
        Changed?.Invoke(this);
    });

    public void ExitRequested(int exitCode) => mw.Dispatcher.BeginInvoke(() => { exitRequested = true; });
}
