using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Host.Manual;

internal sealed class WindowsResourceLimiter : IDisposable
{
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint LimitProcessMemory = 0x00000100;

    private readonly nint _job;
    private readonly UIntPtr _originalAffinity;
    private readonly bool _affinityChanged;
    private readonly WindowsCpuBudget? _cpuBudget;
    private bool _disposed;

    private WindowsResourceLimiter(
        nint job,
        UIntPtr originalAffinity,
        bool affinityChanged,
        WindowsCpuBudget? cpuBudget)
    {
        _job = job;
        _originalAffinity = originalAffinity;
        _affinityChanged = affinityChanged;
        _cpuBudget = cpuBudget;
    }

    public int CpuPercent { get; private init; }
    public long MemoryLimitBytes { get; private init; }
    public UIntPtr AffinityMask { get; private init; }
    public int AllowedCpuCount { get; private init; }

    public static WindowsResourceLimiter Apply(int cpuPercent, int memoryMiB, bool singleCore)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("resource limits are currently supported on Windows only");
        if (cpuPercent is < 0 or > 100)
            throw new ArgumentOutOfRangeException(nameof(cpuPercent), "CPU percent must be between 0 and 100");
        if (memoryMiB is < 0 or > 8192 || (memoryMiB > 0 && memoryMiB < 128))
            throw new ArgumentOutOfRangeException(nameof(memoryMiB), "memory limit must be 0 or between 128 and 8192 MiB");

        nint job = CreateJobObjectW(0, null);
        if (job == 0)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateJobObjectW failed");

        UIntPtr originalAffinity = default;
        bool affinityChanged = false;
        try
        {
            long memoryLimit = memoryMiB > 0 ? (long)memoryMiB * 1024 * 1024 : 0;
            if (memoryLimit > 0)
            {
                using (Process process = Process.GetCurrentProcess())
                {
                    if (process.PrivateMemorySize64 + 64L * 1024 * 1024 > memoryLimit)
                        throw new ArgumentOutOfRangeException(nameof(memoryMiB), "memory limit leaves less than 64 MiB above the current process private bytes");
                }
            }

            if (memoryMiB > 0)
            {
                ExtendedLimitInformation memory = new()
                {
                    BasicLimitInformation = new JobObjectBasicLimitInformation
                    {
                        LimitFlags = LimitProcessMemory,
                    },
                    ProcessMemoryLimit = new UIntPtr((ulong)memoryLimit),
                };
                SetJobInformation(JobObjectExtendedLimitInformation, ref memory);
            }

            nint currentProcess = GetCurrentProcess();
            originalAffinity = GetCurrentAffinity();
            UIntPtr appliedAffinity = originalAffinity;
            if (singleCore)
            {
                ulong mask = originalAffinity.ToUInt64();
                if (mask == 0)
                    throw new InvalidOperationException("process affinity mask is empty");
                appliedAffinity = new UIntPtr(mask & (0UL - mask));
                if (!SetProcessAffinityMask(currentProcess, appliedAffinity))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "SetProcessAffinityMask failed");
                affinityChanged = true;
            }

