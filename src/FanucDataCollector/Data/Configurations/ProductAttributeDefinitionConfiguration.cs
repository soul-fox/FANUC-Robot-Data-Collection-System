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
    public class ProductAttributeDefinitionConfiguration : IEntityTypeConfiguration<ProductAttributeDefinition>
    {
        public void Configure(EntityTypeBuilder<ProductAttributeDefinition> entity)
        {
            entity.ToTable("product_attribute_definitions");

            entity.HasKey(e => e.Id);

            entity.Property(e => e.AttributeKey)
                .IsRequired()
                .HasMaxLength(100);

            entity.Property(e => e.AttributeName)
                .IsRequired()
                .HasMaxLength(100);

            entity.Property(e => e.DataType)
                .HasMaxLength(50)
                .HasDefaultValue("string");

            entity.HasIndex(e => e.ProductTypeId);

            entity.HasOne(e => e.ProductType)
                .WithMany(p => p.AttributeDefinitions)
                .HasForeignKey(e => e.ProductTypeId)
                .OnDelete(DeleteBehavior.Cascade);
        }
    }
}
