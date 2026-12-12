using System.Globalization;
using System.Text.Json;
using VBear.Core;

namespace VBear.Data.Guard;

/// <summary>One thing the ledger remembers: a runner that was allowed to start, and what it was expected to cost.</summary>
public sealed record SpendEntry(string JobId, string BearId, decimal EstimateNtd, DateTimeOffset Utc);

/// <summary>The ledger for one day. <see cref="Unknown"/> is set when an earlier file for the day was damaged: the total can no longer be trusted.</summary>
public sealed record SpendLedger(string Date, bool Unknown, IReadOnlyList<SpendEntry> Entries);

/// <param name="Allowed">True when the runner may start.</param>
/// <param name="Reason">A zh-TW reason, set when blocked.</param>
public sealed record SpendDecision(bool Allowed, string? Reason);

/// <summary>What <c>GET /api/guard/spend</c> shows. Null means "not known / not set", never zero.</summary>
public sealed record SpendSnapshot(string Date, decimal? TotalNtd, decimal? CapNtd, string Source, string Status);

/// <summary>
/// The spend stop. Before every runner starts it is asked what the run is expected to cost; it answers from today's
/// ledger (<c>$VBEAR2_HOME/ledger/spend-yyyy-MM-dd.json</c>) and the daily cap. Anything it cannot prove is a no:
/// an unknown estimate, a cost with no cap set, a total that would pass the cap, or a day whose ledger is damaged.
/// Only a zero estimate is let through without a cap. The day is the local calendar day of the injected clock.
/// </summary>
public sealed class SpendGuard(string home, decimal? dailyCapNtd, TimeProvider? clock = null)
{
    public const string Source = "本機帳本";

    private static readonly JsonSerializerOptions Json = StudioJson.Create(indented: true);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly object _gate = new();

    /// <summary>The cap in NT$, or null when it is not set (or was set to something unusable).</summary>
    public decimal? Cap { get; } = dailyCapNtd is >= 0 ? dailyCapNtd : null;

    public string LedgerDirectory { get; } = Path.Combine(home, "ledger");

    /// <summary>Called when the guard does something worth a log line (a damaged ledger was set aside).</summary>
    public Action<string>? OnWarning { get; set; }

    public string LedgerPath(DateTimeOffset now) => Path.Combine(LedgerDirectory, $"spend-{DayOf(now)}.json");

    /// <summary>Decides, and when the answer is yes writes the entry to the ledger before returning.</summary>
    public SpendDecision Check(string jobId, string bearId, decimal? estimateNtd)
    {
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            if (estimateNtd is not { } estimate || estimate < 0)
                return new(false, "這一步的預估花費未知，為了安全已停止。");

            var ledger = Load(now, out var readable);
            if (!readable) return new(false, "今天的花費帳本讀寫失敗，為了安全已停止。");
            if (estimate > 0)
            {
                if (ledger.Unknown) return new(false, "今天的花費帳本曾損毀，累計未知，凡是要花錢的步驟都先停止。");
                if (Cap is not { } cap) return new(false, "尚未設定每日花費上限（Studio:Guard:DailySpendCap），會花錢的步驟一律停止。");
                var total = ledger.Entries.Sum(e => e.EstimateNtd);
                if (total + estimate > cap)
                    return new(false, $"今天已用 NT${Fmt(total)}，再加 NT${Fmt(estimate)} 會超過上限 NT${Fmt(cap)}，已停止。");
            }

            try
            {
                Save(ledger with { Entries = [.. ledger.Entries, new SpendEntry(jobId, bearId, estimate, now)] });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // An allowed run that cannot be written down would escape the count.
                return new(false, "花費帳本寫不進去，為了安全已停止。");
            }
            return new(true, null);
        }
    }

    /// <summary>Today's total, the cap and where they come from. A damaged ledger gives a null total and status "unknown".</summary>
    public SpendSnapshot Today()
    {
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            var ledger = Load(now, out var readable, writeBack: false);
            var known = readable && !ledger.Unknown;
            return new(DayOf(now), known ? ledger.Entries.Sum(e => e.EstimateNtd) : null, Cap, Source, known ? "ok" : "unknown");
        }
    }

    private string DayOf(DateTimeOffset now) =>
        TimeZoneInfo.ConvertTime(now, _clock.LocalTimeZone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private SpendLedger Load(DateTimeOffset now, out bool readable, bool writeBack = true)
    {
        var day = DayOf(now);
        var empty = new SpendLedger(day, false, []);
        readable = true;
        var directory = new DirectoryInfo(LedgerDirectory);
        if (directory.Exists && (directory.LinkTarget is not null || (directory.Attributes & FileAttributes.ReparsePoint) != 0))
        {
            readable = false; // a linked ledger folder is somewhere else; do not read or write through it
            return empty;
        }
        var path = LedgerPath(now);
        var file = new FileInfo(path);
        if (!file.Exists) return empty;
        try
        {
            if (file.LinkTarget is not null || file.Length > 5_000_000) throw new InvalidDataException("ledger is a link or too big");
            var ledger = JsonSerializer.Deserialize<SpendLedger>(File.ReadAllText(path), Json);
            if (ledger is null || ledger.Date != day || ledger.Entries is null || ledger.Entries.Any(e => e is null || e.EstimateNtd < 0))
                throw new InvalidDataException("ledger content is not valid for today");
            return ledger;
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            // Never overwrite a damaged file: set it aside, and remember that today's total is lost.
            if (!writeBack) return empty with { Unknown = true };
            var aside = $"{path}.corrupt-{now.UtcDateTime:yyyyMMddTHHmmssfffZ}";
            OnWarning?.Invoke($"花費帳本 {Path.GetFileName(path)} 損毀，已改名為 {Path.GetFileName(aside)}；今天的累計視為未知。");
            try
            {
                File.Move(path, aside);
                var fresh = empty with { Unknown = true };
                try { Save(fresh); }
                catch (Exception io) when (io is IOException or UnauthorizedAccessException)
                {
                    File.Move(aside, path); // put it back: a missing file would read as "no spending yet"
                    throw;
                }
                return fresh;
            }
            catch (Exception io) when (io is IOException or UnauthorizedAccessException)
            {
                readable = false;
                return empty with { Unknown = true };
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            readable = false;
            return empty;
        }
    }

    private void Save(SpendLedger ledger)
    {
        Directory.CreateDirectory(LedgerDirectory);
        var path = Path.Combine(LedgerDirectory, $"spend-{ledger.Date}.json");
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(ledger, Json));
        File.Move(temp, path, overwrite: true);
    }

    private static string Fmt(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}
