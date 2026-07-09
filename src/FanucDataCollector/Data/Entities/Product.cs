using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FanucDataCollector.Data.Entities
{
    public class Product
    {
        public long Id { get; set; }
        public long ProductTypeId { get; set; }
        public string? ProductCode { get; set; }
        public string Status { get; set; } = "Running";
        public DateTime? StartTime { get; set; }
        public DateTime? EndTime { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public ProductType ProductType { get; set; } = null!;
        public ICollection<ProductAttributeValue> AttributeValues { get; set; } = new List<ProductAttributeValue>();
    }
}
