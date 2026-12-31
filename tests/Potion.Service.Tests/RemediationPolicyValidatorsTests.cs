using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using Potion.Service.Options;
using Xunit;

namespace Potion.Service.Tests;

/// <summary>
/// RemediationPolicyOptionsValidators are the fluent validators Startup registers via
/// ValidateDataAnnotations-adjacent checks; they must reject duplicate names/tags,
/// unallowlisted commands (with the same bare-name-vs-path rule as CommandValidator),
/// and malformed maintenance windows before the scheduler ever runs.
/// </summary>
public sealed class RemediationPolicyValidatorsTests
{
    private static RemediationTaskOption Task(string name, string command, bool enabled = true) =>
        new() { Name = name, Command = command, Enabled = enabled };

    [Fact]
    public void UniqueNames_EmptyTaskSet_IsValid()
    {
        Assert.True(RemediationPolicyOptionsValidators.HasUniqueTaskNames(new RemediationPolicyOptions()));
    }

    [Fact]
    public void UniqueNames_DistinctNames_IsValid()
    {
        var options = new RemediationPolicyOptions
        {
            Tasks = { Task("a", "sfc.exe"), Task("b", "dism.exe") }
        };

        Assert.True(RemediationPolicyOptionsValidators.HasUniqueTaskNames(options));
    }

