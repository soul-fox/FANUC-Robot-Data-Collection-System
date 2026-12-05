using FanucDataCollector.Data.Entities;
using FanucDataCollector.Services.Recipe;

namespace FanucDataCollector.Services.WorkOrder
{
    public interface IWorkExecutionService
    {
        Task<WorkStartResult> StartAsync(long workOrderId, WorkStartRequest req, CancellationToken ct = default);
        Task<WorkReportResult> ReportAsync(long workOrderId, WorkReportRequest req, CancellationToken ct = default);
        Task<Data.Entities.WorkOrder> PauseAsync(long workOrderId, string? @operator, CancellationToken ct = default);
        /// <summary>取消开工：Active/Paused → Released（未报工时）</summary>
        Task<Data.Entities.WorkOrder> CancelStartAsync(long workOrderId, string? @operator, CancellationToken ct = default);
        /// <summary>取消报工：Active/Paused/Completed → Released（清零完成量，回到未开工）</summary>
        Task<Data.Entities.WorkOrder> CancelReportAsync(long workOrderId, string? @operator, string? remark = null, CancellationToken ct = default);
        Task<List<WorkOrderReport>> ListReportsAsync(long workOrderId, CancellationToken ct = default);
    }

    public class WorkStartRequest
    {
        /// <summary>是否联动工艺下发（默认 true；无产品类型时自动跳过）</summary>
        public bool DownloadRecipe { get; set; } = true;
        /// <summary>工艺下发设备范围；空则兼容旧全量</summary>
        public string? DeviceScope { get; set; }
        /// <summary>匹配时限定工艺模板（取值方案组）</summary>
        public long? TemplateRecipeId { get; set; }
        /// <summary>AlarmOnly（默认）/ Interlock</summary>
        public string FailureStrategy { get; set; } = "AlarmOnly";
        public string? Operator { get; set; }
        public string? Reason { get; set; }
        public string TriggerSource { get; set; } = "manual";
    }

    public class WorkReportRequest
    {
        public decimal Qty { get; set; } = 1;
        /// <summary>强制完工（即使未达计划数量）</summary>
        public bool Complete { get; set; }
        public string? Operator { get; set; }
        public string? Remark { get; set; }
    }

    public class WorkStartResult
    {
        public Data.Entities.WorkOrder WorkOrder { get; set; } = null!;
        public bool RecipeDownloadAttempted { get; set; }
        public bool RecipeDownloadSkipped { get; set; }
        public string? RecipeSkipReason { get; set; }
        public RecipeDownloadTask? RecipeDownloadTask { get; set; }
        public string Message { get; set; } = string.Empty;
    }

    public class WorkReportResult
    {
        public Data.Entities.WorkOrder WorkOrder { get; set; } = null!;
        public WorkOrderReport Report { get; set; } = null!;
        public string Message { get; set; } = string.Empty;
    }
}
