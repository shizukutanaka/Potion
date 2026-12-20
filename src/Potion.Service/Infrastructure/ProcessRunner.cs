using System.Diagnostics;
using System.Text;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;

namespace Potion.Service.Infrastructure;

public interface IProcessRunner
{
    Task<ProcessExecutionResult> RunAsync(ProcessStartInfo startInfo, TimeSpan timeout, CancellationToken cancellationToken);
}

public sealed record ProcessExecutionResult(
    int ExitCode,
    string StandardOutput,
    string StandardError,
    TimeSpan Duration,
    double PeakMemoryMb,
    bool StandardOutputTruncated,
    bool StandardErrorTruncated)
{
    public bool Success => ExitCode == 0;

    public string Output => StandardOutput;

    public string Error => StandardError;
}

public sealed class ProcessRunner : IProcessRunner, IDisposable
{
    private const int MaxCapturedCharacters = 128_000; // Increased for better diagnostics
    private const long BytesPerMegabyte = 1024 * 1024;
    private const long MinMemoryUsageBytes = 128 * BytesPerMegabyte;
    private const long MaxMemoryUsageBytes = 4096 * BytesPerMegabyte;
    private const long DefaultMaxMemoryUsageBytes = 768 * BytesPerMegabyte; // 768MB - Optimized for modern systems
    private static readonly int MaxConcurrentProcesses = Math.Max(1, Environment.ProcessorCount / 2); // Dynamic based on CPU cores
    private readonly ILogger<ProcessRunner> logger;
    private readonly SemaphoreSlim _processSemaphore = new(MaxConcurrentProcesses, MaxConcurrentProcesses);
    private bool _disposed;
    private readonly long _maxMemoryUsageBytes;
    private readonly double _sustainedPressureThreshold;
    private long _consecutivePressureHits;

    public ProcessRunner(ILogger<ProcessRunner> logger) : this(logger, GetConfiguredMemoryLimit())
    {
    }

    internal ProcessRunner(ILogger<ProcessRunner> logger, long maxMemoryUsageBytes)
    {
        this.logger = logger;
        _maxMemoryUsageBytes = Math.Clamp(maxMemoryUsageBytes, MinMemoryUsageBytes, MaxMemoryUsageBytes);
        _sustainedPressureThreshold = _maxMemoryUsageBytes * 0.8;
    }

    public async Task<ProcessExecutionResult> RunAsync(ProcessStartInfo startInfo, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(startInfo);

        if (string.IsNullOrWhiteSpace(startInfo.FileName))
        {
            throw new ArgumentException("Process file name cannot be null or empty", nameof(startInfo));
        }

        if (timeout <= TimeSpan.Zero && timeout != Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "Timeout must be positive or infinite");
        }

