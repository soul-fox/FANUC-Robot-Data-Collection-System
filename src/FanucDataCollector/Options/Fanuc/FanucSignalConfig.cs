using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FanucDataCollector.Options.Fanuc
{
    public  class FanucSignalConfig
    {
        public long Id { get; set; }

        public long DeviceConfigId { get; set; }

        /// <summary>
        /// 信号名称，用于标识和映射到数据库字段
        /// 如焊接电流，焊缝位置
        /// </summary>
        public string SignalName { get; set; } = string.Empty;

        /// <summary>
        /// 地址类型，表示信号在 FANUC 控制器中的数据类型
        /// 如PR，R，DI，DO等
        /// </summary>
        public string AddressType { get; set; } = string.Empty; // e.g., "INT", "FLOAT", "BOOL"

        /// <summary>
        /// 地址编号，表示信号在 FANUC 控制器中的具体地址
        /// </summary>
        public int Address { get; set; } = 0; // Address in the FANUC controller

        /// <summary>
        /// 数据类型，表示信号的数据类型，如整数、浮点数、布尔值等
        /// </summary>
        public string DataType { get; set; } = string.Empty; // Data type of the signal (e.g., INT, FLOAT, BOOL)

        /// <summary>
        /// 安全范围的最小值，用于验证信号值是否在合理范围内
        /// </summary>
        /// <returns></returns>
        public double? MinValue { get; set; } // Optional minimum value for validation

        /// <summary>
        /// 安全范围的最大值，用于验证信号值是否在合理范围内
        /// </summary>
        /// <returns></returns>
        public double? MaxValue { get; set; } // Optional maximum value for validation

        /// <summary>
        /// 是否启用报警功能，如果启用，当信号值超出设定的范围时，将触发报警
        /// </summary>
        public bool EnableAlarm { get; set; } = true; // Whether to enable alarm for this signal

        /// <summary>
        /// 读取长度（默认1，读取数组时可修改）
        /// </summary>
        public int Length { get; set; } = 1;
    }
}
