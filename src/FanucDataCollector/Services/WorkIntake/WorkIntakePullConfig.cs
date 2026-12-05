using System.Text.Json.Serialization;

namespace FanucDataCollector.Services.WorkIntake
{
    /// <summary>存于 work_intake_profiles.pull_config_json（PullApi 通道）</summary>
    public class WorkIntakePullConfig
    {
        public string BaseUrl { get; set; } = string.Empty;
        /// <summary>GET | POST。GET 参数走 URL Query；POST 参数走 JSON Body。</summary>
        public string Method { get; set; } = "GET";
        /// <summary>相对路径，如 /api/orders</summary>
        public string? Path { get; set; }
        /// <summary>None / Bearer / Basic / Header</summary>
        public string AuthType { get; set; } = "None";
        public string? AuthHeader { get; set; }
        /// <summary>Bearer token / Basic 的 user:pass / 自定义 Header 值</summary>
        public string? AuthValue { get; set; }
        public int PollIntervalSeconds { get; set; } = 60;
        /// <summary>响应中数组路径，点号分隔；空则自动推断（根数组 / data / items）</summary>
        public string? ItemsJsonPath { get; set; }
        /// <summary>GET：URL 查询参数；POST：合并进 JSON Body</summary>
        public Dictionary<string, string>? Query { get; set; }
        /// <summary>POST 静态 Body 字段（可与 Query、pull-now 覆盖合并；同名后者覆盖）</summary>
        public Dictionary<string, string>? Body { get; set; }
        public Dictionary<string, string>? Headers { get; set; }
        /// <summary>是否参与后台轮询（仍可手动 pull-now）</summary>
        public bool EnablePoll { get; set; } = true;
    }

    public static class WorkIntakePullConfigParser
    {
        private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        public static WorkIntakePullConfig? Parse(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                return System.Text.Json.JsonSerializer.Deserialize<WorkIntakePullConfig>(json, JsonOptions);
            }
            catch
            {
                return null;
            }
        }

        public static string Serialize(WorkIntakePullConfig cfg) =>
            System.Text.Json.JsonSerializer.Serialize(cfg, JsonOptions);
    }
}
