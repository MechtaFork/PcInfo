using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using PcInfo.Core.Bench;

namespace PcInfo.Platform;

/// <summary>
/// DPC и прерывания из журнала ядра Windows (ETW, «NT Kernel Logger»): длительность каждого отложенного вызова =
/// время события - время начала из его данных; адрес процедуры сопоставляется с драйвером (EnumDeviceDrivers).
/// Нужны права администратора. Журнал занят другой программой (например, LatencyMon) - честная пометка, чужой
/// журнал не останавливается.
/// </summary>
public sealed class EtwDpcSource : IDpcSource
{
    private const string KernelLogger = "NT Kernel Logger";
    private static readonly Guid SystemTraceControl = new("9e814aad-3204-11d2-9a82-006008a86939");
    private static readonly Guid PerfInfo = new("ce1dbfb4-137e-4da6-87b0-3f59aa102cbc");
    private const uint WnodeFlagTracedGuid = 0x00020000, RealTimeMode = 0x00000100, FlagDpc = 0x00000020, FlagInterrupt = 0x00000040;
    private const uint ProcessTraceModeRealTime = 0x00000100, ProcessTraceModeEventRecord = 0x10000000;
    private const int PropsSize = 120, NameBytes = 1024;
    private const uint ErrorAlreadyExists = 183, ErrorAccessDenied = 5;

    private readonly Func<bool> _isAdmin;

    public EtwDpcSource(Func<bool> isAdmin) => _isAdmin = isAdmin;

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void EventRecordCallback(IntPtr record);

    public DpcResult Measure(double seconds, CancellationToken ct)
    {
        if (!_isAdmin()) throw new DpcUnavailableException(DpcUnavailable.NotAdmin, "admin");
        var props = Marshal.AllocHGlobal(PropsSize + NameBytes * 2);
        var events = new ConcurrentQueue<DpcEvent>();
        ulong session = 0, trace = ulong.MaxValue;
        var started = false;
        var qpc = Stopwatch.Frequency;
        EventRecordCallback callback = rec =>
        {
            try
            {
                var provider = Marshal.PtrToStructure<Guid>(rec + 24);
                if (provider != PerfInfo) return;
                var opcode = Marshal.ReadByte(rec + 45);
                if (opcode is not (66 or 67 or 68 or 69)) return; // ThreadDPC, ISR, DPC, TimerDPC
                var len = (ushort)Marshal.ReadInt16(rec + 86);
                var data = Marshal.ReadIntPtr(rec + 96);
                if (len < 16 || data == IntPtr.Zero) return;
                var initial = Marshal.ReadInt64(data);
                var routine = (ulong)Marshal.ReadInt64(data + 8);
                var stamp = Marshal.ReadInt64(rec + 16);
                events.Enqueue(new DpcEvent(routine, (stamp - initial) * 1e6 / qpc, opcode == 67));
            }
            catch (Exception) { /* битое событие - пропустить */ }
        };
        var logfile = Marshal.AllocHGlobal(448);
        var name = Marshal.StringToHGlobalUni(KernelLogger);
        try
        {
            Fill(props);
            var r = StartTraceW(out session, KernelLogger, props);
            if (r == ErrorAlreadyExists) throw new DpcUnavailableException(DpcUnavailable.KernelLoggerBusy, "kernel logger busy");
            if (r == ErrorAccessDenied) throw new DpcUnavailableException(DpcUnavailable.NotAdmin, "access denied");
            if (r != 0) throw new DpcUnavailableException(DpcUnavailable.Failed, "StartTrace " + r);
            started = true;
            for (var i = 0; i < 448; i++) Marshal.WriteByte(logfile, i, 0);
            Marshal.WriteIntPtr(logfile, 8, name);
            Marshal.WriteInt32(logfile, 28, unchecked((int)(ProcessTraceModeRealTime | ProcessTraceModeEventRecord)));
            Marshal.WriteIntPtr(logfile, 424, Marshal.GetFunctionPointerForDelegate(callback));
            trace = OpenTraceW(logfile);
            if (trace == ulong.MaxValue) throw new DpcUnavailableException(DpcUnavailable.Failed, "OpenTrace " + Marshal.GetLastWin32Error());
            var handles = new[] { trace };
            var reader = new Thread(() => ProcessTrace(handles, 1, IntPtr.Zero, IntPtr.Zero)) { IsBackground = true, Name = "ETW DPC" };
            var sw = Stopwatch.StartNew();
            reader.Start();
            while (sw.Elapsed.TotalSeconds < seconds && !ct.IsCancellationRequested) Thread.Sleep(50);
            Stop(props);
            started = false;
            reader.Join(TimeSpan.FromSeconds(5));
            ct.ThrowIfCancellationRequested();
            return DpcStats.Aggregate(events, Drivers(), sw.Elapsed.TotalSeconds);
        }
        finally
        {
            if (started) Stop(props);
            if (trace != ulong.MaxValue) CloseTrace(trace);
            Marshal.FreeHGlobal(name);
            Marshal.FreeHGlobal(logfile);
            Marshal.FreeHGlobal(props);
            GC.KeepAlive(callback);
        }
    }

