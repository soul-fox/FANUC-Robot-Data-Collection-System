namespace FanucDataCollector.Data.Entities
{
    /// <summary>分段工艺库（库2：与工艺参数表同构的表格模型）</summary>
    public class SegmentProcessLibrary
    {
        public long Id { get; set; }
        public string DeviceName { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public bool Enable { get; set; } = true;
        public int Priority { get; set; } = 100;
        public string? Description { get; set; }
        public int MaxSegments { get; set; } = 10;
        public string SegmentCountMode { get; set; } = "Fixed";
        public long? SegmentCountSignalConfigId { get; set; }
        public string? GapSignalsJson { get; set; }
        public int SessionTtlSeconds { get; set; } = 600;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

        public ICollection<SegmentProcessColumn> Columns { get; set; } = new List<SegmentProcessColumn>();
        public ICollection<SegmentProcessWriteGroup> WriteGroups { get; set; } = new List<SegmentProcessWriteGroup>();
        public ICollection<SegmentProcessRow> Rows { get; set; } = new List<SegmentProcessRow>();
    }

    public class SegmentProcessColumn
    {
        public long Id { get; set; }
        public long LibraryId { get; set; }
        public string ParamName { get; set; } = string.Empty;
        public string AddressType { get; set; } = "R";
        /// <summary>相对本组起点的偏移（组内连续）</summary>
        public int AddressOffset { get; set; }
        public int? DbNumber { get; set; }
        public int? StartByteOffset { get; set; }
        public int? Bit { get; set; }
        public string? DataType { get; set; }
        public int SortOrder { get; set; }
        /// <summary>Write=下发写入 | Display=仅界面展示</summary>
        public string ColumnKind { get; set; } = "Write";
        /// <summary>false=备用列停用：保留定义与单元格，但不参与下发/仅显示输出</summary>
        public bool Enable { get; set; } = true;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public SegmentProcessLibrary? Library { get; set; }
    }

    public class SegmentProcessWriteGroup
    {
        public long Id { get; set; }
        public long LibraryId { get; set; }
        public int SegmentIndex { get; set; }
        public string AddressType { get; set; } = "R";
        public int BaseAddress { get; set; }
        public int? DbNumber { get; set; }
        public int? StartByte { get; set; }
        public int? Bit { get; set; }
        public string? DataType { get; set; }
        public string? AddressRaw { get; set; }
        public long? SignalConfigId { get; set; }

        public SegmentProcessLibrary? Library { get; set; }
    }

    public class SegmentProcessRow
    {
        public long Id { get; set; }
        public long LibraryId { get; set; }
        public bool Enable { get; set; } = true;
        public int SortOrder { get; set; }
        public int Priority { get; set; } = 100;
        public string? Remark { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public SegmentProcessLibrary? Library { get; set; }
        public ICollection<SegmentProcessRowCondition> Conditions { get; set; } = new List<SegmentProcessRowCondition>();
        public ICollection<SegmentProcessCell> Cells { get; set; } = new List<SegmentProcessCell>();
    }

    public class SegmentProcessRowCondition
    {
        public long Id { get; set; }
        public long RowId { get; set; }
        /// <summary>SegmentGap | ProductAttribute | WorkOrderAttribute | Signal | Custom</summary>
        public string SourceType { get; set; } = "SegmentGap";
        public string SourceKey { get; set; } = string.Empty;
        /// <summary>条件列显示名（库级统改写入各行同槽；列表优先用此名）</summary>
        public string? DisplayName { get; set; }
        public long? SignalConfigId { get; set; }
        /// <summary>产品/工单属性：来源键随该信号当前值切换</summary>
        public long? SourceSwitchSignalId { get; set; }
        /// <summary>JSON [{when,key}]，信号值到属性键</summary>
        public string? SourceKeyMap { get; set; }
        /// <summary>Equals | Between | Gt | Gte | Lt | Lte</summary>
        public string Operator { get; set; } = "Between";
        public string? ValueText { get; set; }
        public double? MinValue { get; set; }
        public double? MaxValue { get; set; }
        public int DisplayOrder { get; set; }

        public SegmentProcessRow? Row { get; set; }
    }

    public class SegmentProcessCell
    {
        public long Id { get; set; }
        public long RowId { get; set; }
        public long ColumnId { get; set; }
        public string ValueText { get; set; } = string.Empty;

        public SegmentProcessRow? Row { get; set; }
        public SegmentProcessColumn? Column { get; set; }
    }

    public class SegmentProcessSession
    {
        public long Id { get; set; }
        public string DeviceName { get; set; } = string.Empty;
        public long LibraryId { get; set; }
        public string Status { get; set; } = "Ready";
        public string GapsJson { get; set; } = "[]";
        public string? MatchesJson { get; set; }
        public string? ComposedJson { get; set; }
        public string? ErrorMessage { get; set; }
        public long? WorkOrderId { get; set; }
        public long? ProductId { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
        public DateTime ExpiresAt { get; set; }

        public SegmentProcessLibrary? Library { get; set; }
    }
}
