using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FanucDataCollector.Options.Fanuc
{
    public  class FanucConfig: DeviceConfigDto
    {
        // 发那科特有配置可在这里扩展
        // public List<FanucSignalConfig> Signals { get; set; } = new();
        public List<FanucSignalConfig> Signals { get; set; } = new();
    }
}
