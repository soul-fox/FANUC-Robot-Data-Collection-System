using FanucDataCollector.Controllers.Models;
using FanucDataCollector.Services.Product;
using Microsoft.AspNetCore.Mvc;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;

namespace FanucDataCollector.Controllers
{
    /// <summary>
    /// 产品追溯 API（B6 核心接口）
    /// </summary>
    [ApiController]
    [Route("api/traceability/products")]
    [Produces("application/json")]
    public class ProductTraceabilityController : ControllerBase
    {
        private readonly IProductTraceabilityService _traceService;
        private readonly ILogger<ProductTraceabilityController> _logger;

        public ProductTraceabilityController(
            IProductTraceabilityService traceService,
            ILogger<ProductTraceabilityController> logger)
        {
            _traceService = traceService;
            _logger = logger;
        }

        /// <summary>
        /// 获取产品全生命周期追溯报告
        /// </summary>
        /// <remarks>
        /// 返回内容包括：
        /// - 产品基本信息和动态属性
        /// - 关联的主会话列表（SessionSummaryDto，无循环引用）
        /// - 关联的快照/录制窗口列表（SnapshotSummaryDto，无循环引用）
        /// - 完整时间线（按时间升序）
        /// - 统计摘要（会话数、录制窗口数、报警次数等）
        /// </remarks>
        [HttpGet("{productId}/report")]
        [ProducesResponseType(typeof(ApiResponse<ProductTraceReport>), 200)]
        [ProducesResponseType(typeof(ApiResponse), 404)]
        [ProducesResponseType(typeof(ApiResponse), 500)]
        public async Task<IActionResult> GetFullTraceReport(long productId)
        {
            _logger.LogInformation("【追溯API】查询产品追溯报告, ProductId={ProductId}", productId);

            try
            {
                var report = await _traceService.GetFullTraceAsync(productId);
                return Ok(ApiResponse<ProductTraceReport>.Ok(
                    report,
                    $"产品 {report.ProductCode} 追溯报告查询成功"));
            }
            catch (ArgumentException ex)
            {
                return NotFound(ApiResponse.Fail(ex.Message, ErrorCodes.ProductNotFound));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "获取追溯报告失败, ProductId={ProductId}", productId);
                return StatusCode(500, ApiResponse.Fail(
                    "服务器内部错误",
                    ErrorCodes.InternalError));
            }
        }

        /// <summary>
        /// 获取产品生产过程中的 InfluxDB 高频时序数据
        /// </summary>
        /// <param name="productId">产品ID</param>
        /// <param name="signalNames">
        /// 信号名称过滤，逗号分隔（不传=返回所有信号）
        /// 例如：R1,R2,DO1
        /// </param>
        /// <param name="startTime">
        /// 查询起始时间（不传=自动使用产品开始时间）。
        /// 无时区后缀时按 UTC 解析（与库内会话时间一致），例如 2026-07-11T00:00:00 或 …Z / +08:00。
        /// </param>
        /// <param name="endTime">
        /// 查询结束时间（不传=自动使用产品结束时间）
        /// </param>
        /// <param name="aggregateWindow">
        /// 聚合窗口（强烈建议查询超过10分钟时传此参数）
        /// 可选值：5s / 10s / 30s / 1m / 5m / 10m / 30m / 1h
        /// 不传 = 系统根据时间跨度自动推荐
        /// </param>
        /// <param name="maxPoints">
        /// 最大返回数据点数（默认5000，最大20000）
        /// </param>
        [HttpGet("{productId}/timeseries")]
        [ProducesResponseType(typeof(ApiResponse<TimeSeriesQueryResult>), 200)]
        [ProducesResponseType(typeof(ApiResponse), 400)]
        [ProducesResponseType(typeof(ApiResponse), 408)]
        [ProducesResponseType(typeof(ApiResponse), 500)]
        public async Task<IActionResult> GetTimeSeriesData(
            long productId,
            [FromQuery] string? signalNames = null,
            [FromQuery] string? startTime = null,
            [FromQuery] string? endTime = null,
            [FromQuery] string? aggregateWindow = null,
            [FromQuery] int maxPoints = 5000)
        {
            // 用字符串接参：避免 DateTime 无 Z 时被绑成本地时区再 ToUniversalTime 导致窗口漂移
            if (!TryParseUtcQueryTime(startTime, out var startUtc, out var startError))
            {
                return BadRequest(ApiResponse.Fail(
                    startError ?? "startTime 格式无效",
                    ErrorCodes.InvalidParameter));
            }

            if (!TryParseUtcQueryTime(endTime, out var endUtc, out var endError))
            {
                return BadRequest(ApiResponse.Fail(
                    endError ?? "endTime 格式无效",
                    ErrorCodes.InvalidParameter));
            }

            // ==================== 参数校验 ====================
            if (startUtc.HasValue && endUtc.HasValue && startUtc >= endUtc)
            {
                return BadRequest(ApiResponse.Fail(
                    "startTime 必须早于 endTime",
                    ErrorCodes.InvalidParameter));
            }

            if (maxPoints is < 100 or > 20000)
            {
                return BadRequest(ApiResponse.Fail(
                    "maxPoints 范围必须在 100 ~ 20000 之间",
                    ErrorCodes.InvalidParameter));
            }

            _logger.LogInformation(
                "【追溯API】查询时序数据 ProductId={ProductId} | " +
                "Signals={Signals} | Start={Start} | End={End} | " +
                "Aggregate={Agg} | MaxPoints={Max}",
                productId, signalNames ?? "全部",
                startUtc?.ToString("yyyy-MM-ddTHH:mm:ssZ") ?? "自动",
                endUtc?.ToString("yyyy-MM-ddTHH:mm:ssZ") ?? "自动",
                aggregateWindow ?? "自动",
                maxPoints);

            try
            {
                var signalList = string.IsNullOrEmpty(signalNames)
                    ? null
                    : new List<string>(signalNames.Split(',',
                        StringSplitOptions.RemoveEmptyEntries |
                        StringSplitOptions.TrimEntries));

                var result = await _traceService.GetTimeSeriesDataAsync(
                    productId,
                    startUtc,
                    endUtc,
                    signalList,
                    aggregateWindow,
                    maxPoints);

                // 构建友好的提示消息
                var message = result.IsAggregated
                    ? $"共 {result.PointCount} 条聚合数据（窗口={result.AggregateWindow}）" +
                      (result.IsTruncated ? $"，已截断至 {maxPoints} 条" : "")
                    : $"共 {result.PointCount} 条原始数据" +
                      (result.IsTruncated ? $"，已截断至 {maxPoints} 条，建议传入 aggregateWindow 参数" : "");

                return Ok(ApiResponse<TimeSeriesQueryResult>.Ok(result, message));
            }
            catch (TimeoutException ex)
            {
                return StatusCode(408, ApiResponse.Fail(ex.Message, "QUERY_TIMEOUT"));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "获取时序数据失败, ProductId={ProductId}", productId);
                return StatusCode(500, ApiResponse.Fail(
                    "服务器内部错误",
                    ErrorCodes.InternalError));
            }
        }

        /// <summary>
        /// 解析查询时间：无时区按 UTC；带 Z / 偏移则换算为 UTC。
        /// </summary>
        private static bool TryParseUtcQueryTime(
            string? value,
            out DateTime? utc,
            out string? error)
        {
            utc = null;
            error = null;
            if (string.IsNullOrWhiteSpace(value))
                return true;

            if (DateTimeOffset.TryParse(
                    value,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var dto))
            {
                utc = dto.UtcDateTime;
                return true;
            }

            error = $"无法解析时间：{value}";
            return false;
        }
    }
}