using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace VBear.Mcp;

public sealed class EditkinLocatorOptions
{
    public string AppPath { get; set; } = "/Applications/Editkin.app";
    public string PlutilPath { get; set; } = "/usr/bin/plutil";

    /// <summary>
    /// Where Editkin keeps its "agent runtime" state (the folder named <c>agent-runtime-v3</c>). Null means the macOS
    /// per-app folder derived from the bundle identifier: <c>~/Library/Application Support/&lt;bundle id&gt;/agent-runtime-v3</c>.
    /// That default is an inference (it is the usual Tauri location), not something verified on a machine where Editkin's agent is set up.
    /// </summary>
    public string? StateRoot { get; set; }

    public TimeSpan PlutilTimeout { get; set; } = TimeSpan.FromSeconds(5);
}

public enum EditkinLocateStatus
{
    Found,
    NotInstalled,
    /// <summary>Something is there but cannot be read as an Editkin we understand. Never guessed around.</summary>
    Unreadable,
}

/// <summary>What the read-only inventory of the app bundle found.</summary>
public sealed record EditkinInstall(
    string AppPath,
    string BundleId,
    string? Version,
    string? NodePath,
    string? LauncherPath,
    IReadOnlyList<string> LauncherArguments,
    string StateEnvKey,
    string StateRoot,
    bool AgentStateReady);

public sealed record EditkinLocateResult(EditkinLocateStatus Status, EditkinInstall? Install, string Reason);

public interface IEditkinLocator
{
    EditkinLocateResult Locate();
}

/// <summary>
/// Finds Editkin on this computer and reads what it declares about itself. Strictly read-only: it lists a folder,
/// reads <c>Info.plist</c> through <c>/usr/bin/plutil</c>, and reads the small JSON contract Editkin ships for agents.
/// It never opens, copies or links any Editkin code, and writes nothing.
/// </summary>
public sealed class EditkinLocator(EditkinLocatorOptions? options = null) : IEditkinLocator
{
    public const string ExpectedBundleId = "studio.hao.editkin";
    private const string ContractRelativePath = "Contents/Resources/agent-runtime-v3/agent-setup-contract.json";
    private const string NodeRelativePath = "Contents/Resources/runtime/node";
    private const string PointerFileName = "ACTIVE-GENERATION.json";
    private const long MaxContractBytes = 256 * 1024;

    private readonly EditkinLocatorOptions _options = options ?? new EditkinLocatorOptions();

    public EditkinLocateResult Locate()
    {
        var app = _options.AppPath;
        if (string.IsNullOrWhiteSpace(app) || !Directory.Exists(app))
            return new(EditkinLocateStatus.NotInstalled, null, "這台電腦上找不到 Editkin。");

        var plist = Path.Combine(app, "Contents", "Info.plist");
        if (!File.Exists(plist))
            return new(EditkinLocateStatus.Unreadable, null, "找到 Editkin 資料夾，但沒有 Info.plist，讀不到版本。");

        if (!TryReadPlist(plist, out var info, out var plistProblem))
            return new(EditkinLocateStatus.Unreadable, null, plistProblem);

        var bundleId = Text(info, "CFBundleIdentifier");
        if (!string.Equals(bundleId, ExpectedBundleId, StringComparison.Ordinal))
            return new(EditkinLocateStatus.Unreadable, null, "這個 App 的識別碼不是 Editkin，不當成 Editkin 使用。");
        var version = Text(info, "CFBundleShortVersionString") ?? Text(info, "CFBundleVersion");

        var stateRoot = _options.StateRoot;
        if (string.IsNullOrWhiteSpace(stateRoot))
            stateRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Library", "Application Support", ExpectedBundleId, "agent-runtime-v3");

        string? nodePath = Path.Combine(app, NodeRelativePath);
        if (!File.Exists(nodePath)) nodePath = null;

        string? launcher = null;
        IReadOnlyList<string> launcherArgs = [];
        var stateEnvKey = "EDITKIN_AGENT_STATE_ROOT";
        var contractPath = Path.Combine(app, ContractRelativePath);
        if (File.Exists(contractPath) && ReadContract(app, contractPath, out var l, out var a, out var k))
        {
            launcher = l;
            launcherArgs = a;
            if (k is not null) stateEnvKey = k;
        }

        var stateReady = File.Exists(Path.Combine(stateRoot, PointerFileName));
        return new(EditkinLocateStatus.Found,
            new EditkinInstall(app, ExpectedBundleId, version, nodePath, launcher, launcherArgs, stateEnvKey, stateRoot, stateReady),
            version is null ? "找到 Editkin，但讀不到版本。" : $"找到 Editkin {version}。");
    }