        if (timeout > TimeSpan.FromHours(24))
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "Timeout cannot exceed 24 hours for safety");
        }

        await _processSemaphore.WaitAsync(cancellationToken);

        try
        {
            return await ExecuteProcessAsync(startInfo, timeout, cancellationToken);
        }
        finally
        {
            _processSemaphore.Release();
        }
    }


    private async Task<ProcessExecutionResult> ExecuteProcessAsync(ProcessStartInfo startInfo, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var process = new Process
        {
            StartInfo = startInfo,
            EnableRaisingEvents = true
        };

        process.StartInfo.UseShellExecute = false;
        process.StartInfo.RedirectStandardOutput = true;
        process.StartInfo.RedirectStandardError = true;
        process.StartInfo.CreateNoWindow = true;
        // Honor a caller-provided WorkingDirectory; derive from the executable's
        // directory only when the caller left it unset.
        if (string.IsNullOrEmpty(process.StartInfo.WorkingDirectory))
        {
            process.StartInfo.WorkingDirectory = Path.GetDirectoryName(startInfo.FileName) ?? Environment.CurrentDirectory;
        }

        var outputBuffer = new StringBuilder(capacity: 4_096);
        var errorBuffer = new StringBuilder(capacity: 4_096);
        var outputTruncated = false;
        var errorTruncated = false;

        var stopwatch = Stopwatch.StartNew();
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (timeout != Timeout.InfiniteTimeSpan)
        {
            linkedCts.CancelAfter(timeout);
        }

        SafeFileHandle? jobHandle = null;
        Task<bool>? outputCaptureTask = null;
        Task<bool>? errorCaptureTask = null;
        if (OperatingSystem.IsWindows())
        {
            jobHandle = CreateAndConfigureJobObject();
        }

        try
        {
            if (!process.Start())
            {
                throw new InvalidOperationException($"Process {startInfo.FileName} did not start");
            }

            if (jobHandle is not null && !jobHandle.IsInvalid)
            {
                if (!AssignProcessToJobObject(jobHandle, process.SafeHandle))
                {
                    var error = Marshal.GetLastWin32Error();
                    logger.LogWarning("Failed to assign process {FileName} to job object. Win32Error={Error}", startInfo.FileName, error);
                }
            }

            outputCaptureTask = CaptureStreamAsync(process.StandardOutput, outputBuffer);
            errorCaptureTask = CaptureStreamAsync(process.StandardError, errorBuffer);

            try
            {
                await process.WaitForExitAsync(linkedCts.Token);
                await Task.WhenAll(outputCaptureTask, errorCaptureTask).WaitAsync(linkedCts.Token);
                outputTruncated = outputCaptureTask.Result;
                errorTruncated = errorCaptureTask.Result;
            }
            catch (OperationCanceledException) when (linkedCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                TryTerminate(process);
                throw new TimeoutException($"Process {startInfo.FileName} timed out after {timeout}");
            }
        }
        catch (OperationCanceledException)
        {
            TryTerminate(process);
            throw;
        }
        catch (Exception ex)
        {
            TryTerminate(process);
            logger.LogError(ex, "Failed to execute process {FileName}", startInfo.FileName);
            throw;
        }
        finally
        {
            stopwatch.Stop();

            try
            {
                if (!process.HasExited)
                {
                    TryTerminate(process);
                }
            }
            catch (InvalidOperationException)
            {
                // Process was never started (e.g. executable not found)
            }

            if (outputCaptureTask is not null && errorCaptureTask is not null)
            {
                if (!outputCaptureTask.IsCompleted || !errorCaptureTask.IsCompleted)
                {
                    try { process.StandardOutput.Close(); } catch { }
                    try { process.StandardError.Close(); } catch { }
                }

                try
                {
                    await Task.WhenAll(outputCaptureTask, errorCaptureTask);
                }
                catch
                {
                    // The execution error or cancellation already being thrown is the operative result.
                }
            }

            jobHandle?.Dispose();
        }

        // PeakWorkingSet64 throws InvalidOperationException on Unix once the
        // process has exited (procfs entry is gone); memory telemetry is
        // best-effort there and must not fail the whole execution result.
        var peakMemory = 0L;
        try
        {
            peakMemory = process.PeakWorkingSet64;
        }
        catch (InvalidOperationException)
        {
        }
        var peakMemoryMb = peakMemory / (1024.0 * 1024.0);
        var standardOutput = outputBuffer.ToString();
        var standardError = errorBuffer.ToString();

        // メモリ使用量のチェック
        if (peakMemory > _maxMemoryUsageBytes)
        {
            logger.LogWarning("Process {FileName} exceeded memory limit {LimitMB:F1} MB with peak {PeakMemoryMB:F1} MB", startInfo.FileName, _maxMemoryUsageBytes / (1024.0 * 1024.0), peakMemoryMb);
            Interlocked.Increment(ref _consecutivePressureHits);
        }
        else
        {
            Interlocked.Exchange(ref _consecutivePressureHits, 0);
        }

        if (peakMemory > _sustainedPressureThreshold)
        {
            logger.LogDebug("Process {FileName} peak memory {PeakMemoryMB:F1} MB is near threshold {ThresholdMB:F1} MB", startInfo.FileName, peakMemoryMb, _sustainedPressureThreshold / (1024.0 * 1024.0));
        }

        if (Volatile.Read(ref _consecutivePressureHits) >= 3)
        {
            logger.LogError("ProcessRunner observed sustained memory pressure. Consider reducing concurrency or tightening allow list.");
        }

        return new ProcessExecutionResult(
            process.ExitCode,
            standardOutput,
            standardError,
            stopwatch.Elapsed,
            peakMemoryMb,
            outputTruncated,
            errorTruncated);
    }

    private static async Task<bool> CaptureStreamAsync(StreamReader reader, StringBuilder buffer)
    {
        var chunk = new char[4_096];
        var truncated = false;

        while (true)
        {
            var read = await reader.ReadAsync(chunk.AsMemory(0, chunk.Length));
            if (read == 0)
            {
                return truncated;
            }

            var remaining = MaxCapturedCharacters - buffer.Length;
            if (remaining <= 0)
            {
                truncated = true;
                continue;
            }

            var toCapture = Math.Min(read, remaining);
            buffer.Append(chunk, 0, toCapture);
            if (toCapture < read)
            {
                truncated = true;
            }
        }
    }

    private static void TryTerminate(Process process)
    {
        try
        {
            if (process.HasExited)
            {
                return;
            }

            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Process already exited or was never started
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Access denied or process not found
        }
    }

    internal static long GetConfiguredMemoryLimit()
    {
        var memoryLimitMb = EnvironmentVariableHelper.GetLongFromEnvironment(
            "POTION_PROCESS_MAX_MEMORY_MB",
            DefaultMaxMemoryUsageBytes / BytesPerMegabyte);
        // Clamp in MB before converting: multiplying a huge but parseable env
        // value directly can overflow long and wrap the configured ceiling into
        // a negative byte count (which the byte-level clamp then reads as 128MB).
        var clampedMb = Math.Clamp(
            memoryLimitMb,
            MinMemoryUsageBytes / BytesPerMegabyte,
            MaxMemoryUsageBytes / BytesPerMegabyte);
        return clampedMb * BytesPerMegabyte;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _processSemaphore.Dispose();
        _disposed = true;
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(ProcessRunner));
        }
    }

    private SafeFileHandle? CreateAndConfigureJobObject()
    {
        try
        {
            var jobHandle = CreateJobObjectW(IntPtr.Zero, null);
            if (jobHandle is null || jobHandle.IsInvalid)
            {
                return null;
            }

            var limits = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
            {
                BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION
                {
                    LimitFlags = JobObjectLimitFlags.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE | JobObjectLimitFlags.JOB_OBJECT_LIMIT_JOB_MEMORY
                },
                JobMemoryLimit = (UIntPtr)_maxMemoryUsageBytes
            };

            var size = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
            if (!SetInformationJobObject(jobHandle, JobObjectInfoClass.ExtendedLimitInformation, ref limits, size))
            {
                var error = Marshal.GetLastWin32Error();
                logger.LogWarning("Failed to apply job object limits. Win32Error={Error}", error);
                jobHandle.Dispose();
                return null;
            }

            return jobHandle;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to create job object containment");
            return null;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateJobObjectW")]
    private static extern SafeFileHandle CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle hJob, JobObjectInfoClass infoClass, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION lpJobObjectInfo, int cbJobObjectInfoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle hJob, SafeProcessHandle hProcess);

    private enum JobObjectInfoClass
    {
        ExtendedLimitInformation = 9
    }

    [Flags]
    private enum JobObjectLimitFlags : uint
    {
        JOB_OBJECT_LIMIT_WORKINGSET = 0x00000001,
        JOB_OBJECT_LIMIT_JOB_MEMORY = 0x00000200,
        JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public JobObjectLimitFlags LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }
}
