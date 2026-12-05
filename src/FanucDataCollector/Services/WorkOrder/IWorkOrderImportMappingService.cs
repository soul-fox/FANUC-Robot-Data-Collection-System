using System.Text.Json;
using FanucDataCollector.Services.Upstream;

namespace FanucDataCollector.Services.WorkOrder
{
    public interface IWorkOrderImportMappingService
    {
        Task<List<Data.Entities.WorkOrderImportProfile>> ListAsync(bool? enable, CancellationToken ct = default);
        Task<Data.Entities.WorkOrderImportProfile?> GetAsync(long id, CancellationToken ct = default);
        Task<Data.Entities.WorkOrderImportProfile> CreateAsync(UpsertImportProfileRequest req, CancellationToken ct = default);
        Task<Data.Entities.WorkOrderImportProfile> UpdateAsync(long id, UpsertImportProfileRequest req, CancellationToken ct = default);
        Task DeleteAsync(long id, CancellationToken ct = default);

        /// <summary>按配置把客户 JSON 转成标准收单请求（含编码/名称 → ID）</summary>
        Task<WorkOrderReceiveRequest> MapAsync(long profileId, JsonElement payload, CancellationToken ct = default);

        Task<List<WorkOrderReceiveRequest>> MapManyAsync(long profileId, IEnumerable<JsonElement> payloads, CancellationToken ct = default);

        /// <summary>
        /// 从客户整包 JSON 拆出记录再映射。
        /// 支持：根数组；{ data|items|list|rows: [...] }；单对象。
        /// </summary>
        Task<List<WorkOrderReceiveRequest>> MapCustomerPayloadAsync(
            long profileId, JsonElement payload, string? itemsJsonPath = null, CancellationToken ct = default);
    }

    public class UpsertImportProfileRequest
    {
        public string Name { get; set; } = string.Empty;
        public string SourceSystem { get; set; } = "Import";
        public bool Enable { get; set; } = true;
        public string? Description { get; set; }
        /// <summary>绑定工单类型（必填）</summary>
        public long WorkOrderTypeId { get; set; }
        /// <summary>属性来源含产品时必填</summary>
        public long? ProductTypeId { get; set; }
        /// <summary>WorkOrder | Product | Mixed</summary>
        public string AttributeSource { get; set; } = "WorkOrder";
        public List<ImportFieldMapping> Mappings { get; set; } = new();
        /// <summary>整批收单成功后作废同范围未开工 Released 工单</summary>
        public bool ClearUnstartedOnReceive { get; set; }
    }

    public class ImportFieldMapping
    {
        /// <summary>客户 JSON 路径，支持点号：header.WO_NO / attrs.color</summary>
        public string SourcePath { get; set; } = string.Empty;
        /// <summary>
        /// 标准目标字段：
        /// orderNo, externalId, … 固定字段；
        /// 属性键本身（配合 WriteTo）或兼容旧写法 attr:xxx / productAttr:xxx
        /// </summary>
        public string TargetField { get; set; } = string.Empty;
        /// <summary>源为空时使用</summary>
        public string? DefaultValue { get; set; }
        /// <summary>
        /// Fixed | WorkOrderAttr | ProductAttr。
        /// 空则按 TargetField 前缀推断（attr:/productAttr:），否则视为 Fixed。
        /// </summary>
        public string? WriteTo { get; set; }
    }

    public class MappedReceiveRequest
    {
        public long ProfileId { get; set; }
        public JsonElement Payload { get; set; }
        public bool? AutoDownloadRecipe { get; set; }
        public bool? AutoStart { get; set; }
        public string? FailureStrategy { get; set; }
        public string? Operator { get; set; }
        public bool? UpdateIfExists { get; set; }
    }

    public class MappedReceiveBatchRequest
    {
        public long ProfileId { get; set; }
        /// <summary>已拆好的每条记录；与 Payload 二选一</summary>
        public List<JsonElement> Items { get; set; } = new();
        /// <summary>客户整包（含 data/items 数组）时优先用这个</summary>
        public JsonElement? Payload { get; set; }
        public bool AutoDownloadRecipe { get; set; }
        public bool AutoStart { get; set; }
        public string FailureStrategy { get; set; } = "AlarmOnly";
        public string? Operator { get; set; }
        public bool UpdateIfExists { get; set; } = true;
        public string? BatchId { get; set; }
        public string? SourceSystem { get; set; }
    }

    public class IntakeReceiveRequest
    {
        public long IntakeProfileId { get; set; }
        public JsonElement? Payload { get; set; }
        public bool? AutoDownloadRecipe { get; set; }
        public bool? AutoStart { get; set; }
        public string? FailureStrategy { get; set; }
        public string? Operator { get; set; }
        public bool? UpdateIfExists { get; set; }
        public string? RawValue { get; set; }
    }

    public class IntakeReceiveBatchRequest
    {
        public long IntakeProfileId { get; set; }
        public List<JsonElement> Items { get; set; } = new();
        public bool? AutoDownloadRecipe { get; set; }
        public bool AutoStart { get; set; }
        public string? FailureStrategy { get; set; }
        public string? Operator { get; set; }
        public bool? UpdateIfExists { get; set; }
    }
}
