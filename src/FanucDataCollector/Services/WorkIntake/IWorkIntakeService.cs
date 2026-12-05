using System.Text.Json;
using FanucDataCollector.Data.Entities;
using FanucDataCollector.Services.ProductMatch;
using FanucDataCollector.Services.Upstream;

namespace FanucDataCollector.Services.WorkIntake
{
    public interface IWorkIntakeService
    {
        Task<List<WorkIntakeProfile>> ListAsync(bool? enable, string? channelType, CancellationToken ct = default);
        Task<WorkIntakeProfile?> GetAsync(long id, CancellationToken ct = default);
        Task<WorkIntakeProfile> CreateAsync(UpsertWorkIntakeProfileRequest req, CancellationToken ct = default);
        Task<WorkIntakeProfile> UpdateAsync(long id, UpsertWorkIntakeProfileRequest req, CancellationToken ct = default);
        Task DeleteAsync(long id, CancellationToken ct = default);

        /// <summary>按信号配置或设备名查找启用的 DeviceSignal 入口。</summary>
        Task<WorkIntakeProfile?> FindDeviceSignalProfileAsync(
            long? signalConfigId, string? deviceName, CancellationToken ct = default);

        /// <summary>解析设备范围（deviceName 优先，否则从工位关联设备推导）。</summary>
        Task<string?> ResolveDeviceScopeAsync(WorkIntakeProfile profile, CancellationToken ct = default);

        /// <summary>原始值 → 产品匹配 →（可选）设备范围工艺下发。</summary>
        Task<WorkIntakeResolveResult> ResolveAsync(WorkIntakeResolveRequest req, CancellationToken ct = default);

        /// <summary>推送/文件/拉取共用：映射 → 收单 →（可选）产品匹配 + 设备范围下发/开工。</summary>
        Task<WorkIntakeReceiveResult> ReceiveViaIntakeAsync(WorkIntakeReceiveRequest req, CancellationToken ct = default);

        /// <summary>
        /// DeviceSignal：按入口信号映射读设备 → 标准收单（无需导入映射）→ 可选反写生成信号。
        /// </summary>
        Task<WorkIntakeReceiveResult> ReceiveFromDeviceSignalsAsync(
            WorkIntakeReceiveFromSignalsRequest req, CancellationToken ct = default);

        /// <summary>按入口 Pull 配置拉一次上游并逐条 ReceiveViaIntake。overrides 可覆盖 path/query/body（子前端输入等场景）。</summary>
        Task<WorkIntakePullResult> PullOnceAsync(
            long intakeProfileId,
            WorkIntakePullOverride? overrides = null,
            CancellationToken ct = default);

        /// <summary>
        /// 整批收单全部成功后，按入口 ClearUnstartedOnReceive 作废同范围未开工工单。
        /// 未开启或 keepIds 为空时返回 0。
        /// </summary>
        Task<int> ClearUnstartedIfConfiguredAsync(
            long intakeProfileId,
            IReadOnlyCollection<long> keepWorkOrderIds,
            string? @operator,
            CancellationToken ct = default);
    }

    /// <summary>单次拉取时覆盖配置中的 path / query / body（不改库配置）</summary>
    public class WorkIntakePullOverride
    {
        /// <summary>覆盖相对路径；可含已替换好的 {{value}}</summary>
        public string? Path { get; set; }
        /// <summary>合并到配置 Query（同名键覆盖）。GET→URL；POST→并入 JSON Body</summary>
        public Dictionary<string, string>? Query { get; set; }
        /// <summary>合并到 POST Body（同名键覆盖 Query）</summary>
        public Dictionary<string, string>? Body { get; set; }
        /// <summary>可选覆盖 Method（GET/POST）</summary>
        public string? Method { get; set; }
    }

