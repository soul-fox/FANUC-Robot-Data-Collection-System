using FanucDataCollector.Controllers.Models;
using FanucDataCollector.Services.Sheets;

namespace FanucDataCollector.Services.SegmentProcessNs
{
    public interface ISegmentProcessService
    {
        Task<List<SegmentProcessLibrarySummaryDto>> ListByDeviceAsync(string deviceName, CancellationToken ct = default);
        Task<SegmentProcessLibraryDetailDto?> GetAsync(long id, CancellationToken ct = default);
        Task<SegmentProcessLibraryDetailDto?> GetAsync(long id, bool includeRows, CancellationToken ct = default);
        Task<SegmentProcessLibraryDetailDto> CreateAsync(SegmentProcessLibraryCreateRequest req, CancellationToken ct = default);
        /// <summary>深拷贝分段库（列/写入组/可选行）；可指定目标设备与新名称</summary>
        Task<SegmentProcessLibraryDetailDto> CloneAsync(long id, SegmentProcessLibraryCloneRequest? req = null, CancellationToken ct = default);
        Task<SegmentProcessLibraryDetailDto> UpdateMetaAsync(long id, SegmentProcessLibraryMetaRequest req, CancellationToken ct = default);
        Task DeleteAsync(long id, CancellationToken ct = default);
        Task<int> DeleteManyAsync(IReadOnlyList<long> ids, CancellationToken ct = default);
        /// <summary>仅删除全部数据行（条件/单元格一并清），保留列与写入组</summary>
        Task<int> ClearAllRowsAsync(long id, CancellationToken ct = default);
        /// <summary>按行 Id 批量删除（条件/单元格一并清）；分页模式下前端删行立即落库</summary>
        Task<int> DeleteRowsAsync(long id, IReadOnlyList<long> rowIds, CancellationToken ct = default);
        Task<SegmentProcessLibraryDetailDto> SaveGridAsync(long id, SegmentProcessLibraryGridRequest req, CancellationToken ct = default);
        /// <summary>仅追加行（可顺带新增列），不删除已有数据；导入场景避免先全量拉行</summary>
        Task<SegmentProcessLibraryDetailDto> AppendGridAsync(long id, SegmentProcessLibraryGridRequest req, CancellationToken ct = default);
        /// <summary>分页读取行（大库配置页用）</summary>
        Task<SegmentProcessRowsPageDto> ListRowsAsync(long id, int skip, int take, CancellationToken ct = default);
        Task<SegmentProcessRowsPageDto> ListRowsAsync(long id, int skip, int take, bool includeTotal, CancellationToken ct = default);
        /// <summary>按行 Id 取单行（子前端另存为回填）</summary>
        Task<SegmentProcessRowDto?> GetRowAsync(long libraryId, long rowId, CancellationToken ct = default);
        Task UpdateRowAsync(long libraryId, long rowId, SegmentProcessRowDto row, CancellationToken ct = default);
        Task<ConditionUniquenessResult> CheckConditionUniqueAsync(long libraryId, SegmentConditionUniqueRequest req, CancellationToken ct = default);
        /// <summary>仅保存列与写入组，不触碰行数据</summary>
        Task<SegmentProcessLibraryDetailDto> SaveStructureAsync(long id, SegmentProcessLibraryGridRequest req, CancellationToken ct = default);

        /// <summary>汇总库内各条件槽位（按 DisplayOrder），便于像工艺表一样统改条件列</summary>
        Task<List<SegmentConditionColumnDto>> ListConditionColumnsAsync(long libraryId, CancellationToken ct = default);
        /// <summary>按槽位批量改条件元数据（保留各行期望值）；可增删槽位</summary>
        Task<SegmentConditionColumnsApplyResult> ApplyConditionColumnsAsync(
            long libraryId, SegmentConditionColumnsApplyRequest req, CancellationToken ct = default);

        Task<SegmentProcessCollectResult> CollectAsync(SegmentProcessCollectRequest req, CancellationToken ct = default);
        Task<SegmentProcessDownloadResult> DownloadReadyAsync(SegmentProcessDownloadRequest req, CancellationToken ct = default);
        Task<SegmentProcessCollectResult> PreviewMatchAsync(SegmentProcessCollectRequest req, CancellationToken ct = default);
        /// <summary>按属性 JSON（可选手动缝隙）筛选可命中的工艺行，便于核对工单属性是否对得上</summary>
        Task<SegmentProcessFilterRowsResult> FilterRowsAsync(SegmentProcessFilterRowsRequest req, CancellationToken ct = default);
    }

