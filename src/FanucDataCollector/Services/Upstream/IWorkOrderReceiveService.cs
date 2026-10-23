using FanucDataCollector.Data.Entities;

namespace FanucDataCollector.Services.Upstream
{
    public interface IWorkOrderReceiveService
    {
        Task<WorkOrderReceiveResult> ReceiveAsync(WorkOrderReceiveRequest req, CancellationToken ct = default);
        Task<WorkOrderReceiveBatchResult> ReceiveBatchAsync(WorkOrderReceiveBatchRequest req, CancellationToken ct = default);
        Task<(int total, List<WorkOrderReceiveLog> items)> ListLogsAsync(int limit, int offset, CancellationToken ct = default);
    }

    public class WorkOrderReceiveRequest
    {
        /// <summary>来源：MES / ERP / Import / Upstream …</summary>
        public string SourceSystem { get; set; } = "Upstream";
        public string? ExternalId { get; set; }
        public string OrderNo { get; set; } = string.Empty;
        public long WorkOrderTypeId { get; set; }
        public decimal PlannedQty { get; set; } = 1;
        public long? ProductTypeId { get; set; }
        public long? ProductionLineId { get; set; }
        public long? StationId { get; set; }
        public DateTime? PlannedStart { get; set; }
        public DateTime? PlannedEnd { get; set; }
        public Dictionary<string, string>? Attributes { get; set; }
        /// <summary>产品侧属性（与工单属性分袋；工艺匹配时与工单属性合并）</summary>
        public Dictionary<string, string>? ProductAttributes { get; set; }
        /// <summary>收单后自动工艺下发（需 Modules.Recipe）</summary>
        public bool AutoDownloadRecipe { get; set; }
        /// <summary>自动下发时的设备范围；空=全量（多设备建议走 receive-via-intake）</summary>
        public string? DeviceScope { get; set; }
        /// <summary>收单后自动开工（需 Modules.WorkOrder；可再联动下发）</summary>
        public bool AutoStart { get; set; }
        /// <summary>AlarmOnly / Interlock</summary>
        public string FailureStrategy { get; set; } = "AlarmOnly";
        public string? Operator { get; set; }
        public string? BatchId { get; set; }
        /// <summary>已存在时是否更新字段（默认 true）</summary>
        public bool UpdateIfExists { get; set; } = true;
    }

    public class WorkOrderReceiveBatchRequest
    {
        public string? BatchId { get; set; }
        public string SourceSystem { get; set; } = "Upstream";
        public bool AutoDownloadRecipe { get; set; }
        public bool AutoStart { get; set; }
        public string FailureStrategy { get; set; } = "AlarmOnly";
        public string? Operator { get; set; }
        public bool UpdateIfExists { get; set; } = true;
        public List<WorkOrderReceiveRequest> Items { get; set; } = new();
    }

    public class WorkOrderReceiveResult
    {
        public bool Success { get; set; }
        public string Action { get; set; } = string.Empty;
        public long? WorkOrderId { get; set; }
        public string OrderNo { get; set; } = string.Empty;
        public long? RecipeTaskId { get; set; }
        public string Message { get; set; } = string.Empty;
        public long? LogId { get; set; }
    }

    public class WorkOrderReceiveBatchResult
    {
        public string BatchId { get; set; } = string.Empty;
        public int Total { get; set; }
        public int Succeeded { get; set; }
        public int Failed { get; set; }
        public List<WorkOrderReceiveResult> Results { get; set; } = new();
    }
}
