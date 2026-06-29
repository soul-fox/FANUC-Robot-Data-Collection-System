using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Text.Json.Serialization;
using System.Text.Json;

namespace FanucDataCollector.Options
{
    public class DeviceConfigJsonConverter : JsonConverter<DeviceConfig>
    {
        public override DeviceConfig? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.StartObject)
                throw new JsonException();

            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;

            if (!root.TryGetProperty("DeviceType", out var typeProperty))
                throw new JsonException("Missing DeviceType property");

            var deviceType = typeProperty.GetString();

            DeviceConfig? deviceConfig = deviceType switch
            {
                "FANUC" => JsonSerializer.Deserialize<FanucConfig>(root.GetRawText(), options),
                // 后面添加其他设备，例如：
                // "SIEMENS_S7" => JsonSerializer.Deserialize<SiemensS7Config>(root.GetRawText(), options),
                // "MODBUS_TCP" => JsonSerializer.Deserialize<ModbusTcpConfig>(root.GetRawText(), options),
                _ => throw new JsonException($"Unknown DeviceType: {deviceType}")
            };

            return deviceConfig;
        }

        public override void Write(Utf8JsonWriter writer, DeviceConfig value, JsonSerializerOptions options)
        {
            JsonSerializer.Serialize(writer, value, value.GetType(), options);
        }
    }
}