    public class SegmentProcessLibrarySummaryDto
    {
        public long Id { get; set; }
        public string DeviceName { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public bool Enable { get; set; }
        public int Priority { get; set; }
        public string? Description { get; set; }
        public int MaxSegments { get; set; }
        public int ColumnCount { get; set; }
        public int RowCount { get; set; }
        public DateTime UpdatedAt { get; set; }
    }

    public class SegmentProcessLibraryDetailDto
    {
        public long Id { get; set; }
        public string DeviceName { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public bool Enable { get; set; }
        public int Priority { get; set; }
        public string? Description { get; set; }
        public int MaxSegments { get; set; }
        public string SegmentCountMode { get; set; } = "Fixed";
        public long? SegmentCountSignalConfigId { get; set; }
        public List<long> GapSignalConfigIds { get; set; } = new();
        public int SessionTtlSeconds { get; set; }
        public List<SegmentProcessColumnDto> Columns { get; set; } = new();
        public List<SegmentProcessWriteGroupDto> WriteGroups { get; set; } = new();
        public List<SegmentProcessRowDto> Rows { get; set; } = new();
    }

    public class SegmentProcessColumnDto
    {
        public long? Id { get; set; }
        public string ParamName { get; set; } = string.Empty;
        public string AddressType { get; set; } = "R";
        public int AddressOffset { get; set; }
        public int? DbNumber { get; set; }
        public int? StartByteOffset { get; set; }
        public int? Bit { get; set; }
        public string? DataType { get; set; }
        public int SortOrder { get; set; }
        /// <summary>Write | Display</summary>
        public string ColumnKind { get; set; } = "Write";
        /// <summary>false=备用列停用，不参与下发/仅显示输出</summary>
        public bool Enable { get; set; } = true;
        public string? ClientKey { get; set; }
    }

    public class SegmentProcessWriteGroupDto
    {
        public long? Id { get; set; }
        public int SegmentIndex { get; set; }
        public string AddressType { get; set; } = "R";
        public int BaseAddress { get; set; }
        public int? DbNumber { get; set; }
        public int? StartByte { get; set; }
        public int? Bit { get; set; }
        public string? DataType { get; set; }
        public string? AddressRaw { get; set; }
        public long? SignalConfigId { get; set; }
    }

    public class SegmentProcessRowDto
    {
        public long? Id { get; set; }
        public bool Enable { get; set; } = true;
        public int SortOrder { get; set; }
        public int Priority { get; set; } = 100;
        public string? Remark { get; set; }
        public List<SegmentProcessConditionDto> Conditions { get; set; } = new();
        public Dictionary<string, string> Cells { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public string? ClientKey { get; set; }
    }

    public class SegmentProcessConditionDto
    {
        /// <summary>SegmentGap | ProductAttribute | WorkOrderAttribute（当前已开工工单） | Signal | Custom</summary>
        public string SourceType { get; set; } = "SegmentGap";
        public string SourceKey { get; set; } = string.Empty;
        /// <summary>条件列显示名（可选；库级统改写入）</summary>
        public string? DisplayName { get; set; }
        public long? SignalConfigId { get; set; }
        /// <summary>产品/工单属性来源随该信号当前值切换；空表示固定用 SourceKey</summary>
        public long? SourceSwitchSignalId { get; set; }
        public List<SourceKeyRuleDto>? SourceKeyRules { get; set; }
        /// <summary>Equals | Between | Gt | Gte | Lt | Lte</summary>
        public string Operator { get; set; } = "Between";
        public string? ValueText { get; set; }
        public double? MinValue { get; set; }
        public double? MaxValue { get; set; }
        public int DisplayOrder { get; set; }
    }

    public class SegmentProcessLibraryCreateRequest
    {
        public string DeviceName { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public bool Enable { get; set; } = true;
        public int Priority { get; set; } = 100;
        public string? Description { get; set; }
        public int MaxSegments { get; set; } = 10;
        public string SegmentCountMode { get; set; } = "Fixed";
        public long? SegmentCountSignalConfigId { get; set; }
        public List<long>? GapSignalConfigIds { get; set; }
        public int SessionTtlSeconds { get; set; } = 600;
    }

