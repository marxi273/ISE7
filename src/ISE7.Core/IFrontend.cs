// Copyright (c) 2026 Marcel Baumann-Marx (marxi273)
// SPDX-License-Identifier: GPL-3.0-or-later
// ISE7 – https://github.com/marxi273/ISE7

using System.Management.Automation;

namespace Ise7.Core;

public enum EngineState { Starting, Idle, Busy, Input, Debugging }

/// <summary>Schnittstelle zur Oberfläche. Alle Methoden können vom Engine-Thread (oder einem Remoting-Thread) kommen – die Oberfläche marshalt selbst.</summary>
public interface IFrontend
{
    /// <summary>Text in die Konsole schreiben (fg/bg null = Standardfarbe).</summary>
    void Write(string text, ConsoleColor? fg = null, ConsoleColor? bg = null);
    void ClearOutput();
    void StateChanged(EngineState state, string prompt);
    /// <summary>Read-Host & Co.: Konsolen-Eingabe soll jetzt an Engine.Submit gehen.</summary>
    void InputRequested(string prompt, bool secure);
    PSCredential? PromptCredential(string caption, string message, string? userName, string? targetName);
    int PromptChoice(string caption, string message, IReadOnlyList<(string Label, string Help)> choices, int defaultChoice);
    void Progress(long sourceId, ProgressRecord record);
    /// <summary>Debugger hält an. remoteContent = Dateiinhalt, wenn das Skript auf dem Remote-Rechner liegt.</summary>
    void DebugStopped(string? scriptPath, int line, byte[]? remoteContent);
    void DebugResumed();
    void SetTitle(string title);
    /// <summary>Breite der Konsole in Zeichen (für Format-Table).</summary>
    int ConsoleColumns { get; }
    /// <summary>Haltepunkt wurde in der Konsole (Set-/Remove-/Enable-/Disable-PSBreakpoint) geändert.</summary>
    void BreakpointUpdated(string script, int line, bool enabled, bool removed);
    /// <summary>Enter-PSSession / Exit-PSSession: remoteName = Rechnername oder null (wieder lokal).</summary>
    void RunspaceChanged(string? remoteName);
    /// <summary>psedit in einer Remotesitzung: Datei vom Remote-Rechner im Editor öffnen.</summary>
    void OpenRemoteFile(string remoteName, string path, byte[] content);
    /// <summary>„exit“ in der lokalen Sitzung – wie in der ISE wird die PowerShell-Registerkarte geschlossen.</summary>
    void ExitRequested(int exitCode);
}
