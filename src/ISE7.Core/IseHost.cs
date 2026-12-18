// Copyright (c) 2026 Marcel Baumann-Marx (marxi273)
// SPDX-License-Identifier: GPL-3.0-or-later
// ISE7 – https://github.com/marxi273/ISE7

using System.Collections.ObjectModel;
using System.Globalization;
using System.Management.Automation;
using System.Management.Automation.Host;
using System.Management.Automation.Runspaces;
using System.Security;

namespace Ise7.Core;

public sealed class IseHost : PSHost, IHostSupportsInteractiveSession
{
    readonly Engine engine;
    readonly IseHostUI ui;
    readonly Guid id = Guid.NewGuid();
    readonly CultureInfo culture = CultureInfo.CurrentCulture, uiCulture = CultureInfo.CurrentUICulture;
    readonly PSObject privateData;

    internal IseHost(Engine engine, IFrontend fe)
    {
        this.engine = engine;
        ui = new IseHostUI(engine, fe, this);
        privateData = new PSObject();
        ResetStreamColors();
    }

    public static readonly (string Name, ConsoleColor Color)[] DefaultStreamColors =
    {
        ("ErrorForegroundColor", ConsoleColor.Red), ("ErrorBackgroundColor", ConsoleColor.DarkBlue),
        ("WarningForegroundColor", ConsoleColor.Yellow), ("WarningBackgroundColor", ConsoleColor.DarkBlue),
        ("DebugForegroundColor", ConsoleColor.Yellow), ("DebugBackgroundColor", ConsoleColor.DarkBlue),
        ("VerboseForegroundColor", ConsoleColor.Cyan), ("VerboseBackgroundColor", ConsoleColor.DarkBlue),
        ("ProgressForegroundColor", ConsoleColor.Yellow), ("ProgressBackgroundColor", ConsoleColor.DarkCyan),
    };

    /// <summary>$Host.PrivateData.*Color auf Standard (wie die ISE: „Standardwerte wiederherstellen“).</summary>
    public void ResetStreamColors()
    {
        foreach (var (n, c) in DefaultStreamColors)
        {
            if (privateData.Properties[n] is { } p) p.Value = c;
            else privateData.Properties.Add(new PSNoteProperty(n, c));
        }
    }

    public void SetStreamColor(string name, ConsoleColor c)
    {
        if (privateData.Properties[name] is { } p) p.Value = c; else privateData.Properties.Add(new PSNoteProperty(name, c));
    }

    public ConsoleColor StreamColor(string name, ConsoleColor def)
    {
        try
        {
            var v = privateData.Properties[name]?.Value;
            if (v is PSObject po) v = po.BaseObject;
            return v switch { ConsoleColor c => c, string s when Enum.TryParse<ConsoleColor>(s, true, out var c2) => c2, int i when i is >= 0 and < 16 => (ConsoleColor)i, _ => def };
        }
        catch { return def; }
    }

    public override string Name => "ISE7 Host";
    public override Version Version => typeof(IseHost).Assembly.GetName().Version ?? new Version(1, 0);
    public override Guid InstanceId => id;
    public override PSHostUserInterface UI => ui;
    public override CultureInfo CurrentCulture => culture;
    public override CultureInfo CurrentUICulture => uiCulture;
    public override PSObject PrivateData => privateData;
    public override void EnterNestedPrompt() => engine.NestedPrompt();
    public override void ExitNestedPrompt() => engine.ExitNestedPrompt();
    public override void NotifyBeginApplication() { }
    public override void NotifyEndApplication() { }
    public override void SetShouldExit(int exitCode)
    {
        if (engine.IsRemote) engine.PopRunspace();   // „exit“ in Enter-PSSession = Exit-PSSession
        else engine.RequestExit(exitCode);
    }

    // Enter-PSSession / Exit-PSSession / Enter-PSHostProcess
    public void PushRunspace(Runspace runspace) => engine.PushRunspace(runspace);
    public void PopRunspace() => engine.PopRunspace();
    public bool IsRunspacePushed => engine.IsRemote;
    public Runspace Runspace => engine.CurrentRunspace;
}

sealed class IseHostUI : PSHostUserInterface, IHostUISupportsMultipleChoiceSelection
{
    readonly Engine engine;
    readonly IFrontend fe;
    readonly IseRawUI raw;
    readonly IseHost host;

    public IseHostUI(Engine engine, IFrontend fe, IseHost host) { this.engine = engine; this.fe = fe; this.host = host; raw = new IseRawUI(engine, fe); }

    void Stream(string kind, string prefix, string text, ConsoleColor defFg) =>
        Ansi.Write(fe, prefix + text + "\n", F(host.StreamColor(kind + "ForegroundColor", defFg)), B(host.StreamColor(kind + "BackgroundColor", raw.BackgroundColor)));

    public override PSHostRawUserInterface RawUI => raw;
    public override bool SupportsVirtualTerminal => false;

    ConsoleColor? F(ConsoleColor c) => c == raw.ForegroundColor ? null : c;
    ConsoleColor? B(ConsoleColor c) => c == raw.BackgroundColor ? null : c;