    public class SegmentProcessLibraryCloneRequest
    {
        /// <summary>新名称；空则自动「原名 副本」并去重</summary>
        public string? Name { get; set; }
        /// <summary>目标设备；空则仍挂在原设备下</summary>
        public string? DeviceName { get; set; }
        /// <summary>是否复制数据行；默认 true。false 时只复制列与写入组</summary>
        public bool IncludeRows { get; set; } = true;
    }

    public class SegmentProcessLibraryMetaRequest
    {
        public string Name { get; set; } = string.Empty;
        public bool Enable { get; set; } = true;
        public int Priority { get; set; } = 100;
        public string? Description { get; set; }
        public int MaxSegments { get; set; } = 10;
        public string SegmentCountMode { get; set; } = "Fixed";
        public long? SegmentCountSignalConfigId { get; set; }
        public List<long>? GapSignalConfigIds { get; set; }
        public int SessionTtlSeconds { get; set; } = 600;
    }

    public class SegmentProcessLibraryGridRequest
    {
        public List<SegmentProcessColumnDto> Columns { get; set; } = new();
        public List<SegmentProcessWriteGroupDto> WriteGroups { get; set; } = new();
        public List<SegmentProcessRowDto> Rows { get; set; } = new();
    }

    public class SegmentConditionUniqueRequest
    {
        public long? ExcludeRowId { get; set; }
        public List<SegmentProcessConditionDto> Conditions { get; set; } = new();
    }

    /// <summary>分段库「条件列」槽位（库级统改；行上仍存各自期望值）</summary>
    public class SegmentConditionColumnDto
    {
        /// <summary>对应各行 Conditions 的 DisplayOrder / 槽位下标</summary>
        public int SlotIndex { get; set; }
        /// <summary>展示名（落库到各行 DisplayName；空则列表回退 SourceKey / 信号#id）</summary>
        public string Name { get; set; } = string.Empty;
        public string SourceType { get; set; } = "WorkOrderAttribute";
        public string SourceKey { get; set; } = string.Empty;
        public long? SignalConfigId { get; set; }
        public long? SourceSwitchSignalId { get; set; }
        public List<SourceKeyRuleDto>? SourceKeyRules { get; set; }
        public string Operator { get; set; } = "Equals";
        /// <summary>true 时同步改各行 Operator；缝隙列常需保持 Between</summary>
        public bool UpdateOperator { get; set; }
        /// <summary>覆盖了多少行</summary>
        public int CoveringRowCount { get; set; }
        /// <summary>应用时删除该槽位</summary>
        public bool Removed { get; set; }
        /// <summary>应用时追加为新槽位</summary>
        public bool IsNew { get; set; }
    }

    public class SegmentConditionColumnsApplyRequest
    {
        public List<SegmentConditionColumnDto> Columns { get; set; } = new();
    }

    public class SegmentConditionColumnsApplyResult
    {
        public int UpdatedRows { get; set; }
        public int UpdatedConditions { get; set; }
        public int AddedConditions { get; set; }
        public int RemovedConditions { get; set; }
        public string Message { get; set; } = string.Empty;
        public List<SegmentConditionColumnDto> Columns { get; set; } = new();
    }

    public class SegmentProcessRowsPageDto
    {
        public long LibraryId { get; set; }
        public int Total { get; set; }
        public int Skip { get; set; }
        public int Take { get; set; }
        public List<SegmentProcessRowDto> Rows { get; set; } = new();
    }

    public class SegmentProcessCollectRequest
    {
        public string DeviceName { get; set; } = string.Empty;
        public long? LibraryId { get; set; }
        public List<double>? Gaps { get; set; }
        public Dictionary<string, string>? Attributes { get; set; }
        public long? WorkOrderId { get; set; }
        public long? ProductId { get; set; }
        public string? Operator { get; set; }
        public string? Reason { get; set; }
    }

    public class SegmentProcessFilterRowsRequest
    {
        public string DeviceName { get; set; } = string.Empty;
        public long LibraryId { get; set; }
        public Dictionary<string, string>? Attributes { get; set; }
        public long? WorkOrderId { get; set; }
        /// <summary>可选：带缝隙时按段完整试匹配；空则只按属性（忽略间隙条件）筛行</summary>
        public List<double>? Gaps { get; set; }
    }

