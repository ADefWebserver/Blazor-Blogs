using BlazorBlogs.Data;

namespace BlazorBlogs.Mcp.Requests.Actions;

public sealed class ResendPurchaseAction(
    PaidDownloadService paid,
    GeneralSettingsService settings,
    McpAuditDetails details)
    : McpRequestAction<ResendPurchaseAction.Arguments>
{
    public sealed record Arguments(int PurchaseId);

    protected override async Task<RequestPreview> PreviewAsync(Arguments arguments, CancellationToken ct)
    {
        EmailRequirements.CheckMailServerAndGetSiteUrl(await settings.GetGeneralSettingsAsync());
        var purchases = await paid.GetPurchasesToResendAsync(arguments.PurchaseId, ct);
        if (purchases.Count == 0)
            throw new McpToolException(
                McpErrors.Conflict,
                $"There is no paid purchase {arguments.PurchaseId} with an email address.");

        var address = purchases[0].BuyerEmail;
        var warnings = new List<string> { purchases.Count == 1 ? "One email is sent to this buyer." : $"{purchases.Count} emails are sent to this buyer." };
        // For a buyer with an account the link does not change
        if (string.IsNullOrWhiteSpace(purchases[0].UserId))
            warnings.Add("Each email has a new link, and the old one stops working. A purchase whose link was sent in the last 15 minutes is left out.");
        return new RequestPreview(
            $"Send the download links of purchase {arguments.PurchaseId} to {McpText.HideAddress(address)} again",
            arguments.PurchaseId.ToString(),
            [
                new("Buyer", address, null),
                new("Purchases", string.Join("\n", purchases.Select(x =>
                    $"{x.Id}: {x.File?.FileName}, {McpText.ShowAmount(x.Amount)} {x.Currency?.ToUpperInvariant()}")), null)
            ],
            warnings,
            RequestPreview.HashOf(address, purchases.Select(x => x.Id).Order()));
    }

    protected override async Task<RequestOutcome> RunAsync(Arguments arguments, RequestRunContext context, CancellationToken ct)
    {
        details.Summary = $"Send the download links of purchase {arguments.PurchaseId} again";
        var siteUrl = EmailRequirements.CheckMailServerAndGetSiteUrl(await settings.GetGeneralSettingsAsync());
        var result = await paid.ResendPurchaseAsync(arguments.PurchaseId, siteUrl, ct);
        if (result.Sent == 0)
            throw new McpToolException(
                result.Failed > 0 ? McpErrors.Unavailable : McpErrors.Conflict,
                result.Describe());
        return new RequestOutcome(new { sent = result.Sent, heldBack = result.HeldBack, failed = result.Failed });
    }
}
