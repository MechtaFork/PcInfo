using System.Buffers.Binary;
using System.Text;
using PcInfo.Core.ShellBags;

namespace PcInfo.Tests.Support;

/// <summary>
/// Запись куста regf из дерева в памяти - для законов разбора офлайн-кустов (свои фикстуры, без данных человека): базовый
/// блок, одна большая hbin, ячейки nk/vk/lf/списки значений/db для больших значений. Как пишет Windows, но без журнала.
/// </summary>
internal static class RegfWriter
{
    public static byte[] Write(MemNode root, bool asciiNames = true, bool useRi = false)
    {
        var cells = new MemoryStream();
        int Alloc(byte[] data)
        {
            var size = (data.Length + 4 + 7) & ~7;
            var off = (int)cells.Length;
            var buf = new byte[size];
            BinaryPrimitives.WriteInt32LittleEndian(buf, -size);
            data.CopyTo(buf, 4);
            cells.Write(buf);
            return off;
        }
        int Value(string name, object v)
        {
            byte[] data; int type;
            switch (v)
            {
                case int i: data = BitConverter.GetBytes(i); type = 4; break;
                case string s: data = Encoding.Unicode.GetBytes(s + "\0"); type = 1; break;
                default: data = (byte[])v; type = 3; break;
            }
            var nameBytes = asciiNames ? Encoding.Latin1.GetBytes(name) : Encoding.Unicode.GetBytes(name);
            var vk = new byte[20 + nameBytes.Length];
            vk[0] = (byte)'v'; vk[1] = (byte)'k';
            BinaryPrimitives.WriteUInt16LittleEndian(vk.AsSpan(2), (ushort)nameBytes.Length);
            if (data.Length <= 4)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(vk.AsSpan(4), 0x80000000u | (uint)data.Length);
                data.CopyTo(vk, 8);
            }
            else
            {
                int dataOff;
                if (data.Length > 16344)
                {
                    var segs = new List<int>();
                    for (var o = 0; o < data.Length; o += 16344) segs.Add(Alloc(data.AsSpan(o, Math.Min(16344, data.Length - o)).ToArray()));
                    var list = Alloc(segs.SelectMany(BitConverter.GetBytes).ToArray());
                    var db = new byte[8];
                    db[0] = (byte)'d'; db[1] = (byte)'b';
                    BinaryPrimitives.WriteUInt16LittleEndian(db.AsSpan(2), (ushort)segs.Count);
                    BinaryPrimitives.WriteInt32LittleEndian(db.AsSpan(4), list);
                    dataOff = Alloc(db);
                }
                else dataOff = Alloc(data);
                BinaryPrimitives.WriteUInt32LittleEndian(vk.AsSpan(4), (uint)data.Length);
                BinaryPrimitives.WriteInt32LittleEndian(vk.AsSpan(8), dataOff);
            }
            BinaryPrimitives.WriteInt32LittleEndian(vk.AsSpan(12), type);
            BinaryPrimitives.WriteUInt16LittleEndian(vk.AsSpan(16), (ushort)(asciiNames ? 1 : 0));
            nameBytes.CopyTo(vk, 20);
            return Alloc(vk);
        }
        int Key(MemNode n)
        {
            var kids = n.Children.Select(Key).ToList();
            var vals = n.Values.Select(kv => Value(kv.Key, kv.Value)).ToList();
            int subList = -1, valList = -1;
            if (kids.Count > 0)
            {
                if (useRi && kids.Count > 1)
                {
                    var half = kids.Count / 2;
                    int Li(IReadOnlyList<int> part)
                    {
                        var li = new byte[4 + part.Count * 4];
                        li[0] = (byte)'l'; li[1] = (byte)'i';
                        BinaryPrimitives.WriteUInt16LittleEndian(li.AsSpan(2), (ushort)part.Count);
                        for (var i = 0; i < part.Count; i++) BinaryPrimitives.WriteInt32LittleEndian(li.AsSpan(4 + i * 4), part[i]);
                        return Alloc(li);
                    }
                    var a = Li(kids.Take(half).ToList());
                    var b = Li(kids.Skip(half).ToList());
                    var ri = new byte[12];
                    ri[0] = (byte)'r'; ri[1] = (byte)'i';
                    BinaryPrimitives.WriteUInt16LittleEndian(ri.AsSpan(2), 2);
                    BinaryPrimitives.WriteInt32LittleEndian(ri.AsSpan(4), a);
                    BinaryPrimitives.WriteInt32LittleEndian(ri.AsSpan(8), b);
                    subList = Alloc(ri);
                }
                else
                {
                    var lf = new byte[4 + kids.Count * 8];
                    lf[0] = (byte)'l'; lf[1] = (byte)'h';
                    BinaryPrimitives.WriteUInt16LittleEndian(lf.AsSpan(2), (ushort)kids.Count);
                    for (var i = 0; i < kids.Count; i++) BinaryPrimitives.WriteInt32LittleEndian(lf.AsSpan(4 + i * 8), kids[i]);
                    subList = Alloc(lf);
                }
            }
            if (vals.Count > 0) valList = Alloc(vals.SelectMany(BitConverter.GetBytes).ToArray());
            var nameBytes = asciiNames ? Encoding.Latin1.GetBytes(n.Name) : Encoding.Unicode.GetBytes(n.Name);
            var nk = new byte[0x4C + nameBytes.Length];
            nk[0] = (byte)'n'; nk[1] = (byte)'k';
            BinaryPrimitives.WriteUInt16LittleEndian(nk.AsSpan(2), (ushort)(asciiNames ? 0x20 : 0));
            BinaryPrimitives.WriteInt64LittleEndian(nk.AsSpan(4), n.LastWriteUtc?.ToFileTimeUtc() ?? 0);
            BinaryPrimitives.WriteInt32LittleEndian(nk.AsSpan(0x14), kids.Count);
            BinaryPrimitives.WriteInt32LittleEndian(nk.AsSpan(0x1C), subList);
            BinaryPrimitives.WriteInt32LittleEndian(nk.AsSpan(0x24), vals.Count);
            BinaryPrimitives.WriteInt32LittleEndian(nk.AsSpan(0x28), valList);
            BinaryPrimitives.WriteUInt16LittleEndian(nk.AsSpan(0x48), (ushort)nameBytes.Length);
            nameBytes.CopyTo(nk, 0x4C);
            return Alloc(nk);
        }
        // hbin: заголовок 32 байта, ячейки после него (смещения - от начала hbin)
        cells.Write(new byte[32]);
        var rootOff = Key(root);
        var hbin = cells.ToArray();
        var hsize = (hbin.Length + 4095) & ~4095;
        Array.Resize(ref hbin, hsize);
        hbin[0] = (byte)'h'; hbin[1] = (byte)'b'; hbin[2] = (byte)'i'; hbin[3] = (byte)'n';
        BinaryPrimitives.WriteInt32LittleEndian(hbin.AsSpan(8), hsize);
        var file = new byte[4096 + hsize];
        file[0] = (byte)'r'; file[1] = (byte)'e'; file[2] = (byte)'g'; file[3] = (byte)'f';
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(0x24), rootOff);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(0x28), hsize);
        hbin.CopyTo(file, 4096);
        return file;
    }
}