    public class SegmentProcessFilterRowsResult
    {
        public bool Success { get; set; }
        public string Message { get; set; } = string.Empty;
        public long LibraryId { get; set; }
        public Dictionary<string, string> ResolvedAttributes { get; set; } = new(StringComparer.Ordinal);
        public List<SegmentProcessFilteredRowDto> Rows { get; set; } = new();
        public SegmentProcessCollectResult? Preview { get; set; }
        /// <summary>无命中时的抽样失败原因，便于对照手动筛选</summary>
        public List<string> Diagnostics { get; set; } = new();
    }

    public class SegmentProcessFilteredRowDto
    {
        public long RowId { get; set; }
        public int SortOrder { get; set; }
        public int Priority { get; set; }
        public bool Enable { get; set; }
        public string? Remark { get; set; }
        public List<SegmentProcessConditionDto> Conditions { get; set; } = new();
        public Dictionary<string, string> Cells { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> DisplayCells { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public class SegmentProcessDownloadRequest
    {
        public string DeviceName { get; set; } = string.Empty;
        public long? SessionId { get; set; }
        /// <summary>无 SessionId 时，按库过滤 Ready 会话；与 RowId 联用时表示按行直接下发</summary>
        public long? LibraryId { get; set; }
        /// <summary>
        /// 指定工艺行：与 LibraryId 同时传入时跳过会话/工单匹配，
        /// 将该行参数写入库内写入组（默认可写全部组；可用 SegmentIndexes 限定段）。
        /// 若同时传 ValueSourceLibraryId/ValueSourceRowId，则本字段可省略（取值来自源行）。
        /// </summary>
        public long? RowId { get; set; }
        /// <summary>
        /// 参数取值来源库：跨库下发时用选中行所在库，写入地址仍用 LibraryId 目标库。
        /// 与 ValueSourceRowId 同时传入时，按 ParamName 映射源行单元格到目标库写入列。
        /// </summary>
        public long? ValueSourceLibraryId { get; set; }
        /// <summary>
        /// 参数取值来源行（浏览选中行）。与 ValueSourceLibraryId 联用。
        /// </summary>
        public long? ValueSourceRowId { get; set; }
        /// <summary>
        /// 按行下发时限定写入组段号；空/未传 = 写库内全部写入组（兼容旧行为）。
        /// </summary>
        public List<int>? SegmentIndexes { get; set; }
        public bool AllowUnconfiguredAddresses { get; set; } = true;
        public string? Operator { get; set; }
        public string? Reason { get; set; }
    }

    public class SegmentProcessSegmentMatchDto
    {
        public int SegmentIndex { get; set; }
        public double Gap { get; set; }
        public bool Matched { get; set; }
        public long? RowId { get; set; }
        public string? Message { get; set; }
        /// <summary>写入列单元格（含 columnId / ParamName 键）</summary>
        public Dictionary<string, string> Cells { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>仅展示列（ParamName → 值）</summary>
        public Dictionary<string, string> DisplayCells { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public class SegmentProcessCollectResult
    {
        public bool Success { get; set; }
        public string Message { get; set; } = string.Empty;
        public long? LibraryId { get; set; }
        public long? SessionId { get; set; }
        public List<double> Gaps { get; set; } = new();
        public List<SegmentProcessSegmentMatchDto> Matches { get; set; } = new();
        public List<RobotWriteItemRequest>? ComposedCommands { get; set; }
        /// <summary>本次实际参与匹配的属性（工单打底 + 暂存覆盖），失败排查用</summary>
        public Dictionary<string, string> ResolvedAttributes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public class SegmentProcessDownloadResult
    {
        public bool Success { get; set; }
        public string Message { get; set; } = string.Empty;
        public long? SessionId { get; set; }
        public long? LibraryId { get; set; }
        public List<double> Gaps { get; set; } = new();
        /// <summary>会话中的分段命中明细（供子前端布局回填）</summary>
        public List<SegmentProcessSegmentMatchDto> Matches { get; set; } = new();
        public List<RobotWriteItemRequest>? ComposedCommands { get; set; }
        public RobotWriteBatchResultDto? WriteResult { get; set; }
    }
}
