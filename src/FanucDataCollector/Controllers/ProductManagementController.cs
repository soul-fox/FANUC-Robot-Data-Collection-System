using FanucDataCollector.Controllers.Models;
using FanucDataCollector.Data;
using FanucDataCollector.Data.Entities;
using FanucDataCollector.Services.Product;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FanucDataCollector.Controllers
{
    /// <summary>
    /// 产品管理 API（Web 界面调用）
    /// 说明：产品类型/属性配置接口也放在此控制器（绝对路由 /api/config/...），
    /// 以补齐前端所需且不影响其他控制器文件。
    /// </summary>
    [ApiController]
    [Route("api/products")]
    [Produces("application/json")]
    public class ProductManagementController : ControllerBase
    {
        private readonly IProductManagementService _productService;
        private readonly DeviceCollectionDbContext _dbContext;
        private readonly ILogger<ProductManagementController> _logger;

        public ProductManagementController(
            IProductManagementService productService,
            DeviceCollectionDbContext dbContext,
            ILogger<ProductManagementController> logger)
        {
            _productService = productService;
            _dbContext = dbContext;
            _logger = logger;
        }

        // ==================== 产品 CRUD（对齐前端 /api/products） ====================

        /// <summary>
        /// 搜索产品列表（前端 GET /products）
        /// Data 直接返回产品数组，与前端 res.data.data 用法一致
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> SearchProducts(
            [FromQuery] string? productCode = null,
            [FromQuery] long? typeId = null,
            [FromQuery] string? status = null,
            [FromQuery] int limit = 100,
            [FromQuery] int offset = 0)
        {
            try
            {
                if (limit <= 0) limit = 100;
                if (limit > 500) limit = 500;
                if (offset < 0) offset = 0;

                var query = _dbContext.Products.AsQueryable();

                if (!string.IsNullOrWhiteSpace(productCode))
                {
                    query = query.Where(p => p.ProductCode != null && p.ProductCode.Contains(productCode));
                }

                if (typeId.HasValue)
                {
                    query = query.Where(p => p.ProductTypeId == typeId.Value);
                }

                if (!string.IsNullOrWhiteSpace(status))
                {
                    query = query.Where(p => p.Status == status);
                }

                var totalCount = await query.CountAsync();

                var products = await query
                    .OrderByDescending(p => p.CreatedAt)
                    .Skip(offset)
                    .Take(limit)
                    .Select(p => new
                    {
                        p.Id,
                        p.ProductTypeId,
                        p.ProductCode,
                        p.Status,
                        p.StartTime,
                        p.EndTime,
                        p.CreatedAt
                    })
                    .ToListAsync();

                // 前端期望 data 为 Product[]；同时把总数放进 message 方便排查
                return Ok(ApiResponse<object>.Ok(
                    products,
                    $"查询成功，返回 {products.Count} 条，共 {totalCount} 条"));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "查询产品失败");
                return StatusCode(500, ApiResponse.Fail(
                    "查询失败：" + ex.Message,
                    ErrorCodes.InternalError));
            }
        }

        /// <summary>
        /// 按 ID 获取产品详情（含属性，供编辑表单回填）
        /// </summary>
        [HttpGet("by-id/{id:long}")]
        public async Task<IActionResult> GetProductById(long id)
        {
            try
            {
                var product = await _productService.GetByIdAsync(id);
                if (product == null)
                {
                    return NotFound(ApiResponse.Fail(
                        "产品不存在",
                        ErrorCodes.ProductNotFound));
                }

                var attributes = await _productService.GetAttributesAsync(id);

                return Ok(ApiResponse<object>.Ok(new
                {
                    product.Id,
                    product.ProductTypeId,
                    product.ProductCode,
                    product.Status,
                    product.StartTime,
                    product.EndTime,
                    product.CreatedAt,
                    ProductTypeName = product.ProductType?.Name ?? "",
                    Attributes = attributes
                }));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "获取产品详情失败, Id={Id}", id);
                return StatusCode(500, ApiResponse.Fail(
                    "获取产品详情失败：" + ex.Message,
                    ErrorCodes.InternalError));
            }
        }

        /// <summary>
        /// 创建产品（前端 POST /products）
        /// </summary>
        [HttpPost]
        public async Task<IActionResult> CreateProduct([FromBody] CreateProductRequest request)
        {
            try
            {
                if (request == null || request.ProductTypeId <= 0)
                {
                    return BadRequest(ApiResponse.Fail(
                        "产品类型ID不能为空",
                        ErrorCodes.InvalidParameter));
                }

                var productType = await _dbContext.ProductTypes.FindAsync(request.ProductTypeId);
                if (productType == null)
                {
                    return NotFound(ApiResponse.Fail(
                        "产品类型不存在",
                        ErrorCodes.ProductNotFound));
                }

                var product = await _productService.CreateProductAsync(
                    request.ProductTypeId,
                    request.ProductCode,
                    request.Attributes ?? new Dictionary<string, string>());

                _logger.LogInformation("产品创建成功: ID={ProductId}, Code={ProductCode}",
                    product.Id, product.ProductCode);

                return Ok(ApiResponse<object>.Ok(new
                {
                    product.Id,
                    product.ProductTypeId,
                    product.ProductCode,
                    product.Status,
                    product.StartTime,
                    product.EndTime,
                    product.CreatedAt
                }, "产品创建成功"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "创建产品失败");
                return StatusCode(500, ApiResponse.Fail(
                    "创建失败：" + ex.Message,
                    ErrorCodes.InternalError));
            }
        }

        /// <summary>
        /// 更新产品信息（编码 / 类型 / 属性）
        /// </summary>
        [HttpPut("{id:long}")]
        public async Task<IActionResult> UpdateProduct(long id, [FromBody] UpdateProductRequest request)
        {
            try
            {
                if (request == null)
                {
                    return BadRequest(ApiResponse.Fail(
                        "请求体不能为空",
                        ErrorCodes.InvalidParameter));
                }

                var product = await _dbContext.Products.FindAsync(id);
                if (product == null)
                {
                    return NotFound(ApiResponse.Fail(
                        "产品不存在",
                        ErrorCodes.ProductNotFound));
                }

                // 产品编码
                if (request.ProductCode != null)
                {
                    var newCode = request.ProductCode.Trim();
                    if (string.IsNullOrWhiteSpace(newCode))
                    {
                        return BadRequest(ApiResponse.Fail(
                            "产品编码不能为空",
                            ErrorCodes.InvalidParameter));
                    }

                    var codeTaken = await _dbContext.Products.AnyAsync(p =>
                        p.Id != id && p.ProductCode == newCode);
                    if (codeTaken)
                    {
                        return BadRequest(ApiResponse.Fail(
                            $"产品编码 '{newCode}' 已存在",
                            ErrorCodes.DuplicateProduct));
                    }

                    product.ProductCode = newCode;
                }

                // 产品类型
                var typeChanged = false;
                if (request.ProductTypeId.HasValue && request.ProductTypeId.Value > 0
                    && request.ProductTypeId.Value != product.ProductTypeId)
                {
                    var productType = await _dbContext.ProductTypes.FindAsync(request.ProductTypeId.Value);
                    if (productType == null)
                    {
                        return NotFound(ApiResponse.Fail(
                            "产品类型不存在",
                            ErrorCodes.ProductNotFound));
                    }

                    // 切换类型时清除旧属性值（定义归属原类型）
                    var oldValues = await _dbContext.ProductAttributeValues
                        .Where(v => v.ProductId == id)
                        .ToListAsync();
                    if (oldValues.Count > 0)
                    {
                        _dbContext.ProductAttributeValues.RemoveRange(oldValues);
                    }

                    product.ProductTypeId = request.ProductTypeId.Value;
                    typeChanged = true;
                }

                await _dbContext.SaveChangesAsync();

                // 更新属性（类型切换后按新类型写入）
                if (request.Attributes != null)
                {
                    await _productService.SetAttributesAsync(id, request.Attributes);
                }
                else if (typeChanged)
                {
                    // 已在上面清空旧属性
                }

                _logger.LogInformation("产品信息已更新: ID={ProductId}, Code={ProductCode}, TypeId={TypeId}",
                    id, product.ProductCode, product.ProductTypeId);

                return Ok(ApiResponse<object>.Ok(new
                {
                    product.Id,
                    product.ProductTypeId,
                    product.ProductCode,
                    product.Status,
                    product.StartTime,
                    product.EndTime,
                    product.CreatedAt
                }, "产品更新成功"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "更新产品失败, Id={Id}", id);
                return StatusCode(500, ApiResponse.Fail(
                    "更新失败：" + ex.Message,
                    ErrorCodes.InternalError));
            }
        }

        /// <summary>
        /// 更新产品状态（前端 PUT /products/{id}/status）
        /// </summary>
        [HttpPut("{id:long}/status")]
        public async Task<IActionResult> UpdateProductStatus(
            long id,
            [FromBody] UpdateProductStatusRequest request)
        {
            try
            {
                if (request == null || string.IsNullOrWhiteSpace(request.Status))
                {
                    return BadRequest(ApiResponse.Fail(
                        "状态不能为空",
                        ErrorCodes.InvalidParameter));
                }

                var product = await _dbContext.Products.FindAsync(id);
                if (product == null)
                {
                    return NotFound(ApiResponse.Fail(
                        "产品不存在",
                        ErrorCodes.ProductNotFound));
                }

                var oldStatus = product.Status;
                product.Status = request.Status;

                if (request.Status == ProductStatus.Running && !product.StartTime.HasValue)
                {
                    product.StartTime = DateTime.UtcNow;
                }

                if ((request.Status == ProductStatus.Finished || request.Status == ProductStatus.Aborted)
                    && !product.EndTime.HasValue)
                {
                    product.EndTime = DateTime.UtcNow;
                }

                _dbContext.Products.Update(product);
                await _dbContext.SaveChangesAsync();

                _logger.LogInformation("产品状态已更新: ID={ProductId}, {OldStatus} -> {NewStatus}",
                    id, oldStatus, request.Status);

                return Ok(ApiResponse.Ok("产品状态已更新"));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "更新产品状态失败");
                return StatusCode(500, ApiResponse.Fail(
                    "更新失败：" + ex.Message,
                    ErrorCodes.InternalError));
            }
        }

        /// <summary>
        /// 删除产品（前端 DELETE /products/{id}）
        /// </summary>
        [HttpDelete("{id:long}")]
        public async Task<IActionResult> DeleteProduct(long id)
        {
            try
            {
                var product = await _dbContext.Products.FindAsync(id);
                if (product == null)
                {
                    return NotFound(ApiResponse.Fail(
                        "产品不存在",
                        ErrorCodes.ProductNotFound));
                }

                var attributes = await _dbContext.ProductAttributeValues
                    .Where(a => a.ProductId == id)
                    .ToListAsync();

                if (attributes.Count > 0)
                {
                    _dbContext.ProductAttributeValues.RemoveRange(attributes);
                }

                _dbContext.Products.Remove(product);
                await _dbContext.SaveChangesAsync();

                _logger.LogInformation("产品已删除: ID={ProductId}", id);

                return Ok(ApiResponse.Ok("产品已删除"));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "删除产品失败");
                return StatusCode(500, ApiResponse.Fail(
                    "删除失败：" + ex.Message,
                    ErrorCodes.InternalError));
            }
        }

        // ==================== 产品类型 / 属性（对齐前端 /api/config/...） ====================

        /// <summary>获取全部产品类型</summary>
        [HttpGet("/api/config/product-types")]
        public async Task<IActionResult> GetProductTypes()
        {
            try
            {
                var types = await _dbContext.ProductTypes
                    .OrderBy(t => t.Id)
                    .Select(t => new
                    {
                        t.Id,
                        t.Name,
                        t.Description,
                        t.LineName,
                        t.CreatedAt
                    })
                    .ToListAsync();

                return Ok(ApiResponse<object>.Ok(types, $"获取成功，共 {types.Count} 个产品类型"));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "获取产品类型失败");
                return StatusCode(500, ApiResponse.Fail(
                    "获取产品类型失败：" + ex.Message,
                    ErrorCodes.InternalError));
            }
        }

        /// <summary>创建产品类型</summary>
        [HttpPost("/api/config/product-types")]
        public async Task<IActionResult> CreateProductType([FromBody] CreateProductTypeRequest request)
        {
            try
            {
                if (request == null || string.IsNullOrWhiteSpace(request.Name))
                {
                    return BadRequest(ApiResponse.Fail(
                        "产品类型名称不能为空",
                        ErrorCodes.InvalidParameter));
                }

                var entity = new ProductType
                {
                    Name = request.Name.Trim(),
                    Description = request.Description,
                    LineName = request.LineName,
                    CreatedAt = DateTime.UtcNow
                };

                _dbContext.ProductTypes.Add(entity);
                await _dbContext.SaveChangesAsync();

                return Ok(ApiResponse<object>.Ok(new
                {
                    entity.Id,
                    entity.Name,
                    entity.Description,
                    entity.LineName,
                    entity.CreatedAt
                }, "产品类型创建成功"));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "创建产品类型失败");
                return StatusCode(500, ApiResponse.Fail(
                    "创建产品类型失败：" + ex.Message,
                    ErrorCodes.InternalError));
            }
        }

        /// <summary>更新产品类型</summary>
        [HttpPut("/api/config/product-types/{id:long}")]
        public async Task<IActionResult> UpdateProductType(long id, [FromBody] CreateProductTypeRequest request)
        {
            try
            {
                var entity = await _dbContext.ProductTypes.FindAsync(id);
                if (entity == null)
                {
                    return NotFound(ApiResponse.Fail("产品类型不存在", ErrorCodes.ProductNotFound));
                }

                if (request == null || string.IsNullOrWhiteSpace(request.Name))
                {
                    return BadRequest(ApiResponse.Fail(
                        "产品类型名称不能为空",
                        ErrorCodes.InvalidParameter));
                }

                entity.Name = request.Name.Trim();
                entity.Description = request.Description;
                entity.LineName = request.LineName;

                await _dbContext.SaveChangesAsync();
                return Ok(ApiResponse.Ok("产品类型已更新"));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "更新产品类型失败, Id={Id}", id);
                return StatusCode(500, ApiResponse.Fail(
                    "更新产品类型失败：" + ex.Message,
                    ErrorCodes.InternalError));
            }
        }

        /// <summary>删除产品类型</summary>
        [HttpDelete("/api/config/product-types/{id:long}")]
        public async Task<IActionResult> DeleteProductType(long id)
        {
            try
            {
                var entity = await _dbContext.ProductTypes.FindAsync(id);
                if (entity == null)
                {
                    return NotFound(ApiResponse.Fail("产品类型不存在", ErrorCodes.ProductNotFound));
                }

                var hasProducts = await _dbContext.Products.AnyAsync(p => p.ProductTypeId == id);
                if (hasProducts)
                {
                    return BadRequest(ApiResponse.Fail(
                        "该产品类型下仍有产品，无法删除",
                        ErrorCodes.InvalidParameter));
                }

                var defs = await _dbContext.ProductAttributeDefinitions
                    .Where(a => a.ProductTypeId == id)
                    .ToListAsync();
                if (defs.Count > 0)
                {
                    _dbContext.ProductAttributeDefinitions.RemoveRange(defs);
                }

                _dbContext.ProductTypes.Remove(entity);
                await _dbContext.SaveChangesAsync();

                return Ok(ApiResponse.Ok("产品类型已删除"));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "删除产品类型失败, Id={Id}", id);
                return StatusCode(500, ApiResponse.Fail(
                    "删除产品类型失败：" + ex.Message,
                    ErrorCodes.InternalError));
            }
        }

        /// <summary>获取某产品类型的属性定义</summary>
        [HttpGet("/api/config/product-types/{productTypeId:long}/attributes")]
        public async Task<IActionResult> GetProductAttributes(long productTypeId)
        {
            try
            {
                var exists = await _dbContext.ProductTypes.AnyAsync(t => t.Id == productTypeId);
                if (!exists)
                {
                    return NotFound(ApiResponse.Fail("产品类型不存在", ErrorCodes.ProductNotFound));
                }

                var attrs = await _dbContext.ProductAttributeDefinitions
                    .Where(a => a.ProductTypeId == productTypeId)
                    .OrderBy(a => a.DisplayOrder)
                    .ThenBy(a => a.Id)
                    .Select(a => new
                    {
                        a.Id,
                        a.ProductTypeId,
                        a.AttributeKey,
                        a.AttributeName,
                        a.DataType,
                        a.IsRequired,
                        a.DisplayOrder,
                        a.CreatedAt
                    })
                    .ToListAsync();

                return Ok(ApiResponse<object>.Ok(attrs));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "获取产品属性定义失败, ProductTypeId={ProductTypeId}", productTypeId);
                return StatusCode(500, ApiResponse.Fail(
                    "获取属性失败：" + ex.Message,
                    ErrorCodes.InternalError));
            }
        }

        /// <summary>创建产品属性定义</summary>
        [HttpPost("/api/config/product-types/{productTypeId:long}/attributes")]
        public async Task<IActionResult> CreateProductAttribute(
            long productTypeId,
            [FromBody] CreateProductAttributeRequest request)
        {
            try
            {
                var productType = await _dbContext.ProductTypes.FindAsync(productTypeId);
                if (productType == null)
                {
                    return NotFound(ApiResponse.Fail("产品类型不存在", ErrorCodes.ProductNotFound));
                }

                if (request == null || string.IsNullOrWhiteSpace(request.AttributeKey))
                {
                    return BadRequest(ApiResponse.Fail(
                        "attributeKey 不能为空",
                        ErrorCodes.InvalidParameter));
                }

                var duplicated = await _dbContext.ProductAttributeDefinitions.AnyAsync(a =>
                    a.ProductTypeId == productTypeId && a.AttributeKey == request.AttributeKey);
                if (duplicated)
                {
                    return BadRequest(ApiResponse.Fail(
                        $"属性 Key '{request.AttributeKey}' 已存在",
                        ErrorCodes.InvalidParameter));
                }

                var entity = new ProductAttributeDefinition
                {
                    ProductTypeId = productTypeId,
                    AttributeKey = request.AttributeKey.Trim(),
                    AttributeName = string.IsNullOrWhiteSpace(request.AttributeName)
                        ? request.AttributeKey.Trim()
                        : request.AttributeName.Trim(),
                    DataType = string.IsNullOrWhiteSpace(request.DataType) ? "string" : request.DataType,
                    IsRequired = request.IsRequired,
                    DisplayOrder = request.DisplayOrder,
                    CreatedAt = DateTime.UtcNow
                };

                _dbContext.ProductAttributeDefinitions.Add(entity);
                await _dbContext.SaveChangesAsync();

                return Ok(ApiResponse<object>.Ok(new
                {
                    entity.Id,
                    entity.ProductTypeId,
                    entity.AttributeKey,
                    entity.AttributeName,
                    entity.DataType,
                    entity.IsRequired,
                    entity.DisplayOrder,
                    entity.CreatedAt
                }, "属性创建成功"));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "创建产品属性失败, ProductTypeId={ProductTypeId}", productTypeId);
                return StatusCode(500, ApiResponse.Fail(
                    "创建属性失败：" + ex.Message,
                    ErrorCodes.InternalError));
            }
        }

        /// <summary>更新属性定义</summary>
        [HttpPut("/api/config/attributes/{id:long}")]
        public async Task<IActionResult> UpdateProductAttribute(
            long id,
            [FromBody] CreateProductAttributeRequest request)
        {
            try
            {
                var entity = await _dbContext.ProductAttributeDefinitions.FindAsync(id);
                if (entity == null)
                {
                    return NotFound(ApiResponse.Fail("属性定义不存在", ErrorCodes.ProductNotFound));
                }

                if (request == null)
                {
                    return BadRequest(ApiResponse.Fail(
                        "请求体不能为空",
                        ErrorCodes.InvalidParameter));
                }

                if (!string.IsNullOrWhiteSpace(request.AttributeKey))
                {
                    entity.AttributeKey = request.AttributeKey.Trim();
                }

                if (!string.IsNullOrWhiteSpace(request.AttributeName))
                {
                    entity.AttributeName = request.AttributeName.Trim();
                }

                if (!string.IsNullOrWhiteSpace(request.DataType))
                {
                    entity.DataType = request.DataType;
                }

                entity.IsRequired = request.IsRequired;
                entity.DisplayOrder = request.DisplayOrder;

                await _dbContext.SaveChangesAsync();
                return Ok(ApiResponse.Ok("属性已更新"));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "更新产品属性失败, Id={Id}", id);
                return StatusCode(500, ApiResponse.Fail(
                    "更新属性失败：" + ex.Message,
                    ErrorCodes.InternalError));
            }
        }

        /// <summary>删除属性定义</summary>
        [HttpDelete("/api/config/attributes/{id:long}")]
        public async Task<IActionResult> DeleteProductAttribute(long id)
        {
            try
            {
                var entity = await _dbContext.ProductAttributeDefinitions.FindAsync(id);
                if (entity == null)
                {
                    return NotFound(ApiResponse.Fail("属性定义不存在", ErrorCodes.ProductNotFound));
                }

                var hasValues = await _dbContext.ProductAttributeValues
                    .AnyAsync(v => v.AttributeDefinitionId == id);
                if (hasValues)
                {
                    return BadRequest(ApiResponse.Fail(
                        "该属性已有产品取值，无法删除",
                        ErrorCodes.InvalidParameter));
                }

                _dbContext.ProductAttributeDefinitions.Remove(entity);
                await _dbContext.SaveChangesAsync();

                return Ok(ApiResponse.Ok("属性已删除"));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "删除产品属性失败, Id={Id}", id);
                return StatusCode(500, ApiResponse.Fail(
                    "删除属性失败：" + ex.Message,
                    ErrorCodes.InternalError));
            }
        }
    }

    // ==================== 请求模型 ====================

    public class CreateProductRequest
    {
        public long ProductTypeId { get; set; }
        public string? ProductCode { get; set; }
        public Dictionary<string, string>? Attributes { get; set; }
    }

    public class UpdateProductRequest
    {
        public string? ProductCode { get; set; }
        public long? ProductTypeId { get; set; }
        public Dictionary<string, string>? Attributes { get; set; }
    }

    public class UpdateProductStatusRequest
    {
        public string Status { get; set; } = string.Empty;
    }

    public class CreateProductTypeRequest
    {
        public string Name { get; set; } = string.Empty;
        public string? Description { get; set; }
        public string? LineName { get; set; }
    }

    public class CreateProductAttributeRequest
    {
        public string AttributeKey { get; set; } = string.Empty;
        public string? AttributeName { get; set; }
        public string? DataType { get; set; }
        public bool IsRequired { get; set; }
        public int DisplayOrder { get; set; }
    }
}
