using FanucDataCollector.Data.Entities;

namespace FanucDataCollector.Services.Recipe
{
    public interface IRecipeDownloadService
    {
        Task<RecipeMatchResult> MatchAsync(long productTypeId, IDictionary<string, string>? attributes, CancellationToken ct = default);
        Task<RecipePreviewResult> PreviewAsync(RecipeDownloadRequest req, CancellationToken ct = default);
        Task<RecipeDownloadTask> DownloadAsync(RecipeDownloadRequest req, CancellationToken ct = default);
        Task<RecipeDownloadTask?> GetTaskAsync(long taskId, CancellationToken ct = default);
        Task<(int total, List<RecipeDownloadTask> items)> ListTasksAsync(long? workOrderId, long? recipeId, int limit, int offset, CancellationToken ct = default);
        Task<RecipeDownloadTask> RetryAsync(long taskId, string? @operator, string? reason, CancellationToken ct = default);
    }

    public class RecipeDownloadRequest
    {
        /// <summary>直接指定配方；为空则按 productTypeId + attributes 匹配</summary>
        public long? RecipeId { get; set; }
        public long? ProductTypeId { get; set; }
        public Dictionary<string, string>? Attributes { get; set; }
        public long? WorkOrderId { get; set; }
        public string TriggerSource { get; set; } = "manual";
        /// <summary>AlarmOnly（默认）/ Interlock（遇失败中断后续设备批）</summary>
        public string FailureStrategy { get; set; } = "AlarmOnly";
        public string? Operator { get; set; }
        public string? Reason { get; set; }
        /// <summary>仅预览时为 true 不写库、不写设备</summary>
        public bool DryRun { get; set; }
    }

    public class RecipeMatchResult
    {
        public ProcessRecipe? Recipe { get; set; }
        public List<ProcessRecipe> Candidates { get; set; } = new();
        public string? Message { get; set; }
    }

    public class RecipePreviewCommand
    {
        public long? SignalConfigId { get; set; }
        public string SignalName { get; set; } = string.Empty;
        public string DeviceName { get; set; } = string.Empty;
        public string DeviceType { get; set; } = string.Empty;
        public string AddressType { get; set; } = string.Empty;
        public int Address { get; set; }
        public string ValueText { get; set; } = string.Empty;
        /// <summary>来自信号配置表则为 false；自定义地址写时需 AllowUnconfiguredAddresses</summary>
        public bool FromSignalConfig { get; set; }
        public bool Resolvable { get; set; }
        public string? Message { get; set; }
    }

    public class RecipePreviewResult
    {
        public long? RecipeId { get; set; }
        public string? RecipeName { get; set; }
        public List<RecipePreviewCommand> Commands { get; set; } = new();
        public bool AllResolvable => Commands.Count > 0 && Commands.All(c => c.Resolvable);
    }
}
