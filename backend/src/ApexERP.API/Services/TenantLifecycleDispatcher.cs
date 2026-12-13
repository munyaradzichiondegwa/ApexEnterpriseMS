using System.Security.Cryptography;
using System.Net;
using System.Text;
using System.Text.Json;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.API.Services;

/// <summary>
/// Dispatches tenant backup/restore/provisioning/diagnostic jobs to a separately operated
/// worker. The API never receives database credentials or backup payloads from the worker.
/// </summary>
public sealed class TenantLifecycleDispatcher : BackgroundService
{
    private const int DispatchLeaseMinutes = 10;
    public const int MaxDispatchAttempts = 8;
    public const int MaxWorkerResponseBodyBytes = 16 * 1024;
    private const int MaxExternalJobReferenceLength = 200;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IHttpClientFactory _clients;
    private readonly IConfiguration _configuration;
    private readonly ILogger<TenantLifecycleDispatcher> _logger;

    public TenantLifecycleDispatcher(IServiceScopeFactory scopeFactory, IHttpClientFactory clients,
        IConfiguration configuration, ILogger<TenantLifecycleDispatcher> logger)
    {
        _scopeFactory = scopeFactory; _clients = clients; _configuration = configuration; _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var endpoint = _configuration["Operations:WorkerUrl"];
            var secret = _configuration["Operations:WorkerSecret"];
            if (string.IsNullOrWhiteSpace(endpoint) || string.IsNullOrWhiteSpace(secret))
            {
                await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken);
                continue;
            }

