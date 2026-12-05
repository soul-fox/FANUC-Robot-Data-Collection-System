using FanucDataCollector.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FanucDataCollector.Data.Configurations
{
    public class ActionFlowConfiguration : IEntityTypeConfiguration<ActionFlow>
    {
        public void Configure(EntityTypeBuilder<ActionFlow> e)
        {
            e.ToTable("action_flows");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasColumnName("name").HasMaxLength(100).IsRequired();
            e.Property(x => x.Enable).HasColumnName("enable");
            e.Property(x => x.Description).HasColumnName("description").HasMaxLength(500);
            e.Property(x => x.Tags).HasColumnName("tags").HasMaxLength(200);
            e.Property(x => x.GraphJson).HasColumnName("graph_json");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
            e.HasIndex(x => x.Name).IsUnique();
        }
    }
}
