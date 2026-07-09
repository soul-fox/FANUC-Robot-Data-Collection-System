using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FanucDataCollector.Data.Entities
{
    public class ProductAttributeValue
    {
        public long Id { get; set; }
        public long ProductId { get; set; }
        public long AttributeDefinitionId { get; set; }
        public string? AttributeValue { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public Product Product { get; set; } = null!;
        public ProductAttributeDefinition AttributeDefinition { get; set; } = null!;
    }
}
