using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Extensions.Configuration;
using Potion.Service.Options;
using Xunit;

namespace Potion.Service.Tests;

/// <summary>
/// ConfigTool validate/restore is an acceptance gate for the same operator config the
/// service reads at startup. It must not approve values that Startup.ValidateOnStart
/// rejects — otherwise restore can install a config that prevents the service booting.
/// </summary>
public sealed class ConfigToolValidationTests
{
    private static IConfiguration ShippedConfig(IReadOnlyDictionary<string, string?>? overrides = null)
    {
        var builder = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"));
        if (overrides is not null)
        {
            builder.AddInMemoryCollection(overrides);
        }
        return builder.Build();
    }

    [Fact]
    public void ValidateOptions_ShippedConfig_Passes()
    {
        Assert.Empty(OperatorConfigurationValidator.Validate(ShippedConfig()));
    }

    [Fact]
    public void BuildMergedConfiguration_OmittedEnabledFlag_InheritsShippedEnabledState()
    {
        var path = Path.Combine(Path.GetTempPath(), $"potion-configtool-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, """
                {
                  "EventCorrelation": {
                    "CorrelationWindowMinutes": 0
                  }
                }
                """);

            var failures = OperatorConfigurationValidator.Validate(
                OperatorConfigurationValidator.BuildMergedConfiguration(path));

            Assert.Contains("EventCorrelation:CorrelationWindowMinutes must be positive when enabled.", failures);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ValidateOptions_TaskArgumentsOutsideAllowlist_FailsLikeStartup()
    {
        var failures = OperatorConfigurationValidator.Validate(ShippedConfig(new Dictionary<string, string?>
        {
            ["RemediationPolicy:Tasks:0:Arguments"] = "/scanonce",
        }));

        Assert.Contains(failures, failure =>
            failure.Contains("arguments outside the command argument allowlist", StringComparison.Ordinal));
    }

    [Fact]
    public void ValidateOptions_UndefinedMaintenanceWindow_FailsLikeStartup()
    {
        var failures = OperatorConfigurationValidator.Validate(ShippedConfig(new Dictionary<string, string?>
        {
            ["RemediationPolicy:Tasks:0:MaintenanceWindowTag"] = "missing_window",
        }));

        Assert.Contains(failures, failure =>
            failure.Contains("undefined maintenance window", StringComparison.Ordinal));
    }

    [Fact]
    public void ValidateOptions_MemoryMonitorOutsideDataAnnotationRange_FailsLikeStartup()
    {
        var failures = OperatorConfigurationValidator.Validate(ShippedConfig(new Dictionary<string, string?>
        {
            ["MemoryMonitor:MonitoringIntervalSeconds"] = "1",
        }));

        Assert.Contains(failures, failure =>
            failure.Contains("MemoryMonitor", StringComparison.Ordinal)
            && failure.Contains("MonitoringIntervalSeconds", StringComparison.Ordinal));
    }

    [Fact]
    public void ValidateOptions_EnabledEventCorrelationWithNonPositiveWindow_FailsLikeStartup()
    {
        var failures = OperatorConfigurationValidator.Validate(ShippedConfig(new Dictionary<string, string?>
        {
            ["EventCorrelation:Enabled"] = "true",
            ["EventCorrelation:CorrelationWindowMinutes"] = "0",
        }));

        Assert.Contains("EventCorrelation:CorrelationWindowMinutes must be positive when enabled.", failures);
    }
}
