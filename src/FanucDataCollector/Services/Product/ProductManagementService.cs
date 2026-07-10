using FanucDataCollector.Data;
using FanucDataCollector.Data.Entities;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using static FanucDataCollector.Services.Product.IProductManagementService;

namespace FanucDataCollector.Services.Product
{
    public class ProductManagementService : IProductManagementService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<ProductManagementService> _logger;

        public ProductManagementService(
            IServiceScopeFactory scopeFactory,
            ILogger<ProductManagementService> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        /// <summary>
        /// 创建产品（支持动态属性）
        /// </summary>
        public async Task<Data.Entities.Product> CreateProductAsync(
            long productTypeId,
            string? productCode,
            Dictionary<string, string> attributes,
            CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();

            // 验证产品类型是否存在
            var productType = await dbContext.ProductTypes
                .Include(pt => pt.AttributeDefinitions)
                .FirstOrDefaultAsync(pt => pt.Id == productTypeId, ct);

            if (productType == null)
            {
                throw new ArgumentException($"产品类型不存在: {productTypeId}");
            }

            // 生成产品编码（如果未提供）
            if (string.IsNullOrEmpty(productCode))
            {
                productCode = GenerateProductCode(productType.Name);
            }

            // 创建产品实体
            var product = new Data.Entities.Product
            {
                ProductTypeId = productTypeId,
                ProductCode = productCode,
                Status = ProductStatus.Created,
                StartTime = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow
            };

            await dbContext.Products.AddAsync(product, ct);
            await dbContext.SaveChangesAsync(ct);

            _logger.LogInformation("【产品创建】ProductId={ProductId}, ProductCode={ProductCode}, ProductType={ProductType}",
                product.Id, productCode, productType.Name);

            // 保存属性
            if (attributes.Any())
            {
                await SetAttributesAsync(product.Id, attributes, ct);
            }

            return product;
        }

        /// <summary>
        /// 幂等创建：如果 productCode 已存在则返回现有产品
        /// </summary>
        public async Task<Data.Entities.Product> CreateOrGetByCodeAsync(
            long productTypeId,
            string productCode,
            Dictionary<string, string> attributes,
            CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();

            // 查询是否已存在
            var existing = await dbContext.Products
                .FirstOrDefaultAsync(p => p.ProductCode == productCode, ct);

            if (existing != null)
            {
                _logger.LogInformation("【产品已存在】ProductId={ProductId}, ProductCode={ProductCode}, 直接返回",
                    existing.Id, productCode);
                return existing;
            }

            // 不存在则创建
            return await CreateProductAsync(productTypeId, productCode, attributes, ct);
        }

        /// <summary>
        /// 根据产品编码查询产品
        /// </summary>
        public async Task<Data.Entities.Product?> GetByCodeAsync(string productCode, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();

            return await dbContext.Products
                .Include(p => p.AttributeValues)
                    .ThenInclude(av => av.AttributeDefinition)
                .FirstOrDefaultAsync(p => p.ProductCode == productCode, ct);
        }

        /// <summary>
        /// 根据ID查询产品（包含属性）
        /// </summary>
        public async Task<Data.Entities.Product?> GetByIdAsync(long productId, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();

            return await dbContext.Products
                .Include(p => p.ProductType)
                .Include(p => p.AttributeValues)
                    .ThenInclude(av => av.AttributeDefinition)
                .FirstOrDefaultAsync(p => p.Id == productId, ct);
        }

        /// <summary>
        /// 更新产品状态
        /// </summary>
        public async Task<bool> UpdateStatusAsync(long productId, string status, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();

            var product = await dbContext.Products.FindAsync(new object[] { productId }, ct);
            if (product == null)
            {
                _logger.LogWarning("更新产品状态失败：ProductId={ProductId} 不存在", productId);
                return false;
            }

            product.Status = status;
            await dbContext.SaveChangesAsync(ct);

            _logger.LogInformation("【产品状态更新】ProductId={ProductId}, Status={Status}", productId, status);
            return true;
        }

        /// <summary>
        /// 完成产品（设置结束时间和状态）
        /// </summary>
        public async Task<bool> FinishProductAsync(long productId, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();

            var product = await dbContext.Products.FindAsync(new object[] { productId }, ct);
            if (product == null)
            {
                return false;
            }

            product.Status = ProductStatus.Finished;
            product.EndTime = DateTime.UtcNow;
            await dbContext.SaveChangesAsync(ct);

            _logger.LogInformation("【产品完成】ProductId={ProductId}, Duration={Duration}",
                productId, product.EndTime - product.StartTime);

            return true;
        }

        /// <summary>
        /// 获取产品所有属性（返回字典）
        /// </summary>
        public async Task<Dictionary<string, string>> GetAttributesAsync(long productId, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();

            var attributes = await dbContext.ProductAttributeValues
                .Include(av => av.AttributeDefinition)
                .Where(av => av.ProductId == productId)
                .ToDictionaryAsync(
                    av => av.AttributeDefinition.AttributeKey,
                    av => av.AttributeValue ?? "",
                    ct);

            return attributes;
        }

        /// <summary>
        /// 批量设置产品属性（自动创建/更新）
        /// </summary>
        public async Task SetAttributesAsync(long productId, Dictionary<string, string> attributes, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();

            // 查询产品及其类型的属性定义
            var product = await dbContext.Products
                .Include(p => p.ProductType)
                    .ThenInclude(pt => pt.AttributeDefinitions)
                .Include(p => p.AttributeValues)
                .FirstOrDefaultAsync(p => p.Id == productId, ct);

            if (product == null)
            {
                throw new ArgumentException($"产品不存在: {productId}");
            }

            // 遍历传入的属性
            foreach (var kvp in attributes)
            {
                var attributeKey = kvp.Key;
                var attributeValue = kvp.Value;

                // 查找属性定义
                var definition = product.ProductType.AttributeDefinitions
                    .FirstOrDefault(d => d.AttributeKey == attributeKey);

                if (definition == null)
                {
                    _logger.LogWarning("属性定义不存在，跳过: {Key}", attributeKey);
                    continue;
                }

                // 查找现有属性值
                var existingValue = product.AttributeValues
                    .FirstOrDefault(av => av.AttributeDefinitionId == definition.Id);

                if (existingValue != null)
                {
                    // 更新
                    existingValue.AttributeValue = attributeValue;
                }
                else
                {
                    // 创建
                    var newValue = new ProductAttributeValue
                    {
                        ProductId = productId,
                        AttributeDefinitionId = definition.Id,
                        AttributeValue = attributeValue,
                        CreatedAt = DateTime.UtcNow
                    };
                    await dbContext.ProductAttributeValues.AddAsync(newValue, ct);
                }
            }

            await dbContext.SaveChangesAsync(ct);

            _logger.LogInformation("【产品属性保存】ProductId={ProductId}, AttributeCount={Count}",
                productId, attributes.Count);
        }

        /// <summary>
        /// 生成产品编码（默认策略：时间戳）
        /// </summary>
        private string GenerateProductCode(string productTypeName)
        {
            return $"{productTypeName}-{DateTime.Now:yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
        }


        /// <summary>
        /// 根据属性组合查询产品（精确匹配）
        /// </summary>
        public async Task<List<Data.Entities.Product>> FindByAttributesAsync(
            Dictionary<string, string> criteria,
            long? productTypeId = null,
            CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<DeviceCollectionDbContext>();

            if (!criteria.Any())
            {
                _logger.LogWarning("查询条件为空");
                return new List<Data.Entities.Product>();
            }

            // 第一步：查询所有产品的属性值
            var query = dbContext.Products
                .Include(p => p.AttributeValues)
                    .ThenInclude(av => av.AttributeDefinition)
                .Include(p => p.ProductType)
                .AsQueryable();

            // 如果指定了产品类型，先过滤
            if (productTypeId.HasValue)
            {
                query = query.Where(p => p.ProductTypeId == productTypeId.Value);
            }

            var allProducts = await query.ToListAsync(ct);

            // 第二步：在内存中进行属性匹配（因为 EAV 模式难以在 SQL 中高效查询）
            var matchedProducts = allProducts.Where(product =>
            {
                // 检查所有查询条件是否都匹配
                foreach (var criterion in criteria)
                {
                    var attributeValue = product.AttributeValues
                        .FirstOrDefault(av => av.AttributeDefinition.AttributeKey == criterion.Key);

                    // 如果该属性不存在或值不匹配，排除该产品
                    if (attributeValue == null || attributeValue.AttributeValue != criterion.Value)
                    {
                        return false;
                    }
                }
                return true;
            }).ToList();

            _logger.LogInformation("【产品查询】查询条件={Criteria}, 匹配结果={Count}个",
                System.Text.Json.JsonSerializer.Serialize(criteria), matchedProducts.Count);

            return matchedProducts;
        }

        /// <summary>
        /// 根据属性组合查询单个产品（带策略）
        /// </summary>
        public async Task<Data.Entities.Product?> FindSingleByAttributesAsync(
            Dictionary<string, string> criteria,
            long? productTypeId = null,
            string matchStrategy = "Latest",
            CancellationToken ct = default)
        {
            var products = await FindByAttributesAsync(criteria, productTypeId, ct);

            if (!products.Any())
            {
                _logger.LogWarning("【产品查询】未找到匹配的产品，查询条件={Criteria}",
                    System.Text.Json.JsonSerializer.Serialize(criteria));
                return null;
            }

            if (products.Count == 1)
            {
                _logger.LogInformation("【产品查询】找到唯一匹配产品，ProductId={ProductId}, ProductCode={Code}",
                    products[0].Id, products[0].ProductCode);
                return products[0];
            }

            // 多个匹配时，按策略处理
            switch (matchStrategy.ToUpper())
            {
                case "FIRST":
                    _logger.LogWarning("【产品查询】找到{Count}个匹配产品，采用策略=First，选择ProductId={ProductId}",
                        products.Count, products[0].Id);
                    return products[0];

                case "LATEST":
                    var latest = products.OrderByDescending(p => p.CreatedAt).First();
                    _logger.LogWarning("【产品查询】找到{Count}个匹配产品，采用策略=Latest，选择ProductId={ProductId}（创建时间={CreatedAt}）",
                        products.Count, latest.Id, latest.CreatedAt);
                    return latest;

                case "ERROR":
                    _logger.LogError("【产品查询】找到{Count}个匹配产品，策略=Error，无法确定唯一产品",
                        products.Count);
                    throw new InvalidOperationException($"找到 {products.Count} 个匹配产品，无法确定唯一产品");

                default:
                    _logger.LogWarning("未知的匹配策略: {Strategy}，使用默认策略=Latest", matchStrategy);
                    return products.OrderByDescending(p => p.CreatedAt).First();
            }
        }
    }
}
