using FanucDataCollector.Controllers.Models;
using FanucDataCollector.Services.Files;
using Microsoft.AspNetCore.Mvc;

namespace FanucDataCollector.Controllers
{
    [ApiController]
    public class FileController : ControllerBase
    {
        private readonly IFileStorageService _files;

        public FileController(IFileStorageService files) => _files = files;

        /// <summary>查询当前文件存储配置（前端展示存放路径）。</summary>
        [HttpGet("api/files/config")]
        public IActionResult GetConfig()
        {
            var opt = _files.Options;
            return Ok(ApiResponse<object>.Ok(new
            {
                rootPath = _files.ResolveRootPath(),
                requestPath = opt.RequestPath,
                maxSizeMb = opt.MaxSizeMb,
                allowedExtensions = opt.AllowedExtensions
            }));
        }

        /// <summary>上传图片/文件。form-data: file, subPath(可选，相对子目录)。</summary>
        [HttpPost("api/files/upload")]
        [RequestSizeLimit(20_000_000)]
        public async Task<IActionResult> Upload(
            [FromForm] IFormFile? file,
            [FromForm] string? subPath,
            CancellationToken ct)
        {
            try
            {
                var result = await _files.SaveAsync(file!, subPath, ct);
                return Ok(ApiResponse<object>.Ok(result, "上传成功"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
            catch (Exception ex)
            {
                return StatusCode(500, ApiResponse.Fail(ex.Message));
            }
        }
    }
}
