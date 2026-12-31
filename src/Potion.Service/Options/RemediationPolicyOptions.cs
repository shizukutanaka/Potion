using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;

namespace Potion.Service.Options;

public sealed partial class RemediationPolicyOptions
{
    private const int MaxSchedulerIntervalSeconds = 86400; // 24 hours

    [Range(1, 8)]
    public int MaxConcurrency { get; set; } = 1;

    [Range(15, MaxSchedulerIntervalSeconds)]
    public int SchedulerIntervalSeconds { get; set; } = 300;

    public bool DebugMode { get; set; }

    [Range(0, 900)]
    public int ScheduleJitterSeconds { get; set; } = 60;

    [Required]
    public List<string> CommandAllowlist { get; set; } = new();

    public bool SkipSignatureValidation { get; set; } = false;

    // Per-command exact-match argument allowlist. Commands absent from the map
    // keep character-level validation only (backward compatible); a listed
    // command may only run with one of its listed argument strings.
    public Dictionary<string, List<string>> CommandArgumentAllowlist { get; set; } = new();

    public List<MaintenanceWindowOption> MaintenanceWindows { get; set; } = new();

    [Required]
    public List<RemediationTaskOption> Tasks { get; set; } = new();
}

public sealed class RemediationTaskOption
{
    [Required]
    [RegularExpression(@"^[a-zA-Z0-9_\-\.]{1,64}$", ErrorMessage = "Task name must be alphanumeric and shorter than 64 characters.")]
    public string Name { get; set; } = string.Empty;

    [Required]
    [StringLength(128)]
    public string DisplayName { get; set; } = string.Empty;

    [Required]
    [StringLength(260)]
    public string Command { get; set; } = string.Empty;

    [StringLength(512)]
    public string Arguments { get; set; } = string.Empty;

    [Range(5, 10080)]
    public int RunEveryMinutes { get; set; } = 60;

    [Range(60, 14400)]
    public int TimeoutSeconds { get; set; } = 3600;

    public bool RequiresElevation { get; set; } = true;

    public bool Enabled { get; set; } = true;

    [Range(0, 10)]
    public int MaxRetries { get; set; } = 0;

    [Range(1, 3600)]
    public int RetryBackoffSeconds { get; set; } = 300;

    public bool StopOnFailure { get; set; } = false;

    public string? MaintenanceWindowTag { get; set; }

    public List<int> AllowedExitCodes { get; set; } = new();
}

public sealed class MaintenanceWindowOption
{
    [Required]
    [StringLength(64)]
    public string Tag { get; set; } = string.Empty;

    [Required]
    [RegularExpression(@"^([01]?\d|2[0-3]):[0-5]\d$", ErrorMessage = "StartTime must be in HH:mm format.")]
    public string StartTime { get; set; } = "00:00";

    [Required]
    [RegularExpression(@"^([01]?\d|2[0-3]):[0-5]\d$", ErrorMessage = "EndTime must be in HH:mm format.")]
    public string EndTime { get; set; } = "23:59";

    // Null means "not specified" and resolves to every day of the week (see
    // EffectiveDaysOfWeek). The default must stay null: the configuration
    // binder appends configured values to a pre-populated collection instead
    // of replacing it, so a non-empty default here would silently widen
    // every configured window to all seven days (measured: binding only
    // "Monday" produced all seven days plus a duplicate Monday). An
    // explicitly empty list is a configuration error and is rejected by
    // RemediationPolicyOptionsValidators.MaintenanceWindowsAreValid.
    [MinLength(1)]
    public List<DayOfWeek>? DaysOfWeek { get; set; }

    private static readonly List<DayOfWeek> AllDays = Enum.GetValues<DayOfWeek>().ToList();

    /// <summary>
    /// The days this window applies to: the configured days, or every day
    /// of the week when <see cref="DaysOfWeek"/> was not specified.
    /// </summary>
    public IReadOnlyList<DayOfWeek> EffectiveDaysOfWeek => DaysOfWeek ?? AllDays;

    public bool Includes(DayOfWeek day) => EffectiveDaysOfWeek.Contains(day);
}

public static partial class RemediationPolicyOptionsValidators
{
    private const string TaskNamePattern = @"^[a-zA-Z0-9_\-\.]{1,64}$";
    private const string MaintenanceWindowTimePattern = @"^([01]?\d|2[0-3]):[0-5]\d$";

    [GeneratedRegex(TaskNamePattern)]
    private static partial Regex TaskNameRegex();

    [GeneratedRegex(MaintenanceWindowTimePattern)]
    private static partial Regex MaintenanceWindowTimeRegex();

