using System;
using System.Diagnostics;
using System.IO;
using Potion.Service.Infrastructure;
using Xunit;

namespace Potion.Service.Tests;

public class SystemMetricsSamplerRunProbeTests
{
    [Fact]
    public void RunProbe_OutputOverLimit_IsCappedAndProcessExits()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/bin/sh")) return;

        var startInfo = ShellProbe(@"head -c 2000000 /dev/zero | tr '\0' a");

        var (output, exited, exitCode) = SystemMetricsSampler.RunProbe(startInfo, 10000);

        Assert.True(exited);
        Assert.Equal(0, exitCode);
        Assert.NotNull(output);
        Assert.Equal(SystemMetricsSampler.MaxProbeOutputCharacters, output.Length);
        Assert.True(output.Length <= SystemMetricsSampler.MaxProbeOutputCharacters);
    }

    [Fact]
    public void RunProbe_OutputUnderLimit_IsReturnedUnchanged()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/bin/sh")) return;

        var startInfo = ShellProbe("printf 'hello probe\\n'");

        var (output, exited, exitCode) = SystemMetricsSampler.RunProbe(startInfo, 10000);

        Assert.True(exited);
        Assert.Equal(0, exitCode);
        Assert.Equal("hello probe\n", output);
    }

    [Fact]
    public void RunProbe_OutputExactlyAtLimit_IsReturnedUnchanged()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/bin/sh")) return;

        var startInfo = ShellProbe(
            $"head -c {SystemMetricsSampler.MaxProbeOutputCharacters} /dev/zero | tr '\\0' b");

        var (output, exited, exitCode) = SystemMetricsSampler.RunProbe(startInfo, 10000);

        Assert.True(exited);
        Assert.Equal(0, exitCode);
        Assert.Equal(new string('b', SystemMetricsSampler.MaxProbeOutputCharacters), output);
    }

    [Fact]
    public void RunProbe_LargeStandardError_DoesNotDeadlock()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/bin/sh")) return;

        var startInfo = ShellProbe(@"head -c 2000000 /dev/zero | tr '\0' e >&2");

        var (output, exited, exitCode) = SystemMetricsSampler.RunProbe(startInfo, 10000);

        Assert.True(exited);
        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, output);
    }

    private static ProcessStartInfo ShellProbe(string script)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "/bin/sh",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add(script);
        return startInfo;
    }
}
