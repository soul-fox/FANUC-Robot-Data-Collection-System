using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FanucDataCollector.Services.Product
{
    /// <summary>
    /// 产品管理服务接口
    /// </summary>
    public interface IProductManagementService
    {
        /// <summary>
        /// 创建产品（支持动态属性）
        /// </summary>
        /// <param name="productTypeId">产品类型ID</param>
        /// <param name="productCode">产品编码（可为空，自动生成）</param>
        /// <param name="attributes">产品属性字典（key=attributeKey, value=attributeValue）</param>
        /// <param name="ct">取消令牌</param>
        /// <returns>创建的产品实体</returns>
        Task<Data.Entities.Product> CreateProductAsync(
        long productTypeId,
        string? productCode,
        Dictionary<string, string> attributes,
        CancellationToken ct = default);

        /// <summary>
        /// 幂等创建：如果 productCode 已存在则返回现有产品，否则创建新产品
        /// </summary>
        Task<Data.Entities.Product> CreateOrGetByCodeAsync(
        long productTypeId,
        string productCode,
        Dictionary<string, string> attributes,
        CancellationToken ct = default);

        /// <summary>
        /// 根据产品编码查询产品
        /// </summary>
        Task<Data.Entities.Product?> GetByCodeAsync(string productCode, CancellationToken ct = default);

        /// <summary>
        /// 根据ID查询产品（包含属性）
        /// </summary>
        Task<Data.Entities.Product?> GetByIdAsync(long productId, CancellationToken ct = default);

        /// <summary>
        /// 更新产品状态
        /// </summary>
        Task<bool> UpdateStatusAsync(long productId, string status, CancellationToken ct = default);

        /// <summary>
        /// 完成产品（设置结束时间和状态）
        /// </summary>
        Task<bool> FinishProductAsync(long productId, CancellationToken ct = default);

        /// <summary>
        /// 获取产品所有属性（返回字典）
        /// </summary>
        Task<Dictionary<string, string>> GetAttributesAsync(long productId, CancellationToken ct = default);

        /// <summary>
        /// 批量设置产品属性（自动创建/更新）
        /// </summary>
        Task SetAttributesAsync(long productId, Dictionary<string, string> attributes, CancellationToken ct = default);


        /// <summary>
        /// ✅ 新增：根据属性组合查询产品（精确匹配）
        /// </summary>
        /// <param name="criteria">查询条件字典，如 {"batch_no": "2024-001", "model": "ModelA"}</param>
        /// <param name="productTypeId">可选：限定产品类型</param>
        /// <param name="ct">取消令牌</param>
        /// <returns>匹配的产品列表（可能为空或多个）</returns>
        Task<List<Data.Entities.Product>> FindByAttributesAsync(
            Dictionary<string, string> criteria,
            long? productTypeId = null,
            CancellationToken ct = default);

        /// <summary>
        /// ✅ 新增：根据属性组合查询单个产品（严格模式）
        /// </summary>
        /// <param name="criteria">查询条件</param>
        /// <param name="productTypeId">可选：限定产品类型</param>
        /// <param name="matchStrategy">匹配策略：First（取第一个）、Latest（取最新）、Error（多个时报错）</param>
        /// <param name="ct">取消令牌</param>
        /// <returns>匹配的产品（如果找到），否则返回 null</returns>
        Task<Data.Entities.Product?> FindSingleByAttributesAsync(
            Dictionary<string, string> criteria,
            long? productTypeId = null,
            string matchStrategy = "Latest",
            CancellationToken ct = default);
    }

    /// <summary>
    /// 产品状态常量
    /// </summary>
    public static class ProductStatus
    {
        public const string Created = "Created";    // 已创建，未开始加工
        public const string Running = "Running";    // 加工中
        public const string Finished = "Finished";  // 正常完成
        public const string Aborted = "Aborted";    // 人工中止
        public const string Failed = "Failed";      // 加工失败（质量不合格）
    }
}
