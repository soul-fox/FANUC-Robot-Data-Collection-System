using FanucDataCollector.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FanucDataCollector.Data.Configurations
{
    public class WorkIntakeProfileConfiguration : IEntityTypeConfiguration<WorkIntakeProfile>
    {
        public void Configure(EntityTypeBuilder<WorkIntakeProfile> entity)
        {
            entity.ToTable("work_intake_profiles");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.Name).HasColumnName("name").IsRequired().HasMaxLength(100);
            entity.Property(e => e.ChannelType).HasColumnName("channel_type").IsRequired().HasMaxLength(30);
            entity.Property(e => e.ProductionLineId).HasColumnName("production_line_id");
            entity.Property(e => e.DeviceName).HasColumnName("device_name").HasMaxLength(100);
            entity.Property(e => e.StationId).HasColumnName("station_id");
            entity.Property(e => e.Enable).HasColumnName("enable").HasDefaultValue(true);
            entity.Property(e => e.ImportMappingId).HasColumnName("import_mapping_id");
            entity.Property(e => e.SignalConfigId).HasColumnName("signal_config_id");
            entity.Property(e => e.SignalMappingJson).HasColumnName("signal_mapping_json");
            entity.Property(e => e.ProductMatchProfileId).HasColumnName("product_match_profile_id");
            entity.Property(e => e.RecipeMatchProfileId).HasColumnName("recipe_match_profile_id");
            entity.Property(e => e.PullConfigJson).HasColumnName("pull_config_json");
            entity.Property(e => e.DownloadOnMatch).HasColumnName("download_on_match").HasDefaultValue(true);
            entity.Property(e => e.ClearUnstartedOnReceive).HasColumnName("clear_unstarted_on_receive").HasDefaultValue(false);
            entity.Property(e => e.TraceMode).HasColumnName("trace_mode").HasMaxLength(20).HasDefaultValue("Product");
            entity.Property(e => e.Description).HasColumnName("description").HasMaxLength(500);
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.HasIndex(e => e.Enable).HasDatabaseName("idx_wip_enable");
            entity.HasIndex(e => e.DeviceName).HasDatabaseName("idx_wip_device");
            entity.HasIndex(e => e.StationId).HasDatabaseName("idx_wip_station");
            entity.HasIndex(e => e.SignalConfigId).HasDatabaseName("idx_wip_signal");
        }
    }
}
