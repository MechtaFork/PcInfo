using System.Diagnostics;
using System.Numerics;

namespace PcInfo.Core.Gpu;

/// <summary>Шар сцены трассировки: центр, радиус, материал (0 матовый, 1 металл, 2 стекло, 3 свет), цвет, шероховатость.</summary>
public readonly record struct RaySphere(Vector3 Center, float Radius, int Material, Vector3 Color, float Fuzz);

/// <summary>Заказ трассировки: размер картинки, срок, предел сэмплов на пиксель.</summary>
public sealed record RayRequest(int Width, int Height, double Seconds, int MaxSamplesPerPixel = 4096);

/// <summary>Картинка по ходу: BGRA 8 бит (ширина × высота × 4), сколько сэмплов на пиксель уже набрано.</summary>
public sealed record RayImage(int Width, int Height, byte[] Bgra, int SamplesPerPixel);

/// <summary>Итог: всего сэмплов (путей луча с отскоками), секунд, сэмплов на пиксель, средняя яркость картинки (законы).</summary>
public sealed record RayResult(long Samples, double Seconds, int SamplesPerPixel, double MeanLuminance)
{
    /// <summary>Миллионов сэмплов в секунду - балл трассировки.</summary>
    public double MSamplesPerSecond => Seconds > 0 ? Samples / Seconds / 1e6 : 0;
}

/// <summary>
/// Трассировка лучей «как Blender» (этап 10, Алексей 30.10): сцена со светом, отражениями и стеклом, картинка
/// проявляется по ходу; процессор - все ядра (как Cinebench), видеокарта - тот же алгоритм в вычислительном шейдере.
/// Один и тот же генератор случайных чисел (PCG) и та же сцена на обоих: средняя яркость сходится (закон).
/// </summary>
public static class RayTracer
{
    public const int MaxBounces = 6;

    /// <summary>Сцена: пол в клетку (плоскость y = 0), стеклянный, зеркальный и матовые шары, светящийся шар и небо.</summary>
    public static readonly RaySphere[] Scene =
    {
        new(new(0, 1, 0), 1, 2, new(1, 1, 1), 0),               // стекло
        new(new(-2.2f, 1, -0.6f), 1, 1, new(0.9f, 0.8f, 0.6f), 0.02f), // золотистый металл
        new(new(2.2f, 1, -0.4f), 1, 0, new(0.75f, 0.2f, 0.18f), 0),    // красный матовый
        new(new(0.9f, 0.4f, 1.8f), 0.4f, 0, new(0.2f, 0.45f, 0.85f), 0), // синий
        new(new(-1.0f, 0.35f, 2.0f), 0.35f, 1, new(0.95f, 0.95f, 0.95f), 0.25f), // матовое серебро
        new(new(1.6f, 0.3f, 2.4f), 0.3f, 0, new(0.3f, 0.75f, 0.35f), 0), // зелёный
        new(new(0, 6.5f, 2.0f), 1.6f, 3, new(9, 8.2f, 7), 0),   // лампа
    };

    public static readonly Vector3 CamPos = new(0, 2.0f, 7.5f), CamTarget = new(0, 0.8f, 0);
    public const float Fov = 40;

    // ---------- генератор (тот же в шейдере) ----------
    public static uint Pcg(uint v)
    {
        var state = unchecked(v * 747796405u + 2891336453u);
        var word = unchecked(((state >> (int)((state >> 28) + 4u)) ^ state) * 277803737u);
        return (word >> 22) ^ word;
    }

    public static float Rand(ref uint s)
    {
        s = Pcg(s);
        return (s >> 8) * (1f / 16777216f);
    }

    public static uint Seed(int pixel, int sample) => Pcg(unchecked((uint)pixel * 9781u + (uint)sample * 6271u + 1u));

    private static Vector3 Sky(Vector3 d)
    {
        var t = 0.5f * (d.Y + 1);
        return Vector3.Lerp(new Vector3(0.02f, 0.02f, 0.03f), new Vector3(0.18f, 0.22f, 0.32f), t);
    }

