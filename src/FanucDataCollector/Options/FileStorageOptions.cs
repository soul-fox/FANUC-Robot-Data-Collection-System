namespace FanucDataCollector.Options
{
    /// <summary>本地文件/图片存储（大屏点检示意图等）。</summary>
    public class FileStorageOptions
    {
        public const string SectionName = "FileStorage";

        /// <summary>物理根目录。相对路径相对 ContentRoot；可配绝对路径如 D:/fanuc-media。</summary>
        public string RootPath { get; set; } = "App_Data/media";

        /// <summary>对外 URL 前缀，如 /media。</summary>
        public string RequestPath { get; set; } = "/media";

        /// <summary>单文件最大 MB。</summary>
        public int MaxSizeMb { get; set; } = 8;

        /// <summary>允许的扩展名（小写，含点）。</summary>
        public string[] AllowedExtensions { get; set; } =
            { ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp" };
    }
}
