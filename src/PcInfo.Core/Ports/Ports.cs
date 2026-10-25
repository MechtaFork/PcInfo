using System.Buffers.Binary;
using System.Net;

namespace PcInfo.Core.Ports;

public enum PortProto { Tcp, Tcp6, Udp, Udp6 }

/// <summary>Состояния TCP так, как их нумерует MIB_TCP_STATE.</summary>
public enum TcpState
{
    Unknown = 0, Closed = 1, Listen = 2, SynSent = 3, SynReceived = 4, Established = 5, FinWait1 = 6, FinWait2 = 7,
    CloseWait = 8, Closing = 9, LastAck = 10, TimeWait = 11, DeleteTcb = 12,
}

public sealed record PortEntry(PortProto Proto, string LocalAddress, int LocalPort, string? RemoteAddress, int? RemotePort,
    TcpState? State, int Pid);

/// <summary>Сырые таблицы IP Helper (GetExtendedTcpTable / GetExtendedUdpTable).</summary>
public interface IPortSource
{
    byte[]? TcpTable(bool ipv6, bool listenersOnly);
    byte[]? UdpTable(bool ipv6);
}

/// <summary>Программа по PID. Процесс мог завершиться между запросами - тогда null.</summary>
public sealed record ProcessInfo(string Name, string? Path);

public interface IProcessInfoSource
{
    ProcessInfo? Get(int pid);
}

/// <summary>
/// Разбор таблиц IP Helper. Буфер может прийти обрезанным или мусорным: число строк
/// ограничивается тем, что реально помещается, исключений нет (закон PortTableLaws).
/// Порт хранится в сетевом порядке байт в младших двух байтах DWORD.
/// </summary>
public static class IpTables
{
    public const int Tcp4Row = 24, Tcp6Row = 56, Udp4Row = 12, Udp6Row = 28;

    public static int Port(ReadOnlySpan<byte> dword) => (dword[0] << 8) | dword[1];

    private static int Rows(ReadOnlySpan<byte> buf, int rowSize)
    {
        if (buf.Length < 4) return 0;
        var declared = BinaryPrimitives.ReadUInt32LittleEndian(buf);
        var fits = (buf.Length - 4) / rowSize;
        return (int)Math.Min(declared, (uint)fits);
    }

    private static string V4(ReadOnlySpan<byte> b) => new IPAddress(b[..4].ToArray()).ToString();

    private static string V6(ReadOnlySpan<byte> b) => new IPAddress(b[..16].ToArray()).ToString();

    private static TcpState State(uint s) => s is >= 1 and <= 12 ? (TcpState)s : TcpState.Unknown;

    private static int Pid(uint p) => p > int.MaxValue ? -1 : (int)p;

    public static List<PortEntry> ParseTcp4(byte[]? data)
    {
        var list = new List<PortEntry>();
        if (data is null) return list;
        var buf = data.AsSpan();
        var n = Rows(buf, Tcp4Row);
        for (var i = 0; i < n; i++)
        {
            var r = buf.Slice(4 + i * Tcp4Row, Tcp4Row);
            var state = State(BinaryPrimitives.ReadUInt32LittleEndian(r));
            var remote = state == TcpState.Listen ? null : V4(r[12..]);
            list.Add(new PortEntry(PortProto.Tcp, V4(r[4..]), Port(r[8..]), remote, state == TcpState.Listen ? null : Port(r[16..]),
                state, Pid(BinaryPrimitives.ReadUInt32LittleEndian(r[20..]))));
        }
        return list;
    }

    public static List<PortEntry> ParseTcp6(byte[]? data)
    {
        var list = new List<PortEntry>();
        if (data is null) return list;
        var buf = data.AsSpan();
        var n = Rows(buf, Tcp6Row);
        for (var i = 0; i < n; i++)
        {
            var r = buf.Slice(4 + i * Tcp6Row, Tcp6Row);
            var state = State(BinaryPrimitives.ReadUInt32LittleEndian(r[48..]));
            list.Add(new PortEntry(PortProto.Tcp6, V6(r), Port(r[20..]), state == TcpState.Listen ? null : V6(r[24..]),
                state == TcpState.Listen ? null : Port(r[44..]), state, Pid(BinaryPrimitives.ReadUInt32LittleEndian(r[52..]))));
        }
        return list;
    }

    public static List<PortEntry> ParseUdp4(byte[]? data)
    {
        var list = new List<PortEntry>();
        if (data is null) return list;
        var buf = data.AsSpan();
        var n = Rows(buf, Udp4Row);
        for (var i = 0; i < n; i++)
        {
            var r = buf.Slice(4 + i * Udp4Row, Udp4Row);
            list.Add(new PortEntry(PortProto.Udp, V4(r), Port(r[4..]), null, null, null, Pid(BinaryPrimitives.ReadUInt32LittleEndian(r[8..]))));
        }
        return list;
    }