    private static Vector3 RandomUnit(ref uint s)
    {
        var z = Rand(ref s) * 2 - 1;
        var a = Rand(ref s) * 6.2831853f;
        var r = MathF.Sqrt(MathF.Max(0, 1 - z * z));
        return new Vector3(r * MathF.Cos(a), r * MathF.Sin(a), z);
    }

    /// <summary>Яркость одного пути луча (до <see cref="MaxBounces"/> отскоков).</summary>
    public static Vector3 Trace(Vector3 ro, Vector3 rd, ref uint s)
    {
        var through = Vector3.One;
        var color = Vector3.Zero;
        for (var bounce = 0; bounce <= MaxBounces; bounce++)
        {
            var best = 1e30f;
            var hit = -1;
            for (var i = 0; i < Scene.Length; i++)
            {
                var oc = ro - Scene[i].Center;
                var b = Vector3.Dot(oc, rd);
                var c = Vector3.Dot(oc, oc) - Scene[i].Radius * Scene[i].Radius;
                var h = b * b - c;
                if (h < 0) continue;
                h = MathF.Sqrt(h);
                var t = -b - h;
                if (t < 1e-3f) t = -b + h;
                if (t > 1e-3f && t < best) { best = t; hit = i; }
            }
            var plane = rd.Y < -1e-4f ? -ro.Y / rd.Y : 1e30f;
            if (plane > 1e-3f && plane < best) { best = plane; hit = Scene.Length; }
            if (hit < 0) { color += through * Sky(rd); break; }
            var p = ro + rd * best;
            Vector3 n, albedo;
            int mat;
            float fuzz;
            if (hit == Scene.Length)
            {
                n = Vector3.UnitY;
                var check = ((int)MathF.Floor(p.X) + (int)MathF.Floor(p.Z)) & 1;
                albedo = check == 0 ? new Vector3(0.7f, 0.7f, 0.68f) : new Vector3(0.12f, 0.12f, 0.13f);
                mat = 0;
                fuzz = 0;
                if (MathF.Abs(p.X) > 12 || MathF.Abs(p.Z) > 12) { color += through * Sky(rd); break; }
            }
            else
            {
                var sp = Scene[hit];
                n = Vector3.Normalize(p - sp.Center);
                albedo = sp.Color;
                mat = sp.Material;
                fuzz = sp.Fuzz;
            }
            if (mat == 3) { color += through * albedo; break; }
            var front = Vector3.Dot(rd, n) < 0;
            var nn = front ? n : -n;
            if (mat == 0)
            {
                var d = nn + RandomUnit(ref s);
                rd = d.LengthSquared() < 1e-8f ? nn : Vector3.Normalize(d);
                through *= albedo;
            }
            else if (mat == 1)
            {
                var r = Vector3.Reflect(rd, nn) + fuzz * RandomUnit(ref s);
                if (Vector3.Dot(r, nn) <= 0) break;
                rd = Vector3.Normalize(r);
                through *= albedo;
            }
            else
            {
                var eta = front ? 1 / 1.5f : 1.5f;
                var cos = MathF.Min(Vector3.Dot(-rd, nn), 1);
                var sin = MathF.Sqrt(MathF.Max(0, 1 - cos * cos));
                var r0 = (1 - eta) / (1 + eta);
                r0 *= r0;
                var schlick = r0 + (1 - r0) * MathF.Pow(1 - cos, 5);
                if (eta * sin > 1 || Rand(ref s) < schlick) rd = Vector3.Reflect(rd, nn);
                else
                {
                    var perp = eta * (rd + cos * nn);
                    var par = -MathF.Sqrt(MathF.Abs(1 - perp.LengthSquared())) * nn;
                    rd = Vector3.Normalize(perp + par);
                }
            }
            ro = p + rd * 2e-3f;
        }
        return color;
    }

