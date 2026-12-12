namespace VBear.Core.Bears;

/// <summary>A bear on the team. <see cref="SittingAssetId"/>/<see cref="StandingAssetId"/> are asset ids, not paths.</summary>
/// <param name="VColor">The glowing "V" on its chest, as #RRGGBB (used by placeholders and UI accents).</param>
public sealed record BearDefinition(
    string Id,
    string Name,
    string VColor,
    string SittingAssetId,
    string StandingAssetId);

public static class BearCatalog
{
    public static IReadOnlyList<BearDefinition> All { get; } =
    [
        new("editor-bear", "剪輯熊", "#4ADE80", "B01", "B02"),
        new("design-bear", "圖文熊", "#F59E0B", "B03", "B04"),
        new("publish-bear", "發布熊", "#22D3EE", "B05", "B06"),
        new("support-bear", "客服熊", "#A78BFA", "B07", "B08"),
    ];

    public static BearDefinition? Find(string id) => All.FirstOrDefault(b => b.Id == id);
}
