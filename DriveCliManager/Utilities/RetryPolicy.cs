using System.Net;
using Google;

namespace DriveCliManager.Utilities;

public static class RetryPolicy
{
    public static async Task<T> ExecuteAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken,
        int maxAttempts = 4)
    {
        var delay = TimeSpan.FromMilliseconds(500);

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await operation(cancellationToken);
            }
            catch (Exception ex) when (attempt < maxAttempts && IsTransient(ex, cancellationToken))
            {
                var jitter = TimeSpan.FromMilliseconds(Random.Shared.Next(50, 250));
                await Task.Delay(delay + jitter, cancellationToken);
                delay = TimeSpan.FromMilliseconds(Math.Min(delay.TotalMilliseconds * 2, 8_000));
            }
        }
    }

    private static bool IsTransient(Exception exception, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        return exception switch
        {
            GoogleApiException googleApiException => IsTransientGoogleApiException(googleApiException),
            HttpRequestException => true,
            IOException => true,
            TaskCanceledException => true,
            _ => false
        };
    }

    private static bool IsTransientGoogleApiException(GoogleApiException exception)
    {
        var statusCode = (int)exception.HttpStatusCode;
        if (statusCode == 429 || statusCode >= 500)
        {
            return true;
        }

        if (exception.HttpStatusCode != HttpStatusCode.Forbidden)
        {
            return false;
        }

        return exception.Error?.Errors?.Any(error =>
            string.Equals(error.Reason, "rateLimitExceeded", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(error.Reason, "userRateLimitExceeded", StringComparison.OrdinalIgnoreCase)) == true;
    }
}