    public static List<PortEntry> ParseUdp6(byte[]? data)
    {
        var list = new List<PortEntry>();
        if (data is null) return list;
        var buf = data.AsSpan();
        var n = Rows(buf, Udp6Row);
        for (var i = 0; i < n; i++)
        {
            var r = buf.Slice(4 + i * Udp6Row, Udp6Row);
            list.Add(new PortEntry(PortProto.Udp6, V6(r), Port(r[20..]), null, null, null, Pid(BinaryPrimitives.ReadUInt32LittleEndian(r[24..]))));
        }
        return list;
    }
}

/// <summary>Строка таблицы портов для окна: запись + программа.</summary>
public sealed record PortRow(PortEntry Entry, string Program, string? Path, bool Gone)
{
    public string ProtoText => Entry.Proto switch
    {
        PortProto.Tcp => "TCP",
        PortProto.Tcp6 => "TCPv6",
        PortProto.Udp => "UDP",
        _ => "UDPv6",
    };

    public string Local => Entry.Proto is PortProto.Tcp6 or PortProto.Udp6 ? $"[{Entry.LocalAddress}]:{Entry.LocalPort}" : $"{Entry.LocalAddress}:{Entry.LocalPort}";

    public string Remote => Entry.RemoteAddress is null ? "" :
        Entry.Proto == PortProto.Tcp6 ? $"[{Entry.RemoteAddress}]:{Entry.RemotePort}" : $"{Entry.RemoteAddress}:{Entry.RemotePort}";
}

/// <summary>Сборка таблиц портов: слушающие (по умолчанию) и подключения (по кнопке).</summary>
public static class PortList
{
    public static IReadOnlyList<PortRow> Listening(IPortSource ports, IProcessInfoSource processes, Lang lang)
    {
        var entries = new List<PortEntry>();
        entries.AddRange(Safe(() => IpTables.ParseTcp4(ports.TcpTable(false, true))));
        entries.AddRange(Safe(() => IpTables.ParseTcp6(ports.TcpTable(true, true))));
        entries.AddRange(Safe(() => IpTables.ParseUdp4(ports.UdpTable(false))));
        entries.AddRange(Safe(() => IpTables.ParseUdp6(ports.UdpTable(true))));
        // Слушающие TCP - только LISTEN; UDP «слушает» всегда.
        entries = entries.Where(e => e.State is null or TcpState.Listen).ToList();
        return Decorate(entries, processes, lang);
    }

    public static IReadOnlyList<PortRow> Connections(IPortSource ports, IProcessInfoSource processes, Lang lang)
    {
        var entries = new List<PortEntry>();
        entries.AddRange(Safe(() => IpTables.ParseTcp4(ports.TcpTable(false, false))));
        entries.AddRange(Safe(() => IpTables.ParseTcp6(ports.TcpTable(true, false))));
        entries = entries.Where(e => e.State is not null and not TcpState.Listen).ToList();
        return Decorate(entries, processes, lang);
    }

    private static List<PortEntry> Safe(Func<List<PortEntry>> f)
    {
        try { return f(); }
        catch { return new List<PortEntry>(); }
    }

    private static IReadOnlyList<PortRow> Decorate(List<PortEntry> entries, IProcessInfoSource processes, Lang lang)
    {
        var cache = new Dictionary<int, ProcessInfo?>();
        var rows = new List<PortRow>();
        foreach (var e in entries)
        {
            if (!cache.TryGetValue(e.Pid, out var info))
            {
                try { info = e.Pid switch { 0 => new ProcessInfo("System Idle", null), 4 => new ProcessInfo("System", null), _ => processes.Get(e.Pid) }; }
                catch { info = null; }
                cache[e.Pid] = info;
            }
            rows.Add(info is null
                ? new PortRow(e, Strings.T("Ports.Gone", lang), null, true)
                : new PortRow(e, info.Name, info.Path, false));
        }
        return rows.OrderBy(r => r.Entry.Proto is PortProto.Udp or PortProto.Udp6 ? 1 : 0)
            .ThenBy(r => r.Entry.LocalPort).ThenBy(r => r.Entry.Proto).ThenBy(r => r.Entry.LocalAddress, StringComparer.Ordinal)
            .ThenBy(r => r.Entry.RemotePort ?? 0).ToList();
    }

    /// <summary>Фильтр по подстроке: порт, адрес, программа, путь. Пустой - всё.</summary>
    public static IEnumerable<PortRow> Filter(IEnumerable<PortRow> rows, string? text)
    {
        var t = text?.Trim();
        if (string.IsNullOrEmpty(t)) return rows;
        return rows.Where(r =>
            r.Local.Contains(t, StringComparison.OrdinalIgnoreCase) ||
            r.Remote.Contains(t, StringComparison.OrdinalIgnoreCase) ||
            r.Program.Contains(t, StringComparison.OrdinalIgnoreCase) ||
            (r.Path?.Contains(t, StringComparison.OrdinalIgnoreCase) ?? false) ||
            r.ProtoText.Contains(t, StringComparison.OrdinalIgnoreCase) ||
            r.Entry.Pid.ToString(System.Globalization.CultureInfo.InvariantCulture) == t);
    }
}
