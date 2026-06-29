using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;

namespace FanucDataCollector
{
    public class Program
    {
        public static void Main(string[] args)
        {
            // ==================== Serilog 配置 ====================
            Log.Logger = new LoggerConfiguration()
                .MinimumLevel.Debug()                    // 日志最低级别
                .Enrich.FromLogContext()
                .WriteTo.Console()                       // 输出到控制台
                .WriteTo.File("../../Logs/log-.txt",           // 输出到文件，每天一个文件
                    rollingInterval: RollingInterval.Day,
                    retainedFileCountLimit: 7)           // 保留最近7天日志
                .CreateLogger();

            try
            {
                Log.Information("=== FanucDataCollector 服务启动 ===");

                var builder = Host.CreateApplicationBuilder(args);

                // 注册 Worker 服务
                builder.Services.AddHostedService<Worker>();

                var host = builder.Build();
                host.Run();
            }
            catch (Exception ex)
            {
                Log.Fatal(ex, "服务发生致命错误并终止");
            }
            finally
            {
                Log.CloseAndFlush(); // 确保日志全部写入
            }
        }
    }
}