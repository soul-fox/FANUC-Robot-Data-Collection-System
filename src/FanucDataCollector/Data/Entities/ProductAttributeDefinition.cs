using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FanucDataCollector.Data.Entities
{
    public class ProductAttributeDefinition
    {
        public long Id { get; set; }
        public long ProductTypeId { get; set; }
        public string AttributeKey { get; set; } = string.Empty;
        public string AttributeName { get; set; } = string.Empty;
        public string DataType { get; set; } = "string";
        public bool IsRequired { get; set; } = false;
        public int DisplayOrder { get; set; } = 0;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public ProductType ProductType { get; set; } = null!;
        public ICollection<ProductAttributeValue> AttributeValues { get; set; } = new List<ProductAttributeValue>();
    }
}
