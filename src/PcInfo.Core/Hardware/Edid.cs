namespace PcInfo.Core.Hardware;

/// <summary>Что удалось достать из EDID монитора. Серийник EDID (дескриптор 0xFF) не читаем.</summary>
public sealed record EdidInfo(string ManufacturerId, ushort ProductCode, string? Name, int? WidthCm, int? HeightCm,
    int? NativeWidth, int? NativeHeight, int? NativeRefreshHz, int? Year, bool ChecksumOk)
{
    /// <summary>Диагональ в дюймах по размеру в сантиметрах; нет размера (проектор, ТВ) - null.</summary>
    public double? DiagonalInches => Units.DiagonalInches(WidthCm, HeightCm);
}

/// <summary>
/// Разбор базового блока EDID (128 байт, VESA E-EDID 1.3/1.4). Любые байты на входе -
/// никогда не исключение: не EDID - null, кривые поля - null в своём поле.
/// </summary>
public static class Edid
{
    private static readonly byte[] Header = { 0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x00 };

    public static EdidInfo? Parse(byte[]? data)
    {
        if (data is null || data.Length < 128) return null;
        for (var i = 0; i < 8; i++)
            if (data[i] != Header[i]) return null;

        var sum = 0;
        for (var i = 0; i < 128; i++) sum += data[i];
        var checksumOk = (sum & 0xFF) == 0;

        var maker = ManufacturerId(data[8], data[9]);
        var product = (ushort)(data[10] | (data[11] << 8));
        int? year = data[17] is > 0 and < 0xFF ? 1990 + data[17] : null;
        if (year > DateTime.UtcNow.Year + 1) year = null;
        int? wcm = data[21] > 0 ? data[21] : null;
        int? hcm = data[22] > 0 ? data[22] : null;
        // Только ширина при нулевой высоте означает соотношение сторон, а не размер.
        if (wcm is null || hcm is null) { wcm = null; hcm = null; }

        string? name = null;
        int? nw = null, nh = null, hz = null;
        for (var d = 0; d < 4; d++)
        {
            var o = 54 + d * 18;
            var clock = data[o] | (data[o + 1] << 8);
            if (clock != 0)
            {
                if (nw is not null) continue; // первый подробный режим - родной
                var ha = data[o + 2] | ((data[o + 4] & 0xF0) << 4);
                var hb = data[o + 3] | ((data[o + 4] & 0x0F) << 8);
                var va = data[o + 5] | ((data[o + 7] & 0xF0) << 4);
                var vb = data[o + 6] | ((data[o + 7] & 0x0F) << 8);
                if (ha > 0 && va > 0)
                {
                    nw = ha;
                    nh = va;
                    var total = (double)(ha + hb) * (va + vb);
                    var rate = total > 0 ? clock * 10000.0 / total : 0;
                    hz = rate is >= 1 and <= 1000 ? (int)Math.Round(rate) : null;
                }
            }
            else if (data[o + 2] == 0 && data[o + 3] == 0xFC)
            {
                name = Text(data, o + 5);
            }
        }

        return new EdidInfo(maker, product, name, wcm, hcm, nw, nh, hz, year, checksumOk);
    }

    /// <summary>Три буквы PNP-кода производителя: по 5 бит, 1 = 'A'. Вне A-Z - '?'.</summary>
    public static string ManufacturerId(byte hi, byte lo)
    {
        var v = (hi << 8) | lo;
        char C(int x) => x is >= 1 and <= 26 ? (char)('A' + x - 1) : '?';
        return new string(new[] { C((v >> 10) & 0x1F), C((v >> 5) & 0x1F), C(v & 0x1F) });
    }

    private static string? Text(byte[] data, int start)
    {
        var chars = new List<char>();
        for (var i = start; i < start + 13 && i < data.Length; i++)
        {
            var b = data[i];
            if (b == 0x0A || b == 0) break;
            if (b is >= 0x20 and < 0x7F) chars.Add((char)b);
        }
        var s = new string(chars.ToArray()).Trim();
        return s.Length == 0 ? null : s;
    }

    /// <summary>Известные коды производителей - для подписи «Dell» вместо «DEL».</summary>
    public static string VendorName(string pnp) => pnp switch
    {
        "DEL" => "Dell",
        "SAM" or "SEC" => "Samsung",
        "GSM" => "LG",
        "AUS" => "ASUS",
        "ACR" => "Acer",
        "BNQ" => "BenQ",
        "AOC" => "AOC",
        "PHL" => "Philips",
        "HWP" or "HPN" => "HP",
        "LEN" => "Lenovo",
        "VSC" => "ViewSonic",
        "MSI" or "MSG" => "MSI",
        "GBT" => "Gigabyte",
        "SNY" => "Sony",
        "AUO" => "AU Optronics",
        "BOE" => "BOE",
        "CMN" => "Chimei Innolux",
        "LGD" => "LG Display",
        "SHP" => "Sharp",
        "IVM" => "iiyama",
        "NEC" => "NEC",
        "HSD" or "HKC" => "HKC",
        "XMI" => "Xiaomi",
        _ => pnp,
    };
}
