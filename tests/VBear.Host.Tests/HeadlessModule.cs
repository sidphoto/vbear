using System.Runtime.CompilerServices;

namespace VBear.Host.Tests;

internal static class HeadlessModule
{
    // Program.cs opens a native Photino window unless headless; tests must never do that.
    [ModuleInitializer]
    internal static void Init() => Environment.SetEnvironmentVariable("VBEAR_HEADLESS", "1");
}
