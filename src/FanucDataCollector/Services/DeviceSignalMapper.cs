using FanucDataCollector.Controllers.Models;
using FanucDataCollector.Options.Fanuc;
using FanucDataCollector.Options.Siemens;

namespace FanucDataCollector.Services
{
    public static class DeviceSignalMapper
    {
        /// <summary>
        /// 展示用地址。始终按结构化字段重算，避免库中脏 AddressRaw（含空格/括号）导致读错或错位。
        /// </summary>
        public static string BuildSiemensAddressRaw(SiemensSignalConfig s)
        {
            var area = (s.AddressType ?? "DB").Trim().ToUpperInvariant();
            var dt = (s.DataType ?? "Bool").Trim();
            var isString = string.Equals(dt, "String", StringComparison.OrdinalIgnoreCase)
                           || string.Equals(dt, "WString", StringComparison.OrdinalIgnoreCase);
            var strLen = s.Length > 0 ? s.Length : 1;

            if (area == "DB")
            {
                var db = s.DbNumber ?? 1;
                if (isString)
                    return $"DB{db}.DBB{s.StartByte} ({dt}[{strLen}])";
                if (string.Equals(dt, "Bool", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(dt, "Boolean", StringComparison.OrdinalIgnoreCase))
                    return $"DB{db}.DBX{s.StartByte}.{s.Bit ?? 0}";
                if (string.Equals(dt, "LReal", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(dt, "Double", StringComparison.OrdinalIgnoreCase))
                    return $"DB{db}.DBD{s.StartByte} (LReal)";
                if (string.Equals(dt, "Real", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(dt, "Float", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(dt, "DInt", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(dt, "DWord", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(dt, "UDInt", StringComparison.OrdinalIgnoreCase))
                    return $"DB{db}.DBD{s.StartByte}";
                if (string.Equals(dt, "Byte", StringComparison.OrdinalIgnoreCase))
                    return $"DB{db}.DBB{s.StartByte}";
                // Int / UInt / Word
                return $"DB{db}.DBW{s.StartByte}";
            }
            if (isString)
                return $"{area}{s.StartByte} ({dt}[{strLen}])";
            if (string.Equals(dt, "Bool", StringComparison.OrdinalIgnoreCase)
                || string.Equals(dt, "Boolean", StringComparison.OrdinalIgnoreCase))
                return $"{area}{s.StartByte}.{s.Bit ?? 0}";
            return $"{area}{s.StartByte}";
        }

        public static DeviceSignalDto FromFanuc(FanucSignalConfig s, string deviceType = "FANUC") => new()
        {
            Id = s.Id,
            DeviceConfigId = s.DeviceConfigId,
            DeviceType = deviceType,
            SignalName = s.SignalName,
            AddressType = s.AddressType,
            Address = s.Address,
            DataType = s.DataType,
            Length = s.Length,
            MinValue = s.MinValue,
            MaxValue = s.MaxValue,
            EnableAlarm = s.EnableAlarm,
            Enable = true,
            AddressRaw = $"{s.AddressType}[{s.Address}]"
        };

        public static DeviceSignalDto FromSiemens(SiemensSignalConfig s) => new()
        {
            Id = s.Id,
            DeviceConfigId = s.DeviceConfigId,
            DeviceType = "SIEMENS_S7",
            SignalName = s.SignalName,
            AddressType = s.AddressType,
            DbNumber = s.DbNumber,
            StartByte = s.StartByte,
            Bit = s.Bit,
            AddressRaw = BuildSiemensAddressRaw(s),
            DataType = s.DataType,
            Length = s.Length,
            MinValue = s.MinValue,
            MaxValue = s.MaxValue,
            EnableAlarm = s.EnableAlarm,
            Enable = s.Enable
        };

        public static void ApplyToFanuc(FanucSignalConfig target, DeviceSignalDto dto)
        {
            target.SignalName = dto.SignalName.Trim();
            target.AddressType = dto.AddressType?.Trim() ?? "";
            target.Address = dto.Address ?? 0;
            target.DataType = dto.DataType?.Trim() ?? "INT";
            target.Length = dto.Length > 0 ? dto.Length : 1;
            target.MinValue = dto.MinValue;
            target.MaxValue = dto.MaxValue;
            target.EnableAlarm = dto.EnableAlarm;
        }

        public static void ApplyToSiemens(SiemensSignalConfig target, DeviceSignalDto dto)
        {
            target.SignalName = dto.SignalName.Trim();
            target.AddressType = string.IsNullOrWhiteSpace(dto.AddressType) ? "DB" : dto.AddressType.Trim().ToUpperInvariant();
            target.DbNumber = target.AddressType == "DB" ? (dto.DbNumber ?? 1) : null;
            target.StartByte = dto.StartByte ?? 0;
            target.Bit = dto.Bit;
            target.DataType = string.IsNullOrWhiteSpace(dto.DataType) ? "Bool" : dto.DataType.Trim();
            target.Length = dto.Length > 0 ? dto.Length : 1;
            target.MinValue = dto.MinValue;
            target.MaxValue = dto.MaxValue;
            target.EnableAlarm = dto.EnableAlarm;
            target.Enable = dto.Enable;
            target.AddressRaw = BuildSiemensAddressRaw(target);
        }
    }
}
