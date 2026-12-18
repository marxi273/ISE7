// Copyright (c) 2026 Marcel Baumann-Marx (marxi273)
// SPDX-License-Identifier: GPL-3.0-or-later
// ISE7 – https://github.com/marxi273/ISE7

using System.Management.Automation;

namespace Ise7.Core;

/// <summary>Eine PowerShell-Sitzung – entweder im eigenen Prozess (EngineProxy) oder direkt im ISE7-Prozess (Engine).</summary>
public interface IEngine : IDisposable
{
    EngineState State { get; }
    string Prompt { get; }
    bool IsDebugging { get; }
    bool IsRemote { get; }
    string? RemoteName { get; }
    /// <summary>Die Registerkarte läuft gerade in Windows PowerShell 5.1 (lokaler Unterprozess).</summary>
    bool IsWinPs { get; }
    bool InNestedPrompt { get; }
    string? LastCompletionError { get; }
    string ProfileName { get; }
    /// <summary>Prozess-ID der PowerShell-Sitzung (eigener Prozess) bzw. von ISE7.</summary>
    int ProcessId { get; }
    event Action? Ready;
    event Action<string>? Diagnostic;

    void Start();
    void Execute(string script, string? echo);
    void ExecuteScriptBlock(ScriptBlock sb);
    bool ExecuteAndWait(string script, string? echo, int timeoutMs);
    void Submit(string text);
    void Stop();
    void DebugCommand(string cmd);
    void DebugEvaluate(string expression, Action<string?> reply);
    void SetLineBreakpoints(string path, IEnumerable<(int Line, bool Enabled)> lines);
    void SetRemoteLineBreakpoints(string path, IEnumerable<(int Line, bool Enabled)> lines);
    void SaveRemoteFile(string path, byte[] data, Action<string?> done);
    CommandCompletion? Complete(string input, int caret);
    void Query(string script, Action<IList<PSObject>> callback, bool local = false, params object[] args);
    ConsoleColor GetStreamColor(string name, ConsoleColor def);
    void SetStreamColor(string name, ConsoleColor c);
    void ResetStreamColors();
}
