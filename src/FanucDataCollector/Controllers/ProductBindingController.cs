using FanucDataCollector.Services.Product;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace FanucDataCollector.Controllers
{
    /// <summary>
    /// 产品绑定 API（供扫码枪/第三方系统调用）
    /// </summary>
    [ApiController]
    [Route("api/products")]
    public class ProductBindingController : ControllerBase
    {
        private readonly IProductBindingService _bindingService;
        private readonly IProductManagementService _productService;
        private readonly ILogger<ProductBindingController> _logger;

        public ProductBindingController(
            IProductBindingService bindingService,
            IProductManagementService productService,
            ILogger<ProductBindingController> logger)
        {
            _bindingService = bindingService;
            _productService = productService;
            _logger = logger;
        }

        /// <summary>
        /// 场景1：扫码枪绑定产品到主会话
        /// </summary>
        /// <remarks>
        /// 示例请求:
        /// POST /api/products/bind-to-session
        /// {
        ///   "sessionId": "f1ddf78828f14b709dc920907e40e263",
        ///   "productTypeId": 1,
        ///   "productCode": "BATCH-2024-001",
        ///   "attributes": {
        ///     "batch_no": "2024-001",
        ///     "model": "Model-A",
        ///     "weld_seam_no": "001"
        ///   }
        /// }
        /// </remarks>
        [HttpPost("bind-to-session")]
        public async Task<IActionResult> BindProductToSession([FromBody] BindProductToSessionRequest request)
        {
            try
            {
                // 1. 根据 productCode 查找或创建产品
                var product = await _productService.CreateOrGetByCodeAsync(
                    productTypeId: request.ProductTypeId,
                    productCode: request.ProductCode,
                    attributes: request.Attributes ?? new Dictionary<string, string>());

                // 2. 绑定到主会话
                var success = await _bindingService.BindProductToSessionAsync(
                    request.SessionId,
                    product.Id,
                    source: "ScanGun");

                if (success)
                {
                    return Ok(new
                    {
                        success = true,
                        productId = product.Id,
                        productCode = request.ProductCode,
                        message = $"产品 {request.ProductCode} 已成功绑定到会话 {request.SessionId}"
                    });
                }

                return BadRequest(new { success = false, message = "会话不存在或已结束" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "绑定产品失败, SessionId={SessionId}, ProductCode={ProductCode}",
                    request.SessionId, request.ProductCode);
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        /// <summary>
        /// 场景1扩展：绑定产品到 RecordingWindow
        /// </summary>
        [HttpPost("bind-to-recording-window")]
        public async Task<IActionResult> BindProductToRecordingWindow([FromBody] BindProductToWindowRequest request)
        {
            try
            {
                var product = await _productService.CreateOrGetByCodeAsync(
                    productTypeId: request.ProductTypeId,
                    productCode: request.ProductCode,
                    attributes: request.Attributes ?? new Dictionary<string, string>());

                var success = await _bindingService.BindProductToRecordingWindowAsync(
                    request.SnapshotId,
                    product.Id,
                    source: "ExternalAPI");

                if (success)
                {
                    return Ok(new { success = true, productId = product.Id });
                }

                return BadRequest(new { success = false, message = "RecordingWindow 不存在" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "绑定产品到 RecordingWindow 失败");
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        /// <summary>
        /// 查询产品信息（供前端/扫码枪验证使用）
        /// </summary>
        [HttpGet("{productCode}")]
        public async Task<IActionResult> GetProductByCode(string productCode)
        {
            try
            {
                var product = await _productService.GetByCodeAsync(productCode);
                if (product == null)
                {
                    return NotFound(new { success = false, message = "产品不存在" });
                }

                var attributes = await _productService.GetAttributesAsync(product.Id);

                return Ok(new
                {
                    success = true,
                    product = new
                    {
                        id = product.Id,
                        productCode = product.ProductCode,
                        status = product.Status,
                        startTime = product.StartTime,
                        endTime = product.EndTime,
                        attributes = attributes
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "查询产品失败, ProductCode={ProductCode}", productCode);
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }
    }

    // ==================== 请求模型 ====================

    public class BindProductToSessionRequest
    {
        public string SessionId { get; set; } = string.Empty;
        public long ProductTypeId { get; set; }
        public string ProductCode { get; set; } = string.Empty;
        public Dictionary<string, string>? Attributes { get; set; }
    }

    public class BindProductToWindowRequest
    {
        public long SnapshotId { get; set; }
        public long ProductTypeId { get; set; }
        public string ProductCode { get; set; } = string.Empty;
        public Dictionary<string, string>? Attributes { get; set; }
    }
}