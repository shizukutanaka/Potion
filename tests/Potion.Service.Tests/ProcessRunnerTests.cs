using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Moq;
using Potion.Service.Infrastructure;
using Xunit;

namespace Potion.Service.Tests;

public class ProcessRunnerTests : IDisposable
{
    private readonly Mock<ILogger<ProcessRunner>> _loggerMock;
    private readonly ProcessRunner _processRunner;

    public ProcessRunnerTests()
    {
        _loggerMock = new Mock<ILogger<ProcessRunner>>();
        _processRunner = new ProcessRunner(_loggerMock.Object);
    }

    public void Dispose()
    {
        _processRunner.Dispose();
    }

    [Theory]
    [InlineData("8796093022208")] // 2^43 MB: the byte conversion overflows exactly to long.MinValue without saturation.
    [InlineData("9223372036854775807")]
    public void ConfiguredMemoryLimit_HugeMegabyteValue_SaturatesBeforeByteConversion(string value)
    {
        const string variableName = "POTION_PROCESS_MAX_MEMORY_MB";
        var previous = Environment.GetEnvironmentVariable(variableName);
        try
        {
            Environment.SetEnvironmentVariable(variableName, value);
            var bytes = ProcessRunner.GetConfiguredMemoryLimit();

            // The documented ceiling is 4096 MB; overflow must not wrap that to the 128 MB floor.
            Assert.Equal(4L * 1024 * 1024 * 1024, bytes);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variableName, previous);
        }
    }

    [Fact]
    public async Task RunAsync_ValidCommand_ReturnsProcessResult()
    {
        if (!TestEnvironment.IsWindows) return; // cmd.exe は Windows 専用

        // Arrange
        var startInfo = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = "/c echo Hello World",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        var timeout = TimeSpan.FromSeconds(10);
        var cancellationToken = CancellationToken.None;

        // Act
        var result = await _processRunner.RunAsync(startInfo, timeout, cancellationToken);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Hello World", result.StandardOutput);
    }

    [Fact]
    public async Task RunAsync_CommandWithError_ReturnsErrorResult()
    {
        if (!TestEnvironment.IsWindows) return; // cmd.exe は Windows 専用

        // Arrange
        var startInfo = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = "/c dir nonexistent_directory",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        var timeout = TimeSpan.FromSeconds(10);
        var cancellationToken = CancellationToken.None;

        // Act
        var result = await _processRunner.RunAsync(startInfo, timeout, cancellationToken);

        // Assert
        Assert.NotNull(result);
        Assert.NotEqual(0, result.ExitCode);
        Assert.False(string.IsNullOrEmpty(result.StandardError));
    }

    [Fact]
    public async Task RunAsync_NullStartInfo_ThrowsArgumentNullException()
    {
        // Arrange
        var timeout = TimeSpan.FromSeconds(10);
        var cancellationToken = CancellationToken.None;

        // Act & Assert
        await Assert.ThrowsAsync<ArgumentNullException>(
            () => _processRunner.RunAsync(null!, timeout, cancellationToken));
    }

    [Fact]
    public async Task RunAsync_NullFileName_ThrowsArgumentException()
    {
        // Arrange
        var startInfo = new ProcessStartInfo
        {
            FileName = null!,
            Arguments = "test"
        };
        var timeout = TimeSpan.FromSeconds(10);
        var cancellationToken = CancellationToken.None;

        // Act & Assert
        await Assert.ThrowsAsync<ArgumentException>(
            () => _processRunner.RunAsync(startInfo, timeout, cancellationToken));
    }

    [Fact]
    public async Task RunAsync_EmptyFileName_ThrowsArgumentException()
    {
        // Arrange
        var startInfo = new ProcessStartInfo
        {
            FileName = "",
            Arguments = "test"
        };
        var timeout = TimeSpan.FromSeconds(10);
        var cancellationToken = CancellationToken.None;

        // Act & Assert
        await Assert.ThrowsAsync<ArgumentException>(
            () => _processRunner.RunAsync(startInfo, timeout, cancellationToken));
    }

    [Fact]
    public async Task RunAsync_WhitespaceFileName_ThrowsArgumentException()
    {
        // Arrange
        var startInfo = new ProcessStartInfo
        {
            FileName = "   ",
            Arguments = "test"
        };
        var timeout = TimeSpan.FromSeconds(10);
        var cancellationToken = CancellationToken.None;

        // Act & Assert
        await Assert.ThrowsAsync<ArgumentException>(
            () => _processRunner.RunAsync(startInfo, timeout, cancellationToken));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public async Task RunAsync_InvalidTimeout_ThrowsArgumentOutOfRangeException(int timeoutSeconds)
    {
        // Arrange
        var timeout = TimeSpan.FromSeconds(timeoutSeconds);
        var startInfo = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = "/c echo test"
        };
        var cancellationToken = CancellationToken.None;

        // Act & Assert
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => _processRunner.RunAsync(startInfo, timeout, cancellationToken));
    }

    [Fact]
    public async Task RunAsync_TimeoutTooLong_ThrowsArgumentOutOfRangeException()
    {
        // Arrange
        var startInfo = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = "/c echo test"
        };
        var timeout = TimeSpan.FromHours(25); // Exceeds 24 hours limit
        var cancellationToken = CancellationToken.None;

        // Act & Assert
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => _processRunner.RunAsync(startInfo, timeout, cancellationToken));
    }

    [Fact]
    public async Task RunAsync_CancelledToken_ThrowsTaskCanceledException()
    {
        // Arrange
        var startInfo = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = "/c timeout /t 10",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        var timeout = TimeSpan.FromSeconds(30);
        var cancellationTokenSource = new CancellationTokenSource();
        var cancellationToken = cancellationTokenSource.Token;

        // Cancel immediately
        cancellationTokenSource.Cancel();

        // Act & Assert
        await Assert.ThrowsAsync<TaskCanceledException>(
            () => _processRunner.RunAsync(startInfo, timeout, cancellationToken));
    }

    [Fact]
    public async Task RunAsync_TimeoutExceeded_ThrowsTimeoutException()
    {
        if (!TestEnvironment.IsWindows) return; // cmd.exe は Windows 専用

        // Arrange
        var startInfo = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = "/c timeout /t 10 /nobreak", // Long running command
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        var timeout = TimeSpan.FromSeconds(2); // Short timeout
        var cancellationToken = CancellationToken.None;

        // Act & Assert
        await Assert.ThrowsAsync<TimeoutException>(
            () => _processRunner.RunAsync(startInfo, timeout, cancellationToken));
    }

    [Fact]
    public async Task RunAsync_EchoOnAnyPlatform_ReturnsResultWithoutThrowing()
    {
        // PeakWorkingSet64 throws on Unix after the process exits; the runner
        // must still return a result there (regression test).
        var startInfo = OperatingSystem.IsWindows()
            ? new ProcessStartInfo { FileName = "cmd.exe", Arguments = "/c echo hello" }
            : new ProcessStartInfo { FileName = "/bin/echo", Arguments = "hello" };
        startInfo.UseShellExecute = false;
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;
        startInfo.CreateNoWindow = true;

        var result = await _processRunner.RunAsync(startInfo, TimeSpan.FromSeconds(10), CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(0, result.ExitCode);
        Assert.Contains("hello", result.StandardOutput);
    }

    [Fact]
    public async Task RunAsync_LargeOutput_TruncatesProperly()
    {
        // 1400 × (100 chars + newline) exceeds the 128,000-character capture
        // ceiling on both Windows and Unix; the previous 1000 short lines stayed
        // below the ceiling and never exercised truncation.
        var outputLine = new string('x', 100);
        var startInfo = TestEnvironment.IsWindows
            ? new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c for /L %i in (1,1,1400) do @echo {outputLine}",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }
            : new ProcessStartInfo
            {
                FileName = "/bin/sh",
                Arguments = $"-c \"i=0; while [ $i -lt 1400 ]; do echo {outputLine}; i=$((i+1)); done\"",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
        var timeout = TimeSpan.FromSeconds(10);
        var cancellationToken = CancellationToken.None;

        // Act
        var result = await _processRunner.RunAsync(startInfo, timeout, cancellationToken);

        // Assert
        Assert.NotNull(result);
        Assert.True(result.StandardOutputTruncated);
        Assert.True(result.StandardOutput.Length <= 128000); // MaxCapturedCharacters
        Assert.Equal(0, result.ExitCode);
    }

    [Fact]
    public async Task RunAsync_UnixTimeout_KillsChildProcess()
    {
        if (TestEnvironment.IsWindows) return; // /bin/sleep Unix 専用

        var startInfo = new ProcessStartInfo
        {
            FileName = "/bin/sleep",
            Arguments = "30",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        var sw = Stopwatch.StartNew();

        await Assert.ThrowsAsync<TimeoutException>(
            () => _processRunner.RunAsync(startInfo, TimeSpan.FromMilliseconds(300), CancellationToken.None));

        // TryTerminate must have killed the child — a leaked sleep would keep
        // the run blocked until the 30s sleep exits on its own.
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"took {sw.Elapsed}");
    }

    [Fact]
    public async Task RunAsync_UnixCancellationMidRun_KillsChildProcess()
    {
        if (TestEnvironment.IsWindows) return;

        var startInfo = new ProcessStartInfo
        {
            FileName = "/bin/sleep",
            Arguments = "30",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        using var cts = new CancellationTokenSource();
        var sw = Stopwatch.StartNew();

        var runTask = _processRunner.RunAsync(startInfo, Timeout.InfiniteTimeSpan, cts.Token);
        await Task.Delay(200);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runTask);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"took {sw.Elapsed}");
    }

    [Fact]
    public async Task RunAsync_BlankLines_ArePreservedInCapturedOutput()
    {
        var startInfo = TestEnvironment.IsWindows
            ? new ProcessStartInfo { FileName = "cmd.exe", Arguments = "/c echo a&echo.&echo b" }
            : new ProcessStartInfo { FileName = "/bin/sh", Arguments = "-c \"printf 'a\\n\\nb\\n'\"" };

        var result = await _processRunner.RunAsync(startInfo, TimeSpan.FromSeconds(10), CancellationToken.None);

        Assert.Equal(0, result.ExitCode);
        var lines = result.StandardOutput.Split('\n');
        Assert.True(lines.Length >= 3, $"expected >=3 lines, got: '{result.StandardOutput}'");
        Assert.Equal("a", lines[0].Trim());
        Assert.Equal("", lines[1].Trim());
        Assert.Equal("b", lines[2].Trim());
    }

    [Fact]
    public async Task RunAsync_CallerWorkingDirectory_IsHonored()
    {
        // pwd reports the physical path — the current dir has no symlink hops.
        var workingDir = Directory.GetCurrentDirectory();
        var startInfo = TestEnvironment.IsWindows
            ? new ProcessStartInfo { FileName = "cmd.exe", Arguments = "/c cd", WorkingDirectory = workingDir }
            : new ProcessStartInfo { FileName = "/bin/pwd", WorkingDirectory = workingDir };

        var result = await _processRunner.RunAsync(startInfo, TimeSpan.FromSeconds(10), CancellationToken.None);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(workingDir, result.StandardOutput.Trim());
    }

    [Fact]
    public async Task RunAsync_AfterDispose_ThrowsObjectDisposedException()
    {
        var runner = new ProcessRunner(Mock.Of<ILogger<ProcessRunner>>());
        runner.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => runner.RunAsync(
            new ProcessStartInfo { FileName = "cmd.exe" },
            TimeSpan.FromSeconds(1),
            CancellationToken.None));
    }
}