    /// <summary>Луч из камеры через точку пикселя (u, v в 0..1, v сверху вниз).</summary>
    public static (Vector3 Origin, Vector3 Dir) CameraRay(float u, float v, float aspect)
    {
        var w = Vector3.Normalize(CamPos - CamTarget);
        var right = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, w));
        var up = Vector3.Cross(w, right);
        var h = MathF.Tan(Fov * MathF.PI / 360);
        var d = Vector3.Normalize((u * 2 - 1) * h * aspect * right + (1 - v * 2) * h * up - w);
        return (CamPos, d);
    }

    /// <summary>Тон-отображение и гамма: накопленная сумма / число сэмплов -> байт 0..255.</summary>
    public static byte ToByte(float sum, int spp)
    {
        var x = spp > 0 ? sum / spp : 0;
        x = x / (1 + x);
        return (byte)Math.Clamp((int)(MathF.Pow(MathF.Max(x, 0), 1 / 2.2f) * 255 + 0.5f), 0, 255);
    }

    public static byte[] ToBgra(float[] accum, int w, int h, int spp)
    {
        var img = new byte[w * h * 4];
        for (var i = 0; i < w * h; i++)
        {
            img[i * 4] = ToByte(accum[i * 3 + 2], spp);
            img[i * 4 + 1] = ToByte(accum[i * 3 + 1], spp);
            img[i * 4 + 2] = ToByte(accum[i * 3], spp);
            img[i * 4 + 3] = 255;
        }
        return img;
    }

    /// <summary>Средняя яркость (до тон-отображения) - для закона «процессор и видеокарта сходятся».</summary>
    public static double MeanLuminance(float[] accum, int pixels, int spp)
    {
        if (spp <= 0 || pixels <= 0) return 0;
        double s = 0;
        for (var i = 0; i < pixels; i++) s += 0.2126 * accum[i * 3] + 0.7152 * accum[i * 3 + 1] + 0.0722 * accum[i * 3 + 2];
        return s / pixels / spp;
    }

    /// <summary>
    /// Трассировка на процессоре: проходы по 1 сэмплу на пиксель на всех потоках, пока не выйдет срок (минимум один
    /// проход) или не наберётся предел; картинка по ходу - не чаще раза в 0,25 с.
    /// </summary>
    public static RayResult RenderCpu(RayRequest req, int threads, CancellationToken ct, Action<RayImage>? onImage = null, Func<double>? clock = null)
    {
        int w = Math.Max(1, req.Width), h = Math.Max(1, req.Height);
        var accum = new float[w * h * 3];
        var aspect = (float)w / h;
        var sw = Stopwatch.StartNew();
        double Now() => clock?.Invoke() ?? sw.Elapsed.TotalSeconds;
        var start = Now();
        var lastImage = -1.0;
        var spp = 0;
        var opts = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, threads), CancellationToken = ct };
        while (spp < Math.Max(1, req.MaxSamplesPerPixel))
        {
            ct.ThrowIfCancellationRequested();
            var sample = spp;
            Parallel.For(0, h, opts, y =>
            {
                for (var x = 0; x < w; x++)
                {
                    var px = y * w + x;
                    var s = Seed(px, sample);
                    var (ro, rd) = CameraRay((x + Rand(ref s)) / w, (y + Rand(ref s)) / h, aspect);
                    var c = Trace(ro, rd, ref s);
                    if (!float.IsFinite(c.X + c.Y + c.Z)) c = Vector3.Zero;
                    accum[px * 3] += c.X;
                    accum[px * 3 + 1] += c.Y;
                    accum[px * 3 + 2] += c.Z;
                }
            });
            spp++;
            var now = Now();
            if (onImage is not null && (now - lastImage >= 0.25 || now - start >= req.Seconds))
            {
                lastImage = now;
                onImage(new RayImage(w, h, ToBgra(accum, w, h, spp), spp));
            }
            if (now - start >= req.Seconds) break;
        }
        var seconds = Math.Max(Now() - start, 1e-6);
        return new RayResult((long)spp * w * h, seconds, spp, MeanLuminance(accum, w * h, spp));
    }
}
