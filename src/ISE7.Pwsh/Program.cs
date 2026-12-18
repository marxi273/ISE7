// Copyright (c) 2026 Marcel Baumann-Marx (marxi273)
// SPDX-License-Identifier: GPL-3.0-or-later
// ISE7 – https://github.com/marxi273/ISE7

using System;
using Microsoft.PowerShell;

namespace Ise7.Pwsh;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        Ise7.Core.IdentityResolver.Register(null);
        Ise7.Core.CimRuntime.InstallResolver();
        return ConsoleShell.Start(null, null, args);
    }
}