    public static bool HasUniqueTaskNames(RemediationPolicyOptions options)
    {
        // An empty task set vacuously has unique names — a flag-enabled service
        // with no scheduled tasks is a legitimate configuration.
        var taskNames = options.Tasks.Select(task => task.Name).ToList();
        var duplicates = taskNames
            .GroupBy(name => name, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();

        if (duplicates.Any())
        {
            throw new ValidationException($"Duplicate task names found: {string.Join(", ", duplicates)}");
        }

        return taskNames.Distinct(StringComparer.OrdinalIgnoreCase).Count() == taskNames.Count;
    }

    public static bool ItemFieldsAreValid(RemediationPolicyOptions options)
    {
        var violations = new List<string>();

        void AddTaskViolation(RemediationTaskOption task, string fieldName)
        {
            var taskName = string.IsNullOrEmpty(task.Name) ? "<empty>" : task.Name;
            violations.Add($"Task '{taskName}': {fieldName}");
        }

        void AddWindowViolation(MaintenanceWindowOption window, string fieldName)
        {
            var windowTag = string.IsNullOrEmpty(window.Tag) ? "<empty>" : window.Tag;
            violations.Add($"Maintenance window '{windowTag}': {fieldName}");
        }

        foreach (var task in options.Tasks)
        {
            if (string.IsNullOrEmpty(task.Name) || !TaskNameRegex().IsMatch(task.Name))
            {
                AddTaskViolation(task, nameof(RemediationTaskOption.Name));
            }

            if (string.IsNullOrEmpty(task.DisplayName) || task.DisplayName.Length > 128)
            {
                AddTaskViolation(task, nameof(RemediationTaskOption.DisplayName));
            }

            if (string.IsNullOrEmpty(task.Command) || task.Command.Length > 260)
            {
                AddTaskViolation(task, nameof(RemediationTaskOption.Command));
            }

            if ((task.Arguments?.Length ?? 0) > 512)
            {
                AddTaskViolation(task, nameof(RemediationTaskOption.Arguments));
            }

            if (task.RunEveryMinutes is < 5 or > 10080)
            {
                AddTaskViolation(task, nameof(RemediationTaskOption.RunEveryMinutes));
            }

            if (task.TimeoutSeconds is < 60 or > 14400)
            {
                AddTaskViolation(task, nameof(RemediationTaskOption.TimeoutSeconds));
            }

            if (task.MaxRetries is < 0 or > 10)
            {
                AddTaskViolation(task, nameof(RemediationTaskOption.MaxRetries));
            }

            if (task.RetryBackoffSeconds is < 1 or > 3600)
            {
                AddTaskViolation(task, nameof(RemediationTaskOption.RetryBackoffSeconds));
            }
        }

        foreach (var window in options.MaintenanceWindows)
        {
            if (string.IsNullOrEmpty(window.Tag) || window.Tag.Length > 64)
            {
                AddWindowViolation(window, nameof(MaintenanceWindowOption.Tag));
            }

            if (string.IsNullOrEmpty(window.StartTime) || !MaintenanceWindowTimeRegex().IsMatch(window.StartTime))
            {
                AddWindowViolation(window, nameof(MaintenanceWindowOption.StartTime));
            }

            if (string.IsNullOrEmpty(window.EndTime) || !MaintenanceWindowTimeRegex().IsMatch(window.EndTime))
            {
                AddWindowViolation(window, nameof(MaintenanceWindowOption.EndTime));
            }
        }

        if (violations.Count > 0)
        {
            throw new ValidationException(
                $"Task or maintenance window fields outside their declared ranges: {string.Join("; ", violations)}");
        }

        return true;
    }

    public static bool CommandsAreAllowlisted(RemediationPolicyOptions options)
    {
        if (options.CommandAllowlist.Count == 0)
        {
            return false;
        }

        var allowlist = new HashSet<string>(options.CommandAllowlist, StringComparer.OrdinalIgnoreCase);
        var missingCommands = new List<string>();

        foreach (var task in options.Tasks)
        {
            if (!task.Enabled)
            {
                continue;
            }

            var command = task.Command;
            if (allowlist.Contains(command))
            {
                continue;
            }

            // Same rule as CommandValidator: bare-name allowlist entries only bless
            // PATH-resolved bare-name commands; a path-qualified command must match a
            // path-qualified entry (checked above via the full-command comparison).
            var hasExplicitPath = command.IndexOfAny(new[] { '/', '\\', ':' }) >= 0;
            var commandFileName = Path.GetFileName(command);
            if (!hasExplicitPath && !string.IsNullOrEmpty(commandFileName) && allowlist.Contains(commandFileName))
            {
                continue;
            }

            missingCommands.Add($"{task.Name}: {command}");
        }

        if (missingCommands.Any())
        {
            throw new ValidationException(
                $"The following tasks reference commands not in the allowlist: {string.Join(", ", missingCommands)}");
        }

        return true;
    }

    public static bool ArgumentsAreSafe(RemediationPolicyOptions options)
    {
        // Same rule as CommandValidator.EnsureArgumentsAreAllowed — validated at
        // startup so a bad policy fails boot instead of failing per-execution.
        var unsafeTasks = options.Tasks
            .Where(task => task.Enabled && !string.IsNullOrEmpty(task.Arguments) &&
                (task.Arguments.Length > 2048 ||
                 task.Arguments.IndexOf('"') >= 0 ||
                 task.Arguments.Any(char.IsControl)))
            .Select(task => task.Name)
            .ToList();

        if (unsafeTasks.Any())
        {
            throw new ValidationException(
                $"The following tasks contain unsafe arguments (quote/control characters or > 2048 chars): {string.Join(", ", unsafeTasks)}");
        }

        return true;
    }

    public static bool ArgumentsAreAllowlisted(RemediationPolicyOptions options)
    {
        var violations = options.Tasks
            .Where(task => task.Enabled && !CommandArgumentAllowlistPermits(options, task.Command, task.Arguments))
            .Select(task => $"{task.Name}: {task.Arguments}")
            .ToList();

        if (violations.Any())
        {
            throw new ValidationException(
                $"The following tasks use arguments outside the command argument allowlist: {string.Join(", ", violations)}");
        }

        return true;
    }

    private static bool CommandArgumentAllowlistPermits(RemediationPolicyOptions options, string command, string? arguments)
    {
        var fileName = command.Split(' ', '\t')[0];
        var executableName = Path.GetFileName(fileName);
        var entry = options.CommandArgumentAllowlist
            .FirstOrDefault(kv =>
                string.Equals(kv.Key, command, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(kv.Key, fileName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(kv.Key, executableName, StringComparison.OrdinalIgnoreCase));

        // Command not listed -> unrestricted (character-level rules still apply).
        return string.IsNullOrEmpty(entry.Key) || entry.Value.Any(a => string.Equals(a, arguments ?? string.Empty, StringComparison.Ordinal));
    }

    public static bool MaintenanceWindowsAreValid(RemediationPolicyOptions options)
    {
        if (options.MaintenanceWindows.Count == 0)
        {
            return true; // No windows is valid - tasks can run anytime
        }

        var tags = options.MaintenanceWindows.Select(w => w.Tag).ToList();
        var duplicateTags = tags
            .GroupBy(tag => tag, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();

        if (duplicateTags.Any())
        {
            throw new ValidationException($"Duplicate maintenance window tags found: {string.Join(", ", duplicateTags)}");
        }

        foreach (var window in options.MaintenanceWindows)
        {
            if (!TimeSpan.TryParse(window.StartTime, out var startTime) ||
                !TimeSpan.TryParse(window.EndTime, out var endTime))
            {
                throw new ValidationException($"Invalid time format in maintenance window '{window.Tag}'");
            }

            if (startTime == endTime)
            {
                throw new ValidationException($"Maintenance window '{window.Tag}' must not have equal start and end times");
            }

            // Null DaysOfWeek means "not specified" and resolves to every
            // day (see MaintenanceWindowOption.EffectiveDaysOfWeek); only an
            // explicitly empty list is an error.
            if (window.DaysOfWeek is { Count: 0 })
            {
                throw new ValidationException($"Maintenance window '{window.Tag}' must have at least one day of week");
            }

            var undefinedDays = window.EffectiveDaysOfWeek
                .Where(day => !Enum.IsDefined(day))
                .Select(day => (int)day)
                .Distinct()
                .ToList();
            if (undefinedDays.Count > 0)
            {
                throw new ValidationException(
                    $"Maintenance window '{window.Tag}' contains undefined day of week value(s): {string.Join(", ", undefinedDays)}");
            }
        }

        return true;
    }

    public static bool MaintenanceWindowReferencesAreValid(RemediationPolicyOptions options)
    {
        // A task tagging an undefined window can never run (the dispatcher fails
        // closed); catch the typo at startup instead of discovering a weekly
        // repair silently never executes.
        var definedTags = new HashSet<string>(
            options.MaintenanceWindows.Select(w => w.Tag), StringComparer.OrdinalIgnoreCase);
        var broken = options.Tasks
            .Where(task => task.Enabled && !string.IsNullOrEmpty(task.MaintenanceWindowTag)
                && !definedTags.Contains(task.MaintenanceWindowTag))
            .Select(task => $"{task.Name}: {task.MaintenanceWindowTag}")
            .ToList();

        if (broken.Any())
        {
            throw new ValidationException(
                $"The following tasks reference undefined maintenance window tags: {string.Join(", ", broken)}");
        }

        return true;
    }
}
