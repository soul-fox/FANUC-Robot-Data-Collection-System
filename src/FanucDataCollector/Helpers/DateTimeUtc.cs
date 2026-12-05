namespace FanucDataCollector.Helpers
{
    /// <summary>
    /// 业务写入多用 <see cref="DateTime.UtcNow"/>；MySQL datetime 读回为 Unspecified。
    /// API 序列化前标记为 UTC，才能输出带 Z 的 ISO，前端 dayjs 才会按本地时区展示。
    /// 注意：用户录入的计划时间（墙钟）不要走此转换。
    /// </summary>
    public static class DateTimeUtc
    {
        public static DateTime AssumeUtc(DateTime dt) =>
            dt.Kind switch
            {
                DateTimeKind.Utc => dt,
                DateTimeKind.Local => dt.ToUniversalTime(),
                _ => DateTime.SpecifyKind(dt, DateTimeKind.Utc)
            };

        public static DateTime? AssumeUtc(DateTime? dt) =>
            dt.HasValue ? AssumeUtc(dt.Value) : null;
    }
}
