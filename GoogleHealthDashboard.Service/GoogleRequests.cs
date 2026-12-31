using System.Net;
using System.Threading.RateLimiting;

namespace GoogleHealthDashboard;

internal static class GoogleRequests
{
    internal static bool Transient(HttpStatusCode? status) => status is null or HttpStatusCode.RequestTimeout
        or HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable
        or HttpStatusCode.GatewayTimeout;

    // Only for idempotent Health reads (including rollup POSTs) and refreshes, never consent or revocation.
    internal static async Task<HttpResponseMessage> SendAsync(HttpClient client, Func<HttpRequestMessage> create,
        CancellationToken ct, Action? retrying = null, RateLimiter? quota = null)
    {
        for (var attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            using var permit = quota == null ? null : await quota.AcquireAsync(1, ct);
            if (permit is { IsAcquired: false })
                throw new HttpRequestException("Google Health request limit reached.", null, HttpStatusCode.TooManyRequests);
            var delay = TimeSpan.FromMilliseconds(Random.Shared.Next(350, 700));
            using var request = create();
            try
            {
                var response = await client.SendAsync(request, ct);
                if (attempt != 0 || !Transient(response.StatusCode) && response.StatusCode != HttpStatusCode.TooManyRequests)
                    return response;
                if (response.StatusCode == HttpStatusCode.TooManyRequests) delay += TimeSpan.FromSeconds(1);
                var retryAfter = response.Headers.RetryAfter;
                var wait = retryAfter?.Delta ?? retryAfter?.Date - DateTimeOffset.UtcNow;
                if (wait > TimeSpan.FromSeconds(5)) return response;
                if (wait > delay) delay = wait.Value;
                response.Dispose();
            }
            catch (OperationCanceledException) when (attempt == 0 && !ct.IsCancellationRequested) { }
            catch (HttpRequestException e) when (attempt == 0 && e.StatusCode == null && !ct.IsCancellationRequested) { }
            retrying?.Invoke();
            await Task.Delay(delay, ct);
        }
    }
}
