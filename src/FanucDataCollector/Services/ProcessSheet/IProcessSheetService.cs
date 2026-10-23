using FanucDataCollector.Controllers.Models;
using FanucDataCollector.Data.Entities;
using FanucDataCollector.Services.Write;

namespace FanucDataCollector.Services.Sheets
{
    public interface IProcessSheetService
    {
        Task<List<ProcessSheetSummaryDto>> ListByDeviceAsync(string deviceName, CancellationToken ct = default);
        Task<ProcessSheetDetailDto?> GetAsync(long id, CancellationToken ct = default);
        Task<ProcessSheetDetailDto?> GetAsync(long id, bool includeRows, CancellationToken ct = default);
        Task<ProcessSheetDetailDto> CreateAsync(ProcessSheetCreateRequest req, CancellationToken ct = default);
        /// <summary>深拷贝工艺表（列/可选行数据）；可指定目标设备与新名称</summary>
        Task<ProcessSheetDetailDto> CloneAsync(long id, ProcessSheetCloneRequest? req = null, CancellationToken ct = default);
        Task<ProcessSheetDetailDto> UpdateMetaAsync(long id, ProcessSheetMetaRequest req, CancellationToken ct = default);
        Task DeleteAsync(long id, CancellationToken ct = default);
        Task<int> DeleteManyAsync(IReadOnlyList<long> ids, CancellationToken ct = default);
        /// <summary>仅删除全部数据行（条件/单元格一并清），保留列定义</summary>
        Task<int> ClearAllRowsAsync(long id, CancellationToken ct = default);
        /// <summary>整表保存（列+行+条件+单元格），前端一次点保存即可</summary>
        Task<ProcessSheetDetailDto> SaveGridAsync(long id, ProcessSheetGridRequest req, CancellationToken ct = default);
        /// <summary>仅追加行（可顺带新增列），不删除已有数据；导入场景避免先全量拉行</summary>
        Task<ProcessSheetDetailDto> AppendGridAsync(long id, ProcessSheetGridRequest req, CancellationToken ct = default);
        /// <summary>分页读取行（大表配置页用，避免一次 Include 全表卡死）</summary>
        Task<ProcessSheetRowsPageDto> ListRowsAsync(long id, int skip, int take, CancellationToken ct = default);
        Task<ProcessSheetRowsPageDto> ListRowsAsync(long id, int skip, int take, bool includeTotal, CancellationToken ct = default);
        /// <summary>更新单行（条件+单元格），不重写整表</summary>
        Task UpdateRowAsync(long sheetId, long rowId, ProcessSheetRowDto row, CancellationToken ct = default);
        /// <summary>另存新行前：匹配条件在本表是否唯一（0 条已有命中）</summary>
        Task<ConditionUniquenessResult> CheckConditionUniqueAsync(long sheetId, ProcessSheetConditionUniqueRequest req, CancellationToken ct = default);
        /// <summary>仅保存列定义，不触碰行数据</summary>
        Task<ProcessSheetDetailDto> SaveColumnsAsync(long id, ProcessSheetGridRequest req, CancellationToken ct = default);
        Task<ProcessSheetMatchResult> MatchAsync(ProcessSheetMatchRequest req, CancellationToken ct = default);
        Task<ProcessSheetDownloadResult> DownloadAsync(ProcessSheetMatchRequest req, CancellationToken ct = default);
    }

    public class ProcessSheetSummaryDto
    {
        public long Id { get; set; }
        public string DeviceName { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public bool Enable { get; set; }
        public int Priority { get; set; }
        public string? Description { get; set; }
        public int ColumnCount { get; set; }
        public int RowCount { get; set; }
        public DateTime UpdatedAt { get; set; }
    }

    public class ProcessSheetDetailDto
    {
        public long Id { get; set; }
        public string DeviceName { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public bool Enable { get; set; }
        public int Priority { get; set; }
        public string? Description { get; set; }
        public List<ProcessSheetColumnDto> Columns { get; set; } = new();
        /// <summary>表级匹配条件列（可定制；导入 1:1 绑定）</summary>
        public List<ProcessSheetConditionColumnDto> ConditionColumns { get; set; } = new();
        public List<ProcessSheetRowDto> Rows { get; set; } = new();
    }

    public class ProcessSheetConditionColumnDto
    {
        public long? Id { get; set; }
        /// <summary>列名 / 导入绑定名</summary>
        public string Name { get; set; } = string.Empty;
        /// <summary>ProductAttribute | WorkOrderAttribute | Signal | Custom | LookupOutput</summary>
        public string SourceType { get; set; } = "ProductAttribute";
        public string AttributeKey { get; set; } = string.Empty;
        public long? SignalConfigId { get; set; }
        /// <summary>SourceType=LookupOutput 时可选，标明来自哪张中间表</summary>
        public long? LookupTableId { get; set; }
        public long? SourceSwitchSignalId { get; set; }
        public List<SourceKeyRuleDto>? SourceKeyRules { get; set; }
        public int SortOrder { get; set; }
        /// <summary>false=备用条件列停用，不参与匹配</summary>
        public bool Enable { get; set; } = true;
        public string? ClientKey { get; set; }
    }

    public class ProcessSheetColumnDto
    {
        public long? Id { get; set; }
        public string ParamName { get; set; } = string.Empty;
        public long? SignalConfigId { get; set; }
        public string AddressType { get; set; } = string.Empty;
        public int? Address { get; set; }
        public int? DbNumber { get; set; }
        public int? StartByte { get; set; }
        public int? Bit { get; set; }
        public string? DataType { get; set; }
        public string? AddressRaw { get; set; }
        public int SortOrder { get; set; }
        /// <summary>Write | Display</summary>
        public string ColumnKind { get; set; } = "Write";
        /// <summary>Sheet（默认）| Lookup</summary>
        public string ValueSource { get; set; } = "Sheet";
        public long? LookupTableId { get; set; }
        public string? LookupColumnKey { get; set; }
        /// <summary>false=备用列停用，不参与下发/仅显示输出</summary>
        public bool Enable { get; set; } = true;
        /// <summary>前端临时列键，保存前用于对齐单元格</summary>
        public string? ClientKey { get; set; }
    }

