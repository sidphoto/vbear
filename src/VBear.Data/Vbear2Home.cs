namespace VBear.Data;

/// <summary>Where VBear 2.0 keeps user data: <c>$VBEAR2_HOME</c>, else <c>~/.vbear2</c> (never the v1 <c>~/.vbear</c>).</summary>
public static class Vbear2Home
{
    public const string EnvironmentVariable = "VBEAR2_HOME";

    public static string Resolve(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured)) return Path.GetFullPath(configured);
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".vbear2");
    }
}
