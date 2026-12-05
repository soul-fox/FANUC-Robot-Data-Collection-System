using FanucDataCollector.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FanucDataCollector.Data.Configurations
{
    public class WorkOrderImportProfileConfiguration : IEntityTypeConfiguration<WorkOrderImportProfile>
    {
        public void Configure(EntityTypeBuilder<WorkOrderImportProfile> entity)
        {
            entity.ToTable("work_order_import_profiles");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.Name).HasColumnName("name").IsRequired().HasMaxLength(100);
            entity.Property(e => e.SourceSystem).HasColumnName("source_system").IsRequired().HasMaxLength(50).HasDefaultValue("Import");
            entity.Property(e => e.Enable).HasColumnName("enable").HasDefaultValue(true);
            entity.Property(e => e.Description).HasColumnName("description").HasMaxLength(500);
            entity.Property(e => e.WorkOrderTypeId).HasColumnName("work_order_type_id");
            entity.Property(e => e.ProductTypeId).HasColumnName("product_type_id");
            entity.Property(e => e.AttributeSource).HasColumnName("attribute_source").HasMaxLength(20).HasDefaultValue("WorkOrder");
            entity.Property(e => e.MappingsJson).HasColumnName("mappings_json").IsRequired();
            entity.Property(e => e.ClearUnstartedOnReceive).HasColumnName("clear_unstarted_on_receive").HasDefaultValue(false);
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasDefaultValueSql("CURRENT_TIMESTAMP");
        }
    }
}
