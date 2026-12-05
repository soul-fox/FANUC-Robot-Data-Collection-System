namespace FanucDataCollector.Data.Entities
{
    /// <summary>按设备的工艺参数表（表格模型主路径）</summary>
    public class ProcessSheet
    {
        public long Id { get; set; }
        public string DeviceName { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public bool Enable { get; set; } = true;
        public int Priority { get; set; } = 100;
        public string? Description { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

        public ICollection<ProcessSheetColumn> Columns { get; set; } = new List<ProcessSheetColumn>();
        public ICollection<ProcessSheetConditionColumn> ConditionColumns { get; set; } = new List<ProcessSheetConditionColumn>();
        public ICollection<ProcessSheetRow> Rows { get; set; } = new List<ProcessSheetRow>();
    }

    /// <summary>表级匹配条件列定义（行只填期望值；导入可 1:1 绑定）</summary>
    public class ProcessSheetConditionColumn
    {
        public long Id { get; set; }
        public long SheetId { get; set; }
        /// <summary>列显示名 / 导入绑定名</summary>
        public string Name { get; set; } = string.Empty;
        /// <summary>ProductAttribute | WorkOrderAttribute | Signal | Custom | LookupOutput</summary>
        public string SourceType { get; set; } = "ProductAttribute";
        public string AttributeKey { get; set; } = string.Empty;
        public long? SignalConfigId { get; set; }
        /// <summary>SourceType=LookupOutput 时：来源中间表 Id（配置用；匹配仍读 MatchAttributes[AttributeKey]）</summary>
        public long? LookupTableId { get; set; }
        public long? SourceSwitchSignalId { get; set; }
        public string? SourceKeyMap { get; set; }
        public int SortOrder { get; set; }
        /// <summary>false=备用条件列停用：保留定义，不参与匹配</summary>
        public bool Enable { get; set; } = true;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public ProcessSheet? Sheet { get; set; }
    }

    public class ProcessSheetColumn
    {
        public long Id { get; set; }
        public long SheetId { get; set; }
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
        /// <summary>Write=下发写入 | Display=仅界面展示（不参与匹配条件，也不写入设备）</summary>
        public string ColumnKind { get; set; } = "Write";
        /// <summary>Sheet=取本表单元格（默认）| Lookup=取 MatchAttributes 中中间表输出键</summary>
        public string ValueSource { get; set; } = "Sheet";
        /// <summary>ValueSource=Lookup 时：配置用中间表 Id</summary>
        public long? LookupTableId { get; set; }
        /// <summary>
        /// ValueSource=Lookup：MatchAttributes 键（通常=中间表输出列 columnKey）；
        /// ValueSource=Condition：本工艺表条件列 name（按表隔离，勿跨表）。
        /// </summary>
        public string? LookupColumnKey { get; set; }
        /// <summary>值来源随该信号当前值切换；空则固定用 ValueSource</summary>
        public long? ValueSwitchSignalId { get; set; }
        /// <summary>JSON [{when,key,sourceType?}]，信号值 → Sheet|Lookup|属性</summary>
        public string? ValueSwitchMap { get; set; }
        /// <summary>false=备用列停用：保留定义与单元格，但不参与下发/仅显示输出</summary>
        public bool Enable { get; set; } = true;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public ProcessSheet? Sheet { get; set; }
    }

    public class ProcessSheetRow
    {
        public long Id { get; set; }
        public long SheetId { get; set; }
        public bool Enable { get; set; } = true;
        public int SortOrder { get; set; }
        public string? Remark { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public ProcessSheet? Sheet { get; set; }
        public ICollection<ProcessSheetRowCondition> Conditions { get; set; } = new List<ProcessSheetRowCondition>();
        public ICollection<ProcessSheetCell> Cells { get; set; } = new List<ProcessSheetCell>();
    }

    public class ProcessSheetRowCondition
    {
        public long Id { get; set; }
        public long RowId { get; set; }
        /// <summary>所属表级条件列；空表示历史自由条件</summary>
        public long? ConditionColumnId { get; set; }
        /// <summary>ProductAttribute | WorkOrderAttribute | Signal | Custom</summary>
        public string SourceType { get; set; } = "ProductAttribute";
        public string AttributeKey { get; set; } = string.Empty;
        public long? SignalConfigId { get; set; }
        /// <summary>产品/工单属性：来源键随该信号当前值切换</summary>
        public long? SourceSwitchSignalId { get; set; }
        /// <summary>JSON [{when,key}]，信号值到属性键</summary>
        public string? SourceKeyMap { get; set; }
        public string AttributeValue { get; set; } = string.Empty;
        public int DisplayOrder { get; set; }

        public ProcessSheetRow? Row { get; set; }
        public ProcessSheetConditionColumn? ConditionColumn { get; set; }
    }

    public class ProcessSheetCell
    {
        public long Id { get; set; }
        public long RowId { get; set; }
        public long ColumnId { get; set; }
        public string ValueText { get; set; } = string.Empty;

        public ProcessSheetRow? Row { get; set; }
        public ProcessSheetColumn? Column { get; set; }
    }
}
