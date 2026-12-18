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
        return ConsoleShell.Start(null, null, args);
    }
}
