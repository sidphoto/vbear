using VBear.Core.Handoff;

namespace VBear.Core.Tests;

public class TextRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_caption_is_trimmed_and_hashtags_get_one_leading_hash_without_duplicates()
    {
        var copy = TextRules.CleanCopy(new DesignCopyEdit("  你好\n世界  ", ["#熊", "熊", " 辦公室 ", "", "#"]), out var problem);
        Assert.Equal("", problem);
        Assert.Equal(("你好\n世界", true), (copy!.Caption, copy.Simulated));
        Assert.Equal(["#熊", "#辦公室"], copy.Hashtags);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void An_empty_caption_is_refused(string? caption) =>
        Assert.Null(TextRules.CleanCopy(new DesignCopyEdit(caption, []), out _));

    [Fact]
    public void Captions_that_are_too_long_or_hold_control_characters_are_refused()
    {
        Assert.Null(TextRules.CleanCopy(new DesignCopyEdit(new string('字', TextRules.MaxCaption + 1), []), out var tooLong));
        Assert.Contains("2200", tooLong);
        Assert.NotNull(TextRules.CleanCopy(new DesignCopyEdit(new string('字', TextRules.MaxCaption), []), out _));
        Assert.Null(TextRules.CleanCopy(new DesignCopyEdit("a\u0007b", []), out _));
        Assert.Null(TextRules.CleanCopy(new DesignCopyEdit("a\u001b[31mb", []), out _));
    }

    [Theory]
    [InlineData("two words")]
    [InlineData("a#b")]
    [InlineData("tab\there")]
    public void Hashtags_with_spaces_or_hashes_inside_are_refused(string tag) =>
        Assert.Null(TextRules.CleanCopy(new DesignCopyEdit("ok", [tag]), out _));

    [Fact]
    public void There_are_limits_on_the_number_and_length_of_hashtags()
    {
        Assert.Null(TextRules.CleanCopy(new DesignCopyEdit("ok", [new string('a', TextRules.MaxHashtagLength + 1)]), out _));
        Assert.Null(TextRules.CleanCopy(new DesignCopyEdit("ok", [.. Enumerable.Range(0, TextRules.MaxHashtags + 1).Select(i => $"t{i}")]), out _));
        Assert.NotNull(TextRules.CleanCopy(new DesignCopyEdit("ok", [.. Enumerable.Range(0, TextRules.MaxHashtags).Select(i => $"t{i}")]), out _));
    }

    [Fact]
    public void A_draft_keeps_the_platform_order_of_the_catalogue_and_stores_utc()
    {
        var at = new DateTimeOffset(2026, 12, 13, 18, 0, 0, TimeSpan.FromHours(8));
        var draft = TextRules.CleanDraft(new PublishDraftEdit(["threads", "instagram", "threads"], at, " 文案 "), Now, out var problem);
        Assert.Equal("", problem);
        Assert.Equal(["instagram", "threads"], draft!.Platforms);
        Assert.Equal(TimeSpan.Zero, draft.SuggestedAtUtc.Offset);
        Assert.Equal(at.ToUniversalTime(), draft.SuggestedAtUtc);
        Assert.Equal(("文案", true), (draft.CopySummary, draft.Simulated));
    }

    [Fact]
    public void A_draft_needs_known_platforms_a_time_inside_the_next_year_and_some_text()
    {
        var later = Now.AddDays(1);
        Assert.Null(TextRules.CleanDraft(new PublishDraftEdit([], later, "x"), Now, out _));
        Assert.Null(TextRules.CleanDraft(new PublishDraftEdit(null, later, "x"), Now, out _));
        Assert.Null(TextRules.CleanDraft(new PublishDraftEdit(["facebook"], later, "x"), Now, out var unknown));
        Assert.Contains("平台", unknown);
        Assert.Null(TextRules.CleanDraft(new PublishDraftEdit(["instagram"], null, "x"), Now, out _));
        Assert.Null(TextRules.CleanDraft(new PublishDraftEdit(["instagram"], Now, "x"), Now, out _));            // not ahead of now
        Assert.Null(TextRules.CleanDraft(new PublishDraftEdit(["instagram"], Now.AddDays(366), "x"), Now, out _)); // too far
        Assert.Null(TextRules.CleanDraft(new PublishDraftEdit(["instagram"], later, "  "), Now, out _));
        Assert.Null(TextRules.CleanDraft(new PublishDraftEdit(["instagram"], later, new string('x', TextRules.MaxCopySummary + 1)), Now, out _));
        Assert.Null(TextRules.CleanDraft(new PublishDraftEdit(["instagram"], later, "a\u0000b"), Now, out _));
        Assert.NotNull(TextRules.CleanDraft(new PublishDraftEdit(["instagram"], Now.AddDays(365), "x"), Now, out _));
    }

    [Fact]
    public void Cut_never_splits_a_surrogate_pair()
    {
        var text = "ab😀cd";            // the emoji is two UTF-16 units at index 2 and 3
        Assert.Equal("ab", TextRules.Cut(text, 3));
        Assert.Equal("ab😀", TextRules.Cut(text, 4));
        Assert.Equal(text, TextRules.Cut(text, 10));
    }
}
