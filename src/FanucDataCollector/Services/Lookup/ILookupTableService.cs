namespace FanucDataCollector.Services.Lookup
{
    public interface ILookupTableService
    {
        Task<List<LookupTableSummaryDto>> ListAsync(bool? enable = null, CancellationToken ct = default);
        Task<LookupTableDetailDto?> GetAsync(long id, bool includeRows = false, CancellationToken ct = default);
        Task<LookupTableRowsPageDto> ListRowsAsync(long id, int skip, int take, bool includeTotal = true, CancellationToken ct = default);
        Task<LookupTableDetailDto> CreateAsync(LookupTableCreateRequest req, CancellationToken ct = default);
        Task<LookupTableDetailDto> UpdateMetaAsync(long id, LookupTableMetaRequest req, CancellationToken ct = default);
        Task DeleteAsync(long id, CancellationToken ct = default);
        /// <summary>仅删除全部数据行（单元格一并清），保留列定义</summary>
        Task<int> ClearAllRowsAsync(long id, CancellationToken ct = default);
        Task<LookupTableDetailDto> SaveGridAsync(long id, LookupTableGridRequest req, CancellationToken ct = default);
        Task<LookupTableDetailDto> SaveColumnsAsync(long id, LookupTableGridRequest req, CancellationToken ct = default);
        Task<LookupTableDetailDto> AppendGridAsync(long id, LookupTableGridRequest req, CancellationToken ct = default);
        /// <summary>唯一命中才成功；0 或多条返回 HitCount 对应结果，Outputs 为空。</summary>
        Task<LookupMatchResult> MatchUniqueAsync(long tableId, IReadOnlyDictionary<string, string> attributes, CancellationToken ct = default);
    }

    public class LookupTableSummaryDto
    {
        public long Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public bool Enable { get; set; }
        public string? Description { get; set; }
        public int ColumnCount { get; set; }
        public int RowCount { get; set; }
        public int FilterColumnCount { get; set; }
        public int OutputColumnCount { get; set; }
        public DateTime UpdatedAt { get; set; }
    }

    public class LookupTableDetailDto
    {
        public long Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public bool Enable { get; set; }
        public string? Description { get; set; }
        public List<LookupColumnDto> Columns { get; set; } = new();
        public List<LookupRowDto> Rows { get; set; } = new();
    }

    public class LookupTableRowsPageDto
    {
        public long TableId { get; set; }
        public int Total { get; set; }
        public int Skip { get; set; }
        public int Take { get; set; }
        public List<LookupRowDto> Rows { get; set; } = new();
    }

    public class LookupColumnDto
    {
        public long? Id { get; set; }
        public string ColumnKey { get; set; } = string.Empty;
        public string? ColumnName { get; set; }
        public bool IsFilter { get; set; }
        public bool IsOutput { get; set; } = true;
        public int DisplayOrder { get; set; }
        public string? ClientKey { get; set; }
    }

    public class LookupRowDto
    {
        public long? Id { get; set; }
        public bool Enable { get; set; } = true;
        public int SortOrder { get; set; }
        public string? Remark { get; set; }
        /// <summary>key = column.clientKey 或 columnId 字符串</summary>
        public Dictionary<string, string> Cells { get; set; } = new(StringComparer.Ordinal);
        public string? ClientKey { get; set; }
    }

    public class LookupTableCreateRequest
    {
        public string Name { get; set; } = string.Empty;
        public bool Enable { get; set; } = true;
        public string? Description { get; set; }
    }

    public class LookupTableMetaRequest
    {
        public string Name { get; set; } = string.Empty;
        public bool Enable { get; set; } = true;
        public string? Description { get; set; }
    }

    public class LookupTableGridRequest
    {
        public List<LookupColumnDto> Columns { get; set; } = new();
        public List<LookupRowDto> Rows { get; set; } = new();
    }

    public class LookupMatchResult
    {
        public bool Success { get; set; }
        public string Message { get; set; } = string.Empty;
        public int HitCount { get; set; }
        public long? RowId { get; set; }
        public Dictionary<string, string> Outputs { get; set; } = new(StringComparer.Ordinal);
    }
}