            try { await DispatchOneAsync(endpoint, secret, stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { _logger.LogError(ex, "Tenant lifecycle dispatch cycle failed."); }
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }

    private async Task DispatchOneAsync(string endpoint, string secret, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApexErpDbContext>();
        TenantLifecycleJob? job;
        using (db.SystemAccessScope("operations worker: claim tenant lifecycle job"))
        {
            var retryBefore = DateTime.UtcNow.AddMinutes(-DispatchLeaseMinutes);
            await db.TenantLifecycleJobs
                .Where(x => (x.Status == "Queued" || x.Status == "AwaitingProvider" || x.Status == "Dispatching") &&
                    x.StartedAt != null && x.StartedAt < retryBefore && x.DispatchAttempts >= MaxDispatchAttempts)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.Status, "Failed")
                    .SetProperty(x => x.CompletedAt, DateTime.UtcNow)
                    .SetProperty(x => x.ResultSummary, $"Dispatch attempts exhausted ({MaxDispatchAttempts}) after an expired worker lease."), ct);

            job = await db.TenantLifecycleJobs.AsNoTracking()
                .Where(x => x.DispatchAttempts < MaxDispatchAttempts &&
                    (((x.Status == "Queued" || x.Status == "AwaitingProvider") &&
                        (x.StartedAt == null || x.StartedAt < retryBefore)) ||
                     (x.Status == "Dispatching" && x.StartedAt != null && x.StartedAt < retryBefore)))
                .OrderBy(x => x.CreatedAt).FirstOrDefaultAsync(ct);
            if (job is null) return;
            var claimedAt = DateTime.UtcNow;
            var claimed = await db.TenantLifecycleJobs
                .Where(x => x.Id == job.Id && x.DispatchAttempts < MaxDispatchAttempts &&
                    (((x.Status == "Queued" || x.Status == "AwaitingProvider") &&
                        (x.StartedAt == null || x.StartedAt < retryBefore)) ||
                     (x.Status == "Dispatching" && x.StartedAt != null && x.StartedAt < retryBefore)))
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.Status, "Dispatching")
                    .SetProperty(x => x.StartedAt, claimedAt)
                    .SetProperty(x => x.DispatchAttempts, x => x.DispatchAttempts + 1), ct);
            if (claimed != 1) return;
        }

        var payload = JsonSerializer.Serialize(new
        {
            jobId = job.Id, tenantId = job.TenantId, jobType = job.JobType,
            requestedBy = job.RequestedBy, requestedAt = job.CreatedAt
        });
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var signature = Sign(secret, timestamp + "\n" + payload);
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        request.Headers.Add("X-Apex-Timestamp", timestamp);
        request.Headers.Add("X-Apex-Signature", signature);
        try
        {
            using var response = await _clients.CreateClient(nameof(TenantLifecycleDispatcher))
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            await using var responseStream = await response.Content.ReadAsStreamAsync(ct);
            var body = await ReadBoundedResponseBodyAsync(
                responseStream, MaxWorkerResponseBodyBytes, ct);
            using var inner = _scopeFactory.CreateScope();
            var updateDb = inner.ServiceProvider.GetRequiredService<ApexErpDbContext>();
            using var system = updateDb.SystemAccessScope("operations worker: record lifecycle dispatch result");
            var current = await updateDb.TenantLifecycleJobs.SingleOrDefaultAsync(x => x.Id == job.Id, ct);
            if (current is null || current.Status != "Dispatching") return; // A fast callback may already have advanced the job.
            if (response.IsSuccessStatusCode)
            {
                current.Status = "Dispatched";
                var workerReference = response.Headers.TryGetValues("X-Apex-Job-Reference", out var refs)
                    ? refs.FirstOrDefault()
                    : null;
                current.ExternalJobReference = workerReference is { Length: <= MaxExternalJobReferenceLength }
                    ? workerReference
                    : null;
                var summary = string.IsNullOrWhiteSpace(body)
                    ? "Accepted by configured operations worker."
                    : body[..Math.Min(body.Length, 2000)];
                if (workerReference?.Length > MaxExternalJobReferenceLength)
                    summary += " An oversized worker job reference was omitted.";
                current.ResultSummary = summary[..Math.Min(summary.Length, 2000)];
            }
            else
            {
                var transientFailure = IsTransientFailure(response.StatusCode);
                var retryAllowed = ShouldRetry(response.StatusCode, current.DispatchAttempts);
                current.Status = retryAllowed ? "Queued" : "Failed";
                current.CompletedAt = retryAllowed ? null : DateTime.UtcNow;
                current.StartedAt = DateTime.UtcNow;
                current.ResultSummary = $"Worker returned {(int)response.StatusCode}: {body[..Math.Min(body.Length, 1000)]}" +
                    (retryAllowed
                        ? $" Retry {current.DispatchAttempts + 1} will be attempted after {DispatchLeaseMinutes} minutes."
                        : transientFailure ? $" Dispatch attempts exhausted ({MaxDispatchAttempts})." : "");
            }
            await updateDb.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            using var inner = _scopeFactory.CreateScope();
            var updateDb = inner.ServiceProvider.GetRequiredService<ApexErpDbContext>();
            using var system = updateDb.SystemAccessScope("operations worker: record dispatch failure");
            var current = await updateDb.TenantLifecycleJobs.SingleOrDefaultAsync(x => x.Id == job.Id, ct);
            if (current != null && current.Status == "Dispatching")
            {
                // Dispatch is at-least-once: the worker must deduplicate on the stable jobId in
                // the signed payload because a timeout can occur after the worker accepted it.
                var retryAllowed = HasAttemptsRemaining(current.DispatchAttempts);
                current.Status = retryAllowed ? "Queued" : "Failed";
                current.StartedAt = DateTime.UtcNow;
                current.CompletedAt = retryAllowed ? null : DateTime.UtcNow;
                current.ResultSummary = retryAllowed
                    ? $"Dispatch attempt {current.DispatchAttempts} failed; retry will be attempted after {DispatchLeaseMinutes} minutes: " +
                        ex.Message[..Math.Min(ex.Message.Length, 850)]
                    : $"Dispatch attempts exhausted ({MaxDispatchAttempts}). Last error: " +
                        ex.Message[..Math.Min(ex.Message.Length, 850)];
                await updateDb.SaveChangesAsync(ct);
            }
            _logger.LogError(ex, "Unable to dispatch tenant lifecycle job {JobId}.", job.Id);
        }
    }

    /// <summary>
    /// Reads at most maxBytes plus one byte so a remote worker cannot force the API
    /// to buffer an unbounded response body. The marker is retained in the audit summary.
    /// </summary>
    public static async Task<string> ReadBoundedResponseBodyAsync(
        Stream stream, int maxBytes, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (maxBytes < 1 || maxBytes > 1024 * 1024)
            throw new ArgumentOutOfRangeException(nameof(maxBytes));

        var buffer = new byte[maxBytes + 1];
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct);
            if (read == 0) break;
            total += read;
        }

        var truncated = total > maxBytes;
        var body = Encoding.UTF8.GetString(buffer, 0, Math.Min(total, maxBytes));
        return truncated ? body + $"\n[worker response truncated at {maxBytes} bytes]" : body;
    }

    public static bool IsTransientFailure(HttpStatusCode statusCode) =>
        (int)statusCode >= 500 ||
        statusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests;

    public static bool HasAttemptsRemaining(int dispatchAttempts) =>
        dispatchAttempts >= 0 && dispatchAttempts < MaxDispatchAttempts;

    public static bool ShouldRetry(HttpStatusCode statusCode, int dispatchAttempts) =>
        IsTransientFailure(statusCode) && HasAttemptsRemaining(dispatchAttempts);

    public static string Sign(string secret, string value) =>
        Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(value)));
}
