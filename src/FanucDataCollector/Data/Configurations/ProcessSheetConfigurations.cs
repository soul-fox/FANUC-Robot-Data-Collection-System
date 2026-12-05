using FanucDataCollector.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FanucDataCollector.Data.Configurations
{
    public class ProcessSheetConfiguration : IEntityTypeConfiguration<ProcessSheet>
    {
        public void Configure(EntityTypeBuilder<ProcessSheet> e)
        {
            e.ToTable("process_sheets");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.DeviceName).HasColumnName("device_name").HasMaxLength(100).IsRequired();
            e.Property(x => x.Name).HasColumnName("name").HasMaxLength(100).IsRequired();
            e.Property(x => x.Enable).HasColumnName("enable");
            e.Property(x => x.Priority).HasColumnName("priority");
            e.Property(x => x.Description).HasColumnName("description").HasMaxLength(500);
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
            e.HasIndex(x => x.DeviceName);
            e.HasIndex(x => new { x.DeviceName, x.Enable, x.Priority });
            e.HasMany(x => x.Columns).WithOne(x => x.Sheet!).HasForeignKey(x => x.SheetId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.ConditionColumns).WithOne(x => x.Sheet!).HasForeignKey(x => x.SheetId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Rows).WithOne(x => x.Sheet!).HasForeignKey(x => x.SheetId).OnDelete(DeleteBehavior.Cascade);
        }
    }

    public class ProcessSheetConditionColumnConfiguration : IEntityTypeConfiguration<ProcessSheetConditionColumn>
    {
        public void Configure(EntityTypeBuilder<ProcessSheetConditionColumn> e)
        {
            e.ToTable("process_sheet_condition_columns");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.SheetId).HasColumnName("sheet_id");
            e.Property(x => x.Name).HasColumnName("name").HasMaxLength(100).IsRequired();
            e.Property(x => x.SourceType).HasColumnName("source_type").HasMaxLength(30);
            e.Property(x => x.AttributeKey).HasColumnName("attribute_key").HasMaxLength(100);
            e.Property(x => x.SignalConfigId).HasColumnName("signal_config_id");
            e.Property(x => x.LookupTableId).HasColumnName("lookup_table_id");
            e.Property(x => x.SourceSwitchSignalId).HasColumnName("source_switch_signal_id");
            e.Property(x => x.SourceKeyMap).HasColumnName("source_key_map").HasMaxLength(2000);
            e.Property(x => x.SortOrder).HasColumnName("sort_order");
            e.Property(x => x.Enable).HasColumnName("enable").HasDefaultValue(true);
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.HasIndex(x => x.SheetId);
        }
    }

    public class ProcessSheetColumnConfiguration : IEntityTypeConfiguration<ProcessSheetColumn>
    {
        public void Configure(EntityTypeBuilder<ProcessSheetColumn> e)
        {
            e.ToTable("process_sheet_columns");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.SheetId).HasColumnName("sheet_id");
            e.Property(x => x.ParamName).HasColumnName("param_name").HasMaxLength(100).IsRequired();
            e.Property(x => x.SignalConfigId).HasColumnName("signal_config_id");
            e.Property(x => x.AddressType).HasColumnName("address_type").HasMaxLength(30);
            e.Property(x => x.Address).HasColumnName("address");
            e.Property(x => x.DbNumber).HasColumnName("db_number");
            e.Property(x => x.StartByte).HasColumnName("start_byte");
            e.Property(x => x.Bit).HasColumnName("bit");
            e.Property(x => x.DataType).HasColumnName("data_type").HasMaxLength(30);
            e.Property(x => x.AddressRaw).HasColumnName("address_raw").HasMaxLength(128);
            e.Property(x => x.SortOrder).HasColumnName("sort_order");
            e.Property(x => x.ColumnKind).HasColumnName("column_kind").HasMaxLength(16).HasDefaultValue("Write");
            e.Property(x => x.ValueSource).HasColumnName("value_source").HasMaxLength(16).HasDefaultValue("Sheet");
            e.Property(x => x.LookupTableId).HasColumnName("lookup_table_id");
            e.Property(x => x.LookupColumnKey).HasColumnName("lookup_column_key").HasMaxLength(100);
            e.Property(x => x.ValueSwitchSignalId).HasColumnName("value_switch_signal_id");
            e.Property(x => x.ValueSwitchMap).HasColumnName("value_switch_map").HasMaxLength(2000);
            e.Property(x => x.Enable).HasColumnName("enable").HasDefaultValue(true);
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.HasIndex(x => x.SheetId);
        }
    }

    public class ProcessSheetRowConfiguration : IEntityTypeConfiguration<ProcessSheetRow>
    {
        public void Configure(EntityTypeBuilder<ProcessSheetRow> e)
        {
            e.ToTable("process_sheet_rows");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.SheetId).HasColumnName("sheet_id");
            e.Property(x => x.Enable).HasColumnName("enable");
            e.Property(x => x.SortOrder).HasColumnName("sort_order");
            e.Property(x => x.Remark).HasColumnName("remark").HasMaxLength(200);
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.HasIndex(x => x.SheetId);
            e.HasIndex(x => new { x.SheetId, x.SortOrder });
            e.HasMany(x => x.Conditions).WithOne(x => x.Row!).HasForeignKey(x => x.RowId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Cells).WithOne(x => x.Row!).HasForeignKey(x => x.RowId).OnDelete(DeleteBehavior.Cascade);
        }
    }

    public class ProcessSheetRowConditionConfiguration : IEntityTypeConfiguration<ProcessSheetRowCondition>
    {
        public void Configure(EntityTypeBuilder<ProcessSheetRowCondition> e)
        {
            e.ToTable("process_sheet_row_conditions");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.RowId).HasColumnName("row_id");
            e.Property(x => x.ConditionColumnId).HasColumnName("condition_column_id");
            e.Property(x => x.SourceType).HasColumnName("source_type").HasMaxLength(30);
            e.Property(x => x.AttributeKey).HasColumnName("attribute_key").HasMaxLength(100).IsRequired();
            e.Property(x => x.SignalConfigId).HasColumnName("signal_config_id");
            e.Property(x => x.SourceSwitchSignalId).HasColumnName("source_switch_signal_id");
            e.Property(x => x.SourceKeyMap).HasColumnName("source_key_map").HasMaxLength(2000);
            e.Property(x => x.AttributeValue).HasColumnName("attribute_value").HasMaxLength(200).IsRequired();
            e.Property(x => x.DisplayOrder).HasColumnName("display_order");
            e.HasIndex(x => x.RowId);
            e.HasIndex(x => x.ConditionColumnId);
            e.HasOne(x => x.ConditionColumn).WithMany().HasForeignKey(x => x.ConditionColumnId)
                .OnDelete(DeleteBehavior.SetNull);
        }
    }

    public class ProcessSheetCellConfiguration : IEntityTypeConfiguration<ProcessSheetCell>
    {
        public void Configure(EntityTypeBuilder<ProcessSheetCell> e)
        {
            e.ToTable("process_sheet_cells");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.RowId).HasColumnName("row_id");
            e.Property(x => x.ColumnId).HasColumnName("column_id");
            e.Property(x => x.ValueText).HasColumnName("value_text").HasMaxLength(200);
            e.HasIndex(x => new { x.RowId, x.ColumnId }).IsUnique();
            e.HasOne(x => x.Column).WithMany().HasForeignKey(x => x.ColumnId).OnDelete(DeleteBehavior.Cascade);
        }
    }
}
