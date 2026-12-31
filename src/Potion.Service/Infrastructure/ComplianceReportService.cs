using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Potion.Service.Options;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

namespace Potion.Service.Infrastructure;

public class ComplianceOptions
{
    public bool Enabled { get; set; } = false;

    // Null means "not specified" and resolves to the default standards (see
    // EffectiveStandards). The default must stay null: the configuration
    // binder appends configured values to a pre-populated collection instead
    // of replacing it, so a non-empty default here would silently widen
    // every configured list — an operator who configured only "GDPR" would
    // still get GDPR, HIPAA and PCI-DSS, plus a duplicate GDPR (measured).
    public List<string>? Standards { get; set; }

    private static readonly List<string> DefaultStandards = new() { "GDPR", "HIPAA", "PCI-DSS" };

    /// <summary>
    /// The standards to report on: the configured standards, or the default
    /// standards when <see cref="Standards"/> was not specified.
    /// </summary>
    public IReadOnlyList<string> EffectiveStandards => Standards ?? DefaultStandards;
    public int ReportIntervalHours { get; set; } = 24;
    public string ReportDirectory { get; set; } = "reports/compliance";
}

public class ComplianceReportService : IHostedService, IDisposable
{
    private readonly ILogger<ComplianceReportService> _logger;
    private readonly ComplianceOptions _options;
    private readonly ISystemHealthMonitor _healthMonitor;
    private readonly IConfiguration _configuration;
    private PeriodicAsyncLoop? _reportLoop;

    public ComplianceReportService(
        ILogger<ComplianceReportService> logger,
        IOptions<ComplianceOptions> options,
        ISystemHealthMonitor healthMonitor,
        IConfiguration configuration)
    {
        _logger = logger;
        _options = options.Value;
        _healthMonitor = healthMonitor;
        _configuration = configuration;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("Compliance reporting is disabled");
            return Task.CompletedTask;
        }

        if (_options.ReportIntervalHours <= 0)
        {
            throw new InvalidOperationException(
                "Compliance:ReportIntervalHours must be a positive number of hours when compliance reporting is enabled.");
        }

        // Mirrors the ComplianceOptions validator (1-1193 hours): keep the
        // bound here as well because tests construct the service directly,
        // bypassing ValidateOnStart.
        if (_options.ReportIntervalHours > 1193)
        {
            throw new InvalidOperationException(
                "Compliance:ReportIntervalHours cannot exceed 1193 hours.");
        }

        _logger.LogInformation("Starting compliance report service with standards: {Standards}",
            string.Join(", ", _options.EffectiveStandards));

        _reportLoop = new PeriodicAsyncLoop(
            TimeSpan.Zero,
            TimeSpan.FromHours(_options.ReportIntervalHours),
            _ => GenerateComplianceReportAsync(),
            ex => _logger.LogError(ex, "Compliance report iteration failed"));

