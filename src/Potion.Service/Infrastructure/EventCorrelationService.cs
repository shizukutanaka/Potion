using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Potion.Service.Options;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace Potion.Service.Infrastructure;

public class EventCorrelationOptions
{
    public bool Enabled { get; set; } = false;
    public int CorrelationWindowMinutes { get; set; } = 5;
    public int MaxEventsToCorrelate { get; set; } = 1000;
}

public class EventCorrelationService : IHostedService, IDisposable
{
    private static readonly IReadOnlyDictionary<string, string> MetricEventTypes = new Dictionary<string, string>
    {
        ["CpuUsage"] = "cpu_usage",
        ["MemoryUsage"] = "memory_usage",
        ["DiskUsage"] = "disk_usage",
        ["BytesReceivedPerSec"] = "network_bytes_per_sec",
        ["BytesSentPerSec"] = "network_bytes_per_sec",
    };

    private readonly ILogger<EventCorrelationService> _logger;
    private readonly EventCorrelationOptions _options;
    private readonly ISystemHealthMonitor _healthMonitor;
    private readonly EventCorrelationStats _stats;
    private readonly ConcurrentQueue<SystemEvent> _eventBuffer = new();
    private readonly List<CorrelationRule> _rules = new();
    // Per-rule last-reported timestamp: a persistent condition would
    // otherwise re-log the same correlation every window indefinitely.
    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastCorrelationAt = new();
    private static readonly TimeSpan CorrelationCooldown = TimeSpan.FromMinutes(15);
    private PeriodicAsyncLoop? _correlationLoop;

    public EventCorrelationService(
        ILogger<EventCorrelationService> logger,
        IOptions<EventCorrelationOptions> options,
        ISystemHealthMonitor healthMonitor,
        EventCorrelationStats stats)
    {
        _logger = logger;
        _options = options.Value;
        _healthMonitor = healthMonitor;
        _stats = stats;
        InitializeRules();
        _stats.SetActiveRuleCount(_rules.Count);
    }

    private void InitializeRules()
    {
        // Default correlation rules
        _rules.Add(new CorrelationRule
        {
            Name = "High CPU + Memory Pressure",
            Conditions = new List<EventCondition>
            {
                new EventCondition { EventType = "cpu_usage", Operator = ">", Threshold = 90.0 },
                new EventCondition { EventType = "memory_usage", Operator = ">", Threshold = 85.0 }
            },
            Severity = "Critical",
            Description = "System under extreme resource pressure"
        });

        _rules.Add(new CorrelationRule
        {
            Name = "Network + Disk Pressure",
            Conditions = new List<EventCondition>
            {
                new EventCondition { EventType = "network_bytes_per_sec", Operator = ">", Threshold = 100000000 }, // 100MB/s
                new EventCondition { EventType = "disk_usage", Operator = ">", Threshold = 90.0 }
            },
            Severity = "High",
            Description = "High I/O activity detected"
        });

        _rules.Add(new CorrelationRule
        {
            Name = "Alert Storm",
            Conditions = new List<EventCondition>
            {
                // health.alert events are recorded by OnHealthAlert; a burst
                // of them in the window means several components are failing.
                new EventCondition { EventType = "health.alert", Operator = "count", Threshold = 3 }
            },
            Severity = "High",
            Description = "Multiple health alerts in the correlation window"
        });
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("Event correlation is disabled");
            return Task.CompletedTask;
        }

        if (_options.CorrelationWindowMinutes <= 0)
        {
            throw new InvalidOperationException(
                "EventCorrelation:CorrelationWindowMinutes must be a positive number of minutes when event correlation is enabled.");
        }

        if (_options.CorrelationWindowMinutes > 71580)
        {
            throw new InvalidOperationException(
                "EventCorrelation:CorrelationWindowMinutes cannot exceed 71580 minutes.");
        }

