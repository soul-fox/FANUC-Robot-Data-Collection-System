using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace FanucDataCollector.Data.Entities
{
    /// <summary>中间表（Lookup）：按筛选列唯一命中后输出列补全当次匹配上下文</summary>
    [Table("lookup_tables")]
    public class LookupTable
    {
        [Key]
        public long Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public bool Enable { get; set; } = true;
        public string? Description { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

        public ICollection<LookupTableColumn> Columns { get; set; } = new List<LookupTableColumn>();
        public ICollection<LookupTableRow> Rows { get; set; } = new List<LookupTableRow>();
    }

    [Table("lookup_table_columns")]
    public class LookupTableColumn
    {
        [Key]
        public long Id { get; set; }
        public long TableId { get; set; }
        /// <summary>键区分大小写，可中文；与 MatchAttributes 键对齐</summary>
        public string ColumnKey { get; set; } = string.Empty;
        public string? ColumnName { get; set; }
        public bool IsFilter { get; set; }
        public bool IsOutput { get; set; } = true;
        public int DisplayOrder { get; set; }

        public LookupTable? Table { get; set; }
    }

    [Table("lookup_table_rows")]
    public class LookupTableRow
    {
        [Key]
        public long Id { get; set; }
        public long TableId { get; set; }
        public bool Enable { get; set; } = true;
        public int SortOrder { get; set; }
        public string? Remark { get; set; }

        public LookupTable? Table { get; set; }
        public ICollection<LookupTableCell> Cells { get; set; } = new List<LookupTableCell>();
    }

    [Table("lookup_table_cells")]
    public class LookupTableCell
    {
        [Key]
        public long Id { get; set; }
        public long RowId { get; set; }
        public long ColumnId { get; set; }
        public string ValueText { get; set; } = string.Empty;

        public LookupTableRow? Row { get; set; }
        public LookupTableColumn? Column { get; set; }
    }
}
