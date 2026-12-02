using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Vst3.Interop;

namespace Host.Manual;

internal static unsafe class PerformanceTest
{
    private static readonly (int SampleRate, int BlockSize)[] Configurations =
    [
        (48000, 64),
        (48000, 128),
        (48000, 256),
        (96000, 128),
    ];

    public static int Run(string path, int cpuPercent = 0, int memoryMiB = 0, bool singleCore = false)
    {
        path = Path.GetFullPath(path);
        if (!File.Exists(path))
        {
            Console.Error.WriteLine($"not found: {path}");
            return 2;
        }

        int iterations = ReadIntegerEnvironment("VST3SHARP_PERF_ITERATIONS", 500_000, 50_000, 5_000_000);
        int warmup = ReadIntegerEnvironment("VST3SHARP_PERF_WARMUP", 20_000, 5_000, 500_000);

        Console.WriteLine("=== Vst3Sharp audio performance ===");
        Console.WriteLine($"OS: {RuntimeInformation.OSDescription}");
        Console.WriteLine($"Runtime: {RuntimeInformation.FrameworkDescription}; architecture: {RuntimeInformation.ProcessArchitecture}");
        Console.WriteLine($"CPU: {Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "unknown"}; logical processors: {Environment.ProcessorCount}");
        Console.WriteLine($"Plugin: {path}");
        Console.WriteLine($"Warmup: {warmup:N0} blocks/configuration; measured: {iterations:N0} blocks/configuration");
        Console.WriteLine("PASS criteria/configuration:");
        Console.WriteLine("  mean <= 5% of block deadline; p99 <= 10%; p99.9 <= 25%");
        Console.WriteLine("  max is diagnostic only because this benchmark host is not a hard-real-time audio driver");
        Console.WriteLine("  host allocations <= 8 bytes/block; host GC collections = 0");
        Console.WriteLine("  private-byte growth after warmup <= 16 MiB; output finite and non-silent");
        Console.WriteLine("CPU observed = benchmark-thread busy time / wall time; scheduler preemption is counted as busy.");
        Console.WriteLine("Note: host allocation counters do not observe allocations inside the NativeAOT plugin runtime.");

        WindowsResourceLimiter? limiter = null;
        try
        {
            if (cpuPercent > 0 || memoryMiB > 0 || singleCore)
            {
                try
                {
                    limiter = WindowsResourceLimiter.Apply(cpuPercent, memoryMiB, singleCore);
                }
                catch (Exception ex) when (ex is ArgumentException or PlatformNotSupportedException or Win32Exception)
                {
                    Console.Error.WriteLine($"resource limits: {ex.Message}");
                    return 2;
                }

                limiter.Print();
                Console.WriteLine("Resource PASS criteria: observed CPU <= cap + 10% relative tolerance; peak job memory <= cap.");
            }
            else
            {
                Console.WriteLine("Resource limits: none (baseline)");
            }

            using var benchmark = new AudioBenchmark(path);
            return benchmark.Run(Configurations, warmup, iterations, limiter);
        }
        finally
        {
            limiter?.Dispose();
        }
    }

    private static int ReadIntegerEnvironment(string name, int fallback, int min, int max)
    {
        string? text = Environment.GetEnvironmentVariable(name);
        return int.TryParse(text, out int value) && value >= min && value <= max ? value : fallback;
    }

    private sealed class AudioBenchmark : IDisposable
    {
        private const int MaxBlockSize = 256;
        private const long MaxPrivateGrowth = 16L * 1024 * 1024;

        private readonly nint _library;
        private readonly Process _process = Process.GetCurrentProcess();
        private void* _factory;
        private void* _component;
        private void* _processor;
        private void* _controller;
        private NativeEventList? _events;
        private float* _inputLeft;
        private float* _inputRight;
        private float* _outputLeft;
        private float* _outputRight;
        private float** _inputChannels;
        private float** _outputChannels;
        private AudioBusBuffers* _buses;
        private ProcessData* _data;
        private bool _instrument;
        private bool _disposed;

