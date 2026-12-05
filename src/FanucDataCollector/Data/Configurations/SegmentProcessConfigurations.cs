using FanucDataCollector.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FanucDataCollector.Data.Configurations
{
    public class SegmentProcessLibraryConfiguration : IEntityTypeConfiguration<SegmentProcessLibrary>
    {
        public void Configure(EntityTypeBuilder<SegmentProcessLibrary> e)
        {
            e.ToTable("segment_process_libraries");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.DeviceName).HasColumnName("device_name").HasMaxLength(100).IsRequired();
            e.Property(x => x.Name).HasColumnName("name").HasMaxLength(100).IsRequired();
            e.Property(x => x.Enable).HasColumnName("enable");
            e.Property(x => x.Priority).HasColumnName("priority");
            e.Property(x => x.Description).HasColumnName("description").HasMaxLength(500);
            e.Property(x => x.MaxSegments).HasColumnName("max_segments");
            e.Property(x => x.SegmentCountMode).HasColumnName("segment_count_mode").HasMaxLength(30);
            e.Property(x => x.SegmentCountSignalConfigId).HasColumnName("segment_count_signal_config_id");
            e.Property(x => x.GapSignalsJson).HasColumnName("gap_signals_json");
            e.Property(x => x.SessionTtlSeconds).HasColumnName("session_ttl_seconds");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
            e.HasIndex(x => x.DeviceName);
            e.HasIndex(x => new { x.DeviceName, x.Enable, x.Priority });
            e.HasMany(x => x.Columns).WithOne(x => x.Library!).HasForeignKey(x => x.LibraryId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.WriteGroups).WithOne(x => x.Library!).HasForeignKey(x => x.LibraryId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Rows).WithOne(x => x.Library!).HasForeignKey(x => x.LibraryId).OnDelete(DeleteBehavior.Cascade);
        }
    }

    public class SegmentProcessColumnConfiguration : IEntityTypeConfiguration<SegmentProcessColumn>
    {
        public void Configure(EntityTypeBuilder<SegmentProcessColumn> e)
        {
            e.ToTable("segment_process_columns");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.LibraryId).HasColumnName("library_id");
            e.Property(x => x.ParamName).HasColumnName("param_name").HasMaxLength(100).IsRequired();
            e.Property(x => x.AddressType).HasColumnName("address_type").HasMaxLength(30);
            e.Property(x => x.AddressOffset).HasColumnName("address_offset");
            e.Property(x => x.DbNumber).HasColumnName("db_number");
            e.Property(x => x.StartByteOffset).HasColumnName("start_byte_offset");
            e.Property(x => x.Bit).HasColumnName("bit");
            e.Property(x => x.DataType).HasColumnName("data_type").HasMaxLength(30);
            e.Property(x => x.SortOrder).HasColumnName("sort_order");
            e.Property(x => x.ColumnKind).HasColumnName("column_kind").HasMaxLength(16).HasDefaultValue("Write");
            e.Property(x => x.Enable).HasColumnName("enable").HasDefaultValue(true);
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.HasIndex(x => x.LibraryId);
        }
    }

    public class SegmentProcessWriteGroupConfiguration : IEntityTypeConfiguration<SegmentProcessWriteGroup>
    {
        public void Configure(EntityTypeBuilder<SegmentProcessWriteGroup> e)
        {
            e.ToTable("segment_process_write_groups");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.LibraryId).HasColumnName("library_id");
            e.Property(x => x.SegmentIndex).HasColumnName("segment_index");
            e.Property(x => x.AddressType).HasColumnName("address_type").HasMaxLength(30);
            e.Property(x => x.BaseAddress).HasColumnName("base_address");
            e.Property(x => x.DbNumber).HasColumnName("db_number");
            e.Property(x => x.StartByte).HasColumnName("start_byte");
            e.Property(x => x.Bit).HasColumnName("bit");
            e.Property(x => x.DataType).HasColumnName("data_type").HasMaxLength(30);
            e.Property(x => x.AddressRaw).HasColumnName("address_raw").HasMaxLength(128);
            e.Property(x => x.SignalConfigId).HasColumnName("signal_config_id");
            e.HasIndex(x => new { x.LibraryId, x.SegmentIndex }).IsUnique();
        }
    }

    public class SegmentProcessRowConfiguration : IEntityTypeConfiguration<SegmentProcessRow>
    {
        public void Configure(EntityTypeBuilder<SegmentProcessRow> e)
        {
            e.ToTable("segment_process_rows");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.LibraryId).HasColumnName("library_id");
            e.Property(x => x.Enable).HasColumnName("enable");
            e.Property(x => x.SortOrder).HasColumnName("sort_order");
            e.Property(x => x.Priority).HasColumnName("priority");
            e.Property(x => x.Remark).HasColumnName("remark").HasMaxLength(200);
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.HasIndex(x => x.LibraryId);
            e.HasIndex(x => new { x.LibraryId, x.SortOrder });
            e.HasMany(x => x.Conditions).WithOne(x => x.Row!).HasForeignKey(x => x.RowId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Cells).WithOne(x => x.Row!).HasForeignKey(x => x.RowId).OnDelete(DeleteBehavior.Cascade);
        }
    }

    public class SegmentProcessRowConditionConfiguration : IEntityTypeConfiguration<SegmentProcessRowCondition>
    {
        public void Configure(EntityTypeBuilder<SegmentProcessRowCondition> e)
        {
            e.ToTable("segment_process_row_conditions");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.RowId).HasColumnName("row_id");
            e.Property(x => x.SourceType).HasColumnName("source_type").HasMaxLength(30);
            e.Property(x => x.SourceKey).HasColumnName("source_key").HasMaxLength(100);
            e.Property(x => x.DisplayName).HasColumnName("display_name").HasMaxLength(100);
            e.Property(x => x.SignalConfigId).HasColumnName("signal_config_id");
            e.Property(x => x.SourceSwitchSignalId).HasColumnName("source_switch_signal_id");
            e.Property(x => x.SourceKeyMap).HasColumnName("source_key_map").HasMaxLength(2000);
            e.Property(x => x.Operator).HasColumnName("operator").HasMaxLength(20);
            e.Property(x => x.ValueText).HasColumnName("value_text").HasMaxLength(200);
            e.Property(x => x.MinValue).HasColumnName("min_value");
            e.Property(x => x.MaxValue).HasColumnName("max_value");
            e.Property(x => x.DisplayOrder).HasColumnName("display_order");
            e.HasIndex(x => x.RowId);
        }
    }

    public class SegmentProcessCellConfiguration : IEntityTypeConfiguration<SegmentProcessCell>
    {
        public void Configure(EntityTypeBuilder<SegmentProcessCell> e)
        {
            e.ToTable("segment_process_cells");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.RowId).HasColumnName("row_id");
            e.Property(x => x.ColumnId).HasColumnName("column_id");
            e.Property(x => x.ValueText).HasColumnName("value_text").HasMaxLength(200);
            e.HasIndex(x => new { x.RowId, x.ColumnId }).IsUnique();
            e.HasOne(x => x.Column).WithMany().HasForeignKey(x => x.ColumnId).OnDelete(DeleteBehavior.Cascade);
        }
    }

    public class SegmentProcessSessionConfiguration : IEntityTypeConfiguration<SegmentProcessSession>
    {
        public void Configure(EntityTypeBuilder<SegmentProcessSession> e)
        {
            e.ToTable("segment_process_sessions");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.DeviceName).HasColumnName("device_name").HasMaxLength(100).IsRequired();
            e.Property(x => x.LibraryId).HasColumnName("library_id");
            e.Property(x => x.Status).HasColumnName("status").HasMaxLength(30);
            e.Property(x => x.GapsJson).HasColumnName("gaps_json");
            e.Property(x => x.MatchesJson).HasColumnName("matches_json");
            e.Property(x => x.ComposedJson).HasColumnName("composed_json");
            e.Property(x => x.ErrorMessage).HasColumnName("error_message").HasMaxLength(500);
            e.Property(x => x.WorkOrderId).HasColumnName("work_order_id");
            e.Property(x => x.ProductId).HasColumnName("product_id");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
            e.Property(x => x.ExpiresAt).HasColumnName("expires_at");
            e.HasIndex(x => new { x.DeviceName, x.Status });
            e.HasOne(x => x.Library).WithMany().HasForeignKey(x => x.LibraryId).OnDelete(DeleteBehavior.Cascade);
        }
    }
}