        return Task.CompletedTask;
    }

    private async Task GenerateComplianceReportAsync()
    {
        try
        {
            var report = await CreateComplianceReportAsync();
            await SaveComplianceReportAsync(report);
            _logger.LogInformation("Compliance report generated successfully");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to generate compliance report");
        }
    }

    private async Task<ComplianceReport> CreateComplianceReportAsync()
    {
        var timestamp = DateTimeOffset.UtcNow;
        var healthSnapshot = await _healthMonitor.GetCurrentHealthAsync(CancellationToken.None);

        var report = new ComplianceReport
        {
            GeneratedAt = timestamp,
            Standards = new Dictionary<string, ComplianceStatus>()
        };

        foreach (var standard in _options.EffectiveStandards)
        {
            report.Standards[standard] = EvaluateCompliance(standard, healthSnapshot);
        }

        return report;
    }

    internal ComplianceStatus EvaluateCompliance(string standard, SystemHealthSnapshot healthSnapshot)
    {
        var status = new ComplianceStatus
        {
            Standard = standard,
            OverallCompliance = true,
            Checks = new List<ComplianceCheck>()
        };

        // GDPR compliance checks
        if (standard == "GDPR")
        {
            var httpsEndpoints = CountHttpsEndpoints();
            status.Checks.Add(new ComplianceCheck
            {
                CheckName = "Data Encryption",
                Compliant = httpsEndpoints > 0,
                Details = httpsEndpoints > 0
                    ? $"Encrypted in transit: {httpsEndpoints} HTTPS endpoint(s) configured"
                    : "No HTTPS endpoint configured; traffic is not encrypted in transit"
            });

            status.Checks.Add(new ComplianceCheck
            {
                CheckName = "Access Logging",
                Compliant = healthSnapshot.Metrics.Security.LastSecurityScan > DateTimeOffset.UtcNow.AddDays(-30),
                Details = $"Last security scan: {healthSnapshot.Metrics.Security.LastSecurityScan}"
            });

            status.Checks.Add(new ComplianceCheck
            {
                CheckName = "Data Minimization",
                Compliant = true, // assertion — scope is not automatically measurable
                Details = "Asserted: the service collects only system metrics; " +
                    "collection scope should be reviewed when new collectors are added"
            });
        }

        // HIPAA compliance checks
        if (standard == "HIPAA")
        {
            status.Checks.Add(new ComplianceCheck
            {
                CheckName = "Security Rule Compliance",
                Compliant = healthSnapshot.Metrics.Security.WindowsDefenderEnabled,
                Details = $"Windows Defender enabled: {healthSnapshot.Metrics.Security.WindowsDefenderEnabled}"
            });

            status.Checks.Add(new ComplianceCheck
            {
                CheckName = "Audit Controls",
                Compliant = healthSnapshot.Metrics.WindowsEvents.SecurityEventCount > 0,
                Details = $"Security events logged: {healthSnapshot.Metrics.WindowsEvents.SecurityEventCount}"
            });
        }

        // PCI-DSS compliance checks
        if (standard == "PCI-DSS")
        {
            status.Checks.Add(new ComplianceCheck
            {
                CheckName = "Network Security",
                Compliant = healthSnapshot.Metrics.Security.FirewallEnabled,
                Details = $"Firewall enabled: {healthSnapshot.Metrics.Security.FirewallEnabled}"
            });

            status.Checks.Add(new ComplianceCheck
            {
                CheckName = "Required Privileges",
                Compliant = healthSnapshot.Metrics.SecurityContext.CurrentUserIsAdmin,
                Details = healthSnapshot.Metrics.SecurityContext.CurrentUserIsAdmin
                    ? "Running elevated — required for system repair functions (SFC/DISM); " +
                      "PCI-DSS least-privilege must be assessed at the service-account level"
                    : "Not running elevated — repair functions will fail"
            });
        }

        // Overall compliance requires at least one real check: an unknown or
        // misspelled standard must not report as vacuously compliant.
        if (status.Checks.Count == 0)
        {
            _logger.LogWarning("No compliance checks are defined for configured standard {Standard}; reporting it as non-compliant", standard);
        }

        status.OverallCompliance = status.Checks.Count > 0 && status.Checks.All(c => c.Compliant);

        return status;
    }

    private int CountHttpsEndpoints()
    {
        var count = 0;
        foreach (var endpoint in _configuration.GetSection("Kestrel:Endpoints").GetChildren())
        {
            var url = endpoint.GetValue<string>("Url");
            if (url is not null && url.StartsWith("https", StringComparison.OrdinalIgnoreCase))
            {
                count++;
            }
        }

        return count;
    }

    private async Task SaveComplianceReportAsync(ComplianceReport report)
    {
        var reportDir = Path.Combine(ServicePaths.Base, _options.ReportDirectory);
        Directory.CreateDirectory(reportDir);

        var fileName = $"compliance_report_{report.GeneratedAt:yyyyMMdd_HHmmss}.json";
        var filePath = Path.Combine(reportDir, fileName);

        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions
        {
            WriteIndented = true
        });

        // Write-then-move keeps a crash mid-write from leaving a truncated,
        // corrupt JSON report at the final path (both paths share a volume).
        var tempPath = filePath + ".tmp";
        await File.WriteAllTextAsync(tempPath, json);
        File.Move(tempPath, filePath, overwrite: true);
        _logger.LogInformation("Compliance report saved to {Path}", filePath);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_reportLoop is not null)
        {
            await _reportLoop.DisposeAsync();
        }
    }

    public void Dispose()
    {
        _reportLoop?.CancelNow();
    }
}

public class ComplianceReport
{
    public DateTimeOffset GeneratedAt { get; set; }
    public Dictionary<string, ComplianceStatus> Standards { get; set; } = new();
}

public class ComplianceStatus
{
    public string Standard { get; set; } = string.Empty;
    public bool OverallCompliance { get; set; }
    public List<ComplianceCheck> Checks { get; set; } = new();
}

public class ComplianceCheck
{
    public string CheckName { get; set; } = string.Empty;
    public bool Compliant { get; set; }
    public string Details { get; set; } = string.Empty;
}