    [Fact]
    public void UniqueNames_DuplicateIgnoringCase_ThrowsWithNames()
    {
        var options = new RemediationPolicyOptions
        {
            Tasks = { Task("Cleanup", "sfc.exe"), Task("CLEANUP", "dism.exe"), Task("other", "chkdsk.exe") }
        };

        var ex = Assert.Throws<ValidationException>(
            () => RemediationPolicyOptionsValidators.HasUniqueTaskNames(options));
        Assert.Contains("cleanup", ex.Message, System.StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Allowlist_EmptyAllowlist_IsInvalid()
    {
        var options = new RemediationPolicyOptions
        {
            Tasks = { Task("a", "sfc.exe") }
        };

        Assert.False(RemediationPolicyOptionsValidators.CommandsAreAllowlisted(options));
    }

    [Fact]
    public void Allowlist_BareNameMatch_IsValid()
    {
        var options = new RemediationPolicyOptions
        {
            CommandAllowlist = { "sfc.exe" },
            Tasks = { Task("a", "sfc.exe") }
        };

        Assert.True(RemediationPolicyOptionsValidators.CommandsAreAllowlisted(options));
    }

    [Fact]
    public void Allowlist_DisabledTask_Skipped()
    {
        var options = new RemediationPolicyOptions
        {
            CommandAllowlist = { "sfc.exe" },
            Tasks = { Task("a", "sfc.exe"), Task("off", "evil.exe", enabled: false) }
        };

        Assert.True(RemediationPolicyOptionsValidators.CommandsAreAllowlisted(options));
    }

    [Fact]
    public void Allowlist_PathQualifiedCommand_NotBlessedByBareNameEntry()
    {
        // Same bypass rule as CommandValidator: "evil.exe" in the allowlist must
        // not bless "C:\tools\evil.exe" — path-qualified commands need a
        // path-qualified entry.
        var options = new RemediationPolicyOptions
        {
            CommandAllowlist = { "evil.exe" },
            Tasks = { Task("a", "C:\\tools\\evil.exe") }
        };

        var ex = Assert.Throws<ValidationException>(
            () => RemediationPolicyOptionsValidators.CommandsAreAllowlisted(options));
        Assert.Contains("evil.exe", ex.Message);
    }

    [Fact]
    public void Allowlist_MissingCommand_ThrowsListingTaskAndCommand()
    {
        var options = new RemediationPolicyOptions
        {
            CommandAllowlist = { "sfc.exe" },
            Tasks = { Task("cleanup", "notallowed.exe") }
        };

        var ex = Assert.Throws<ValidationException>(
            () => RemediationPolicyOptionsValidators.CommandsAreAllowlisted(options));
        Assert.Contains("cleanup", ex.Message);
        Assert.Contains("notallowed.exe", ex.Message);
    }

    [Fact]
    public void MaintenanceWindows_None_IsValid()
    {
        Assert.True(RemediationPolicyOptionsValidators.MaintenanceWindowsAreValid(new RemediationPolicyOptions()));
    }

    [Fact]
    public void MaintenanceWindows_Valid_IsValid()
    {
        var options = new RemediationPolicyOptions
        {
            MaintenanceWindows =
            {
                new MaintenanceWindowOption { Tag = "nightly", StartTime = "01:00", EndTime = "03:00" }
            }
        };

        Assert.True(RemediationPolicyOptionsValidators.MaintenanceWindowsAreValid(options));
    }

    [Fact]
    public void MaintenanceWindows_EqualStartAndEnd_ThrowsWithTag()
    {
        var options = new RemediationPolicyOptions
        {
            MaintenanceWindows =
            {
                new MaintenanceWindowOption { Tag = "equal", StartTime = "08:00", EndTime = "08:00" }
            }
        };

        var ex = Assert.Throws<ValidationException>(
            () => RemediationPolicyOptionsValidators.MaintenanceWindowsAreValid(options));
        Assert.Contains("equal", ex.Message);
        Assert.Contains("equal start and end", ex.Message, System.StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("08:00", "18:00")]
    [InlineData("22:00", "06:00")]
    public void MaintenanceWindows_NonEmptyTimeRange_IsValid(string startTime, string endTime)
    {
        var options = new RemediationPolicyOptions
        {
            MaintenanceWindows =
            {
                new MaintenanceWindowOption { Tag = "nonempty", StartTime = startTime, EndTime = endTime }
            }
        };

        Assert.True(RemediationPolicyOptionsValidators.MaintenanceWindowsAreValid(options));
    }

    [Fact]
    public void MaintenanceWindows_DuplicateTag_Throws()
    {
        var options = new RemediationPolicyOptions
        {
            MaintenanceWindows =
            {
                new MaintenanceWindowOption { Tag = "Nightly" },
                new MaintenanceWindowOption { Tag = "nightly" }
            }
        };

        var ex = Assert.Throws<ValidationException>(
            () => RemediationPolicyOptionsValidators.MaintenanceWindowsAreValid(options));
        Assert.Contains("nightly", ex.Message, System.StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void MaintenanceWindows_UnparseableTime_Throws()
    {
        var options = new RemediationPolicyOptions
        {
            MaintenanceWindows =
            {
                new MaintenanceWindowOption { Tag = "bad", StartTime = "not-a-time" }
            }
        };

        var ex = Assert.Throws<ValidationException>(
            () => RemediationPolicyOptionsValidators.MaintenanceWindowsAreValid(options));
        Assert.Contains("bad", ex.Message);
    }

    [Fact]
    public void MaintenanceWindows_EmptyDaysOfWeek_Throws()
    {
        var options = new RemediationPolicyOptions
        {
            MaintenanceWindows =
            {
                new MaintenanceWindowOption
                {
                    Tag = "empty",
                    DaysOfWeek = new List<DayOfWeek>()
                }
            }
        };

        var ex = Assert.Throws<ValidationException>(
            () => RemediationPolicyOptionsValidators.MaintenanceWindowsAreValid(options));
        Assert.Contains("empty", ex.Message);
        Assert.Contains("day of week", ex.Message, System.StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void MaintenanceWindows_UndefinedDayOfWeek_ThrowsWithTagAndValue()
    {
        var options = new RemediationPolicyOptions
        {
            MaintenanceWindows =
            {
                new MaintenanceWindowOption
                {
                    Tag = "undefined-day",
                    DaysOfWeek = new List<DayOfWeek> { DayOfWeek.Monday, (DayOfWeek)99 }
                }
            }
        };

        var ex = Assert.Throws<ValidationException>(
            () => RemediationPolicyOptionsValidators.MaintenanceWindowsAreValid(options));
        Assert.Contains("undefined-day", ex.Message);
        Assert.Contains("undefined day of week", ex.Message, System.StringComparison.OrdinalIgnoreCase);
        Assert.Contains("99", ex.Message);
    }

    [Fact]
    public void MaintenanceWindows_UnspecifiedDaysOfWeek_IsValid()
    {
        // DaysOfWeek left unset means "not specified" and resolves to every
        // day; only an explicitly empty list is rejected (see
        // MaintenanceWindows_EmptyDaysOfWeek_Throws).
        var options = new RemediationPolicyOptions
        {
            MaintenanceWindows =
            {
                new MaintenanceWindowOption
                {
                    Tag = "unspecified-days"
                }
            }
        };

        Assert.True(RemediationPolicyOptionsValidators.MaintenanceWindowsAreValid(options));
    }

    [Fact]
    public void MaintenanceWindows_OnlyDefinedDaysOfWeek_IsValid()
    {
        var options = new RemediationPolicyOptions
        {
            MaintenanceWindows =
            {
                new MaintenanceWindowOption
                {
                    Tag = "defined-days",
                    DaysOfWeek = new List<DayOfWeek> { DayOfWeek.Monday, DayOfWeek.Saturday }
                }
            }
        };

        Assert.True(RemediationPolicyOptionsValidators.MaintenanceWindowsAreValid(options));
    }

    [Fact]
    public void ArgumentsAreSafe_AcceptsBenignArguments()
    {
        var options = new RemediationPolicyOptions
        {
            Tasks = new List<RemediationTaskOption>
            {
                new() { Name = "a", Command = "sfc.exe", Arguments = "/scannow", Enabled = true }
            }
        };
        Assert.True(RemediationPolicyOptionsValidators.ArgumentsAreSafe(options));
    }

    [Fact]
    public void ArgumentsAreSafe_IgnoresDisabledTasks()
    {
        var options = new RemediationPolicyOptions
        {
            Tasks = new List<RemediationTaskOption>
            {
                new() { Name = "a", Command = "net.exe", Arguments = "user \" /add", Enabled = false }
            }
        };
        Assert.True(RemediationPolicyOptionsValidators.ArgumentsAreSafe(options));
    }

    [Fact]
    public void ArgumentsAreSafe_RejectsQuoteSmugglingAndControlChars()
    {
        var options = new RemediationPolicyOptions
        {
            Tasks = new List<RemediationTaskOption>
            {
                new() { Name = "a", Command = "net.exe", Arguments = "user \" /add", Enabled = true },
                new() { Name = "b", Command = "sfc.exe", Arguments = "/scannow\nx", Enabled = true }
            }
        };
        var ex = Assert.Throws<System.ComponentModel.DataAnnotations.ValidationException>(
            () => RemediationPolicyOptionsValidators.ArgumentsAreSafe(options));
        Assert.Contains("a", ex.Message);
        Assert.Contains("b", ex.Message);
    }

    [Fact]
    public void ArgumentsAreSafe_RejectsOversizedArguments()
    {
        var options = new RemediationPolicyOptions
        {
            Tasks = new List<RemediationTaskOption>
            {
                new() { Name = "a", Command = "sfc.exe", Arguments = new string('a', 2049), Enabled = true }
            }
        };
        Assert.Throws<System.ComponentModel.DataAnnotations.ValidationException>(
            () => RemediationPolicyOptionsValidators.ArgumentsAreSafe(options));
    }

    [Fact]
    public void ArgumentsAreAllowlisted_AcceptsMatchingArguments()
    {
        var options = new RemediationPolicyOptions
        {
            CommandArgumentAllowlist = new Dictionary<string, List<string>>
            {
                ["sfc.exe"] = new() { "/scannow" }
            },
            Tasks = new List<RemediationTaskOption>
            {
                new() { Name = "a", Command = "sfc.exe", Arguments = "/scannow", Enabled = true }
            }
        };
        Assert.True(RemediationPolicyOptionsValidators.ArgumentsAreAllowlisted(options));
    }

    [Fact]
    public void ArgumentsAreAllowlisted_UnlistedCommandIsUnrestricted()
    {
        var options = new RemediationPolicyOptions
        {
            CommandArgumentAllowlist = new Dictionary<string, List<string>>
            {
                ["sfc.exe"] = new() { "/scannow" }
            },
            Tasks = new List<RemediationTaskOption>
            {
                new() { Name = "a", Command = "chkdsk.exe", Arguments = "/f /r", Enabled = true }
            }
        };
        Assert.True(RemediationPolicyOptionsValidators.ArgumentsAreAllowlisted(options));
    }

    [Fact]
    public void ArgumentsAreAllowlisted_RejectsUnlistedArguments()
    {
        var options = new RemediationPolicyOptions
        {
            CommandArgumentAllowlist = new Dictionary<string, List<string>>
            {
                ["net.exe"] = new() { "user /domain" }
            },
            Tasks = new List<RemediationTaskOption>
            {
                new() { Name = "a", Command = "net.exe", Arguments = "user badguy /add", Enabled = true }
            }
        };
        Assert.Throws<System.ComponentModel.DataAnnotations.ValidationException>(
            () => RemediationPolicyOptionsValidators.ArgumentsAreAllowlisted(options));
    }

    [Fact]
    public void ItemFields_WindowStartTimeWithDayComponent_Throws()
    {
        var options = new RemediationPolicyOptions
        {
            MaintenanceWindows =
            {
                new MaintenanceWindowOption { Tag = "bad-date", StartTime = "1.02:00" }
            }
        };

        var ex = Assert.Throws<ValidationException>(
            () => RemediationPolicyOptionsValidators.ItemFieldsAreValid(options));
        Assert.Contains("bad-date", ex.Message);
        Assert.Contains(nameof(MaintenanceWindowOption.StartTime), ex.Message);
    }

    [Fact]
    public void ItemFields_WindowStartTimeNegative_Throws()
    {
        var options = new RemediationPolicyOptions
        {
            MaintenanceWindows =
            {
                new MaintenanceWindowOption { Tag = "negative", StartTime = "-02:00" }
            }
        };

        var ex = Assert.Throws<ValidationException>(
            () => RemediationPolicyOptionsValidators.ItemFieldsAreValid(options));
        Assert.Contains("negative", ex.Message);
        Assert.Contains(nameof(MaintenanceWindowOption.StartTime), ex.Message);
    }

    [Fact]
    public void ItemFields_TaskRunEveryMinutesBelowRange_Throws()
    {
        var options = new RemediationPolicyOptions
        {
            Tasks =
            {
                new RemediationTaskOption
                {
                    Name = "interval",
                    DisplayName = "Interval task",
                    Command = "sfc.exe",
                    RunEveryMinutes = 0
                }
            }
        };

        var ex = Assert.Throws<ValidationException>(
            () => RemediationPolicyOptionsValidators.ItemFieldsAreValid(options));
        Assert.Contains("interval", ex.Message);
        Assert.Contains(nameof(RemediationTaskOption.RunEveryMinutes), ex.Message);
    }

    [Fact]
    public void ItemFields_TaskTimeoutBelowRange_Throws()
    {
        var options = new RemediationPolicyOptions
        {
            Tasks =
            {
                new RemediationTaskOption
                {
                    Name = "timeout",
                    DisplayName = "Timeout task",
                    Command = "sfc.exe",
                    TimeoutSeconds = 0
                }
            }
        };

        var ex = Assert.Throws<ValidationException>(
            () => RemediationPolicyOptionsValidators.ItemFieldsAreValid(options));
        Assert.Contains("timeout", ex.Message);
        Assert.Contains(nameof(RemediationTaskOption.TimeoutSeconds), ex.Message);
    }

    [Fact]
    public void ItemFields_TaskMaxRetriesAboveRange_Throws()
    {
        var options = new RemediationPolicyOptions
        {
            Tasks =
            {
                new RemediationTaskOption
                {
                    Name = "retries",
                    DisplayName = "Retry task",
                    Command = "sfc.exe",
                    MaxRetries = 999
                }
            }
        };

        var ex = Assert.Throws<ValidationException>(
            () => RemediationPolicyOptionsValidators.ItemFieldsAreValid(options));
        Assert.Contains("retries", ex.Message);
        Assert.Contains(nameof(RemediationTaskOption.MaxRetries), ex.Message);
    }

    [Fact]
    public void ItemFields_TaskNameViolatingPattern_Throws()
    {
        var options = new RemediationPolicyOptions
        {
            Tasks =
            {
                new RemediationTaskOption
                {
                    Name = "bad name!",
                    DisplayName = "Badly named task",
                    Command = "sfc.exe"
                }
            }
        };

        var ex = Assert.Throws<ValidationException>(
            () => RemediationPolicyOptionsValidators.ItemFieldsAreValid(options));
        Assert.Contains("bad name!", ex.Message);
        Assert.Contains(nameof(RemediationTaskOption.Name), ex.Message);
    }

    [Fact]
    public void ItemFields_DefaultedValidTaskAndWindow_IsValid()
    {
        var options = new RemediationPolicyOptions
        {
            Tasks =
            {
                new RemediationTaskOption
                {
                    Name = "cleanup",
                    DisplayName = "Cleanup task",
                    Command = "sfc.exe"
                }
            },
            MaintenanceWindows =
            {
                new MaintenanceWindowOption { Tag = "nightly", StartTime = "01:00", EndTime = "03:00" }
            }
        };

        Assert.True(RemediationPolicyOptionsValidators.ItemFieldsAreValid(options));
    }
}
