using FanucDataCollector.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FanucDataCollector.Data.Configurations
{
    public class WorkOrderPlanProfileConfiguration : IEntityTypeConfiguration<WorkOrderPlanProfile>
    {
        public void Configure(EntityTypeBuilder<WorkOrderPlanProfile> entity)
        {
            entity.ToTable("work_order_plan_profiles");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.Name).HasColumnName("name").IsRequired().HasMaxLength(100);
            entity.Property(e => e.ProfileKind).HasColumnName("profile_kind").IsRequired().HasMaxLength(20).HasDefaultValue("Template");
            entity.Property(e => e.ParentProfileId).HasColumnName("parent_profile_id");
            entity.Property(e => e.ProductionLineId).HasColumnName("production_line_id");
            entity.Property(e => e.StationId).HasColumnName("station_id");
            entity.Property(e => e.Priority).HasColumnName("priority").HasDefaultValue(0);
            entity.Property(e => e.Enable).HasColumnName("enable").HasDefaultValue(true);
            entity.Property(e => e.Description).HasColumnName("description").HasMaxLength(500);
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.HasOne(e => e.ParentProfile)
                .WithMany()
                .HasForeignKey(e => e.ParentProfileId)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(e => e.ProductionLine)
                .WithMany()
                .HasForeignKey(e => e.ProductionLineId)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(e => e.Station)
                .WithMany()
                .HasForeignKey(e => e.StationId)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasMany(e => e.Filters)
                .WithOne(f => f.Profile)
                .HasForeignKey(f => f.ProfileId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(e => e.SortKeys)
                .WithOne(s => s.Profile)
                .HasForeignKey(s => s.ProfileId)
                .OnDelete(DeleteBehavior.Cascade);
        }
    }

    public class WorkOrderPlanFilterConfiguration : IEntityTypeConfiguration<WorkOrderPlanFilter>
    {
        public void Configure(EntityTypeBuilder<WorkOrderPlanFilter> entity)
        {
            entity.ToTable("work_order_plan_filters");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.ProfileId).HasColumnName("profile_id");
            entity.Property(e => e.FieldKey).HasColumnName("field_key").IsRequired().HasMaxLength(100);
            entity.Property(e => e.Operator).HasColumnName("operator").IsRequired().HasMaxLength(20).HasDefaultValue("eq");
            entity.Property(e => e.ValueText).HasColumnName("value_text").HasMaxLength(500).HasDefaultValue("");
            entity.Property(e => e.DisplayOrder).HasColumnName("display_order").HasDefaultValue(0);
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("CURRENT_TIMESTAMP");
        }
    }

    public class WorkOrderPlanSortKeyConfiguration : IEntityTypeConfiguration<WorkOrderPlanSortKey>
    {
        public void Configure(EntityTypeBuilder<WorkOrderPlanSortKey> entity)
        {
            entity.ToTable("work_order_plan_sort_keys");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.ProfileId).HasColumnName("profile_id");
            entity.Property(e => e.FieldKey).HasColumnName("field_key").IsRequired().HasMaxLength(100);
            entity.Property(e => e.Direction).HasColumnName("direction").IsRequired().HasMaxLength(10).HasDefaultValue("asc");
            entity.Property(e => e.DisplayOrder).HasColumnName("display_order").HasDefaultValue(0);
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("CURRENT_TIMESTAMP");
        }
    }
}