            if (!AssignProcessToJobObject(job, currentProcess))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "AssignProcessToJobObject failed; the host may already be inside a restricted job");

            int allowedCpuCount = CountSetBits(appliedAffinity.ToUInt64());
            var cpuBudget = cpuPercent > 0 ? new WindowsCpuBudget(cpuPercent, allowedCpuCount) : null;
            var limiter = new WindowsResourceLimiter(job, originalAffinity, affinityChanged, cpuBudget)
            {
                CpuPercent = cpuPercent,
                MemoryLimitBytes = memoryLimit,
                AffinityMask = appliedAffinity,
                AllowedCpuCount = allowedCpuCount,
            };
            job = 0;
            return limiter;

            void SetJobInformation<T>(int informationClass, ref T information) where T : unmanaged
            {
                int size = Marshal.SizeOf<T>();
                nint buffer = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.StructureToPtr(information, buffer, false);
                    if (!SetInformationJobObject(job, informationClass, buffer, (uint)size))
                        throw new Win32Exception(Marshal.GetLastWin32Error(), $"SetInformationJobObject({informationClass}) failed");
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
        }
        catch
        {
            if (affinityChanged)
                SetProcessAffinityMask(GetCurrentProcess(), originalAffinity);
            if (job != 0)
                CloseHandle(job);
            throw;
        }
    }

    public long GetPeakJobMemoryBytes()
    {
        if (_job == 0)
            return -1;

        int size = Marshal.SizeOf<ExtendedLimitInformation>();
        nint buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (!QueryInformationJobObject(_job, JobObjectExtendedLimitInformation, buffer, (uint)size, out _))
                return -1;
            var information = Marshal.PtrToStructure<ExtendedLimitInformation>(buffer);
            return (long)information.PeakJobMemoryUsed.ToUInt64();
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public void ThrottleCpu(TimeSpan activeDuration)
    {
        _cpuBudget?.Throttle(activeDuration);
    }

    public void Print()
    {
        Console.WriteLine("=== Windows resource limits ===");
        Console.WriteLine($"CPU budget target: {(CpuPercent > 0 ? $"{CpuPercent}% of allowed affinity" : "none")}");
        if (_cpuBudget != null)
            Console.WriteLine($"CPU budget mode: benchmark-thread duty cycle {_cpuBudget.DutyCycle * 100.0:F1}% with high-resolution waits");
        Console.WriteLine($"Process memory cap: {(MemoryLimitBytes > 0 ? $"{MemoryLimitBytes / 1048576.0:F0} MiB (Job Object)" : "none")}");
        Console.WriteLine($"Affinity mask: 0x{AffinityMask.ToUInt64():X} ({AllowedCpuCount} allowed logical CPU(s))");
        Console.WriteLine("CPU duty cycling limits average compute budget; it does not reproduce a slower CPU clock or OS-enforced hard real-time behavior.");
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        if (_affinityChanged)
            SetProcessAffinityMask(GetCurrentProcess(), _originalAffinity);
        if (_job != 0)
            CloseHandle(_job);
        _cpuBudget?.Dispose();
    }

    private static int CountSetBits(ulong value)
    {
        int count = 0;
        while (value != 0)
        {
            value &= value - 1;
            count++;
        }
        return count;
    }

    private static UIntPtr GetCurrentAffinity()
    {
        if (!GetProcessAffinityMask(GetCurrentProcess(), out UIntPtr processMask, out _))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "GetProcessAffinityMask failed");
        return processMask;
    }

    internal sealed class WindowsCpuBudget : IDisposable
    {
        private readonly nint _timer;
        private bool _disposed;

        public WindowsCpuBudget(int cpuPercent, int allowedCpuCount)
        {
            DutyCycle = Math.Clamp(allowedCpuCount * cpuPercent / 100.0, 0.0, 1.0);
            if (DutyCycle < 1.0)
                _timer = CreateWaitableTimerExW(0, null, 0x2, 0x1F0003);
        }

        public double DutyCycle { get; }

        public void Throttle(TimeSpan activeDuration)
        {
            if (_disposed || DutyCycle >= 1.0)
                return;

            double targetMilliseconds = activeDuration.TotalMilliseconds / DutyCycle;
            double delayMilliseconds = targetMilliseconds - activeDuration.TotalMilliseconds;
            if (delayMilliseconds < 0.5)
                return;

            if (_timer != 0)
            {
                long dueTime = -(long)Math.Ceiling(delayMilliseconds * 10_000.0);
                if (SetWaitableTimer(_timer, ref dueTime, 0, 0, 0, false))
                {
                    if (WaitForSingleObject(_timer, uint.MaxValue) == uint.MaxValue)
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "WaitForSingleObject failed");
                    return;
                }
            }

            Thread.Sleep((int)Math.Ceiling(delayMilliseconds));
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            if (_timer != 0)
                CloseHandle(_timer);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern nint CreateWaitableTimerExW(
            nint attributes,
            string? name,
            uint flags,
            uint desiredAccess);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWaitableTimer(
            nint timer,
            ref long dueTime,
            long period,
            nint completionRoutine,
            nint arg,
            [MarshalAs(UnmanagedType.Bool)] bool resume);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(nint handle, uint milliseconds);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicLimitInformation
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimitInformation
    {
        public JobObjectBasicLimitInformation BasicLimitInformation;
        public IoCounters IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateJobObjectW(nint attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(nint job, nint process);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(nint job, int informationClass, nint information, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryInformationJobObject(nint job, int informationClass, nint information, uint length, out uint returnedLength);

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessAffinityMask(nint process, out UIntPtr processMask, out UIntPtr systemMask);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessAffinityMask(nint process, UIntPtr mask);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);
}
