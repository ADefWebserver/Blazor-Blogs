using BlazorBlogs.Data;
using BlazorBlogs.Mcp;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Globalization;

namespace BlazorBlogs
{
    public class FileObject
    {
        public string FileName { get; set; }
        public string FilePath { get; set; }
        public int Height { get; set; }
        public int Width { get; set; }
        public int ThumbnailHeight { get; set; }
        public int ThumbnailWidth { get; set; }
    }

    [Route("api/[controller]")]
    [ApiController]
    // to ensure that user must be in the Administrator Role
    [Authorize(Roles = "Administrators")]
    public class UploadController : Controller
    {
        private readonly UserContentPaths _userContentPaths;
        private readonly DownloadAdministrationService _downloads;

        public UploadController(
            UserContentPaths userContentPaths,
            DownloadAdministrationService downloads)
        {
            _userContentPaths = userContentPaths;
            _downloads = downloads;
        }

        #region public async Task<IActionResult> MultipleAsync(IFormFile[] files, string CurrentDirectory)    
        [HttpPost("[action]")]
        public async Task<IActionResult> MultipleAsync(
            IFormFile[] files, string CurrentDirectory)
        {
            try
            {
                if (HttpContext.Request.Form.Files.Any())
                {
                    foreach (var file in HttpContext.Request.Form.Files)
                    {
                        // reconstruct the path to ensure everything 
                        // goes to uploads directory

                        if(CurrentDirectory == null)
                        {
                            CurrentDirectory = "";
                        }

                        var relativeDirectory = (CurrentDirectory ?? "")
                            .Replace('\\', '/')
                            .Trim('/');
                        var directory = string.IsNullOrWhiteSpace(relativeDirectory)
                            ? _userContentPaths.UploadsPath
                            : _userContentPaths.ResolvePublicPath($"uploads/{relativeDirectory}");
                        string path = Path.Combine(directory, Path.GetFileName(file.FileName));

                        await MediaLibraryService.ChangeLock.WaitAsync();
                        try
                        {
                            Directory.CreateDirectory(directory);
                            using (var stream =
                                new FileStream(path, FileMode.Create))
                            {
                                await file.CopyToAsync(stream);
                            }
                        }
                        finally
                        {
                            MediaLibraryService.ChangeLock.Release();
                        }
                    }
                }
                return StatusCode(200);
            }
            catch (Exception ex)
            {
                return StatusCode(500, ex.Message);
            }
        } 
        #endregion

        #region public async Task<IActionResult> SingleAsync(IFormFile file, string FileTitle)
        [HttpPost("[action]")]
        public async Task<IActionResult> SingleAsync(
            IFormFile file, string FileTitle, string Price)
        {
            try
            {
                if (!decimal.TryParse(Price, NumberStyles.Number, CultureInfo.InvariantCulture, out var price))
                    return BadRequest("Enter a valid non-negative price.");

                var title = string.IsNullOrWhiteSpace(FileTitle) ? "[Unknown]" : FileTitle;
                var fileId = await _downloads.CreateAsync(file, title, price, null, HttpContext.RequestAborted);
                return Ok(new { fileId });
            }
            catch (McpToolException ex)
            {
                return BadRequest(ex.Message);
            }
            catch (Exception ex)
            {
                return StatusCode(500, ex.Message);
            }
        }
        #endregion

    }
}