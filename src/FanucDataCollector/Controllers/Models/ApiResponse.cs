namespace FanucDataCollector.Controllers.Models
{
    /// <summary>
    /// 统一 API 响应模型
    /// </summary>
    public class ApiResponse<T>
    {
        public bool Success { get; set; }
        public string? Message { get; set; }
        public T? Data { get; set; }
        public string? ErrorCode { get; set; }

        public static ApiResponse<T> Ok(T data, string? message = null) => new()
        {
            Success = true,
            Data = data,
            Message = message
        };

        public static ApiResponse<T> Fail(string message, string? errorCode = null) => new()
        {
            Success = false,
            Message = message,
            ErrorCode = errorCode
        };
    }

    /// <summary>
    /// 无数据的统一响应
    /// </summary>
    public class ApiResponse : ApiResponse<object>
    {
        public static ApiResponse Ok(string? message = null) => new()
        {
            Success = true,
            Message = message
        };

        public new static ApiResponse Fail(string message, string? errorCode = null) => new()
        {
            Success = false,
            Message = message,
            ErrorCode = errorCode
        };
    }

    /// <summary>
    /// 错误码常量
    /// </summary>
    public static class ErrorCodes
    {
        public const string InvalidParameter = "INVALID_PARAMETER";
        public const string SessionNotFound = "SESSION_NOT_FOUND";
        public const string SessionFinished = "SESSION_FINISHED";
        public const string SessionHasProduct = "SESSION_HAS_PRODUCT";
        public const string SnapshotNotFound = "SNAPSHOT_NOT_FOUND";
        public const string ProductNotFound = "PRODUCT_NOT_FOUND";
        public const string DuplicateProduct = "DUPLICATE_PRODUCT";
        public const string InternalError = "INTERNAL_ERROR";
        public const string DeviceNotFound = "DEVICE_NOT_FOUND";
        public const string DeviceNotConnected = "DEVICE_NOT_CONNECTED";
        public const string WriteFailed = "WRITE_FAILED";
        public const string WriteTimeout = "WRITE_TIMEOUT";
        public const string WriteQueueFull = "WRITE_QUEUE_FULL";
        public const string UnsupportedAddressType = "UNSUPPORTED_ADDRESS_TYPE";
        public const string ModuleDisabled = "MODULE_DISABLED";
        public const string WorkOrderNotFound = "WORK_ORDER_NOT_FOUND";
        public const string WorkOrderTypeNotFound = "WORK_ORDER_TYPE_NOT_FOUND";
        public const string DuplicateWorkOrder = "DUPLICATE_WORK_ORDER";
        public const string RecipeNotFound = "RECIPE_NOT_FOUND";
        public const string RecipeDownloadNotFound = "RECIPE_DOWNLOAD_NOT_FOUND";
    }
}