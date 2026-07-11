using FanucDataCollector.Controllers.Models;
using FanucDataCollector.Data;
using FanucDataCollector.Services.Product;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Controllers
{
    /// <summary>
    /// 产品绑定 API（供扫码枪 / MES / 第三方系统调用）
    /// </summary>
    [ApiController]
    [Route("api/products")]
    [Produces("application/json")]
    public class ProductBindingController : ControllerBase
    {
        private readonly IProductBindingService _bindingService;
        private readonly IProductManagementService _productService;
        private readonly DeviceCollectionDbContext _dbContext;
        private readonly ILogger<ProductBindingController> _logger;

        public ProductBindingController(
            IProductBindingService bindingService,
            IProductManagementService productService,
            DeviceCollectionDbContext dbContext,
            ILogger<ProductBindingController> logger)
        {
            _bindingService = bindingService;
            _productService = productService;
            _dbContext = dbContext;
            _logger = logger;
        }

        // ==================== 接口1：绑定产品到主会话 ====================

        /// <summary>
        /// 绑定产品到主会话（场景1：扫码枪/MES调用）
        /// </summary>
        /// <remarks>
        /// 示例请求：
        ///
        ///     POST /api/products/bind-to-session
        ///     {
        ///       "sessionId": "abc123",
        ///       "productTypeId": 1,
        ///       "productCode": "BATCH-2024-001",
        ///       "attributes": {
        ///         "batch_no": "2024-001",
        ///         "model": "Model-A"
        ///       },
        ///       "overrideStrategy": "Reject",
        ///       "finishedSessionStrategy": "Reject"
        ///     }
        /// </remarks>
        [HttpPost("bind-to-session")]
        [ProducesResponseType(typeof(ApiResponse<BindProductResult>), 200)]
        [ProducesResponseType(typeof(ApiResponse), 400)]
        [ProducesResponseType(typeof(ApiResponse), 409)]
        [ProducesResponseType(typeof(ApiResponse), 500)]
        public async Task<IActionResult> BindProductToSession(
            [FromBody] BindProductToSessionRequest request)
        {
            // ==================== 参数校验 ====================
            if (!ModelState.IsValid)
            {
                var errors = ModelState.Values
                    .SelectMany(v => v.Errors)
                    .Select(e => e.ErrorMessage)
                    .FirstOrDefault();

                return BadRequest(ApiResponse.Fail(
                    errors ?? "请求参数不合法",
                    ErrorCodes.InvalidParameter));
            }

            _logger.LogInformation(
                "【API-绑定会话】SessionId={SessionId}, ProductCode={Code}, " +
                "OverrideStrategy={Override}, FinishedStrategy={Finished}",
                request.SessionId, request.ProductCode,
                request.OverrideStrategy, request.FinishedSessionStrategy);

            try
            {
                // ==================== 查询会话 ====================
                var session = await _dbContext.ProductionCycleSessions
                    .FirstOrDefaultAsync(s => s.SessionId == request.SessionId);

                if (session == null)
                {
                    return NotFound(ApiResponse.Fail(
                        $"会话 {request.SessionId} 不存在",
                        ErrorCodes.SessionNotFound));
                }

                // ==================== 校验会话状态 ====================
                if (session.Status != "Running")
                {
                    if (request.FinishedSessionStrategy == "Reject")
                    {
                        return Conflict(ApiResponse.Fail(
                            $"会话 {request.SessionId} 状态为 {session.Status}，" +
                            $"不允许绑定产品（如需补绑，请设置 finishedSessionStrategy=Allow）",
                            ErrorCodes.SessionFinished));
                    }

                    _logger.LogWarning(
                        "【API-绑定会话】会话已结束（{Status}），" +
                        "FinishedSessionStrategy=Allow，允许补绑，SessionId={SessionId}",
                        session.Status, request.SessionId);
                }

                // ==================== 校验重复绑定 ====================
                if (session.ProductId.HasValue)
                {
                    if (request.OverrideStrategy == "Reject")
                    {
                        return Conflict(ApiResponse.Fail(
                            $"会话 {request.SessionId} 已绑定产品 {session.ProductId}，" +
                            $"不允许覆盖（如需覆盖，请设置 overrideStrategy=Override）",
                            ErrorCodes.SessionHasProduct));
                    }

                    _logger.LogWarning(
                        "【API-绑定会话】会话已绑定产品 {OldProductId}，" +
                        "OverrideStrategy=Override，将覆盖为新产品，SessionId={SessionId}",
                        session.ProductId, request.SessionId);
                }

                // ==================== 创建或获取产品 ====================
                var product = await _productService.CreateOrGetByCodeAsync(
                    productTypeId: request.ProductTypeId,
                    productCode: request.ProductCode,
                    attributes: request.Attributes ?? new Dictionary<string, string>());

                bool isNewProduct = product.CreatedAt >= DateTime.UtcNow.AddSeconds(-5);
                string action = isNewProduct ? "Created" : "Existing";

                if (session.ProductId.HasValue && request.OverrideStrategy == "Override")
                {
                    action = "Overridden";
                }

                // ==================== 执行绑定 ====================
                var success = await _bindingService.BindProductToSessionAsync(
                    request.SessionId,
                    product.Id,
                    source: "API-ScanGun");

                if (!success)
                {
                    return StatusCode(500, ApiResponse.Fail(
                        "绑定操作失败，请重试",
                        ErrorCodes.InternalError));
                }

                _logger.LogInformation(
                    "【API-绑定会话-成功】SessionId={SessionId}, ProductId={ProductId}, " +
                    "ProductCode={Code}, Action={Action}",
                    request.SessionId, product.Id, product.ProductCode, action);

                return Ok(ApiResponse<BindProductResult>.Ok(
                    new BindProductResult
                    {
                        ProductId = product.Id,
                        ProductCode = product.ProductCode ?? "",
                        SessionId = request.SessionId,
                        Action = action
                    },
                    $"产品 {request.ProductCode} 已成功绑定到会话 {request.SessionId}"));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "【API-绑定会话-异常】SessionId={SessionId}, ProductCode={Code}",
                    request.SessionId, request.ProductCode);

                return StatusCode(500, ApiResponse.Fail(
                    $"服务器内部错误：{ex.Message}",
                    ErrorCodes.InternalError));
            }
        }

        // ==================== 接口2：绑定产品到 RecordingWindow ====================

        /// <summary>
        /// 绑定产品到 RecordingWindow（EventSnapshot）
        /// </summary>
        [HttpPost("bind-to-recording-window")]
        [ProducesResponseType(typeof(ApiResponse<BindProductResult>), 200)]
        [ProducesResponseType(typeof(ApiResponse), 400)]
        [ProducesResponseType(typeof(ApiResponse), 404)]
        [ProducesResponseType(typeof(ApiResponse), 409)]
        [ProducesResponseType(typeof(ApiResponse), 500)]
        public async Task<IActionResult> BindProductToRecordingWindow(
            [FromBody] BindProductToWindowRequest request)
        {
            // ==================== 参数校验 ====================
            if (!ModelState.IsValid)
            {
                var errors = ModelState.Values
                    .SelectMany(v => v.Errors)
                    .Select(e => e.ErrorMessage)
                    .FirstOrDefault();

                return BadRequest(ApiResponse.Fail(
                    errors ?? "请求参数不合法",
                    ErrorCodes.InvalidParameter));
            }

            _logger.LogInformation(
                "【API-绑定快照】SnapshotId={SnapshotId}, ProductCode={Code}",
                request.SnapshotId, request.ProductCode);

            try
            {
                // ==================== 查询快照 ====================
                var snapshot = await _dbContext.EventSnapshots
                    .FirstOrDefaultAsync(e => e.Id == request.SnapshotId);

                if (snapshot == null)
                {
                    return NotFound(ApiResponse.Fail(
                        $"RecordingWindow {request.SnapshotId} 不存在",
                        ErrorCodes.SnapshotNotFound));
                }

                // ==================== 校验重复绑定 ====================
                if (snapshot.ProductId.HasValue)
                {
                    if (request.OverrideStrategy == "Reject")
                    {
                        return Conflict(ApiResponse.Fail(
                            $"RecordingWindow {request.SnapshotId} 已绑定产品 {snapshot.ProductId}，" +
                            $"如需覆盖请设置 overrideStrategy=Override",
                            ErrorCodes.SessionHasProduct));
                    }

                    _logger.LogWarning(
                        "【API-绑定快照】快照已绑定产品 {OldProductId}，" +
                        "OverrideStrategy=Override，将覆盖，SnapshotId={Id}",
                        snapshot.ProductId, request.SnapshotId);
                }

                // ==================== 创建或获取产品 ====================
                var product = await _productService.CreateOrGetByCodeAsync(
                    productTypeId: request.ProductTypeId,
                    productCode: request.ProductCode,
                    attributes: request.Attributes ?? new Dictionary<string, string>());

                // ==================== 执行绑定 ====================
                var success = await _bindingService.BindProductToRecordingWindowAsync(
                    request.SnapshotId,
                    product.Id,
                    source: "API-External");

                if (!success)
                {
                    return StatusCode(500, ApiResponse.Fail(
                        "绑定操作失败，请重试",
                        ErrorCodes.InternalError));
                }

                _logger.LogInformation(
                    "【API-绑定快照-成功】SnapshotId={SnapshotId}, ProductId={ProductId}",
                    request.SnapshotId, product.Id);

                return Ok(ApiResponse<BindProductResult>.Ok(
                    new BindProductResult
                    {
                        ProductId = product.Id,
                        ProductCode = product.ProductCode ?? "",
                        SessionId = snapshot.SessionId,
                        Action = "Bound"
                    },
                    $"产品 {request.ProductCode} 已成功绑定到 RecordingWindow {request.SnapshotId}"));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "【API-绑定快照-异常】SnapshotId={SnapshotId}",
                    request.SnapshotId);

                return StatusCode(500, ApiResponse.Fail(
                    $"服务器内部错误：{ex.Message}",
                    ErrorCodes.InternalError));
            }
        }

        // ==================== 接口3：查询产品信息 ====================

        /// <summary>
        /// 根据产品编码查询产品详情
        /// </summary>
        [HttpGet("{productCode}")]
        [ProducesResponseType(typeof(ApiResponse<ProductDetailResult>), 200)]
        [ProducesResponseType(typeof(ApiResponse), 404)]
        [ProducesResponseType(typeof(ApiResponse), 500)]
        public async Task<IActionResult> GetProductByCode(
            [FromRoute] string productCode)
        {
            // ==================== 参数校验 ====================
            if (string.IsNullOrWhiteSpace(productCode))
            {
                return BadRequest(ApiResponse.Fail(
                    "productCode 不能为空",
                    ErrorCodes.InvalidParameter));
            }

            _logger.LogDebug("【API-查询产品】ProductCode={Code}", productCode);

            try
            {
                // ==================== 查询产品 ====================
                var product = await _productService.GetByCodeAsync(productCode);

                if (product == null)
                {
                    return NotFound(ApiResponse.Fail(
                        $"产品 {productCode} 不存在",
                        ErrorCodes.ProductNotFound));
                }

                // ==================== 查询属性 ====================
                var attributes = await _productService.GetAttributesAsync(product.Id);

                // ==================== 查询产品类型名称 ====================
                var productTypeName = product.ProductType?.Name ?? "";

                return Ok(ApiResponse<ProductDetailResult>.Ok(
                    new ProductDetailResult
                    {
                        Id = product.Id,
                        ProductCode = product.ProductCode ?? "",
                        Status = product.Status,
                        StartTime = product.StartTime,
                        EndTime = product.EndTime,
                        CreatedAt = product.CreatedAt,
                        ProductTypeName = productTypeName,
                        Attributes = attributes
                    }));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "【API-查询产品-异常】ProductCode={Code}", productCode);

                return StatusCode(500, ApiResponse.Fail(
                    $"服务器内部错误：{ex.Message}",
                    ErrorCodes.InternalError));
            }
        }

        // ==================== 接口4：查询产品列表（按属性搜索） ====================

        /// <summary>
        /// 根据属性组合查询产品列表
        /// </summary>
        [HttpPost("search")]
        [ProducesResponseType(typeof(ApiResponse<List<ProductDetailResult>>), 200)]
        [ProducesResponseType(typeof(ApiResponse), 400)]
        [ProducesResponseType(typeof(ApiResponse), 500)]
        public async Task<IActionResult> SearchProducts(
            [FromBody] SearchProductsRequest request)
        {
            if (request.Criteria == null || !request.Criteria.Any())
            {
                return BadRequest(ApiResponse.Fail(
                    "查询条件不能为空",
                    ErrorCodes.InvalidParameter));
            }

            try
            {
                var products = await _productService.FindByAttributesAsync(
                    request.Criteria,
                    request.ProductTypeId);

                var results = new List<ProductDetailResult>();

                foreach (var product in products)
                {
                    var attributes = await _productService.GetAttributesAsync(product.Id);
                    results.Add(new ProductDetailResult
                    {
                        Id = product.Id,
                        ProductCode = product.ProductCode ?? "",
                        Status = product.Status,
                        StartTime = product.StartTime,
                        EndTime = product.EndTime,
                        CreatedAt = product.CreatedAt,
                        ProductTypeName = product.ProductType?.Name ?? "",
                        Attributes = attributes
                    });
                }

                return Ok(ApiResponse<List<ProductDetailResult>>.Ok(
                    results,
                    $"共找到 {results.Count} 条产品记录"));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "【API-搜索产品-异常】");

                return StatusCode(500, ApiResponse.Fail(
                    $"服务器内部错误：{ex.Message}",
                    ErrorCodes.InternalError));
            }
        }
    }

    // ==================== 搜索请求模型（放在同文件底部） ====================

    public class SearchProductsRequest
    {
        /// <summary>查询条件（key=属性Key, value=属性值）</summary>
        public Dictionary<string, string> Criteria { get; set; } = new();

        /// <summary>限定产品类型（可选）</summary>
        public long? ProductTypeId { get; set; }
    }
}