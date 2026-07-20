using FanucDataCollector.Controllers.Models;
using FanucDataCollector.Services.Write;
using Microsoft.AspNetCore.Mvc;

namespace FanucDataCollector.Controllers
{
    /// <summary>
    /// 机器人信号写入 API（MES / 前端 / 第三方）。
    /// 支持 R / DI / DO / UO / GI / GO / PR_JOINT / PR_WORLD；队列满明确失败，不静默丢包。
    /// </summary>
    [ApiController]
    [Route("api/devices/{deviceName}/write")]
    [Produces("application/json")]
    public class RobotWriteController : ControllerBase
    {
        private readonly IRobotWriteService _writeService;
        private readonly ILogger<RobotWriteController> _logger;

        public RobotWriteController(IRobotWriteService writeService, ILogger<RobotWriteController> logger)
        {
            _writeService = writeService;
            _logger = logger;
        }

        /// <summary>
        /// 查询写入能力与当前队列压力
        /// </summary>
        [HttpGet("capabilities")]
        [ProducesResponseType(typeof(ApiResponse<RobotWriteCapabilitiesDto>), 200)]
        public async Task<IActionResult> GetCapabilities(string deviceName, CancellationToken ct)
        {
            try
            {
                var data = await _writeService.GetCapabilitiesAsync(deviceName, ct);
                return Ok(ApiResponse<RobotWriteCapabilitiesDto>.Ok(data));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "查询写入能力失败 Device={Device}", deviceName);
                return StatusCode(500, ApiResponse.Fail(ex.Message, ErrorCodes.InternalError));
            }
        }

        /// <summary>
        /// 单条写入
        /// </summary>
        /// <remarks>
        /// POST /api/devices/{deviceName}/write
        /// {
        ///   "addressType": "R",
        ///   "address": 10,
        ///   "value": 1.5,
        ///   "operator": "mes",
        ///   "reason": "set weld current"
        /// }
        /// </remarks>
        [HttpPost]
        [ProducesResponseType(typeof(ApiResponse<RobotWriteBatchResultDto>), 200)]
        [ProducesResponseType(typeof(ApiResponse), 400)]
        [ProducesResponseType(typeof(ApiResponse), 409)]
        [ProducesResponseType(typeof(ApiResponse), 503)]
        public async Task<IActionResult> WriteSingle(
            string deviceName,
            [FromBody] RobotWriteSingleRequest request,
            CancellationToken ct)
        {
            if (!ModelState.IsValid)
            {
                var errors = ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage).FirstOrDefault();
                return BadRequest(ApiResponse.Fail(errors ?? "请求参数不合法", ErrorCodes.InvalidParameter));
            }

            var batch = new RobotWriteBatchRequest
            {
                Commands = new List<RobotWriteItemRequest>
                {
                    new()
                    {
                        AddressType = request.AddressType,
                        Address = request.Address,
                        Value = request.Value,
                        BoolValue = request.BoolValue,
                        AxisValues = request.AxisValues,
                        Config = request.Config,
                        UserFrame = request.UserFrame,
                        UserTool = request.UserTool,
                        ClientTag = request.ClientTag
                    }
                },
                AllowUnconfiguredAddresses = request.AllowUnconfiguredAddresses,
                TimeoutMs = request.TimeoutMs,
                Operator = request.Operator,
                Reason = request.Reason
            };

            return await ExecuteBatch(deviceName, batch, ct);
        }

        /// <summary>
        /// 批量写入（推荐：一次请求多条，减少 STA 往返）
        /// </summary>
        [HttpPost("batch")]
        [ProducesResponseType(typeof(ApiResponse<RobotWriteBatchResultDto>), 200)]
        [ProducesResponseType(typeof(ApiResponse), 400)]
        [ProducesResponseType(typeof(ApiResponse), 409)]
        [ProducesResponseType(typeof(ApiResponse), 503)]
        public async Task<IActionResult> WriteBatch(
            string deviceName,
            [FromBody] RobotWriteBatchRequest request,
            CancellationToken ct)
        {
            if (!ModelState.IsValid)
            {
                var errors = ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage).FirstOrDefault();
                return BadRequest(ApiResponse.Fail(errors ?? "请求参数不合法", ErrorCodes.InvalidParameter));
            }

            return await ExecuteBatch(deviceName, request, ct);
        }

        private async Task<IActionResult> ExecuteBatch(
            string deviceName,
            RobotWriteBatchRequest request,
            CancellationToken ct)
        {
            try
            {
                var data = await _writeService.WriteBatchAsync(deviceName, request, ct);
                if (!data.Success)
                {
                    var partial = ApiResponse<RobotWriteBatchResultDto>.Fail(
                        $"写入完成但有 {data.Failed}/{data.Total} 条失败",
                        ErrorCodes.WriteFailed);
                    partial.Data = data;
                    return Ok(partial);
                }

                return Ok(ApiResponse<RobotWriteBatchResultDto>.Ok(data, "写入成功"));
            }
            catch (RobotWriteException ex)
            {
                _logger.LogWarning("【写入 API】业务失败 Device={Device} Code={Code} Msg={Msg}",
                    deviceName, ex.ErrorCode, ex.Message);

                return ex.ErrorCode switch
                {
                    ErrorCodes.DeviceNotFound => NotFound(ApiResponse.Fail(ex.Message, ex.ErrorCode)),
                    ErrorCodes.DeviceNotConnected => StatusCode(503, ApiResponse.Fail(ex.Message, ex.ErrorCode)),
                    ErrorCodes.WriteQueueFull => StatusCode(503, ApiResponse.Fail(ex.Message, ex.ErrorCode)),
                    ErrorCodes.WriteTimeout => StatusCode(504, ApiResponse.Fail(ex.Message, ex.ErrorCode)),
                    ErrorCodes.InvalidParameter or ErrorCodes.UnsupportedAddressType
                        => BadRequest(ApiResponse.Fail(ex.Message, ex.ErrorCode)),
                    _ => Conflict(ApiResponse.Fail(ex.Message, ex.ErrorCode))
                };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return StatusCode(499, ApiResponse.Fail("客户端取消请求", ErrorCodes.WriteTimeout));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "写入 API 异常 Device={Device}", deviceName);
                return StatusCode(500, ApiResponse.Fail(ex.Message, ErrorCodes.InternalError));
            }
        }
    }
}