    public class UpsertWorkIntakeProfileRequest
    {
        public string Name { get; set; } = string.Empty;
        public string ChannelType { get; set; } = "DeviceSignal";
        public long? ProductionLineId { get; set; }
        public string? DeviceName { get; set; }
        public long? StationId { get; set; }
        public bool Enable { get; set; } = true;
        public long? ImportMappingId { get; set; }
        public long? SignalConfigId { get; set; }
        /// <summary>DeviceSignal 信号映射 JSON；与 SignalMapping 二选一，对象优先</summary>
        public string? SignalMappingJson { get; set; }
        /// <summary>若提供则序列化写入 SignalMappingJson</summary>
        public WorkIntakeSignalMappingConfig? SignalMapping { get; set; }
        public long? ProductMatchProfileId { get; set; }
        /// <summary>工艺模板 RecipeId（取值方案组）</summary>
        public long? RecipeMatchProfileId { get; set; }
        public string? PullConfigJson { get; set; }
        /// <summary>若提供则序列化写入 PullConfigJson</summary>
        public WorkIntakePullConfig? PullConfig { get; set; }
        public bool DownloadOnMatch { get; set; } = true;
        /// <summary>整批收单成功后作废入口范围内未开工 Released 工单</summary>
        public bool ClearUnstartedOnReceive { get; set; }
        /// <summary>Product | WorkOrder</summary>
        public string TraceMode { get; set; } = "Product";
        public string? Description { get; set; }
    }

    public class WorkIntakeResolveRequest
    {
        public long IntakeProfileId { get; set; }
        public string? RawValue { get; set; }
        public Dictionary<string, string>? Fields { get; set; }
        public Dictionary<string, string>? Attributes { get; set; }
        /// <summary>覆盖入口默认的 DownloadOnMatch；null 则用配置</summary>
        public bool? Download { get; set; }
        public string? TriggerSource { get; set; }
        public string? Operator { get; set; }
        public string FailureStrategy { get; set; } = "AlarmOnly";
        public long? WorkOrderId { get; set; }
    }

    public class WorkIntakeResolveResult
    {
        public bool Success { get; set; }
        public long IntakeProfileId { get; set; }
        public string? DeviceScope { get; set; }
        public long? ProductId { get; set; }
        public string? ProductCode { get; set; }
        public long? ProductTypeId { get; set; }
        public string? MatchedByRule { get; set; }
        public long? DownloadTaskId { get; set; }
        public string? DownloadStatus { get; set; }
        public long? ProcessSheetId { get; set; }
        public long? ProcessSheetRowId { get; set; }
        public bool? ProcessSheetDownloaded { get; set; }
        public long? WorkOrderId { get; set; }
        /// <summary>Product | WorkOrder</summary>
        public string TraceMode { get; set; } = "Product";
        public string Message { get; set; } = string.Empty;
        public ProductMatchResult? Match { get; set; }
    }

    public class WorkIntakeReceiveRequest
    {
        public long IntakeProfileId { get; set; }
        /// <summary>客户原始 JSON（单条）；与 Standard 二选一</summary>
        public JsonElement? Payload { get; set; }
        /// <summary>已是标准收单契约时直接传入</summary>
        public WorkOrderReceiveRequest? Standard { get; set; }
        public bool? AutoDownloadRecipe { get; set; }
        public bool? AutoStart { get; set; }
        public string? FailureStrategy { get; set; }
        public string? Operator { get; set; }
        public bool? UpdateIfExists { get; set; }
        /// <summary>覆盖入口产品匹配用的 rawValue（默认取 orderNo）</summary>
        public string? RawValue { get; set; }
    }

    public class WorkIntakeReceiveResult
    {
        public bool Success { get; set; }
        public long IntakeProfileId { get; set; }
        public string? DeviceScope { get; set; }
        public WorkOrderReceiveRequest? Mapped { get; set; }
        public WorkOrderReceiveResult? Receive { get; set; }
        public WorkIntakeResolveResult? Resolve { get; set; }
        public long? DownloadTaskId { get; set; }
        public string Message { get; set; } = string.Empty;
    }

    public class WorkIntakePullResult
    {
        public bool Success { get; set; }
        public long IntakeProfileId { get; set; }
        public int Fetched { get; set; }
        public int Succeeded { get; set; }
        public int Failed { get; set; }
        public string Message { get; set; } = string.Empty;
        public List<WorkIntakeReceiveResult> Results { get; set; } = new();
    }

    public class WorkIntakeReceiveFromSignalsRequest
    {
        public long IntakeProfileId { get; set; }
        /// <summary>覆盖入口默认 DownloadOnMatch；null 用配置</summary>
        public bool? AutoDownloadRecipe { get; set; }
        public bool? AutoStart { get; set; }
        public string? Operator { get; set; }
        public string FailureStrategy { get; set; } = "AlarmOnly";
        /// <summary>覆盖是否反写生成信号；null 用入口配置</summary>
        public bool? TriggerWriteBack { get; set; }
        /// <summary>触发时原始值（可作 orderNo 兜底）</summary>
        public string? TriggerRawValue { get; set; }
    }
}
