// Copyright (c) 2026 Marcel Baumann-Marx (marxi273)
// SPDX-License-Identifier: GPL-3.0-or-later
// ISE7 – https://github.com/marxi273/ISE7

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Ise7;

public sealed class Settings
{
    // Standard wie Windows PowerShell ISE 5.1: Lucida Console 9 pt (= 12 px)
    public double EditorFontSize { get; set; } = 12;
    public double ConsoleFontSize { get; set; } = 12;
    public string FontFamily { get; set; } = "Lucida Console, Consolas, Courier New";
    public bool HighlightCurrentLine { get; set; }
    /// <summary>1 = Aussehen auf ISE 5.1 umgestellt (einmalige Umstellung älterer Einstellungen).</summary>
    public int LookVersion { get; set; } = 1;
    public int SettingsRev { get; set; } = 304;
    public int Zoom { get; set; } = 100;
    public List<string> RecentFiles { get; set; } = new();
    public List<string> OpenFiles { get; set; } = new();
    public int ActiveTab { get; set; }
    public double Left { get; set; } = -99999;
    public double Top { get; set; } = -99999;
    public double Width { get; set; } = 1200;
    public double Height { get; set; } = 800;
    public bool Maximized { get; set; }
    public double ScriptPaneRatio { get; set; } = 0.55;
    /// <summary>Top, Right oder Maximized – wie in der ISE (Strg+1/2/3).</summary>
    public string ScriptPaneState { get; set; } = "Top";
    public bool ShowScriptPane { get; set; } = true;
    public bool ShowCommands { get; set; } = true;
    public double CommandsWidth { get; set; } = 320;
    public bool ShowToolBar { get; set; } = true;
    public bool ShowLineNumbers { get; set; } = true;
    public bool ShowOutlining { get; set; } = true;
    public bool IntellisenseScript { get; set; } = true;
    public bool IntellisenseConsole { get; set; } = true;
    public bool TabCompletionInScript { get; set; } = true;
    public bool ShowWarningForDuplicateFiles { get; set; } = true;
    public bool ShowWarningBeforeSavingOnRun { get; set; } = false;
    public bool UseLocalHelp { get; set; } = true;
    public int MruCount { get; set; } = 12;
    public int AutoSaveMinutes { get; set; } = 2;
    public bool LoadProfiles { get; set; } = true;
    public bool ConsoleWordWrap { get; set; } = true;
    public bool ConsoleAutoScroll { get; set; } = true;
    /// <summary>Jede PowerShell-Registerkarte in einem eigenen Prozess (Module mit unterschiedlichen DLL-Versionen stören sich nicht).</summary>
    public bool SeparateProcesses { get; set; } = true;
    /// <summary>Neueste Microsoft-Anmeldebibliothek (MSAL) beim Start vorab laden.</summary>
    public bool PreloadIdentity { get; set; } = false;
    /// <summary>Skripte, die Windows PowerShell 5.1 brauchen, bei F5/F8 automatisch in einer 5.1-Registerkarte ausführen.</summary>
    public bool AutoWindowsPowerShell { get; set; } = true;
    /// <summary>Abbrechen: reagiert der Befehl nicht binnen StopTimeoutSeconds, PowerShell der Registerkarte ohne Rückfrage neu starten.</summary>
    public bool AutoKillHung { get; set; } = true;
    public int StopTimeoutSeconds { get; set; } = 3;
    /// <summary>Darstellung der Oberfläche: Hell, Dunkel oder System (wie Windows-Apps).</summary>
    public string UiTheme { get; set; } = "Hell";
    public string ThemeName { get; set; } = "Standard";
    public string ScriptBack { get; set; } = "#FFFFFF";
    public string ScriptFore { get; set; } = "#000000";
    public string ConsoleBack { get; set; } = "#012456";
    public string ConsoleFore { get; set; } = "#F5F5F5";
    public Dictionary<string, string> TokenColors { get; set; } = new();
    public Dictionary<string, string> ConsoleTokenColors { get; set; } = new();

    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ISE7");
    static string FilePath => Path.Combine(Dir, "settings.json");

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new();
                if (!File.ReadAllText(FilePath).Contains("\"LookVersion\""))
                {   // Einstellungen aus 1.0/2.0 → Aussehen der ISE 5.1
                    var d = new Settings();
                    s.FontFamily = d.FontFamily; s.EditorFontSize = d.EditorFontSize; s.ConsoleFontSize = d.ConsoleFontSize; s.Zoom = 100;
                    s.ScriptBack = d.ScriptBack; s.ScriptFore = d.ScriptFore; s.ConsoleBack = d.ConsoleBack; s.ConsoleFore = d.ConsoleFore;
                    s.TokenColors = new(); s.ConsoleTokenColors = new(); s.ThemeName = "Standard";
                    s.LookVersion = 1;
                }
                if (!File.ReadAllText(FilePath).Contains("\"SettingsRev\"")) s.PreloadIdentity = false;   // 3.0.4: Vorabladen standardmäßig aus
                return s;
            }
        }
        catch { }
        return new();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    public void AddRecent(string path)
    {
        RecentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        RecentFiles.Insert(0, path);
        var max = Math.Clamp(MruCount, 1, 32);
        if (RecentFiles.Count > max) RecentFiles.RemoveRange(max, RecentFiles.Count - max);
    }

    public double EditorSize => Math.Round(EditorFontSize * Zoom / 100.0, 1);
    public double ConsoleSize => Math.Round(ConsoleFontSize * Zoom / 100.0, 1);
}
