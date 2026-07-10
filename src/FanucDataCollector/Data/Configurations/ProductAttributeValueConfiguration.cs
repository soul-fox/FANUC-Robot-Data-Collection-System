using FanucDataCollector.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FanucDataCollector.Data.Configurations
{
    public class ProductAttributeValueConfiguration : IEntityTypeConfiguration<ProductAttributeValue>
    {
        public void Configure(EntityTypeBuilder<ProductAttributeValue> entity)
        {
            entity.ToTable("product_attribute_values");

            entity.HasKey(e => e.Id);

            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.ProductId).HasColumnName("product_id");
            entity.Property(e => e.AttributeDefinitionId).HasColumnName("attribute_definition_id");
            entity.Property(e => e.AttributeValue).HasColumnName("attribute_value").HasMaxLength(500);
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("CURRENT_TIMESTAMP");

            entity.HasIndex(e => e.ProductId).HasDatabaseName("idx_product");
            entity.HasIndex(e => e.AttributeDefinitionId).HasDatabaseName("idx_definition");

            entity.HasOne(e => e.Product)
                .WithMany(p => p.AttributeValues)
                .HasForeignKey(e => e.ProductId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.AttributeDefinition)
                .WithMany(d => d.AttributeValues)
                .HasForeignKey(e => e.AttributeDefinitionId)
                .OnDelete(DeleteBehavior.Restrict);
        }
    }
}