        if (_options.MaxEventsToCorrelate <= 0)
        {
            throw new InvalidOperationException(
                "EventCorrelation:MaxEventsToCorrelate must be positive when event correlation is enabled.");
        }

        _logger.LogInformation("Starting event correlation service");

        _correlationLoop = new PeriodicAsyncLoop(
            TimeSpan.Zero,
            TimeSpan.FromMinutes(_options.CorrelationWindowMinutes),
            _ => ProcessEventCorrelationsAsync(),
            ex => _logger.LogError(ex, "Event correlation iteration failed"));

        _healthMonitor.HealthAlert += OnHealthAlert;

        return Task.CompletedTask;
    }

    public void RecordEvent(string eventType, object data, DateTimeOffset timestamp, string source = "system")
    {
        var systemEvent = new SystemEvent
        {
            Id = Guid.NewGuid().ToString(),
            Type = eventType,
            Data = data,
            Timestamp = timestamp,
            Source = source
        };

        _eventBuffer.Enqueue(systemEvent);

        // Keep buffer size manageable
        while (_eventBuffer.Count > _options.MaxEventsToCorrelate)
        {
            _eventBuffer.TryDequeue(out _);
        }
    }

    private void OnHealthAlert(object? sender, SystemHealthAlert alert)
    {
        RecordEvent("health.alert", alert, alert.Timestamp, "health-monitor");
    }

    internal async Task ProcessEventCorrelationsAsync()
    {
        try
        {
            var metrics = await _healthMonitor.GetCurrentMetricsAsync();
            var now = DateTimeOffset.UtcNow;
            foreach (var (metric, eventType) in MetricEventTypes)
            {
                if (metrics.TryGetValue(metric, out var value))
                {
                    RecordEvent(eventType, value, now, "health-monitor");
                }
            }

            var events = _eventBuffer.ToArray();
            var windowStart = DateTimeOffset.UtcNow - TimeSpan.FromMinutes(_options.CorrelationWindowMinutes);

            // Get events within correlation window
            var recentEvents = events
                .Where(e => e.Timestamp >= windowStart)
                .OrderBy(e => e.Timestamp)
                .ToList();

            if (!recentEvents.Any())
                return;

            var correlations = FindCorrelations(recentEvents);

            foreach (var correlation in correlations)
            {
                if (_lastCorrelationAt.TryGetValue(correlation.Rule.Name, out var lastAt)
                    && now - lastAt < CorrelationCooldown)
                {
                    continue;
                }

                _lastCorrelationAt[correlation.Rule.Name] = now;
                _stats.IncrementCorrelated();

                _logger.LogWarning("Event correlation detected: {Name} - {Description}",
                    correlation.Rule.Name, correlation.Rule.Description);

                // Trigger alerts or remediation
                HandleCorrelation(correlation);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to process event correlations");
        }
    }

    private List<EventCorrelation> FindCorrelations(List<SystemEvent> events)
    {
        var correlations = new List<EventCorrelation>();

        foreach (var rule in _rules)
        {
            if (EvaluateRule(rule, events))
            {
                var matchedEvents = events.Where(e => MatchesCondition(e, rule.Conditions)).ToList();
                correlations.Add(new EventCorrelation
                {
                    Rule = rule,
                    MatchedEvents = matchedEvents,
                    DetectedAt = DateTimeOffset.UtcNow
                });
            }
        }

        return correlations;
    }

    private bool EvaluateRule(CorrelationRule rule, List<SystemEvent> events)
    {
        foreach (var condition in rule.Conditions)
        {
            if (!EvaluateCondition(condition, events))
                return false;
        }
        return true;
    }

    private bool EvaluateCondition(EventCondition condition, List<SystemEvent> events)
    {
        var matchingEvents = events.Where(e => e.Type == condition.EventType).ToList();

        switch (condition.Operator)
        {
            case "count":
                return matchingEvents.Count >= condition.Threshold;
            default:
                return matchingEvents.Any(e => EventSatisfies(condition, e));
        }
    }

    // A single event satisfies a threshold condition when its numeric value
    // meets the operator's comparison; "count" is a set-level check and has
    // no per-event meaning (any event of the type counts as contributing).
    private static bool EventSatisfies(EventCondition condition, SystemEvent systemEvent)
    {
        return condition.Operator switch
        {
            ">" => TryGetEventValue(systemEvent, out var v) && v > condition.Threshold,
            "<" => TryGetEventValue(systemEvent, out var v) && v < condition.Threshold,
            ">=" => TryGetEventValue(systemEvent, out var v) && v >= condition.Threshold,
            "<=" => TryGetEventValue(systemEvent, out var v) && v <= condition.Threshold,
            "count" => true,
            _ => false,
        };
    }

    private bool MatchesCondition(SystemEvent systemEvent, List<EventCondition> conditions)
    {
        return conditions.Any(c => c.EventType == systemEvent.Type && EventSatisfies(c, systemEvent));
    }

    private static bool TryGetEventValue(SystemEvent systemEvent, out double value)
    {
        switch (systemEvent.Data)
        {
            case double d:
                value = d;
                return true;
            case int i:
                value = i;
                return true;
            case long l:
                value = l;
                return true;
            case float f:
                value = f;
                return true;
            case string s:
                // Event payloads are produced in-process or from procfs/sysfs;
                // ambient culture would misparse "85.5" as 855 on comma-decimal locales.
                return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
            default:
                value = 0;
                return false;
        }
    }

    private void HandleCorrelation(EventCorrelation correlation)
    {
        // Log detailed correlation information
        _logger.LogWarning(
            "Correlation Details: Rule={RuleName}, Severity={Severity}, Events={EventCount}, TimeWindow={Minutes}min",
            correlation.Rule.Name,
            correlation.Rule.Severity,
            correlation.MatchedEvents.Count,
            _options.CorrelationWindowMinutes);

        // Here you could trigger:
        // - Alert notifications
        // - Automated remediation
        // - Incident creation
        // - Escalation procedures

        // For now, just log the correlation
        var correlationJson = JsonSerializer.Serialize(correlation, new JsonSerializerOptions
        {
            WriteIndented = true
        });

        _logger.LogInformation("Correlation data: {Data}", correlationJson);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _healthMonitor.HealthAlert -= OnHealthAlert;
        if (_correlationLoop is not null)
        {
            await _correlationLoop.DisposeAsync();
        }
    }

    public void Dispose()
    {
        _correlationLoop?.CancelNow();
    }
}

