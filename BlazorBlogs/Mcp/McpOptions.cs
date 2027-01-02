namespace BlazorBlogs.Mcp;

/// <summary>The section "Mcp" of the configuration. All keys are optional.</summary>
public sealed class McpOptions
{
    public const string SectionName = "Mcp";

    /// <summary>Turns the feature off for the whole host, whatever the setting McpEnabled says.</summary>
    public bool Disabled { get; set; }
    public int RequestsPerMinute { get; set; } = 120;
    public int WritesPerMinute { get; set; } = 30;
    public int MaxResultChars { get; set; } = 80_000;
    public int ApprovalHours { get; set; } = 24;
    public int MaxWaitingRequests { get; set; } = 50;
    public int UploadLinkMinutes { get; set; } = 60;
    public int CampaignBatchSize { get; set; } = 20;
    public int CampaignBatchSeconds { get; set; } = 45;
    public int AuditDays { get; set; } = 180;
    public int RequestDays { get; set; } = 30;

    /// <summary>Null means <see cref="DefaultFrameHosts"/>. A default list here would be added to, not replaced.</summary>
    public string[] AllowedFrameHosts { get; set; }

    public static readonly IReadOnlyList<string> DefaultFrameHosts =
        ["www.youtube-nocookie.com", "www.youtube.com", "player.vimeo.com"];

    public IReadOnlyList<string> GetAllowedFrameHosts() => AllowedFrameHosts ?? DefaultFrameHosts;
}
