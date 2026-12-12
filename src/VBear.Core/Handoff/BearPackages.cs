using System.Text;

namespace VBear.Core.Handoff;

/// <summary>The four places a publish plan may name. A draft can only pick from these; anything else is refused.</summary>
public static class PublishPlatforms
{
    public static IReadOnlyList<string> All { get; } = ["instagram", "youtube", "tiktok", "threads"];

    /// <summary>What a fresh draft has ticked.</summary>
    public static IReadOnlyList<string> Default { get; } = ["instagram", "youtube"];

    public static bool IsKnown(string? id) => id is not null && All.Contains(id, StringComparer.Ordinal);
}

/// <summary>One slide of the simulated carousel.</summary>
public sealed record CarouselCard(string Title, string Body);

/// <summary>What the design bear made for a carousel: three cards of text. <see cref="Simulated"/> is always true in Phase 3.</summary>
public sealed record DesignCarousel(bool Simulated, IReadOnlyList<CarouselCard> Cards, string Note);

/// <summary>Where the cover picture of a design job came from (design-cover.json).</summary>
public static class CoverFrameSources
{
    /// <summary>A real frame of the uploaded video, taken by a local ffmpeg.</summary>
    public const string Ffmpeg = "ffmpeg";

    /// <summary>The generated stand-in picture; never a frame of the video.</summary>
    public const string Placeholder = "placeholder";
}

/// <summary>
/// The record next to the cover picture. <see cref="FrameSource"/> is <c>ffmpeg</c> or <c>placeholder</c>;
/// <see cref="FfmpegVersion"/> (first line of <c>ffmpeg -version</c>) and <see cref="AtSeconds"/> are set only for a real frame;
/// <see cref="Reason"/> says, in zh-TW, why the stand-in was used and is null for a real frame.
/// </summary>
public sealed record DesignCoverInfo(string FrameSource, string? FfmpegVersion, double? AtSeconds, string? Reason);

/// <summary>The caption and hashtags the design bear drafted. A person may edit it before handing it on.</summary>
public sealed record DesignCopy(bool Simulated, string Caption, IReadOnlyList<string> Hashtags);

/// <summary>What a window sends to change the copy: no <c>simulated</c> flag, the server sets it.</summary>
public sealed record DesignCopyEdit(string? Caption, IReadOnlyList<string>? Hashtags);

/// <summary>What a window sends to change the publish draft.</summary>
public sealed record PublishDraftEdit(IReadOnlyList<string>? Platforms, DateTimeOffset? SuggestedAtUtc, string? CopySummary);

/// <summary>A keyword that sets off one reply script (simulated, nothing is connected to any inbox).</summary>
public sealed record KeywordRule(string Keyword, string ScriptId);

/// <summary>A reply the support bear would send, step by step.</summary>
public sealed record ReplyScript(string Id, string Title, IReadOnlyList<string> Steps);

/// <summary>The support bear's result: keyword rules and the reply scripts they point at.</summary>
public sealed record SupportBrief(bool Simulated, IReadOnlyList<string> Platforms, IReadOnlyList<KeywordRule> Rules, IReadOnlyList<ReplyScript> Scripts, string Note);

/// <summary>The one place that says what an editable text may contain, so the server and its tests agree.</summary>
public static class TextRules
{
    public const int MaxCaption = 2200;
    public const int MaxHashtags = 30;
    public const int MaxHashtagLength = 50;
    public const int MaxCopySummary = 2200;

    /// <summary>Longest time ahead a draft may be scheduled.</summary>
    public static readonly TimeSpan MaxScheduleAhead = TimeSpan.FromDays(365);

    /// <summary>Text without control characters other than a line break or a tab.</summary>
    public static bool IsPlain(string text) => text.All(c => !char.IsControl(c) || c is '\n' or '\r' or '\t');

    /// <summary>The copy as it would be stored, or null and a reason in <paramref name="problem"/>. Hashtags get a leading '#'.</summary>
    public static DesignCopy? CleanCopy(DesignCopyEdit? edit, out string problem)
    {
        problem = "";
        var caption = edit?.Caption?.Trim() ?? "";
        if (caption.Length == 0) { problem = "文案不能是空的。"; return null; }
        if (caption.Length > MaxCaption) { problem = $"文案不能超過 {MaxCaption} 字。"; return null; }
        if (!IsPlain(caption)) { problem = "文案裡有不能用的控制字元。"; return null; }
        var tags = new List<string>();
        foreach (var raw in edit?.Hashtags ?? [])
        {
            var tag = (raw ?? "").Trim().TrimStart('#');
            if (tag.Length == 0) continue;
            if (tag.Length > MaxHashtagLength) { problem = $"每個標籤不能超過 {MaxHashtagLength} 字。"; return null; }
            if (tag.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c == '#')) { problem = "標籤裡不能有空白或 #。"; return null; }
            var withHash = "#" + tag;
            if (!tags.Contains(withHash, StringComparer.Ordinal)) tags.Add(withHash);
        }
        if (tags.Count > MaxHashtags) { problem = $"標籤最多 {MaxHashtags} 個。"; return null; }
        return new DesignCopy(true, caption, tags);
    }

    /// <summary>The draft as it would be stored, or null and a reason. The time must be ahead of <paramref name="now"/> and within a year.</summary>
    public static PublishDraft? CleanDraft(PublishDraftEdit? edit, DateTimeOffset now, out string problem)
    {
        problem = "";
        var platforms = (edit?.Platforms ?? []).Distinct(StringComparer.Ordinal).ToList();
        if (platforms.Count == 0) { problem = "至少要選一個平台。"; return null; }
        if (platforms.Any(p => !PublishPlatforms.IsKnown(p))) { problem = "有不認得的平台。"; return null; }
        // Keep the order the person sees (the catalogue's), not the order the request happened to use.
        platforms = [.. PublishPlatforms.All.Where(platforms.Contains)];
        if (edit?.SuggestedAtUtc is not { } at) { problem = "請填排程時間。"; return null; }
        if (at <= now) { problem = "排程時間要在現在之後。"; return null; }
        if (at > now + MaxScheduleAhead) { problem = "排程時間不能超過一年後。"; return null; }
        var summary = edit.CopySummary?.Trim() ?? "";
        if (summary.Length == 0) { problem = "文案不能是空的。"; return null; }
        if (summary.Length > MaxCopySummary) { problem = $"文案不能超過 {MaxCopySummary} 字。"; return null; }
        if (!IsPlain(summary)) { problem = "文案裡有不能用的控制字元。"; return null; }
        return new PublishDraft(platforms, at.ToUniversalTime(), summary, Simulated: true);
    }

    /// <summary>A text cut to <paramref name="max"/> characters without splitting a surrogate pair.</summary>
    public static string Cut(string text, int max)
    {
        if (text.Length <= max) return text;
        var end = max;
        if (char.IsHighSurrogate(text[end - 1])) end--;
        return new StringBuilder(text, 0, end, end).ToString();
    }
}
