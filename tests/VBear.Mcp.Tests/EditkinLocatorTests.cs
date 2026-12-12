using System.Text.Json;
using VBear.Mcp;

namespace VBear.Mcp.Tests;

/// <summary>The locator against a make-believe .app bundle in a temp folder (real /usr/bin/plutil, no real Editkin).</summary>
public sealed class EditkinLocatorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vbear-locator-" + Guid.NewGuid().ToString("N"));
    private string App => Path.Combine(_root, "Editkin.app");
    private string State => Path.Combine(_root, "state", "agent-runtime-v3");

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private static bool HasPlutil => File.Exists("/usr/bin/plutil");

    private void MakeApp(string bundleId = "studio.hao.editkin", string version = "1.2.3", string? contractLauncher = "agent-runtime-v3/launcher.mjs",
        bool node = true)
    {
        var contents = Path.Combine(App, "Contents");
        var resources = Path.Combine(contents, "Resources");
        Directory.CreateDirectory(Path.Combine(resources, "agent-runtime-v3"));
        Directory.CreateDirectory(Path.Combine(resources, "runtime"));
        File.WriteAllText(Path.Combine(contents, "Info.plist"), $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0"><dict>
              <key>CFBundleIdentifier</key><string>{bundleId}</string>
              <key>CFBundleShortVersionString</key><string>{version}</string>
              <key>CFBundleVersion</key><string>build-9</string>
            </dict></plist>
            """);
        File.WriteAllText(Path.Combine(resources, "agent-runtime-v3", "launcher.mjs"), "// not run by tests");
        if (node) File.WriteAllText(Path.Combine(resources, "runtime", "node"), "not a real binary");
        if (contractLauncher is not null)
            File.WriteAllText(Path.Combine(resources, "agent-runtime-v3", "agent-setup-contract.json"),
                JsonSerializer.Serialize(new
                {
                    launcher = new { resourceRelativePath = contractLauncher, stateEnvKey = "EDITKIN_AGENT_STATE_ROOT", args = Array.Empty<string>() },
                }));
    }

    private EditkinLocator Locator(string? app = null) =>
        new(new EditkinLocatorOptions { AppPath = app ?? App, StateRoot = State });

    [Fact]
    public void Missing_app_is_not_installed()
    {
        var r = Locator().Locate();
        Assert.Equal(EditkinLocateStatus.NotInstalled, r.Status);
        Assert.Null(r.Install);
    }

    [Fact]
    public void Reads_version_and_launcher_and_reports_agent_state_missing_until_the_pointer_exists()
    {
        if (!HasPlutil) return;
        MakeApp();
        var r = Locator().Locate();

        Assert.Equal(EditkinLocateStatus.Found, r.Status);
        var i = r.Install!;
        Assert.Equal("1.2.3", i.Version);                          // short version wins over CFBundleVersion
        Assert.Equal(EditkinLocator.RealPath(Path.Combine(App, "Contents", "Resources", "agent-runtime-v3", "launcher.mjs")), i.LauncherPath);
        Assert.Equal(Path.Combine(App, "Contents", "Resources", "runtime", "node"), i.NodePath);
        Assert.Equal("EDITKIN_AGENT_STATE_ROOT", i.StateEnvKey);
        Assert.False(i.AgentStateReady);

        Directory.CreateDirectory(State);
        File.WriteAllText(Path.Combine(State, "ACTIVE-GENERATION.json"), "{}");
        Assert.True(Locator().Locate().Install!.AgentStateReady);
    }

    [Fact]
    public void Locating_writes_nothing_and_changes_nothing()
    {
        if (!HasPlutil) return;
        MakeApp();
        string Snapshot() => string.Join("\n", Directory.EnumerateFileSystemEntries(_root, "*", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.Ordinal)
            .Select(p => $"{p}|{(File.Exists(p) ? new FileInfo(p).Length : -1)}|{File.GetLastWriteTimeUtc(p).Ticks}"));

        var before = Snapshot();
        Locator().Locate();
        Locator().Locate();
        Assert.Equal(before, Snapshot());
    }

    [Theory]
    [InlineData("../Info.plist")]
    [InlineData("/etc/hosts")]
    [InlineData("agent-runtime-v3/../../Info.plist")]
    public void Launcher_path_in_the_contract_cannot_leave_the_resources_folder(string evil)
    {
        if (!HasPlutil) return;
        MakeApp(contractLauncher: evil);
        var r = Locator().Locate();
        Assert.Equal(EditkinLocateStatus.Found, r.Status);
        Assert.Null(r.Install!.LauncherPath);
    }

    [Fact]
    public void Launcher_that_is_a_symlink_to_a_file_outside_the_app_is_refused()
    {
        if (!HasPlutil) return;
        MakeApp(contractLauncher: "agent-runtime-v3/evil.mjs");
        var outside = Path.Combine(_root, "outside.mjs");
        File.WriteAllText(outside, "// somewhere else");
        File.CreateSymbolicLink(Path.Combine(App, "Contents", "Resources", "agent-runtime-v3", "evil.mjs"), outside);

        var r = Locator().Locate();
        Assert.Equal(EditkinLocateStatus.Found, r.Status);
        Assert.Null(r.Install!.LauncherPath);
    }

    [Fact]
    public void Launcher_below_a_symlinked_folder_that_leaves_the_app_is_refused()
    {
        if (!HasPlutil) return;
        MakeApp(contractLauncher: "linked/launcher.mjs");
        var elsewhere = Path.Combine(_root, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        File.WriteAllText(Path.Combine(elsewhere, "launcher.mjs"), "// somewhere else");
        Directory.CreateSymbolicLink(Path.Combine(App, "Contents", "Resources", "linked"), elsewhere);

        var r = Locator().Locate();
        Assert.Equal(EditkinLocateStatus.Found, r.Status);
        Assert.Null(r.Install!.LauncherPath);
    }

    [Fact]
    public void Launcher_symlink_that_stays_inside_the_resources_folder_is_allowed()
    {
        if (!HasPlutil) return;
        MakeApp(contractLauncher: "agent-runtime-v3/alias.mjs");
        File.CreateSymbolicLink(Path.Combine(App, "Contents", "Resources", "agent-runtime-v3", "alias.mjs"), "launcher.mjs");

        var r = Locator().Locate();
        // P2-b review point 5: what comes back is the real file that was checked, not the link's name.
        var real = EditkinLocator.RealPath(Path.Combine(App, "Contents", "Resources", "agent-runtime-v3", "launcher.mjs"));
        Assert.Equal(real, r.Install!.LauncherPath);
        Assert.DoesNotContain("alias.mjs", r.Install.LauncherPath);
    }

    [Fact]
    public void RealPath_follows_links_and_gives_up_on_loops()
    {
        Directory.CreateDirectory(Path.Combine(_root, "real"));
        File.CreateSymbolicLink(Path.Combine(_root, "link"), Path.Combine(_root, "real"));
        var real = EditkinLocator.RealPath(Path.Combine(_root, "link"));
        Assert.Equal(EditkinLocator.RealPath(Path.Combine(_root, "real")), real);

        File.CreateSymbolicLink(Path.Combine(_root, "loopA"), Path.Combine(_root, "loopB"));
        File.CreateSymbolicLink(Path.Combine(_root, "loopB"), Path.Combine(_root, "loopA"));
        Assert.Null(EditkinLocator.RealPath(Path.Combine(_root, "loopA")));
    }

    [Fact]
    public void Missing_contract_or_node_leaves_those_parts_null()
    {
        if (!HasPlutil) return;
        MakeApp(contractLauncher: null, node: false);
        var i = Locator().Locate().Install!;
        Assert.Null(i.LauncherPath);
        Assert.Null(i.NodePath);
    }

    [Fact]
    public void Wrong_bundle_id_is_not_treated_as_editkin()
    {
        if (!HasPlutil) return;
        MakeApp(bundleId: "com.example.other");
        var r = Locator().Locate();
        Assert.Equal(EditkinLocateStatus.Unreadable, r.Status);
        Assert.Null(r.Install);
    }

    [Fact]
    public void Broken_or_absent_plist_is_unreadable()
    {
        if (!HasPlutil) return;
        Directory.CreateDirectory(Path.Combine(App, "Contents"));
        Assert.Equal(EditkinLocateStatus.Unreadable, Locator().Locate().Status);          // no Info.plist

        File.WriteAllText(Path.Combine(App, "Contents", "Info.plist"), "this is not a plist");
        Assert.Equal(EditkinLocateStatus.Unreadable, Locator().Locate().Status);
    }

    [Fact]
    public void Missing_plutil_is_unreadable_not_a_crash()
    {
        if (!HasPlutil) return;
        MakeApp();
        var locator = new EditkinLocator(new EditkinLocatorOptions { AppPath = App, StateRoot = State, PlutilPath = "/no/such/plutil" });
        Assert.Equal(EditkinLocateStatus.Unreadable, locator.Locate().Status);
    }
}
