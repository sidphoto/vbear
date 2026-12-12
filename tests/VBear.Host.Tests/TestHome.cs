using System.Runtime.CompilerServices;

namespace VBear.Host.Tests;

/// <summary>
/// Tests must never read or write the real ~/.vbear2. Point VBEAR2_HOME at a throw-away folder for the whole
/// test process; individual tests override it with their own folder through configuration.
/// </summary>
internal static class TestHome
{
    internal static readonly string ProcessHome =
        Path.Combine(Path.GetTempPath(), "vbear2-hosttests-" + Guid.NewGuid().ToString("N"));

    [ModuleInitializer]
    internal static void Init() => Environment.SetEnvironmentVariable("VBEAR2_HOME", ProcessHome);
}
