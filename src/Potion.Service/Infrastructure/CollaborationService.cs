using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Potion.Service.Infrastructure;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace Potion.Service.Hubs;

public class CollaborationOptions
{
    public int MaxConcurrentUsers { get; set; } = 50;
    public bool EnableRealTimeAlerts { get; set; } = true;
}

public class CollaborationHub : Hub
{
    private const int MaxMessageLength = 2000;
    private const int MaxAlertTypeLength = 64;

    private readonly ILogger<CollaborationHub> _logger;
    private readonly CollaborationService _collaborationService;

    public CollaborationHub(
        ILogger<CollaborationHub> logger,
        CollaborationService collaborationService)
    {
        _logger = logger;
        _collaborationService = collaborationService;
    }

    public override async Task OnConnectedAsync()
    {
        var userId = Context.UserIdentifier ?? Context.ConnectionId;
        if (!await _collaborationService.UserConnectedAsync(userId, Context.ConnectionId))
        {
            _logger.LogWarning("Rejected connection {ConnectionId}: concurrent user limit reached", Context.ConnectionId);
            Context.Abort();
            return;
        }
        await Groups.AddToGroupAsync(Context.ConnectionId, "system-monitors");

        _logger.LogInformation("User connected: {UserId}", userId);
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        await _collaborationService.UserDisconnectedAsync(Context.ConnectionId);

        _logger.LogInformation("User disconnected: {ConnectionId}", Context.ConnectionId);
        await base.OnDisconnectedAsync(exception);
    }

    public async Task SubscribeToAlerts(string alertType)
    {
        // Anonymous clients can join arbitrary alert groups; bound the name so
        // one connection cannot accumulate an unbounded set of memberships.
        if (string.IsNullOrWhiteSpace(alertType) || alertType.Length > MaxAlertTypeLength)
        {
            return;
        }
        if (!_collaborationService.TryAddAlertSubscription(Context.ConnectionId, alertType))
        {
            return;
        }
        await Groups.AddToGroupAsync(Context.ConnectionId, $"alerts-{alertType}");
        await Clients.Caller.SendAsync("Subscribed", alertType);
    }

    public async Task UnsubscribeFromAlerts(string alertType)
    {
        if (string.IsNullOrWhiteSpace(alertType) || alertType.Length > MaxAlertTypeLength)
        {
            return;
        }
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, $"alerts-{alertType}");
        _collaborationService.RemoveAlertSubscription(Context.ConnectionId, alertType);
        await Clients.Caller.SendAsync("Unsubscribed", alertType);
    }

    public async Task SendMessage(string message)
    {
        // Anonymous clients can reach this hub method; cap the payload so a
        // single connection cannot amplify an arbitrarily large message to
        // every connected client.
        if (string.IsNullOrWhiteSpace(message) || message.Length > MaxMessageLength)
        {
            return;
        }
        var userId = Context.UserIdentifier ?? Context.ConnectionId;
        await _collaborationService.BroadcastMessageAsync(userId, message);
    }

}

public class CollaborationService : IDisposable, IAsyncDisposable
{
    internal const int MaxAlertSubscriptionsPerConnection = 32;

    private sealed class AlertSubscriptionSet
    {
        public object SyncRoot { get; } = new();
        public HashSet<string> Types { get; } = new(StringComparer.Ordinal);
    }

    private readonly ILogger<CollaborationService> _logger;
    private readonly CollaborationOptions _options;
    private readonly IHubContext<CollaborationHub> _hubContext;
    private readonly ISystemHealthMonitor _healthMonitor;
    private readonly ConcurrentDictionary<string, UserSession> _activeUsers = new();
    private readonly ConcurrentDictionary<string, AlertSubscriptionSet> _alertSubscriptions = new();
    private readonly PeriodicAsyncLoop _healthBroadcastLoop;
    private static readonly TimeSpan HealthBroadcastInterval = TimeSpan.FromMinutes(1);

    public CollaborationService(
        ILogger<CollaborationService> logger,
        IOptions<CollaborationOptions> options,
        IHubContext<CollaborationHub> hubContext,
        ISystemHealthMonitor healthMonitor,
        AnomalyDetector anomalyDetector,
        RemediationExecutionStats executionStats)
    {
        _logger = logger;
        _options = options.Value;
        _hubContext = hubContext;
        _healthMonitor = healthMonitor;
        healthMonitor.HealthAlert += (_, alert) =>
        {
            // Fire-and-forget: alert fan-out must not block the monitor loop.
            _ = BroadcastAlertAsync(alert.Component, alert.Message, alert);
        };
        anomalyDetector.AnomalyDetected += (_, anomaly) =>
        {
            _ = NotifyAnomalyDetectedAsync(anomaly.AnomalyType, anomaly.Score, anomaly);
        };
        executionStats.TaskCompleted += (_, task) =>
        {
            _ = NotifyTaskCompletedAsync(task.TaskName, task.Success, task);
        };
        _healthBroadcastLoop = new PeriodicAsyncLoop(
            HealthBroadcastInterval,
            HealthBroadcastInterval,
            _ => BroadcastHealthTickAsync(),
            ex => _logger.LogError(ex, "Health broadcast iteration failed"));
    }