    public class ProcessSheetRowDto
    {
        public long? Id { get; set; }
        public bool Enable { get; set; } = true;
        public int SortOrder { get; set; }
        public string? Remark { get; set; }
        public List<ProcessSheetConditionDto> Conditions { get; set; } = new();
        /// <summary>key=条件列 ClientKey 或 Id；value=期望匹配值（优先于 Conditions 展开）</summary>
        public Dictionary<string, string> ConditionCells { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>key=列 ClientKey 或列 Id 字符串；value=写入值</summary>
        public Dictionary<string, string> Cells { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public string? ClientKey { get; set; }
    }

    public class ProcessSheetConditionDto
    {
        public long? ConditionColumnId { get; set; }
        public string? ConditionColumnClientKey { get; set; }
        /// <summary>ProductAttribute | WorkOrderAttribute | Signal | Custom</summary>
        public string SourceType { get; set; } = "ProductAttribute";
        public string AttributeKey { get; set; } = string.Empty;
        public long? SignalConfigId { get; set; }
        public string AttributeValue { get; set; } = string.Empty;
        /// <summary>产品/工单属性来源随该信号当前值切换；空表示固定用 AttributeKey</summary>
        public long? SourceSwitchSignalId { get; set; }
        /// <summary>信号值 → 属性键。例如 when=1 key=端1型号，when=2 key=端2型号</summary>
        public List<SourceKeyRuleDto>? SourceKeyRules { get; set; }
    }

    public class ProcessSheetCreateRequest
    {
        public string DeviceName { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public bool Enable { get; set; } = true;
        public int Priority { get; set; } = 100;
        public string? Description { get; set; }
    }

    public class ProcessSheetCloneRequest
    {
        /// <summary>新名称；空则自动「原名 副本」并去重</summary>
        public string? Name { get; set; }
        /// <summary>目标设备；空则仍挂在原设备下</summary>
        public string? DeviceName { get; set; }
        /// <summary>是否复制数据行（条件/单元格）；默认 true。false 时只复制列定义</summary>
        public bool IncludeRows { get; set; } = true;
    }

    public class ProcessSheetMetaRequest
    {
        public string Name { get; set; } = string.Empty;
        public bool Enable { get; set; } = true;
        public int Priority { get; set; } = 100;
        public string? Description { get; set; }
    }

    public class ProcessSheetGridRequest
    {
        public List<ProcessSheetColumnDto> Columns { get; set; } = new();
        public List<ProcessSheetConditionColumnDto>? ConditionColumns { get; set; }
        public List<ProcessSheetRowDto> Rows { get; set; } = new();
    }

    public class ProcessSheetConditionUniqueRequest
    {
        public long? ExcludeRowId { get; set; }
        public List<ProcessSheetConditionDto> Conditions { get; set; } = new();
    }

    public class ConditionUniquenessResult
    {
        public bool Unique { get; set; }
        public int MatchCount { get; set; }
        public string Message { get; set; } = string.Empty;
    }

    public class ProcessSheetRowsPageDto
    {
        public long SheetId { get; set; }
        public int Total { get; set; }
        public int Skip { get; set; }
        public int Take { get; set; }
        public List<ProcessSheetRowDto> Rows { get; set; } = new();
    }

    public class ProcessSheetMatchRequest
    {
        public string DeviceName { get; set; } = string.Empty;
        /// <summary>指定工艺表；空则匹配该设备下全部启用表（按 Priority）</summary>
        public long? SheetId { get; set; }
        public Dictionary<string, string>? Attributes { get; set; }
        public string? Operator { get; set; }
        public string? Reason { get; set; }
        public bool AllowUnconfiguredAddresses { get; set; }
    }

    public class ProcessSheetMatchResult
    {
        public bool Matched { get; set; }
        public string? Message { get; set; }
        public long? SheetId { get; set; }
        public string? SheetName { get; set; }
        public long? RowId { get; set; }
        public int? RowSortOrder { get; set; }
        public List<ProcessSheetConditionDto> Conditions { get; set; } = new();
        /// <summary>下发写入项</summary>
        public List<ProcessSheetWriteItemDto> Items { get; set; } = new();
        /// <summary>仅界面展示项</summary>
        public List<ProcessSheetDisplayItemDto> DisplayItems { get; set; } = new();
    }

    public class ProcessSheetWriteItemDto
    {
        public string ParamName { get; set; } = string.Empty;
        public long? SignalConfigId { get; set; }
        public string AddressType { get; set; } = string.Empty;
        public int Address { get; set; }
        public int? DbNumber { get; set; }
        public int? StartByte { get; set; }
        public int? Bit { get; set; }
        public string? DataType { get; set; }
        public string? AddressRaw { get; set; }
        public string ValueText { get; set; } = string.Empty;
    }

    public class ProcessSheetDisplayItemDto
    {
        public string ParamName { get; set; } = string.Empty;
        public string ValueText { get; set; } = string.Empty;
        public int SortOrder { get; set; }
    }

    public class ProcessSheetDownloadResult
    {
        public bool Success { get; set; }
        public string? Message { get; set; }
        public ProcessSheetMatchResult Match { get; set; } = new();
        public RobotWriteBatchResultDto? WriteResult { get; set; }
    }
}
