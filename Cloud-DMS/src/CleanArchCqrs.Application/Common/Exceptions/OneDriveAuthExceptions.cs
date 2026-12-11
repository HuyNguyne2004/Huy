namespace CleanArchCqrs.Application.Common.Exceptions;

public enum OneDriveAuthIssue
{
    ReconnectRequired,
    AppConfigInvalid
}

/// <summary>Lỗi xác thực/Graph của OneDrive đã được phân loại. Message không chứa thân phản hồi của Microsoft.</summary>
public abstract class OneDriveAuthException : Exception
{
    protected OneDriveAuthException(string message) : base(message) { }

    public static OneDriveAuthException? Find(Exception ex)
    {
        if (ex is OneDriveAuthException typed) return typed;
        if (ex is AggregateException aggregate)
        {
            foreach (var inner in aggregate.InnerExceptions)
            {
                var found = Find(inner);
                if (found is not null) return found;
            }
            return null;
        }
        return ex.InnerException is null ? null : Find(ex.InnerException);
    }
}

/// <summary>Tài khoản cần người dùng kết nối lại (refresh token hết hạn/bị thu hồi).</summary>
public sealed class OneDriveReauthRequiredException(string reason)
    : OneDriveAuthException("Tài khoản OneDrive cần kết nối lại.")
{
    public string Reason { get; } = reason;
}

/// <summary>Cấu hình ứng dụng Azure không hợp lệ (client secret/client id sai hoặc client không được phép).</summary>
public sealed class OneDriveAppConfigException(string reason)
    : OneDriveAuthException("Cấu hình ứng dụng OneDrive không hợp lệ.")
{
    public string Reason { get; } = reason;
}

/// <summary>Lỗi tạm thời phía Microsoft (429/5xx); có thể thử lại sau RetryAfter.</summary>
public sealed class OneDriveTransientAuthException(TimeSpan? retryAfter)
    : OneDriveAuthException("Microsoft OneDrive tạm thời không phản hồi, thử lại sau.")
{
    public TimeSpan? RetryAfter { get; } = retryAfter;
}

/// <summary>Không nhận diện được lỗi OneDrive.</summary>
public sealed class OneDriveUnknownAuthException(int? httpStatus)
    : OneDriveAuthException("Lỗi OneDrive không xác định.")
{
    public int? HttpStatus { get; } = httpStatus;
}
