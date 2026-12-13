using System.Globalization;
using System.Management;
using System.Text.RegularExpressions;
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

public sealed class WebViewProcessLoopback : IDisposable
{
    private const string VirtualDevice = @"VAD\Process_Loopback";
    private const uint StreamFlags = 0x00020000 | 0x00040000 | 0x80000000;
    private const uint SilentFlag = 2;

    [StructLayout(LayoutKind.Sequential)]
    internal struct ActivationParameters
    {
        public int ActivationType;
        public uint ProcessId;
        public int LoopbackMode;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Blob
    {
        public int Size;
        public IntPtr Pointer;
    }

    [StructLayout(LayoutKind.Explicit)]
    internal struct PropVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public Blob Value;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    internal struct WaveFormat
    {
        public ushort Tag, Channels;
        public uint SamplesPerSecond, BytesPerSecond;
        public ushort BlockAlignment, BitsPerSample, ExtraSize;
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, uint flags, long bufferDuration, long periodicity,
            ref WaveFormat format, IntPtr sessionGuid);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint padding);
        [PreserveSig] int IsFormatSupported(int shareMode, ref WaveFormat format, out IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr handle);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags,
            out ulong devicePosition, out ulong qpcPosition);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }

    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IActivationOperation
    {
        [PreserveSig] int GetActivateResult(out int result, [MarshalAs(UnmanagedType.IUnknown)] out object activated);
    }

    [ComVisible(true), Guid("41D949AB-9862-444A-80F6-C261334DA5EB")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IActivationCompletion
    {
        [PreserveSig] int ActivateCompleted(IActivationOperation operation);
    }

    [ComVisible(true), Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAgileObject { }

    internal const int SampleRate = 44100;
    internal const int Channels = 2;
    internal const int BytesPerFrame = 4;

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class Completion : IActivationCompletion, IAgileObject
    {
        private readonly ManualResetEvent completed = new ManualResetEvent(false);
        private readonly object gate = new object();
        private IntPtr parameters;
        private object resultObject;
        private int resultCode;
        private bool abandoned;

        internal Completion(IntPtr buffer) { parameters = buffer; }

        public int ActivateCompleted(IActivationOperation operation)
        {
            object activated = null;
            int result;
            try
            {
                int call = operation.GetActivateResult(out result, out activated);
                if (call < 0) result = call;
            }
            catch (Exception error) { result = Marshal.GetHRForException(error); }
            finally { FreeParameters(); }

            lock (gate)
            {
                if (abandoned) Release(activated);
                else
                {
                    resultCode = result;
                    resultObject = activated;
                    completed.Set();
                }
            }
            return 0;
        }

        internal IAudioClient TakeResult()
        {
            bool ready = completed.WaitOne(3500);
            lock (gate)
            {
                abandoned = true;
                completed.Dispose();
                if (!ready || resultCode < 0)
                {
                    Release(resultObject);
                    if (!ready) throw new TimeoutException("WASAPI activation timed out.");
                    Check(resultCode);
                }
                return (IAudioClient)resultObject;
            }
        }

        internal void OnSynchronousFailure()
        {
            lock (gate)
            {
                abandoned = true;
                completed.Dispose();
            }
            FreeParameters();
        }

        private void FreeParameters()
        {
            IntPtr value = Interlocked.Exchange(ref parameters, IntPtr.Zero);
            if (value != IntPtr.Zero) Marshal.FreeHGlobal(value);
        }
    }

    [DllImport("Mmdevapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int ActivateAudioInterfaceAsync(string path, ref Guid iid, ref PropVariant activation,
        IActivationCompletion callback, out IActivationOperation operation);

    private sealed class ProcessLifetime : WaitHandle
    {
        private const uint Synchronize = 0x00100000;
        private const uint QueryLimitedInformation = 0x00001000;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern SafeWaitHandle OpenProcess(uint access, bool inheritHandle, uint processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetProcessTimes(SafeWaitHandle process, out long creation,
            out long exit, out long kernel, out long user);

        internal uint Id { get; private set; }
        internal long CreatedAt { get; private set; }

        private ProcessLifetime(uint id, long createdAt, SafeWaitHandle handle)
        {
            Id = id;
            CreatedAt = createdAt;
            SafeWaitHandle = handle;
        }

        internal static ProcessLifetime TryOpen(uint id)
        {
            var handle = OpenProcess(Synchronize | QueryLimitedInformation, false, id);
            long creation, exit, kernel, user;
            if (!handle.IsInvalid && GetProcessTimes(handle, out creation, out exit, out kernel, out user))
                return new ProcessLifetime(id, creation, handle);
            handle.Dispose();
            return null;
        }

        internal bool HasExited { get { return WaitOne(0); } }

        internal bool MatchesCreation(string wmiCreation)
        {
            if (String.IsNullOrEmpty(wmiCreation)) return false;
            long expected = ManagementDateTimeConverter.ToDateTime(wmiCreation).ToUniversalTime().ToFileTimeUtc();
            // WMI reports microseconds. GetProcessTimes keeps the final 100 ns digit.
            return CreatedAt >= expected && CreatedAt - expected < 10 && !HasExited;
        }
    }

    private static readonly Regex AudioServiceArgument = new Regex(
        @"(?:^|\s)""?--utility-sub-type=audio\.mojom\.AudioService""?(?=\s|$)",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private readonly Func<int> browserPid;
    private readonly Action<long, byte[], int> onPcm;
    private readonly int ownerPid;
    private readonly object gate = new object();
    private readonly AutoResetEvent changed = new AutoResetEvent(false);
    private Thread worker;
    private long generation;
    private bool enabled, disposed;

    public WebViewProcessLoopback(Func<int> browserPid, Action<long, byte[], int> onPcm)
    {
        if (browserPid == null) throw new ArgumentNullException("browserPid");
        if (onPcm == null) throw new ArgumentNullException("onPcm");
        this.browserPid = browserPid;
        this.onPcm = onPcm;
        using (var owner = Process.GetCurrentProcess()) ownerPid = owner.Id;
    }

    public void Start(long generation)
    {
        lock (gate)
        {
            if (disposed) throw new ObjectDisposedException("WebViewProcessLoopback");
            if (enabled && this.generation == generation) return;
            this.generation = generation;
            enabled = true;
            if (worker == null)
            {
                worker = new Thread(Run) { IsBackground = true, Name = "SunoMini WebView2 audio capture" };
                worker.SetApartmentState(ApartmentState.MTA);
                worker.Start();
            }
            changed.Set();
        }
    }

    public void Stop()
    {
        lock (gate)
        {
            if (disposed || !enabled) return;
            enabled = false;
            changed.Set();
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            enabled = false;
            if (worker == null) changed.Dispose();
            else changed.Set();
        }
    }

    private bool IsCurrent(long captureGeneration)
    {
        lock (gate) return enabled && !disposed && generation == captureGeneration;
    }

    private void Run()
    {
        try
        {
            while (true)
            {
                long captureGeneration;
                bool shouldCapture;
                lock (gate)
                {
                    if (disposed) return;
                    captureGeneration = generation;
                    shouldCapture = enabled;
                }

                if (!shouldCapture)
                {
                    changed.WaitOne();
                    continue;
                }

                try
                {
                    int browser = browserPid();
                    if (browser > 0 && browser != ownerPid)
                    {
                        using (var browserProcess = ProcessLifetime.TryOpen((uint)browser))
                        using (var audioProcess = browserProcess == null ? null : FindAudioService(browserProcess))
                        {
                            if (audioProcess != null && IsCaptureCurrent(captureGeneration, browserProcess, audioProcess))
                                Capture(captureGeneration, browserProcess, audioProcess);
                        }
                    }
                }
                // A WebView restart or activation failure releases the old client.
                // No other process can become a fallback for the missing service.
                catch (Exception error)
                {
                    if (error is OutOfMemoryException || error is StackOverflowException ||
                        error is AccessViolationException || error is ThreadAbortException) throw;
                }
                if (IsCurrent(captureGeneration)) changed.WaitOne(500);
            }
        }
        finally
        {
            lock (gate) changed.Dispose();
        }
    }

    private ProcessLifetime FindAudioService(ProcessLifetime browser)
    {
        string id = browser.Id.ToString(CultureInfo.InvariantCulture);
        string query = "SELECT ProcessId, ParentProcessId, CommandLine, CreationDate FROM Win32_Process " +
            "WHERE Name = 'msedgewebview2.exe' AND (ProcessId = " + id + " OR ParentProcessId = " + id + ")";
        var options = new EnumerationOptions { ReturnImmediately = true, Timeout = TimeSpan.FromSeconds(2) };
        bool owned = false;
        uint audioService = 0;
        string audioCreation = null;
        using (var searcher = new ManagementObjectSearcher(new ManagementScope(), new ObjectQuery(query), options))
        using (var rows = searcher.Get())
        {
            foreach (ManagementObject row in rows)
            {
                using (row)
                {
                    uint pid = Convert.ToUInt32(row["ProcessId"], CultureInfo.InvariantCulture);
                    uint parent = Convert.ToUInt32(row["ParentProcessId"], CultureInfo.InvariantCulture);
                    if (pid == browser.Id)
                    {
                        owned = parent == (uint)ownerPid && browser.MatchesCreation(row["CreationDate"] as string);
                        continue;
                    }
                    if (parent != browser.Id || !AudioServiceArgument.IsMatch(row["CommandLine"] as string ?? ""))
                        continue;
                    if (audioService != 0) return null;
                    audioService = pid;
                    audioCreation = row["CreationDate"] as string;
                }
            }
        }
        if (!owned || audioService == 0 || browser.HasExited) return null;
        var process = ProcessLifetime.TryOpen(audioService);
        if (process == null) return null;
        try
        {
            if (process.CreatedAt < browser.CreatedAt || !process.MatchesCreation(audioCreation) || browser.HasExited)
                return null;
            var matched = process;
            process = null;
            return matched;
        }
        finally
        {
            if (process != null) process.Dispose();
        }
    }

    private static void Check(int result)
    {
        if (result < 0) Marshal.ThrowExceptionForHR(result);
    }

    private static void Release(object value)
    {
        if (value != null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
    }

    private static IAudioClient Open(uint service)
    {
        var target = new ActivationParameters { ActivationType = 1, ProcessId = service, LoopbackMode = 0 };
        int size = Marshal.SizeOf(typeof(ActivationParameters));
        IntPtr buffer = Marshal.AllocHGlobal(size);
        var completion = new Completion(buffer);
        IActivationOperation operation = null;
        bool callbackPending = false;
        try
        {
            Marshal.StructureToPtr(target, buffer, false);
            var parameter = new PropVariant { Type = 65, Value = new Blob { Size = size, Pointer = buffer } };
            Guid iid = typeof(IAudioClient).GUID;
            Check(ActivateAudioInterfaceAsync(VirtualDevice, ref iid, ref parameter, completion, out operation));
            callbackPending = true;
            return completion.TakeResult();
        }
        finally
        {
            if (!callbackPending) completion.OnSynchronousFailure();
            Release(operation);
            GC.KeepAlive(completion);
        }
    }

    private bool IsCaptureCurrent(long captureGeneration, ProcessLifetime browser, ProcessLifetime service)
    {
        return IsCurrent(captureGeneration) && browserPid() == (int)browser.Id &&
            !browser.HasExited && !service.HasExited;
    }

    private void Capture(long captureGeneration, ProcessLifetime browser, ProcessLifetime service)
    {
        IAudioClient client = null;
        object raw = null;
        try
        {
            client = Open(service.Id);
            if (!IsCaptureCurrent(captureGeneration, browser, service)) return;
            var pcm = new WaveFormat { Tag = 1, Channels = Channels, SamplesPerSecond = SampleRate,
                BytesPerSecond = SampleRate * BytesPerFrame, BlockAlignment = BytesPerFrame, BitsPerSample = 16 };
            Check(client.Initialize(0, StreamFlags, 0, 0, ref pcm, IntPtr.Zero));
            Guid captureIid = typeof(IAudioCaptureClient).GUID;
            Check(client.GetService(ref captureIid, out raw));
            var capture = (IAudioCaptureClient)raw;
            using (var ready = new AutoResetEvent(false))
            {
                Check(client.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle()));
                if (!IsCaptureCurrent(captureGeneration, browser, service)) return;
                Check(client.Start());
                try
                {
                    // Process-object handles signal on exit and keep their original
                    // identity if the numeric PID would otherwise be reassigned.
                    var wait = new WaitHandle[] { changed, browser, service, ready };
                    byte[] packet = new byte[4096 * BytesPerFrame];
                    while (IsCaptureCurrent(captureGeneration, browser, service))
                    {
                        int signal = WaitHandle.WaitAny(wait, 150);
                        if (signal == 1 || signal == 2) break;
                        ReadPackets(capture, captureGeneration, browser, service, ref packet);
                    }
                }
                finally { client.Stop(); }
            }
        }
        finally
        {
            Release(raw);
            Release(client);
        }
    }

    private void ReadPackets(IAudioCaptureClient capture, long captureGeneration,
        ProcessLifetime browser, ProcessLifetime service, ref byte[] packet)
    {
        while (IsCaptureCurrent(captureGeneration, browser, service))
        {
            uint pending;
            Check(capture.GetNextPacketSize(out pending));
            if (pending == 0) return;

            IntPtr data;
            uint frames, flags;
            ulong devicePosition, capturePosition;
            Check(capture.GetBuffer(out data, out frames, out flags, out devicePosition, out capturePosition));
            int size;
            try
            {
                if (frames == 0) return;
                if (frames > SampleRate) throw new InvalidOperationException("Unexpected WASAPI packet size.");
                size = checked((int)frames * BytesPerFrame);
                if (packet.Length < size) packet = new byte[size];
                if (data == IntPtr.Zero || (flags & SilentFlag) != 0) Array.Clear(packet, 0, size);
                else Marshal.Copy(data, packet, 0, size);
            }
            finally { Check(capture.ReleaseBuffer(frames)); }

            // The host must consume or copy this reusable array synchronously.
            if (IsCaptureCurrent(captureGeneration, browser, service)) onPcm(captureGeneration, packet, size);
        }
    }
}
