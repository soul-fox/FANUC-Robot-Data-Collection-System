using FanucDataCollector.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FanucDataCollector.Data.Configurations
{
    public class LookupTableConfiguration : IEntityTypeConfiguration<LookupTable>
    {
        public void Configure(EntityTypeBuilder<LookupTable> e)
        {
            e.ToTable("lookup_tables");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasColumnName("name").HasMaxLength(100).IsRequired();
            e.Property(x => x.Enable).HasColumnName("enable");
            e.Property(x => x.Description).HasColumnName("description").HasMaxLength(500);
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
            e.HasIndex(x => x.Name).IsUnique();
            e.HasMany(x => x.Columns).WithOne(c => c.Table!).HasForeignKey(c => c.TableId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Rows).WithOne(r => r.Table!).HasForeignKey(r => r.TableId).OnDelete(DeleteBehavior.Cascade);
        }
    }

    public class LookupTableColumnConfiguration : IEntityTypeConfiguration<LookupTableColumn>
    {
        public void Configure(EntityTypeBuilder<LookupTableColumn> e)
        {
            e.ToTable("lookup_table_columns");
            e.HasKey(x => x.Id);
            e.Property(x => x.TableId).HasColumnName("table_id");
            e.Property(x => x.ColumnKey).HasColumnName("column_key").HasMaxLength(100).IsRequired()
                .UseCollation("utf8mb4_bin");
            e.Property(x => x.ColumnName).HasColumnName("column_name").HasMaxLength(100);
            e.Property(x => x.IsFilter).HasColumnName("is_filter");
            e.Property(x => x.IsOutput).HasColumnName("is_output");
            e.Property(x => x.DisplayOrder).HasColumnName("display_order");
            e.HasIndex(x => new { x.TableId, x.ColumnKey }).IsUnique();
        }
    }

    public class LookupTableRowConfiguration : IEntityTypeConfiguration<LookupTableRow>
    {
        public void Configure(EntityTypeBuilder<LookupTableRow> e)
        {
            e.ToTable("lookup_table_rows");
            e.HasKey(x => x.Id);
            e.Property(x => x.TableId).HasColumnName("table_id");
            e.Property(x => x.Enable).HasColumnName("enable");
            e.Property(x => x.SortOrder).HasColumnName("sort_order");
            e.Property(x => x.Remark).HasColumnName("remark").HasMaxLength(200);
            e.HasIndex(x => new { x.TableId, x.SortOrder });
            e.HasIndex(x => new { x.TableId, x.Enable });
            e.HasMany(x => x.Cells).WithOne(c => c.Row!).HasForeignKey(c => c.RowId).OnDelete(DeleteBehavior.Cascade);
        }
    }

    public class LookupTableCellConfiguration : IEntityTypeConfiguration<LookupTableCell>
    {
        public void Configure(EntityTypeBuilder<LookupTableCell> e)
        {
            e.ToTable("lookup_table_cells");
            e.HasKey(x => x.Id);
            e.Property(x => x.RowId).HasColumnName("row_id");
            e.Property(x => x.ColumnId).HasColumnName("column_id");
            e.Property(x => x.ValueText).HasColumnName("value_text").HasMaxLength(500);
            e.HasIndex(x => new { x.RowId, x.ColumnId }).IsUnique();
            e.HasIndex(x => x.ColumnId);
            e.HasOne(x => x.Column).WithMany().HasForeignKey(x => x.ColumnId).OnDelete(DeleteBehavior.Cascade);
        }
    }
}