/// <summary>
/// Shared counters so the health snapshot can report live correlation state.
/// </summary>
public sealed class EventCorrelationStats
{
    private int _correlatedEventCount;
    private int _activeCorrelationRules;

    public int CorrelatedEventCount => Volatile.Read(ref _correlatedEventCount);

    public int ActiveCorrelationRules => Volatile.Read(ref _activeCorrelationRules);

    internal void IncrementCorrelated() => Interlocked.Increment(ref _correlatedEventCount);

    internal void SetActiveRuleCount(int count) => Volatile.Write(ref _activeCorrelationRules, count);
}

public class SystemEvent
{
    public string Id { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public object Data { get; set; } = new();
    public DateTimeOffset Timestamp { get; set; }
    public string Source { get; set; } = string.Empty;
}

public class CorrelationRule
{
    public string Name { get; set; } = string.Empty;
    public List<EventCondition> Conditions { get; set; } = new();
    public string Severity { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
}

public class EventCondition
{
    public string EventType { get; set; } = string.Empty;
    public string Operator { get; set; } = string.Empty;
    public double Threshold { get; set; }
}

public class EventCorrelation
{
    public CorrelationRule Rule { get; set; } = new();
    public List<SystemEvent> MatchedEvents { get; set; } = new();
    public DateTimeOffset DetectedAt { get; set; }
}
