using System.Security.Claims;
using BlazorBlogs.Data;
using BlazorBlogs.Mcp;
using BlazorBlogs.Mcp.Requests;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlazorBlogs.Controllers;

/// <summary>What an administrator decides and uploads for assistants.</summary>
/// <remarks>
/// A controller and not a button of the page: the services of a theme need the HTTP request
/// of the approver.
/// </remarks>
[ApiController]
[Route("api/assistants")]
[Authorize(Roles = "Administrators")]
[AutoValidateAntiforgeryToken]
public sealed class AssistantsController(
    McpRequestService requests,
    McpUploadService uploads,
    SiteUrlService siteUrl) : ControllerBase
{
    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier);

    [HttpPost("requests/{id:guid}/approve")]
    public Task<IActionResult> Approve(Guid id, CancellationToken cancellationToken) =>
        ShowAsync($"~/assistants/requests/{id}", async () => await requests.ApproveAsync(
            id,
            UserId,
            await siteUrl.GetBaseUrlAsync(McpCallerAccessor.GetRequestBaseUrl(Request)),
            cancellationToken));

    [HttpPost("requests/{id:guid}/reject")]
    public Task<IActionResult> Reject(Guid id, CancellationToken cancellationToken) =>
        ShowAsync($"~/assistants/requests/{id}", () => requests.RejectAsync(id, UserId, cancellationToken));

    [HttpPost("uploads/{id:guid}")]
    public Task<IActionResult> Upload(Guid id, IFormFile file, CancellationToken cancellationToken) =>
        ShowAsync($"~/assistants/uploads/{id}", () => uploads.StoreAsync(id, UserId, file, cancellationToken));

    // The page shows the result. "See other" makes the browser load it with GET.
    private async Task<IActionResult> ShowAsync(string page, Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (McpToolException ex) when (ex.Code == McpErrors.Forbidden)
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        Response.Headers.Location = Url.Content(page);
        return StatusCode(StatusCodes.Status303SeeOther);
    }
}