        private delegate* unmanaged[Stdcall]<void*, ProcessSetup*, int> _setupProcessing;
        private delegate* unmanaged[Stdcall]<void*, byte, int> _setProcessing;
        private delegate* unmanaged[Stdcall]<void*, ProcessData*, int> _processBlock;
        private delegate* unmanaged[Stdcall]<void*, byte, int> _setActive;
        private delegate* unmanaged[Stdcall]<void*, uint, double, int> _setParameter;
        private delegate* unmanaged[Stdcall]<void*, int> _terminate;
        private delegate* unmanaged[Stdcall]<void*, uint> _releaseComponent;
        private delegate* unmanaged[Stdcall]<void*, uint> _releaseProcessor;
        private delegate* unmanaged[Stdcall]<void*, uint> _releaseController;
        private delegate* unmanaged[Stdcall]<void*, uint> _releaseFactory;

        public AudioBenchmark(string path)
        {
            _library = NativeLibrary.Load(path);
            try
            {
                LoadPlugin();
                AllocateBuffers();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public int Run((int SampleRate, int BlockSize)[] configurations, int warmup, int iterations, WindowsResourceLimiter? limiter)
        {
            double[] timings = new double[iterations];
            bool allPassed = true;

            foreach (var configuration in configurations)
            {
                int sampleRate = configuration.SampleRate;
                int blockSize = configuration.BlockSize;
                Prepare(sampleRate, blockSize);

                for (int i = 0; i < warmup; i++)
                    EnsureSuccess(ProcessBlock());

                _process.Refresh();
                long privateBefore = _process.PrivateMemorySize64;
                int gcBefore = CollectionCount();
                long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
                long batchStart = Stopwatch.GetTimestamp();
                int completed = 0;
                bool callsPassed = true;
                double activeMilliseconds = 0.0;
                const int cpuBudgetChunk = 8192;
                long chunkStart = batchStart;

                for (; completed < iterations; completed++)
                {
                    long callStart = Stopwatch.GetTimestamp();
                    int hr = _processBlock(_processor, _data);
                    timings[completed] = Stopwatch.GetElapsedTime(callStart).TotalMilliseconds;
                    if (hr != Result.Ok)
                    {
                        callsPassed = false;
                        completed++;
                        break;
                    }

                    if ((completed & (cpuBudgetChunk - 1)) == cpuBudgetChunk - 1)
                    {
                        TimeSpan active = Stopwatch.GetElapsedTime(chunkStart);
                        activeMilliseconds += active.TotalMilliseconds;
                        limiter?.ThrottleCpu(active);
                        chunkStart = Stopwatch.GetTimestamp();
                    }
                }

                activeMilliseconds += Stopwatch.GetElapsedTime(chunkStart).TotalMilliseconds;
                double batchMilliseconds = Stopwatch.GetElapsedTime(batchStart).TotalMilliseconds;
                double cpuPercentOneCore = activeMilliseconds / batchMilliseconds * 100.0;
                int allowedCpuCount = limiter?.AllowedCpuCount ?? Environment.ProcessorCount;
                double cpuPercentAllowed = cpuPercentOneCore / allowedCpuCount;
                long peakJobMemory = limiter?.GetPeakJobMemoryBytes() ?? -1;
                long allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
                int gcDelta = CollectionCount() - gcBefore;
                _process.Refresh();
                long privateGrowth = _process.PrivateMemorySize64 - privateBefore;
                bool outputPassed = CheckOutput(blockSize, out double peak);

                Array.Sort(timings, 0, completed);
                double timingSum = 0.0;
                for (int i = 0; i < completed; i++)
                    timingSum += timings[i];
                double mean = timingSum / completed;
                double p50 = Percentile(timings, completed, 0.50);
                double p95 = Percentile(timings, completed, 0.95);
                double p99 = Percentile(timings, completed, 0.99);
                double p999 = Percentile(timings, completed, 0.999);
                double max = timings[completed - 1];
                double deadline = blockSize * 1000.0 / sampleRate;
                double realtimeFactor = completed * blockSize / (sampleRate * batchMilliseconds / 1000.0);
                double allocatedPerBlock = allocated / (double)completed;

                bool latencyPassed = mean <= deadline * 0.05 && p99 <= deadline * 0.10 && p999 <= deadline * 0.25;
                bool allocationPassed = allocatedPerBlock <= 8.0 && gcDelta == 0;
                bool memoryPassed = privateGrowth <= MaxPrivateGrowth;
                bool resourcePassed = true;
                if (limiter != null)
                {
                    if (limiter.CpuPercent > 0)
                    {
                        double tolerance = Math.Max(3.0, limiter.CpuPercent * 0.10);
                        resourcePassed &= cpuPercentAllowed <= limiter.CpuPercent + tolerance;
                    }
                    if (limiter.MemoryLimitBytes > 0)
                        resourcePassed &= peakJobMemory >= 0 && peakJobMemory <= limiter.MemoryLimitBytes;
                }
                bool passed = callsPassed && outputPassed && latencyPassed && allocationPassed && memoryPassed && resourcePassed;
                allPassed &= passed;

                Console.WriteLine();
                Console.WriteLine($"--- {sampleRate:N0} Hz / {blockSize} samples: {(passed ? "PASS" : "FAIL")} ---");
                Console.WriteLine($"deadline={deadline:F4} ms; realtime factor={realtimeFactor:F1}x; blocks/s={completed * 1000.0 / batchMilliseconds:N0}");
                Console.WriteLine($"CPU observed (thread busy estimate): {cpuPercentOneCore:F1}% of one core; {cpuPercentAllowed:F1}% of {allowedCpuCount} allowed CPU(s)");
                Console.WriteLine($"process ms: mean={mean:F6}; p50={p50:F6}; p95={p95:F6}; p99={p99:F6}; p99.9={p999:F6}; max={max:F6}");
                Console.WriteLine($"latency limits ms: mean<={deadline * 0.05:F4}; p99<={deadline * 0.10:F4}; p99.9<={deadline * 0.25:F4} -> {(latencyPassed ? "PASS" : "FAIL")}");
                Console.WriteLine($"host allocated={allocated:N0} B ({allocatedPerBlock:F3} B/block); GC collections={gcDelta} -> {(allocationPassed ? "PASS" : "FAIL")}");
                Console.WriteLine($"private bytes growth={privateGrowth / 1048576.0:F2} MiB (limit 16.00) -> {(memoryPassed ? "PASS" : "FAIL")}");
                if (limiter != null)
                {
                    string cpuTarget = limiter.CpuPercent > 0 ? $"{limiter.CpuPercent}% + {Math.Max(3.0, limiter.CpuPercent * 0.10):F1} points" : "none";
                    string memoryTarget = limiter.MemoryLimitBytes > 0 ? $"{limiter.MemoryLimitBytes / 1048576.0:F0} MiB" : "none";
                    Console.WriteLine($"resource limits: CPU target<={cpuTarget}; peak job memory={peakJobMemory / 1048576.0:F2} MiB target<={memoryTarget} -> {(resourcePassed ? "PASS" : "FAIL")}");
                }
                Console.WriteLine($"native calls={completed:N0}; output peak={peak:F6}; finite/non-silent -> {(outputPassed ? "PASS" : "FAIL")}");
            }

            Console.WriteLine();
            Console.WriteLine($"audio performance result: {(allPassed ? "PASS" : "FAIL")}");
            return allPassed ? 0 : 1;
        }

        private void LoadPlugin()
        {
            if (NativeLibrary.TryGetExport(_library, "InitDll", out nint initDll))
                ((delegate* unmanaged[Stdcall]<byte>)initDll)();

            if (!NativeLibrary.TryGetExport(_library, "GetPluginFactory", out nint getFactory))
                throw new InvalidOperationException("GetPluginFactory is not exported");

            _factory = ((delegate* unmanaged[Stdcall]<void*>)getFactory)();
            if (_factory == null)
                throw new InvalidOperationException("GetPluginFactory returned null");

            nint* factoryVt = Vtable.Of(_factory);
            _releaseFactory = (delegate* unmanaged[Stdcall]<void*, uint>)factoryVt[2];
            var countClasses = (delegate* unmanaged[Stdcall]<void*, int>)factoryVt[4];
            var getClassInfo = (delegate* unmanaged[Stdcall]<void*, int, PClassInfo*, int>)factoryVt[5];
            var createInstance = (delegate* unmanaged[Stdcall]<void*, Guid*, Guid*, void**, int>)factoryVt[6];

            PClassInfo classInfo = default;
            if (countClasses(_factory) < 1 || getClassInfo(_factory, 0, &classInfo) != Result.Ok)
                throw new InvalidOperationException("factory exposes no usable class");

            Guid classId = classInfo.Cid;
            Guid componentIid = IIds.IComponent;
            void* component = null;
            if (createInstance(_factory, &classId, &componentIid, &component) != Result.Ok || component == null)
                throw new InvalidOperationException("createInstance failed");
            _component = component;

            nint* componentVt = Vtable.Of(_component);
            var queryInterface = (delegate* unmanaged[Stdcall]<void*, Guid*, void**, int>)componentVt[0];
            _releaseComponent = (delegate* unmanaged[Stdcall]<void*, uint>)componentVt[2];
            var initialize = (delegate* unmanaged[Stdcall]<void*, void*, int>)componentVt[3];
            _terminate = (delegate* unmanaged[Stdcall]<void*, int>)componentVt[4];
            var getBusCount = (delegate* unmanaged[Stdcall]<void*, int, int, int>)componentVt[7];
            _setActive = (delegate* unmanaged[Stdcall]<void*, byte, int>)componentVt[11];
            if (initialize(_component, null) != Result.Ok)
                throw new InvalidOperationException("initialize failed");

            Guid processorIid = IIds.IAudioProcessor;
            Guid controllerIid = IIds.IEditController;
            void* processor = null;
            void* controller = null;
            if (queryInterface(_component, &processorIid, &processor) != Result.Ok || processor == null ||
                queryInterface(_component, &controllerIid, &controller) != Result.Ok || controller == null)
                throw new InvalidOperationException("processor/controller missing");
            _processor = processor;
            _controller = controller;

            nint* processorVt = Vtable.Of(_processor);
            _releaseProcessor = (delegate* unmanaged[Stdcall]<void*, uint>)processorVt[2];
            _setupProcessing = (delegate* unmanaged[Stdcall]<void*, ProcessSetup*, int>)processorVt[7];
            _setProcessing = (delegate* unmanaged[Stdcall]<void*, byte, int>)processorVt[8];
            _processBlock = (delegate* unmanaged[Stdcall]<void*, ProcessData*, int>)processorVt[9];

            nint* controllerVt = Vtable.Of(_controller);
            _releaseController = (delegate* unmanaged[Stdcall]<void*, uint>)controllerVt[2];
            var getParameterCount = (delegate* unmanaged[Stdcall]<void*, int>)controllerVt[8];
            _setParameter = (delegate* unmanaged[Stdcall]<void*, uint, double, int>)controllerVt[15];

            _instrument = getBusCount(_component, MediaTypes.Audio, BusDirections.Input) == 0;
            if (getParameterCount(_controller) > 0)
                EnsureSuccess(_setParameter(_controller, 0, 0.5));

            Console.WriteLine($"class=\"{classInfo.GetName()}\"; kind={(_instrument ? "instrument" : "effect")}");
        }

        private void AllocateBuffers()
        {
            nuint samples = (nuint)MaxBlockSize;
            _inputLeft = (float*)NativeMemory.Alloc(samples, (nuint)sizeof(float));
            _inputRight = (float*)NativeMemory.Alloc(samples, (nuint)sizeof(float));
            _outputLeft = (float*)NativeMemory.Alloc(samples, (nuint)sizeof(float));
            _outputRight = (float*)NativeMemory.Alloc(samples, (nuint)sizeof(float));
            _inputChannels = (float**)NativeMemory.Alloc(2, (nuint)sizeof(float*));
            _outputChannels = (float**)NativeMemory.Alloc(2, (nuint)sizeof(float*));
            _buses = (AudioBusBuffers*)NativeMemory.Alloc(2, (nuint)sizeof(AudioBusBuffers));

            for (int i = 0; i < MaxBlockSize; i++)
            {
                _inputLeft[i] = 0.25f;
                _inputRight[i] = 0.25f;
            }

            _inputChannels[0] = _inputLeft;
            _inputChannels[1] = _inputRight;
            _outputChannels[0] = _outputLeft;
            _outputChannels[1] = _outputRight;
            _buses[0] = new AudioBusBuffers
            {
                NumChannels = 2,
                ChannelBuffers32 = _inputChannels,
            };

            _buses[1] = new AudioBusBuffers
            {
                NumChannels = 2,
                ChannelBuffers32 = _outputChannels,
            };

            _data = (ProcessData*)NativeMemory.Alloc(1, (nuint)sizeof(ProcessData));
            *_data = new ProcessData
            {
                ProcessMode = ProcessModes.Realtime,
                SymbolicSampleSize = SampleSizes.Sample32,
                NumSamples = 128,
                NumInputs = _instrument ? 0 : 1,
                NumOutputs = 1,
                Inputs = _instrument ? null : _buses,
                Outputs = &_buses[1],
                InputEvents = _instrument ? CreateNoteList().Pointer : null,
            };
        }

        private NativeEventList CreateNoteList()
        {
            var events = NativeEventList.Create();
            Event noteOn = default;
            noteOn.Type = EventTypes.NoteOn;
            noteOn.NoteOn.Channel = 0;
            noteOn.NoteOn.Pitch = 69;
            noteOn.NoteOn.Velocity = 0.8f;
            noteOn.NoteOn.NoteId = -1;
            events.Add(noteOn);
            _events = events;
            return events;
        }

        private void Prepare(int sampleRate, int blockSize)
        {
            ProcessSetup setup = new()
            {
                ProcessMode = ProcessModes.Realtime,
                SymbolicSampleSize = SampleSizes.Sample32,
                MaxSamplesPerBlock = blockSize,
                SampleRate = sampleRate,
            };
            EnsureSuccess(_setupProcessing(_processor, &setup));
            EnsureSuccess(_setActive(_component, 0));
            EnsureSuccess(_setActive(_component, 1));
            EnsureSuccess(_setProcessing(_processor, 1));
            _data->NumSamples = blockSize;

            if (_instrument)
            {
                EnsureSuccess(ProcessBlock());
                _events!.Clear();
            }
        }

        private int ProcessBlock()
        {
            int hr = _processBlock(_processor, _data);
            if (hr != Result.Ok)
                throw new InvalidOperationException($"process returned 0x{hr:X8}");
            return hr;
        }

        private bool CheckOutput(int blockSize, out double peak)
        {
            peak = 0.0;
            for (int i = 0; i < blockSize; i++)
            {
                if (!float.IsFinite(_outputLeft[i]) || !float.IsFinite(_outputRight[i]))
                    return false;
                peak = Math.Max(peak, Math.Abs(_outputLeft[i]));
                peak = Math.Max(peak, Math.Abs(_outputRight[i]));
            }

            return peak > 0.00001;
        }

        private static int CollectionCount() => GC.CollectionCount(0) + GC.CollectionCount(1) + GC.CollectionCount(2);

        private static double Percentile(double[] sorted, int count, double percentile)
        {
            int index = Math.Clamp((int)Math.Ceiling(count * percentile) - 1, 0, count - 1);
            return sorted[index];
        }

        private static void EnsureSuccess(int hr)
        {
            if (hr != Result.Ok)
                throw new InvalidOperationException($"native call returned 0x{hr:X8}");
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;

            if (_processor != null)
                _setProcessing(_processor, 0);
            if (_component != null)
            {
                if (_controller != null)
                    _releaseController(_controller);
                if (_processor != null)
                    _releaseProcessor(_processor);
                if (_factory != null)
                    _terminate(_component);
                _releaseComponent(_component);
            }
            if (_factory != null)
                _releaseFactory(_factory);

            _events?.Release();
            NativeMemory.Free(_buses);
            NativeMemory.Free(_data);
            NativeMemory.Free(_inputChannels);
            NativeMemory.Free(_outputChannels);
            NativeMemory.Free(_inputLeft);
            NativeMemory.Free(_inputRight);
            NativeMemory.Free(_outputLeft);
            NativeMemory.Free(_outputRight);

            if (NativeLibrary.TryGetExport(_library, "ExitDll", out nint exitDll))
                ((delegate* unmanaged[Stdcall]<byte>)exitDll)();
            NativeLibrary.Free(_library);
        }
    }
}