    public override void Write(string value) => Ansi.Write(fe, value, null, null);
    public override void Write(ConsoleColor fg, ConsoleColor bg, string value) => Ansi.Write(fe, value, F(fg), B(bg));
    public override void WriteLine(string value) => Ansi.Write(fe, value + "\n", null, null);
    public override void WriteLine(ConsoleColor fg, ConsoleColor bg, string value) => Ansi.Write(fe, value + "\n", F(fg), B(bg));
    public override void WriteErrorLine(string value) => Stream("Error", "", value, ConsoleColor.Red);
    public override void WriteDebugLine(string message) => Stream("Debug", "DEBUG: ", message, ConsoleColor.Yellow);
    public override void WriteVerboseLine(string message) => Stream("Verbose", "VERBOSE: ", message, ConsoleColor.Cyan);
    public override void WriteWarningLine(string message) => Stream("Warning", "WARNING: ", message, ConsoleColor.Yellow);
    public override void WriteProgress(long sourceId, ProgressRecord record) => fe.Progress(sourceId, record);

    public override string ReadLine() => engine.ReadInput("", false) ?? "";

    public override SecureString ReadLineAsSecureString()
    {
        var s = new SecureString();
        foreach (var c in engine.ReadInput("", true) ?? "") s.AppendChar(c);
        s.MakeReadOnly();
        return s;
    }

    public override Dictionary<string, PSObject> Prompt(string caption, string message, Collection<FieldDescription> descriptions)
    {
        if (!string.IsNullOrEmpty(caption)) WriteLine(caption);
        if (!string.IsNullOrEmpty(message)) WriteLine(message);
        var result = new Dictionary<string, PSObject>();
        foreach (var d in descriptions)
        {
            var label = string.IsNullOrEmpty(d.Label) ? d.Name : d.Label.Replace("&", "");
            var type = d.ParameterTypeFullName ?? "";
            if (type.EndsWith("PSCredential"))
                result[d.Name] = new PSObject(PromptForCredential(caption, message, null, null));
            else if (type.EndsWith("SecureString"))
            {
                Write(label + ": ");
                result[d.Name] = new PSObject(ReadLineAsSecureString());
            }
            else if (type.EndsWith("[]"))
            {   // wie die Konsole: mehrere Werte, leere Zeile beendet
                var list = new List<string>();
                for (int i = 0; ; i++)
                {
                    var v = engine.ReadInput($"{label}[{i}]", false);
                    if (string.IsNullOrEmpty(v)) break;
                    list.Add(v);
                }
                result[d.Name] = new PSObject(list.ToArray());
            }
            else
                result[d.Name] = new PSObject(engine.ReadInput(label, false) ?? "");
        }
        return result;
    }

    public override int PromptForChoice(string caption, string message, Collection<ChoiceDescription> choices, int defaultChoice)
        => fe.PromptChoice(caption, message, choices.Select(c => (c.Label, c.HelpMessage ?? "")).ToList(), defaultChoice);

    public Collection<int> PromptForChoice(string? caption, string? message, Collection<ChoiceDescription> choices, IEnumerable<int>? defaultChoices)
    {
        var r = fe.PromptChoice(caption ?? "", message ?? "", choices.Select(c => (c.Label, c.HelpMessage ?? "")).ToList(), defaultChoices?.FirstOrDefault(-1) ?? -1);
        return new Collection<int> { r };
    }

    public override PSCredential PromptForCredential(string caption, string message, string? userName, string? targetName)
        => fe.PromptCredential(caption, message, userName, targetName) ?? throw new PipelineStoppedException();

    public override PSCredential PromptForCredential(string caption, string message, string? userName, string? targetName,
        PSCredentialTypes allowedCredentialTypes, PSCredentialUIOptions options)
        => PromptForCredential(caption, message, userName, targetName);
}

sealed class IseRawUI : PSHostRawUserInterface
{
    readonly Engine engine;
    readonly IFrontend fe;
    string title = "ISE7";
    public IseRawUI(Engine engine, IFrontend fe) { this.engine = engine; this.fe = fe; }

    public override ConsoleColor ForegroundColor { get; set; } = ConsoleColor.White;
    public override ConsoleColor BackgroundColor { get; set; } = ConsoleColor.DarkBlue;
    public override Size BufferSize { get => new(Math.Max(40, fe.ConsoleColumns), 9999); set { } }
    public override Coordinates CursorPosition { get; set; }
    public override int CursorSize { get; set; } = 25;
    public override bool KeyAvailable => false;
    public override Size MaxPhysicalWindowSize => new(Math.Max(40, fe.ConsoleColumns), 200);
    public override Size MaxWindowSize => MaxPhysicalWindowSize;
    public override Coordinates WindowPosition { get; set; }
    public override Size WindowSize { get => new(Math.Max(40, fe.ConsoleColumns), 50); set { } }
    public override string WindowTitle { get => title; set { title = value; fe.SetTitle(value); } }
    public override void FlushInputBuffer() { }
    public override BufferCell[,] GetBufferContents(Rectangle rectangle) => throw new NotSupportedException("GetBufferContents wird von ISE7 nicht unterstützt.");
    public override KeyInfo ReadKey(ReadKeyOptions options)
    {   // „Drücken Sie eine Taste …“ – in der GUI per Eingabezeile (Enter genügt)
        var s = engine.ReadInput("(Enter drücken)", false);
        return new KeyInfo(13, string.IsNullOrEmpty(s) ? '\r' : s[0], ControlKeyStates.NumLockOn, true);
    }
    public override void ScrollBufferContents(Rectangle source, Coordinates destination, Rectangle clip, BufferCell fill) { }
    public override void SetBufferContents(Coordinates origin, BufferCell[,] contents) { }
    public override void SetBufferContents(Rectangle rectangle, BufferCell fill)
    {   // Clear-Host / cls
        if (rectangle.Top == -1 && rectangle.Bottom == -1 && rectangle.Left == -1 && rectangle.Right == -1) fe.ClearOutput();
    }
}

