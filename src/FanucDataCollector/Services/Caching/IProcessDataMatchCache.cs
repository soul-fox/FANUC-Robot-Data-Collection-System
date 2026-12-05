namespace FanucDataCollector.Services.Caching
{
    /// <summary>
    /// 工艺表 / 分段库 / 中间表匹配用进程内快照缓存。写操作后主动失效。
    /// </summary>
    public interface IProcessDataMatchCache
    {
        bool TryGetProcessSheets(string deviceName, out ProcessSheetMatchSnapshot? snapshot);
        void SetProcessSheets(string deviceName, ProcessSheetMatchSnapshot snapshot);
        void InvalidateProcessSheets(string deviceName);
        void InvalidateProcessSheet(long sheetId);

        bool TryGetSegmentLibrary(long libraryId, out SegmentLibraryMatchSnapshot? snapshot);
        void SetSegmentLibrary(long libraryId, SegmentLibraryMatchSnapshot snapshot);
        void InvalidateSegmentLibrary(long libraryId);

        bool TryGetLookupTable(long tableId, out LookupTableMatchSnapshot? snapshot);
        void SetLookupTable(long tableId, LookupTableMatchSnapshot snapshot);
        void InvalidateLookupTable(long tableId);
    }

    public sealed class ProcessSheetMatchSnapshot
    {
        public string DeviceName { get; init; } = "";
        public DateTime BuiltAtUtc { get; init; } = DateTime.UtcNow;
        public List<ProcessSheetSnap> Sheets { get; init; } = new();
    }

    public sealed class ProcessSheetSnap
    {
        public long Id { get; init; }
        public string Name { get; init; } = "";
        public int Priority { get; init; }
        public List<ProcessColumnSnap> Columns { get; init; } = new();
        public List<ProcessCondColSnap> ConditionColumns { get; init; } = new();
        public List<ProcessRowSnap> Rows { get; init; } = new();
    }

    public sealed class ProcessColumnSnap
    {
        public long Id { get; init; }
        public string ParamName { get; init; } = "";
        public string ColumnKind { get; init; } = "Write";
        public string ValueSource { get; init; } = "Sheet";
        public long? LookupTableId { get; init; }
        public string? LookupColumnKey { get; init; }
        public long? SignalConfigId { get; init; }
        public string? AddressType { get; init; }
        public int? Address { get; init; }
        public int? DbNumber { get; init; }
        public int? StartByte { get; init; }
        public int? Bit { get; init; }
        public string? DataType { get; init; }
        public string? AddressRaw { get; init; }
        public long? ValueSwitchSignalId { get; init; }
        public string? ValueSwitchMap { get; init; }
        public bool Enable { get; init; } = true;
        public int SortOrder { get; init; }
    }

    public sealed class ProcessCondColSnap
    {
        public long Id { get; init; }
        public string Name { get; init; } = "";
        public string SourceType { get; init; } = "";
        public string AttributeKey { get; init; } = "";
        public long? SignalConfigId { get; init; }
        public long? LookupTableId { get; init; }
        public long? SourceSwitchSignalId { get; init; }
        public string? SourceKeyMap { get; init; }
        public bool Enable { get; init; } = true;
        public int SortOrder { get; init; }
    }

    public sealed class ProcessRowSnap
    {
        public long Id { get; init; }
        public bool Enable { get; init; }
        public int SortOrder { get; init; }
        public List<ProcessCondSnap> Conditions { get; init; } = new();
        public Dictionary<long, string> CellsByColumnId { get; init; } = new();
    }

    public sealed class ProcessCondSnap
    {
        public long? ConditionColumnId { get; init; }
        public string SourceType { get; init; } = "";
        public string AttributeKey { get; init; } = "";
        public string AttributeValue { get; init; } = "";
        public long? SignalConfigId { get; init; }
        public long? SourceSwitchSignalId { get; init; }
        public string? SourceKeyMap { get; init; }
        public int DisplayOrder { get; init; }
    }

    public sealed class SegmentLibraryMatchSnapshot
    {
        public long Id { get; init; }
        public string DeviceName { get; init; } = "";
        public string Name { get; init; } = "";
        public bool Enable { get; init; }
        public int Priority { get; init; }
        public DateTime BuiltAtUtc { get; init; } = DateTime.UtcNow;
        public List<SegmentColumnSnap> Columns { get; init; } = new();
        public List<SegmentWriteGroupSnap> WriteGroups { get; init; } = new();
        public List<SegmentRowSnap> Rows { get; init; } = new();
        public string? GapSignalsJson { get; init; }
        public string? SegmentCountMode { get; init; }
        public long? SegmentCountSignalConfigId { get; init; }
        public int MaxSegments { get; init; }
        public int SessionTtlSeconds { get; init; }
    }

    public sealed class SegmentColumnSnap
    {
        public long Id { get; init; }
        public string ParamName { get; init; } = "";
        public string ColumnKind { get; init; } = "Write";
        public string AddressType { get; init; } = "";
        public int AddressOffset { get; init; }
        public int? DbNumber { get; init; }
        public int? StartByteOffset { get; init; }
        public int? Bit { get; init; }
        public string? DataType { get; init; }
        public bool Enable { get; init; } = true;
        public int SortOrder { get; init; }
    }

    public sealed class SegmentWriteGroupSnap
    {
        public long Id { get; init; }
        public int SegmentIndex { get; init; }
        public string AddressType { get; init; } = "";
        public int BaseAddress { get; init; }
        public int? DbNumber { get; init; }
        public int? StartByte { get; init; }
        public int? Bit { get; init; }
        public string? DataType { get; init; }
        public string? AddressRaw { get; init; }
        public long? SignalConfigId { get; init; }
    }

    public sealed class SegmentRowSnap
    {
        public long Id { get; init; }
        public bool Enable { get; init; }
        public int SortOrder { get; init; }
        public int Priority { get; init; }
        public List<SegmentCondSnap> Conditions { get; init; } = new();
        public Dictionary<long, string> CellsByColumnId { get; init; } = new();
    }

    public sealed class SegmentCondSnap
    {
        public string SourceType { get; init; } = "";
        public string SourceKey { get; init; } = "";
        public string Operator { get; init; } = "Equals";
        public string? ValueText { get; init; }
        public double? MinValue { get; init; }
        public double? MaxValue { get; init; }
        public long? SignalConfigId { get; init; }
        public long? SourceSwitchSignalId { get; init; }
        public string? SourceKeyMap { get; init; }
        public int DisplayOrder { get; init; }
    }

    public sealed class LookupTableMatchSnapshot
    {
        public long Id { get; init; }
        public string Name { get; init; } = "";
        public bool Enable { get; init; }
        public DateTime BuiltAtUtc { get; init; } = DateTime.UtcNow;
        public List<LookupColumnSnap> Columns { get; init; } = new();
        public List<LookupRowSnap> Rows { get; init; } = new();
    }

    public sealed class LookupColumnSnap
    {
        public long Id { get; init; }
        public string ColumnKey { get; init; } = "";
        public string? ColumnName { get; init; }
        public bool IsFilter { get; init; }
        public bool IsOutput { get; init; }
        public int DisplayOrder { get; init; }
    }

    public sealed class LookupRowSnap
    {
        public long Id { get; init; }
        public bool Enable { get; init; }
        public int SortOrder { get; init; }
        public Dictionary<long, string> CellsByColumnId { get; init; } = new();
    }
}
