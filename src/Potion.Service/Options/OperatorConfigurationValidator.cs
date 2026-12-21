using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Configuration;
using Potion.Service.Hubs;
using Potion.Service.Infrastructure;

namespace Potion.Service.Options;

/// <summary>
/// Startup-equivalent validation for the operator-managed configuration overlay.
/// ConfigTool uses this before approving or restoring a file that the service
/// will later read with ValidateOnStart.
/// </summary>
internal static class OperatorConfigurationValidator
{
    internal static bool IsCollaborationValid(CollaborationOptions options) =>
        options.MaxConcurrentUsers > 0;

    internal static bool IsEventCorrelationWindowValid(EventCorrelationOptions options) =>
        !options.Enabled || options.CorrelationWindowMinutes is >= 1 and <= 71580;

    internal static bool IsEventCorrelationBufferValid(EventCorrelationOptions options) =>
        !options.Enabled || options.MaxEventsToCorrelate > 0;

    internal static bool IsComplianceReportIntervalValid(ComplianceOptions options) =>
        !options.Enabled || options.ReportIntervalHours is >= 1 and <= 1193;

    internal static IConfiguration BuildMergedConfiguration(string configPath)
    {
        // Overlay semantics: the external file layers on top of the bundled
        // appsettings.json the service boots with. Validate the merged view —
        // a file that omits a section inherits the bundled values, including
        // Enabled flags that control conditional validation.
        var bundledPath = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        if (!File.Exists(bundledPath))
        {
            throw new FileNotFoundException(
                "Bundled appsettings.json was not found next to the executable; cannot validate service startup semantics.",
                bundledPath);
        }

        return new ConfigurationBuilder()
            .AddJsonFile(bundledPath, optional: false)
            .AddJsonFile(configPath, optional: false)
            .Build();
    }

    internal static IReadOnlyList<string> Validate(IConfiguration config)
    {
        var failures = new List<string>();

        var collaboration = config.GetSection("Collaboration").Get<CollaborationOptions>() ?? new CollaborationOptions();
        if (!IsCollaborationValid(collaboration))
        {
            failures.Add("Collaboration:MaxConcurrentUsers must be positive (the hub is always mapped).");
        }

        AddDataAnnotationFailures(
            MemoryMonitorOptions.SectionName,
            config.GetSection(MemoryMonitorOptions.SectionName).Get<MemoryMonitorOptions>() ?? new MemoryMonitorOptions(),
            failures);
        AddDataAnnotationFailures(
            PerformanceOptimizerOptions.SectionName,
            config.GetSection(PerformanceOptimizerOptions.SectionName).Get<PerformanceOptimizerOptions>() ?? new PerformanceOptimizerOptions(),
            failures);

        var eventCorrelation = config.GetSection("EventCorrelation").Get<EventCorrelationOptions>() ?? new EventCorrelationOptions();
        if (!IsEventCorrelationWindowValid(eventCorrelation))
        {
            failures.Add("EventCorrelation:CorrelationWindowMinutes must be positive when enabled.");
        }
        if (!IsEventCorrelationBufferValid(eventCorrelation))
        {
            failures.Add("EventCorrelation:MaxEventsToCorrelate must be positive when enabled.");
        }

        var compliance = config.GetSection("Compliance").Get<ComplianceOptions>() ?? new ComplianceOptions();
        if (!IsComplianceReportIntervalValid(compliance))
        {
            failures.Add("Compliance:ReportIntervalHours must be 1-1193 hours when enabled.");
        }

        var policy = config.GetSection("RemediationPolicy").Get<RemediationPolicyOptions>() ?? new RemediationPolicyOptions();
        AddDataAnnotationFailures("RemediationPolicy", policy, failures);
        ValidatePolicyRule(policy, RemediationPolicyOptionsValidators.HasUniqueTaskNames,
            "Remediation policy contains duplicate task names.", failures);
        ValidatePolicyRule(policy, RemediationPolicyOptionsValidators.CommandsAreAllowlisted,
            "Remediation policy references commands outside the allowlist.", failures);
        ValidatePolicyRule(policy, RemediationPolicyOptionsValidators.ArgumentsAreSafe,
            "Remediation policy contains unsafe task arguments.", failures);
        ValidatePolicyRule(policy, RemediationPolicyOptionsValidators.ArgumentsAreAllowlisted,
            "Remediation policy uses arguments outside the command argument allowlist.", failures);
        ValidatePolicyRule(policy, RemediationPolicyOptionsValidators.MaintenanceWindowsAreValid,
            "Remediation policy contains invalid maintenance windows.", failures);
        ValidatePolicyRule(policy, RemediationPolicyOptionsValidators.MaintenanceWindowReferencesAreValid,
            "Remediation policy tasks reference undefined maintenance window tags.", failures);
        ValidatePolicyRule(policy, RemediationPolicyOptionsValidators.ItemFieldsAreValid,
            "Remediation policy contains task or maintenance window fields outside their declared ranges.", failures);

        return failures;
    }

    private static void AddDataAnnotationFailures<T>(string sectionName, T options, List<string> failures)
        where T : notnull
    {
        var results = new List<ValidationResult>();
        if (Validator.TryValidateObject(options, new ValidationContext(options), results, validateAllProperties: true))
        {
            return;
        }

        foreach (var result in results)
        {
            var members = result.MemberNames.Any() ? string.Join(",", result.MemberNames) : "value";
            failures.Add($"{sectionName}:{members}: {result.ErrorMessage ?? "invalid value"}");
        }
    }

    private static void ValidatePolicyRule(
        RemediationPolicyOptions policy,
        Func<RemediationPolicyOptions, bool> rule,
        string failureMessage,
        List<string> failures)
    {
        try
        {
            if (!rule(policy))
            {
                failures.Add(failureMessage);
            }
        }
        catch (ValidationException ex)
        {
            failures.Add(ex.Message);
        }
    }
}