    private async Task BroadcastHealthTickAsync()
    {
        if (GetActiveUserCount() == 0)
        {
            return;
        }

        try
        {
            var snapshot = await _healthMonitor.GetCurrentHealthAsync(CancellationToken.None);
            await BroadcastSystemHealthAsync(snapshot);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to broadcast system health to collaboration clients");
        }
    }

    public void Dispose()
    {
        _healthBroadcastLoop.CancelNow();
    }

    // Preferred shutdown path: the host awaits IAsyncDisposable, so the
    // in-flight broadcast finishes before the service provider (and the
    // SignalR context it uses) is torn down. Sync Dispose stays as the
    // non-blocking fallback for containers that cannot await.
    public async ValueTask DisposeAsync()
    {
        await _healthBroadcastLoop.DisposeAsync().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }

    public async Task<bool> UserConnectedAsync(string userId, string connectionId)
    {
        // Rejected connections must never enter _activeUsers: an aborted transport
        // may not raise OnDisconnectedAsync, which would leak a ghost session.
        if (_activeUsers.Count >= _options.MaxConcurrentUsers)
        {
            return false;
        }

        var session = new UserSession
        {
            UserId = userId,
            ConnectionId = connectionId,
            ConnectedAt = DateTimeOffset.UtcNow,
            IsActive = true
        };

        // Keyed by connection: one user may hold several live connections and
        // each must count independently so one disconnect does not drop the rest.
        _activeUsers[connectionId] = session;

        await BroadcastUserCountAsync();
        await _hubContext.Clients.All.SendAsync("UserConnected", userId);
        return true;
    }

    public async Task UserDisconnectedAsync(string connectionId)
    {
        _alertSubscriptions.TryRemove(connectionId, out _);
        if (_activeUsers.TryRemove(connectionId, out var session))
        {
            session.IsActive = false;
            await BroadcastUserCountAsync();
            await _hubContext.Clients.All.SendAsync("UserDisconnected", session.UserId);
        }
    }

    internal bool TryAddAlertSubscription(string connectionId, string alertType)
    {
        var subscriptions = _alertSubscriptions.GetOrAdd(connectionId, _ => new AlertSubscriptionSet());
        lock (subscriptions.SyncRoot)
        {
            if (!subscriptions.Types.Add(alertType))
            {
                return true;
            }
            if (subscriptions.Types.Count <= MaxAlertSubscriptionsPerConnection)
            {
                return true;
            }
            subscriptions.Types.Remove(alertType);
            return false;
        }
    }

    internal void RemoveAlertSubscription(string connectionId, string alertType)
    {
        if (!_alertSubscriptions.TryGetValue(connectionId, out var subscriptions))
        {
            return;
        }
        lock (subscriptions.SyncRoot)
        {
            subscriptions.Types.Remove(alertType);
        }
    }

    public async Task BroadcastAlertAsync(string alertType, string message, object? data = null)
    {
        if (!_options.EnableRealTimeAlerts) return;

        // Callers fire-and-forget this method from health-monitor events; a
        // SignalR send failure must not surface as an unobserved task exception.
        try
        {
            await _hubContext.Clients.Group($"alerts-{alertType}").SendAsync("Alert", new
            {
                Type = alertType,
                Message = message,
                Data = data,
                Timestamp = DateTimeOffset.UtcNow
            });

            _logger.LogInformation("Broadcasted alert: {Type} - {Message}", alertType, message);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to broadcast alert {AlertType} to collaboration clients", alertType);
        }
    }

    public async Task BroadcastSystemHealthAsync(object healthData)
    {
        await _hubContext.Clients.Group("system-monitors").SendAsync("SystemHealthUpdate", healthData);
    }

    public async Task BroadcastMessageAsync(string userId, string message)
    {
        var chatMessage = new
        {
            UserId = userId,
            Message = message,
            Timestamp = DateTimeOffset.UtcNow
        };

        await _hubContext.Clients.All.SendAsync("ChatMessage", chatMessage);
        _logger.LogInformation("Broadcasted chat message from {UserId}", userId);
    }

    public async Task NotifyAnomalyDetectedAsync(string anomalyType, double severity, object details)
    {
        await BroadcastAlertAsync("anomaly", $"Anomaly detected: {anomalyType}", new
        {
            AnomalyType = anomalyType,
            Severity = severity,
            Details = details
        });
    }

    public async Task NotifyTaskCompletedAsync(string taskName, bool success, object? result = null)
    {
        await BroadcastAlertAsync("task", $"Task {taskName} {(success ? "completed" : "failed")}", new
        {
            TaskName = taskName,
            Success = success,
            Result = result
        });
    }

    private async Task BroadcastUserCountAsync()
    {
        var activeCount = _activeUsers.Count(u => u.Value.IsActive);
        await _hubContext.Clients.All.SendAsync("ActiveUserCount", activeCount);
    }

    public IEnumerable<UserSession> GetActiveUsers()
    {
        return _activeUsers.Values.Where(u => u.IsActive);
    }

    public int GetActiveUserCount()
    {
        return _activeUsers.Count(u => u.Value.IsActive);
    }
}

public class UserSession
{
    public string UserId { get; set; } = string.Empty;
    public string ConnectionId { get; set; } = string.Empty;
    public DateTimeOffset ConnectedAt { get; set; }
    public bool IsActive { get; set; }
}
