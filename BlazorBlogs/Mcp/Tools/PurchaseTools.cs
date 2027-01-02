using System.ComponentModel;
using BlazorBlogs.Data;
using BlazorBlogs.Data.Models;
using BlazorBlogs.Mcp.Requests;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Server;

namespace BlazorBlogs.Mcp.Tools;

[McpServerToolType]
public sealed class PurchaseTools(BlazorBlogsContext context, McpRequestSender requests, McpAuditDetails details)
{
    private const int PageSize = 20;
    private static readonly string[] Statuses = ["Pending", "Paid", "Refunded", "Failed", "Expired"];

    [McpServerTool(Name = "list_purchases", Title = "List purchases", ReadOnly = true)]
    [McpToolInfo(McpToolKind.Read, PersonalData = true)]
    [Description("Lists purchases of downloads, the newest first, 20 a page. The addresses of the buyers are hidden.")]
    public async Task<object> ListPurchases(
        [Description("The page, from 1.")] int page = 1,
        [Description("Only this status: Pending, Paid, Refunded, Failed or Expired.")] string status = null,
        CancellationToken ct = default)
    {
        details.Summary = "List purchases";
        ContentAdministrationService.CheckPage(page);
        var rows = context.FilePurchases.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status))
        {
            var known = Statuses.FirstOrDefault(x => x.Equals(status.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? throw new McpToolException(
                    McpErrors.ValidationFailed,
                    "Unknown status.",
                    new { fields = new[] { "status" }, allowed = Statuses });
            rows = rows.Where(x => x.Status == known);
        }

        var items = await rows
            .Include(x => x.File)
            .OrderByDescending(x => x.CreatedUtc)
            .ThenByDescending(x => x.Id)
            .Skip((page - 1) * PageSize)
            .Take(PageSize)
            .ToListAsync(ct);
        return new
        {
            purchases = items.Select(x => ToResult(x, McpText.HideAddress(x.BuyerEmail))),
            page,
            pageSize = PageSize,
            total = await rows.CountAsync(ct)
        };
    }

    [McpServerTool(Name = "get_purchase", Title = "Get a purchase", ReadOnly = true)]
    [McpToolInfo(McpToolKind.Read, PersonalData = true)]
    [Description("Returns a purchase with the whole address of the buyer. Ask for it only if the user needs the address.")]
    public async Task<object> GetPurchase(
        [Description("The id of the purchase.")] int purchaseId,
        CancellationToken ct = default)
    {
        details.TargetId = purchaseId.ToString();
        details.Summary = $"Read purchase {purchaseId}";
        var purchase = await context.FilePurchases.AsNoTracking()
            .Include(x => x.File)
            .SingleOrDefaultAsync(x => x.Id == purchaseId, ct)
            ?? throw new KeyNotFoundException($"There is no purchase {purchaseId}.");
        return ToResult(purchase, purchase.BuyerEmail);
    }

    [McpServerTool(Name = "request_resend_purchase", Title = "Ask to send download links again", ReadOnly = false, Destructive = false)]
    [McpToolInfo(McpToolKind.Ask)]
    [Description("Asks an administrator to send the download link of a paid purchase to its buyer again. A buyer without an account gets new links for all own purchases. Sends nothing until the request is approved on the website.")]
    public Task<object> RequestResendPurchase(
        [Description("The id of the purchase.")] int purchaseId,
        [Description("Why, in 1 to 500 characters. The administrator sees it.")] string reason,
        CancellationToken ct = default) =>
        requests.AskAsync("resend_purchase", new { purchaseId }, reason, ct);

    private static object ToResult(FilePurchases purchase, string address) => new
    {
        purchaseId = purchase.Id,
        createdUtc = McpTime.Utc(purchase.CreatedUtc),
        paidUtc = McpTime.Utc(purchase.PaidUtc),
        refundedUtc = McpTime.Utc(purchase.RefundedUtc),
        downloadId = purchase.FileId,
        title = McpText.Cut(purchase.File?.FileName),
        amount = purchase.Amount,
        taxAmount = purchase.TaxAmount,
        currency = purchase.Currency?.ToUpperInvariant(),
        status = purchase.Status,
        mode = purchase.LiveMode ? "Live" : "Test",
        untrusted = new { buyerEmail = address }
    };
}
