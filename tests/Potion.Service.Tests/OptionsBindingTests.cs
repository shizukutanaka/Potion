using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Extensions.Configuration;
using Potion.Service.Hubs;
using Potion.Service.Infrastructure;
using Potion.Service.Options;
using Xunit;

namespace Potion.Service.Tests;

/// <summary>
/// Guards the regression where "MaxConcurrency": "env:POTION_MAX_CONCURRENCY:default:4"
/// shipped as a literal string — no provider understands env: interpolation, so binding
/// threw InvalidOperationException the first time the flag-gated options were read.
/// Every configured options class must bind cleanly against the real appsettings files
/// (which are copied to the test output directory).
/// </summary>
public sealed class OptionsBindingTests
{
    [Theory]
    [InlineData("appsettings.json")]
    [InlineData("appsettings.Production.json")]
    [InlineData("appsettings.Development.json")]
    public void AllConfiguredOptions_BindCleanly(string overlayFile)
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"))
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, overlayFile), optional: true)
            .Build();

        // The same sections Startup.ConfigureServices binds — each must parse without throwing.
        // Sections absent from config yield null (options fall back to their defaults).
        var collaboration = configuration.GetSection("Collaboration").Get<CollaborationOptions>();
        var memoryMonitor = configuration.GetSection(MemoryMonitorOptions.SectionName).Get<MemoryMonitorOptions>();
        var performanceOptimizer = configuration.GetSection(PerformanceOptimizerOptions.SectionName).Get<PerformanceOptimizerOptions>();
        var eventCorrelation = configuration.GetSection("EventCorrelation").Get<EventCorrelationOptions>();
        var compliance = configuration.GetSection("Compliance").Get<ComplianceOptions>();
        var remediationPolicy = configuration.GetSection("RemediationPolicy").Get<RemediationPolicyOptions>();

        Assert.NotNull(eventCorrelation);
        Assert.NotNull(compliance);
        Assert.NotNull(remediationPolicy);
        Assert.InRange(remediationPolicy!.MaxConcurrency, 1, 8);
    }

    [Fact]
    public void ConfiguredDaysOfWeek_BindsExactlyTheConfiguredDays()
    {
        // Regression: DaysOfWeek used to default to all seven days and the
        // configuration binder appends to a pre-populated collection, so a
        // window configured for Monday only silently applied on every day.
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["RemediationPolicy:MaintenanceWindows:0:Tag"] = "probe",
                ["RemediationPolicy:MaintenanceWindows:0:StartTime"] = "08:00",
                ["RemediationPolicy:MaintenanceWindows:0:EndTime"] = "18:00",
                ["RemediationPolicy:MaintenanceWindows:0:DaysOfWeek:0"] = "Monday",
            })
            .Build();

        var policy = configuration.GetSection("RemediationPolicy").Get<RemediationPolicyOptions>();

        Assert.NotNull(policy);
        var window = Assert.Single(policy!.MaintenanceWindows);
        Assert.Equal(new[] { DayOfWeek.Monday }, window.DaysOfWeek);
        Assert.Equal(new[] { DayOfWeek.Monday }, window.EffectiveDaysOfWeek);
        Assert.True(window.Includes(DayOfWeek.Monday));
        Assert.False(window.Includes(DayOfWeek.Tuesday));
    }

    [Fact]
    public void OmittedDaysOfWeek_ResolvesToAllDays()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["RemediationPolicy:MaintenanceWindows:0:Tag"] = "probe",
                ["RemediationPolicy:MaintenanceWindows:0:StartTime"] = "08:00",
                ["RemediationPolicy:MaintenanceWindows:0:EndTime"] = "18:00",
            })
            .Build();

        var policy = configuration.GetSection("RemediationPolicy").Get<RemediationPolicyOptions>();

        Assert.NotNull(policy);
        var window = Assert.Single(policy!.MaintenanceWindows);
        Assert.Null(window.DaysOfWeek);
        Assert.Equal(Enum.GetValues<DayOfWeek>(), window.EffectiveDaysOfWeek);
        Assert.All(Enum.GetValues<DayOfWeek>(), day => Assert.True(window.Includes(day)));
    }

    [Fact]
    public void BaseConfig_MaintenanceWindows_ApplyOnlyOnConfiguredDays()
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"))
            .Build();

        var policy = configuration.GetSection("RemediationPolicy").Get<RemediationPolicyOptions>();

        Assert.NotNull(policy);
        var overnight = policy!.MaintenanceWindows.Single(w => w.Tag == "overnight");
        Assert.Equal(
            new[] { DayOfWeek.Sunday, DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday },
            overnight.EffectiveDaysOfWeek);
        Assert.False(overnight.Includes(DayOfWeek.Friday));

        var businessHours = policy.MaintenanceWindows.Single(w => w.Tag == "business_hours");
        Assert.Equal(
            new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday },
            businessHours.EffectiveDaysOfWeek);
        Assert.False(businessHours.Includes(DayOfWeek.Saturday));
    }

    [Fact]
    public void ConfiguredStandards_BindExactlyTheConfiguredStandards()
    {
        // Regression: Standards used to default to GDPR/HIPAA/PCI-DSS and
        // the configuration binder appends to a pre-populated collection,
        // so an operator who configured only "GDPR" still got all three
        // default standards, plus a duplicate GDPR.
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Compliance:Enabled"] = "true",
                ["Compliance:Standards:0"] = "GDPR",
            })
            .Build();

        var compliance = configuration.GetSection("Compliance").Get<ComplianceOptions>();

        Assert.NotNull(compliance);
        Assert.Equal(new[] { "GDPR" }, compliance!.Standards);
        Assert.Equal(new[] { "GDPR" }, compliance.EffectiveStandards);
    }

    [Fact]
    public void ConfiguredCustomStandard_ReplacesTheDefaults()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Compliance:Enabled"] = "true",
                ["Compliance:Standards:0"] = "SOC2",
            })
            .Build();

        var compliance = configuration.GetSection("Compliance").Get<ComplianceOptions>();

        Assert.NotNull(compliance);
        Assert.Equal(new[] { "SOC2" }, compliance!.EffectiveStandards);
    }

    [Fact]
    public void OmittedStandards_ResolveToTheDefaults()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Compliance:Enabled"] = "true",
            })
            .Build();

        var compliance = configuration.GetSection("Compliance").Get<ComplianceOptions>();

        Assert.NotNull(compliance);
        Assert.Null(compliance!.Standards);
        Assert.Equal(new[] { "GDPR", "HIPAA", "PCI-DSS" }, compliance.EffectiveStandards);
    }

    [Fact]
    public void BaseConfig_CommandAllowlist_IsNonEmpty()
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"))
            .Build();

        var policy = configuration.GetSection("RemediationPolicy").Get<RemediationPolicyOptions>();

        Assert.NotNull(policy);
        Assert.NotEmpty(policy!.CommandAllowlist);
    }
}