    private bool TryReadPlist(string plist, out JsonElement info, out string problem)
    {
        info = default;
        var psi = new ProcessStartInfo(_options.PlutilPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false),
        };
        foreach (var arg in new[] { "-convert", "json", "-o", "-", "--", plist }) psi.ArgumentList.Add(arg);

        Process? process = null;
        try
        {
            process = Process.Start(psi);
            if (process is null) { problem = "無法啟動 plutil 讀取 Info.plist。"; return false; }
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(_options.PlutilTimeout))
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                problem = "plutil 讀取 Info.plist 逾時。";
                return false;
            }
            Task.WaitAll([stdout, stderr], TimeSpan.FromSeconds(2));
            if (process.ExitCode != 0) { problem = "plutil 讀不懂 Editkin 的 Info.plist。"; return false; }
            using var doc = JsonDocument.Parse(stdout.Result);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) { problem = "Info.plist 的內容格式不對。"; return false; }
            info = doc.RootElement.Clone();
            problem = "";
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or JsonException or IOException or AggregateException)
        {
            problem = "無法用 plutil 讀取 Editkin 的 Info.plist。";
            return false;
        }
        finally
        {
            process?.Dispose();
        }
    }

    /// <summary>Reads the launcher path and arguments from the contract. The launcher must stay inside the app's Resources folder.</summary>
    private static bool ReadContract(string app, string contractPath, out string? launcher, out IReadOnlyList<string> args, out string? stateEnvKey)
    {
        launcher = null;
        args = [];
        stateEnvKey = null;
        try
        {
            if (new FileInfo(contractPath).Length > MaxContractBytes) return false;
            using var doc = JsonDocument.Parse(File.ReadAllBytes(contractPath));
            if (!doc.RootElement.TryGetProperty("launcher", out var l) || l.ValueKind != JsonValueKind.Object) return false;
            var rel = Text(l, "resourceRelativePath");
            if (string.IsNullOrEmpty(rel) || Path.IsPathRooted(rel)) return false;

            var resources = Path.GetFullPath(Path.Combine(app, "Contents", "Resources")) + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(Path.Combine(resources, rel));
            if (!full.StartsWith(resources, StringComparison.Ordinal) || !File.Exists(full)) return false;
            // The text check above only looks at the name. A symlink inside Resources (or a linked folder on the way)
            // can still lead out of the app, so compare the real locations, as the P1 asset guard does.
            var realResources = RealPath(resources);
            var realLauncher = RealPath(full);
            if (realResources is null || realLauncher is null
                || !realLauncher.StartsWith(realResources.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || !File.Exists(realLauncher))
                return false;
            // Hand back the place that was checked, not the name that led to it: a link swapped in after this check
            // would otherwise change what gets started.
            launcher = realLauncher;
            stateEnvKey = Text(l, "stateEnvKey");
            if (l.TryGetProperty("args", out var a) && a.ValueKind == JsonValueKind.Array)
                args = a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList();
            return true;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// The path with every link on the way followed (like <c>realpath</c>), or null when a link is broken or the chain
    /// is suspiciously long (a loop).
    /// </summary>
    public static string? RealPath(string path, int depth = 0)
    {
        if (depth > 16) return null;
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full) ?? Path.DirectorySeparatorChar.ToString();
        var current = root;
        foreach (var segment in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
            if (info.LinkTarget is null) continue;
            FileSystemInfo? target;
            try { target = info.ResolveLinkTarget(returnFinalTarget: true); }
            catch (IOException) { return null; } // a link loop or an unreadable link
            if (target is null) return null;
            var resolved = RealPath(target.FullName, depth + 1);
            if (resolved is null) return null;
            current = resolved;
        }
        return current;
    }

    private static string? Text(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;
}