    private static void Fill(IntPtr p)
    {
        for (var i = 0; i < PropsSize + NameBytes * 2; i++) Marshal.WriteByte(p, i, 0);
        Marshal.WriteInt32(p, 0, PropsSize + NameBytes * 2);            // Wnode.BufferSize
        Marshal.StructureToPtr(SystemTraceControl, p + 24, false);       // Wnode.Guid
        Marshal.WriteInt32(p, 40, 1);                                   // Wnode.ClientContext = QPC
        Marshal.WriteInt32(p, 44, unchecked((int)WnodeFlagTracedGuid)); // Wnode.Flags
        Marshal.WriteInt32(p, 48, 64);                                  // BufferSize, КБ
        Marshal.WriteInt32(p, 64, unchecked((int)RealTimeMode));        // LogFileMode
        Marshal.WriteInt32(p, 68, 1);                                   // FlushTimer, с
        Marshal.WriteInt32(p, 72, unchecked((int)(FlagDpc | FlagInterrupt)));
        Marshal.WriteInt32(p, 116, PropsSize);                          // LoggerNameOffset
    }

    private static void Stop(IntPtr props)
    {
        Fill(props);
        ControlTraceW(0, KernelLogger, props, 1); // EVENT_TRACE_CONTROL_STOP
    }

    /// <summary>Драйверы ядра: адрес начала и имя (адреса настоящие только от администратора).</summary>
    public static IReadOnlyList<DriverImage> Drivers()
    {
        var list = new List<DriverImage>();
        try
        {
            EnumDeviceDrivers(null, 0, out var need);
            var arr = new IntPtr[need / IntPtr.Size + 16];
            if (!EnumDeviceDrivers(arr, (uint)(arr.Length * IntPtr.Size), out need)) return list;
            var n = (int)(need / IntPtr.Size);
            var sb = new StringBuilder(260);
            for (var i = 0; i < n && i < arr.Length; i++)
            {
                sb.Clear();
                if (GetDeviceDriverBaseNameW(arr[i], sb, sb.Capacity) > 0) list.Add(new DriverImage((ulong)arr[i], sb.ToString()));
            }
        }
        catch (Exception) { /* без списка - «?» */ }
        return list;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern uint StartTraceW(out ulong handle, string name, IntPtr properties);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ControlTraceW(ulong handle, string name, IntPtr properties, uint control);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ulong OpenTraceW(IntPtr logfile);

    [DllImport("advapi32.dll")]
    private static extern uint ProcessTrace(ulong[] handles, uint count, IntPtr start, IntPtr end);

    [DllImport("advapi32.dll")]
    private static extern uint CloseTrace(ulong handle);

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool EnumDeviceDrivers([Out] IntPtr[]? images, uint cb, out uint needed);

    [DllImport("psapi.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetDeviceDriverBaseNameW(IntPtr image, StringBuilder name, int size);
}
