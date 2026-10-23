using FanucDataCollector.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FanucDataCollector.Data.Configurations
{
    public class ProductionStatDailyConfiguration : IEntityTypeConfiguration<ProductionStatDaily>
    {
        public void Configure(EntityTypeBuilder<ProductionStatDaily> builder)
        {
            builder.ToTable("production_stat_daily");
            builder.HasKey(x => x.Id);
            builder.Property(x => x.Id).HasColumnName("id");
            builder.Property(x => x.StationCode).HasColumnName("station_code").HasMaxLength(64).IsRequired();
            builder.Property(x => x.MetricKind).HasColumnName("metric_kind").HasMaxLength(32).IsRequired();
            builder.Property(x => x.ProductType).HasColumnName("product_type").HasMaxLength(128).IsRequired();
            builder.Property(x => x.StatDate).HasColumnName("stat_date").HasColumnType("date");
            builder.Property(x => x.Qty).HasColumnName("qty").HasColumnType("decimal(18,3)");
            builder.Property(x => x.OkQty).HasColumnName("ok_qty").HasColumnType("decimal(18,3)");
            builder.Property(x => x.CycleSec).HasColumnName("cycle_sec").HasColumnType("decimal(12,3)");
            builder.Property(x => x.WeldLenM).HasColumnName("weld_len_m").HasColumnType("decimal(12,3)");
            builder.Property(x => x.ExtraJson).HasColumnName("extra_json").HasColumnType("longtext");
            builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");
            builder.HasIndex(x => new { x.StationCode, x.MetricKind, x.StatDate, x.ProductType }).IsUnique();
            builder.HasIndex(x => x.StatDate);
        }
    }

    public class BigScreenInspectionRecordConfiguration : IEntityTypeConfiguration<BigScreenInspectionRecord>
    {
        public void Configure(EntityTypeBuilder<BigScreenInspectionRecord> builder)
        {
            builder.ToTable("big_screen_inspection_records");
            builder.HasKey(x => x.Id);
            builder.Property(x => x.Id).HasColumnName("id");
            builder.Property(x => x.ChecklistId).HasColumnName("checklist_id").HasMaxLength(128).IsRequired();
            builder.Property(x => x.ItemId).HasColumnName("item_id").HasMaxLength(128).IsRequired();
            builder.Property(x => x.ItemTitle).HasColumnName("item_title").HasMaxLength(200);
            builder.Property(x => x.OperatorName).HasColumnName("operator_name").HasMaxLength(64);
            builder.Property(x => x.Confirmed).HasColumnName("confirmed");
            builder.Property(x => x.ActionName).HasColumnName("action_name").HasMaxLength(64);
            builder.Property(x => x.ConfirmedAt).HasColumnName("confirmed_at");
            builder.Property(x => x.Remark).HasColumnName("remark").HasMaxLength(512);
            builder.Property(x => x.ImageUrl).HasColumnName("image_url").HasMaxLength(500);
            builder.HasIndex(x => new { x.ChecklistId, x.ConfirmedAt });
        }
    }

    public class BigScreenActionLogConfiguration : IEntityTypeConfiguration<BigScreenActionLog>
    {
        public void Configure(EntityTypeBuilder<BigScreenActionLog> builder)
        {
            builder.ToTable("big_screen_action_logs");
            builder.HasKey(x => x.Id);
            builder.Property(x => x.Id).HasColumnName("id");
            builder.Property(x => x.ScreenId).HasColumnName("screen_id").HasMaxLength(64);
            builder.Property(x => x.OperatorName).HasColumnName("operator_name").HasMaxLength(64);
            builder.Property(x => x.ActionName).HasColumnName("action_name").HasMaxLength(128).IsRequired();
            builder.Property(x => x.DetailText).HasColumnName("detail_text").HasMaxLength(512);
            builder.Property(x => x.CreatedAt).HasColumnName("created_at");
            builder.HasIndex(x => x.CreatedAt);
            builder.HasIndex(x => x.ScreenId);
        }
    }

    public class BigScreenWidgetStateConfiguration : IEntityTypeConfiguration<BigScreenWidgetState>
    {
        public void Configure(EntityTypeBuilder<BigScreenWidgetState> builder)
        {
            builder.ToTable("big_screen_widget_states");
            builder.HasKey(x => x.Id);
            builder.Property(x => x.Id).HasColumnName("id");
            builder.Property(x => x.ScreenId).HasColumnName("screen_id").HasMaxLength(64).IsRequired();
            builder.Property(x => x.WidgetId).HasColumnName("widget_id").HasMaxLength(128).IsRequired();
            builder.Property(x => x.StateJson).HasColumnName("state_json").HasColumnType("longtext").IsRequired();
            builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");
            builder.HasIndex(x => new { x.ScreenId, x.WidgetId }).IsUnique();
            builder.HasIndex(x => x.ScreenId);
        }
    }

    public class BigScreenWidgetValueDailyConfiguration : IEntityTypeConfiguration<BigScreenWidgetValueDaily>
    {
        public void Configure(EntityTypeBuilder<BigScreenWidgetValueDaily> builder)
        {
            builder.ToTable("big_screen_widget_value_daily");
            builder.HasKey(x => x.Id);
            builder.Property(x => x.Id).HasColumnName("id");
            builder.Property(x => x.ScreenId).HasColumnName("screen_id").HasMaxLength(64).IsRequired();
            builder.Property(x => x.WidgetId).HasColumnName("widget_id").HasMaxLength(128).IsRequired();
            builder.Property(x => x.Title).HasColumnName("title").HasMaxLength(200);
            builder.Property(x => x.Unit).HasColumnName("unit").HasMaxLength(64);
            builder.Property(x => x.StatDate).HasColumnName("stat_date").HasColumnType("date");
            builder.Property(x => x.NumericValue).HasColumnName("numeric_value");
            builder.Property(x => x.TextValue).HasColumnName("text_value").HasMaxLength(256);
            builder.Property(x => x.CapturedAt).HasColumnName("captured_at");
            builder.HasIndex(x => new { x.ScreenId, x.WidgetId, x.StatDate }).IsUnique();
            builder.HasIndex(x => new { x.ScreenId, x.WidgetId, x.StatDate });
        }
    }

    public class BigScreenMaintenanceRecordConfiguration : IEntityTypeConfiguration<BigScreenMaintenanceRecord>
    {
        public void Configure(EntityTypeBuilder<BigScreenMaintenanceRecord> builder)
        {
            builder.ToTable("big_screen_maintenance_records");
            builder.HasKey(x => x.Id);
            builder.Property(x => x.Id).HasColumnName("id");
            builder.Property(x => x.ScreenId).HasColumnName("screen_id").HasMaxLength(64).IsRequired();
            builder.Property(x => x.WidgetId).HasColumnName("widget_id").HasMaxLength(128).IsRequired();
            builder.Property(x => x.EquipmentKey).HasColumnName("equipment_key").HasMaxLength(128).IsRequired();
            builder.Property(x => x.Title).HasColumnName("title").HasMaxLength(200).IsRequired();
            builder.Property(x => x.ActionName).HasColumnName("action_name").HasMaxLength(64).IsRequired();
            builder.Property(x => x.ValueAtAction).HasColumnName("value_at_action");
            builder.Property(x => x.Mode).HasColumnName("mode").HasMaxLength(32);
            builder.Property(x => x.OperatorName).HasColumnName("operator_name").HasMaxLength(64);
            builder.Property(x => x.Remark).HasColumnName("remark").HasMaxLength(512);
            builder.Property(x => x.ImageUrl).HasColumnName("image_url").HasMaxLength(500);
            builder.Property(x => x.CreatedAt).HasColumnName("created_at");
            builder.HasIndex(x => new { x.ScreenId, x.WidgetId, x.CreatedAt });
            builder.HasIndex(x => x.EquipmentKey);
        }
    }

    public class BigScreenRecordSessionConfiguration : IEntityTypeConfiguration<BigScreenRecordSession>
    {
        public void Configure(EntityTypeBuilder<BigScreenRecordSession> builder)
        {
            builder.ToTable("big_screen_record_sessions");
            builder.HasKey(x => x.Id);
            builder.Property(x => x.Id).HasColumnName("id");
            builder.Property(x => x.ScreenId).HasColumnName("screen_id").HasMaxLength(64).IsRequired();
            builder.Property(x => x.ScreenCode).HasColumnName("screen_code").HasMaxLength(64).IsRequired();
            builder.Property(x => x.WidgetId).HasColumnName("widget_id").HasMaxLength(128).IsRequired();
            builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(16).IsRequired();
            builder.Property(x => x.StartAt).HasColumnName("start_at");
            builder.Property(x => x.EndAt).HasColumnName("end_at");
            builder.Property(x => x.DurationMs).HasColumnName("duration_ms");
            builder.Property(x => x.CloseReason).HasColumnName("close_reason").HasMaxLength(32).IsRequired();
            builder.Property(x => x.SampleCount).HasColumnName("sample_count");
            builder.Property(x => x.AvgJson).HasColumnName("avg_json").HasColumnType("longtext");
            builder.Property(x => x.LastJson).HasColumnName("last_json").HasColumnType("longtext");
            builder.Property(x => x.SampleMode).HasColumnName("sample_mode").HasMaxLength(32).IsRequired();
            builder.Property(x => x.SampleDelayMs).HasColumnName("sample_delay_ms");
            builder.Property(x => x.CreatedAt).HasColumnName("created_at");
            builder.HasIndex(x => new { x.ScreenId, x.WidgetId, x.StartAt });
            builder.HasIndex(x => x.Status);
        }
    }

    public class BigScreenRecordSampleConfiguration : IEntityTypeConfiguration<BigScreenRecordSample>
    {
        public void Configure(EntityTypeBuilder<BigScreenRecordSample> builder)
        {
            builder.ToTable("big_screen_record_samples");
            builder.HasKey(x => x.Id);
            builder.Property(x => x.Id).HasColumnName("id");
            builder.Property(x => x.SessionId).HasColumnName("session_id");
            builder.Property(x => x.SampledAt).HasColumnName("sampled_at");
            builder.Property(x => x.ElapsedMs).HasColumnName("elapsed_ms");
            builder.Property(x => x.DeviceName).HasColumnName("device_name").HasMaxLength(128).IsRequired();
            builder.Property(x => x.SignalName).HasColumnName("signal_name").HasMaxLength(128).IsRequired();
            builder.Property(x => x.NumericValue).HasColumnName("numeric_value");
            builder.Property(x => x.RawValue).HasColumnName("raw_value").HasMaxLength(256);
            builder.HasIndex(x => new { x.SessionId, x.ElapsedMs });
            builder.HasIndex(x => new { x.SessionId, x.DeviceName, x.SignalName });
        }
    }

    public class BigScreenConfiguration : IEntityTypeConfiguration<BigScreen>
    {
        public void Configure(EntityTypeBuilder<BigScreen> builder)
        {
            builder.ToTable("big_screens");
            builder.HasKey(x => x.Id);
            builder.Property(x => x.Id).HasColumnName("id");
            builder.Property(x => x.Code).HasColumnName("code").HasMaxLength(64).IsRequired();
            builder.Property(x => x.Name).HasColumnName("name").HasMaxLength(100).IsRequired();
            builder.Property(x => x.Enable).HasColumnName("enable");
            builder.Property(x => x.DesignWidth).HasColumnName("design_width");
            builder.Property(x => x.DesignHeight).HasColumnName("design_height");
            builder.Property(x => x.Background).HasColumnName("background").HasMaxLength(1000);
            builder.Property(x => x.ScaleMode).HasColumnName("scale_mode").HasMaxLength(20).IsRequired();
            builder.Property(x => x.LayoutJson).HasColumnName("layout_json").HasColumnType("longtext").IsRequired();
            builder.Property(x => x.Description).HasColumnName("description").HasMaxLength(500);
            builder.Property(x => x.CreatedAt).HasColumnName("created_at");
            builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");
            builder.HasIndex(x => x.Code).IsUnique();
            builder.HasIndex(x => x.Enable);
        }
    }

    public class BigScreenProductionCycleConfiguration : IEntityTypeConfiguration<BigScreenProductionCycle>
    {
        public void Configure(EntityTypeBuilder<BigScreenProductionCycle> builder)
        {
            builder.ToTable("big_screen_production_cycles");
            builder.HasKey(x => x.Id);
            builder.Property(x => x.Id).HasColumnName("id");
            builder.Property(x => x.ScreenId).HasColumnName("screen_id").HasMaxLength(64).IsRequired();
            builder.Property(x => x.ScreenCode).HasColumnName("screen_code").HasMaxLength(64).IsRequired();
            builder.Property(x => x.WidgetId).HasColumnName("widget_id").HasMaxLength(128).IsRequired();
            builder.Property(x => x.StationCode).HasColumnName("station_code").HasMaxLength(64).IsRequired();
            builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(16).IsRequired();
            builder.Property(x => x.StartAt).HasColumnName("start_at");
            builder.Property(x => x.EndAt).HasColumnName("end_at");
            builder.Property(x => x.DurationMs).HasColumnName("duration_ms");
            builder.Property(x => x.CloseReason).HasColumnName("close_reason").HasMaxLength(32);
            builder.Property(x => x.ProductType).HasColumnName("product_type").HasMaxLength(128).IsRequired();
            builder.Property(x => x.Qty).HasColumnName("qty").HasColumnType("decimal(18,3)");
            builder.Property(x => x.OkQty).HasColumnName("ok_qty").HasColumnType("decimal(18,3)");
            builder.Property(x => x.CycleSec).HasColumnName("cycle_sec").HasColumnType("decimal(12,3)");
            builder.Property(x => x.LastJson).HasColumnName("last_json").HasColumnType("longtext");
            builder.Property(x => x.AvgJson).HasColumnName("avg_json").HasColumnType("longtext");
            builder.Property(x => x.ComputedJson).HasColumnName("computed_json").HasColumnType("longtext");
            builder.Property(x => x.SampleCount).HasColumnName("sample_count");
            builder.Property(x => x.CreatedAt).HasColumnName("created_at");
            builder.HasIndex(x => new { x.ScreenId, x.WidgetId, x.StartAt });
            builder.HasIndex(x => new { x.WidgetId, x.ProductType, x.StartAt });
            builder.HasIndex(x => x.Status);
        }
    }
}
