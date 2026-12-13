using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using PcInfo.Core.Gpu;
using Vortice.Direct2D1;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectWrite;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace PcInfo.Platform;

/// <summary>
/// Сцены реального времени (этап 10, Алексей 30.10: «сцены по нашим проектам - ночной город с машинами в духе Drift,
/// поле кубиков Рубика, частицы/свет», 1080p/1440p, FPS ~60-300) и трассировка лучей вычислительным шейдером.
/// Сцена рисуется в текстуру выбранного разрешения; если задано окно - не чаще 60 раз в секунду кадр растягивается в
/// окно и поверх пишется FPS и время кадра (Direct2D). Время кадра меряется до показа, поэтому показ баллы не меняет.
/// Анимация идёт по номеру кадра (1/60 с на кадр) - каждый кадр одинаково тяжёлый на любом ПК.
/// </summary>
public sealed partial class D3D11Bench
{
    private const string SceneHlsl = """
        cbuffer Frame : register(b0) { float time; float aspect; uint load; uint grid; };
        struct VsOut { float4 pos : SV_Position; float3 n : NORMAL; float3 wp : TEXCOORD1; float2 uv : TEXCOORD0; float4 col : COLOR0; };

        float hash21(float2 p) { p = frac(p * float2(123.34, 456.21)); p += dot(p, p + 45.32); return frac(p.x * p.y); }
        float hash11(uint n) { n = (n << 13u) ^ n; n = n * (n * n * 15731u + 789221u) + 1376312589u; return float(n & 0x7fffffffu) / 2147483647.0; }
        float sdBox(float3 p, float3 b) { float3 q = abs(p) - b; return length(max(q, 0)) + min(max(q.x, max(q.y, q.z)), 0); }

        float4 project(float3 w, float3 eye, float3 at)
        {
            float3 fw = normalize(at - eye), rt = normalize(cross(float3(0, 1, 0), fw)), up = cross(fw, rt);
            float3 v = w - eye;
            float3 c = float3(dot(v, rt), dot(v, up), dot(v, fw));
            float f = 1.0 / tan(0.45);
            const float zn = 0.5, zf = 400;
            return float4(c.x * f / aspect, c.y * f, (c.z - zn) * zf / (zf - zn), c.z);
        }

        VsOut VsFull(uint vid : SV_VertexID)
        {
            float2 uv = float2((vid << 1) & 2, vid & 2);
            VsOut o = (VsOut)0;
            o.pos = float4(uv * float2(2, -2) + float2(-1, 1), 0.5, 1);
            o.uv = uv;
            return o;
        }

        Texture2D blitSrc : register(t0);
        SamplerState blitSmp : register(s0);
        float4 PsBlit(VsOut i) : SV_Target { return float4(blitSrc.Sample(blitSmp, i.uv).rgb, 1); }

        // ---------- Ночной город: дома, окна, машины с фарами, мокрый асфальт с отражением ----------
        float cityMap(float3 p, out int kind)
        {
            float2 cell = floor(p.xz / 8.0);
            float2 l = p.xz - cell * 8.0 - 4.0;
            float h = 3.0 + hash21(cell) * hash21(cell + 3.7) * 34.0;
            float w = 2.0 + hash21(cell + 7.1) * 0.6;
            float d = sdBox(float3(l.x, p.y - h * 0.5, l.y), float3(w, h * 0.5, w));
            float2 edge = 4.0 - abs(l);
            d = min(d, max(min(edge.x, edge.y), 0.0) + 0.15);
            // машины на полосах дорог вдоль z (x = 8k ± 0.6), едут навстречу друг другу
            float lx = p.x - round(p.x / 8.0) * 8.0;
            float z1 = p.z - time * 14.0, cz1 = z1 - round(z1 / 9.0) * 9.0;
            float z2 = p.z + time * 11.0, cz2 = z2 - round(z2 / 7.0) * 7.0;
            float car = min(sdBox(float3(lx - 0.6, p.y - 0.32, cz1), float3(0.32, 0.26, 0.8)),
                            sdBox(float3(lx + 0.6, p.y - 0.32, cz2), float3(0.32, 0.26, 0.8)));
            kind = 0;
            float m = p.y;
            if (d < m) { m = d; kind = 1; }
            if (car < m) { m = car; kind = 2; }
            return m;
        }

        float cityMarch(float3 ro, float3 rd, int steps, out int kind)
        {
            float t = 0.05;
            kind = -1;
            [loop] for (int i = 0; i < steps; i++)
            {
                int k;
                float d = cityMap(ro + rd * t, k);
                if (d < 0.0015 * t) { kind = k; return t; }
                t += d;
                if (t > 220) break;
            }
            return 1e9;
        }

        float3 cityNormal(float3 p)
        {
            int k;
            float2 e = float2(0.004, 0);
            return normalize(float3(cityMap(p + e.xyy, k) - cityMap(p - e.xyy, k), cityMap(p + e.yxy, k) - cityMap(p - e.yxy, k),
                                    cityMap(p + e.yyx, k) - cityMap(p - e.yyx, k)));
        }

        float3 citySky(float3 rd)
        {
            float3 c = lerp(float3(0.10, 0.06, 0.12), float3(0.01, 0.015, 0.04), saturate(rd.y * 3));
            float2 sp = floor(rd.xz / max(rd.y, 0.05) * 90);
            c += step(0.997, hash21(sp)) * saturate(rd.y * 4) * 0.8;
            return c;
        }

        float3 roadGlow(float3 p)
        {
            float lx = p.x - round(p.x / 8.0) * 8.0;
            float z1 = p.z - time * 14.0, cz1 = z1 - round(z1 / 9.0) * 9.0;
            float z2 = p.z + time * 11.0, cz2 = z2 - round(z2 / 7.0) * 7.0;
            float3 c = float3(1.0, 0.92, 0.75) * exp(-((lx - 0.6) * (lx - 0.6) * 18 + (cz1 - 2.2) * (cz1 - 2.2) * 0.35)) * 1.6;
            c += float3(1.0, 0.08, 0.04) * exp(-((lx + 0.6) * (lx + 0.6) * 18 + (cz2 - 1.4) * (cz2 - 1.4) * 0.8)) * 0.9;
            // фонари по краям дорог
            float lz = p.z - round(p.z / 6.0) * 6.0;
            float side = abs(lx) - 1.4;
            c += float3(1.0, 0.55, 0.2) * exp(-(side * side * 3 + lz * lz * 0.6)) * 0.55;
            return c;
        }

        float3 cityShade(float3 ro, float3 rd, float t, int kind, out float3 p, out float3 n)
        {
            p = ro + rd * t;
            n = float3(0, 1, 0);
            if (kind < 0) return citySky(rd);
            if (kind > 0) n = cityNormal(p);
            float3 moon = normalize(float3(-0.4, 0.6, -0.5));
            float3 c;
            if (kind == 1)
            {
                float2 uv = abs(n.x) > 0.5 ? p.zy : p.xy;
                float2 g = uv * float2(1.6, 1.25), id = floor(g), f = frac(g);
                float on = step(0.55, hash21(id + floor(p.xz / 8.0) * 13.1)) * step(0.6, p.y) * (1 - step(0.5, abs(n.y)));
                float inside = step(0.18, f.x) * step(f.x, 0.82) * step(0.25, f.y) * step(f.y, 0.8);
                float3 warm = lerp(float3(1.0, 0.72, 0.38), float3(0.55, 0.75, 1.0), hash21(id * 1.7));
                c = float3(0.014, 0.014, 0.022) * (0.3 + saturate(dot(n, moon))) + warm * on * inside * 1.4 + roadGlow(p) * 0.25 * saturate(1.5 - p.y);
            }
            else if (kind == 2)
            {
                float3 h = normalize(moon - rd);
                c = float3(0.05, 0.06, 0.09) + pow(saturate(dot(n, h)), 40) * 0.6 + roadGlow(p) * 0.2;
            }
            else
            {
                float lane = step(abs(frac(p.z * 0.25) - 0.5), 0.25) * step(abs(p.x - round(p.x / 8.0) * 8.0), 0.05);
                c = float3(0.02, 0.02, 0.025) + lane * 0.15 + roadGlow(p);
            }
            return c;
        }

        float4 PsCity(VsOut i) : SV_Target
        {
            float3 acc = 0;
            uint n = max(load, 1u) * 2u;
            [loop] for (uint s = 0; s < n; s++)
            {
                float2 jitter = float2(hash11(s * 2u + 1u), hash11(s * 2u + 7u)) - 0.5;
                float2 uv = (i.uv - 0.5 + jitter * 0.0006) * float2(aspect, -1) * 2;
                float3 ro = float3(0.15, 2.4 + sin(time * 0.5) * 0.4, time * 9.0);
                float3 at = ro + float3(sin(time * 0.17) * 0.6, -0.25, 1.0);
                float3 fw = normalize(at - ro), rt = normalize(cross(float3(0, 1, 0), fw)), up = cross(fw, rt);
                float3 rd = normalize(fw * 1.6 + rt * uv.x + up * uv.y);
                int kind;
                float t = cityMarch(ro, rd, 120, kind);
                float3 p, nrm;
                float3 c = cityShade(ro, rd, t, kind, p, nrm);
                if (kind == 0)
                {
                    float3 rr = reflect(rd, float3(0, 1, 0));
                    int k2;
                    float t2 = cityMarch(p + rr * 0.02, rr, 64, k2);
                    float3 p2, n2;
                    float3 refl = cityShade(p + rr * 0.02, rr, t2, k2, p2, n2);
                    float fres = 0.15 + 0.6 * pow(1 - saturate(-rd.y), 4);
                    c = lerp(c, refl, fres);
                }
                float fog = exp(-min(t, 300) * 0.014);
                c = lerp(float3(0.025, 0.015, 0.03), c, fog);
                acc += c;
            }
            float3 col = acc / n;
            return float4(pow(col / (1 + col), 1 / 2.2), 1);
        }

        // ---------- Поле кубиков Рубика: каждый крутит свой слой ----------
        static const float3 FN[6] = { float3(1,0,0), float3(-1,0,0), float3(0,1,0), float3(0,-1,0), float3(0,0,1), float3(0,0,-1) };
        static const float3 FU[6] = { float3(0,1,0), float3(0,1,0), float3(0,0,1), float3(0,0,1), float3(1,0,0), float3(1,0,0) };
        static const float3 FV[6] = { float3(0,0,1), float3(0,0,1), float3(1,0,0), float3(1,0,0), float3(0,1,0), float3(0,1,0) };
        static const float2 QC[6] = { float2(-1,-1), float2(1,-1), float2(1,1), float2(-1,-1), float2(1,1), float2(-1,1) };
        static const float3 STICK[6] = { float3(0.75,0.06,0.06), float3(1,0.42,0.02), float3(0.95,0.95,0.95), float3(1,0.85,0.05), float3(0.05,0.6,0.2), float3(0.05,0.25,0.8) };

        float3 rotAxis(float3 v, uint axis, float a)
        {
            float c = cos(a), s = sin(a);
            if (axis == 0) return float3(v.x, v.y * c - v.z * s, v.y * s + v.z * c);
            if (axis == 1) return float3(v.x * c + v.z * s, v.y, -v.x * s + v.z * c);
            return float3(v.x * c - v.y * s, v.x * s + v.y * c, v.z);
        }

        float3 cubesEye() { return float3(sin(time * 0.12) * 46, 26 + sin(time * 0.3) * 5, cos(time * 0.12) * 46); }

        VsOut VsCube(uint vid : SV_VertexID, uint iid : SV_InstanceID)
        {
            uint cube = iid / 27u, k = iid % 27u;
            uint N = max(grid, 1u);
            float cx = float(cube % N), cz = float(cube / N);
            int3 c = int3(k % 3u, (k / 3u) % 3u, k / 9u) - 1;
            uint f = vid / 6u;
            float2 q = QC[vid % 6u];
            float3 n = FN[f];
            float3 pos = float3(c) + n * 0.47 + (FU[f] * q.x + FV[f] * q.y) * 0.47;
            float seed = hash21(float2(cx, cz) + 0.5);
            uint axis = uint(seed * 3.0) % 3u;
            float phase = frac(time * 0.4 + seed);
            float ang = smoothstep(0.0, 0.45, phase) * 1.5707963;
            int layer = axis == 0 ? c.x : (axis == 1 ? c.y : c.z);
            float outward = (f == 0 && c.x == 1) || (f == 1 && c.x == -1) || (f == 2 && c.y == 1) || (f == 3 && c.y == -1) || (f == 4 && c.z == 1) || (f == 5 && c.z == -1);
            if (layer == 1) { pos = rotAxis(pos, axis, ang); n = rotAxis(n, axis, ang); }
            float spin = time * 0.5 + seed * 6.2831853;
            pos = rotAxis(pos, 1, spin); n = rotAxis(n, 1, spin);
            pos = rotAxis(pos, 0, 0.4 + seed); n = rotAxis(n, 0, 0.4 + seed);
            float half = (N - 1) * 0.5;
            float3 w = pos * 0.5 + float3((cx - half) * 2.6, 1.4 + sin(time * 1.3 + seed * 6.2831853) * 0.35, (cz - half) * 2.6);
            VsOut o;
            o.pos = project(w, cubesEye(), float3(0, 0, 0));
            o.n = n;
            o.wp = w;
            o.uv = q * 0.5 + 0.5;
            o.col = float4(STICK[f], outward);
            return o;
        }

        float4 PsCube(VsOut i) : SV_Target
        {
            float2 e = abs(i.uv - 0.5);
            float sticker = step(max(e.x, e.y), 0.41) * i.col.a;
            float3 albedo = lerp(float3(0.015, 0.015, 0.02), i.col.rgb, sticker);
            float3 n = normalize(i.n);
            float3 v = normalize(cubesEye() - i.wp);
            float3 c = albedo * 0.08;
            [unroll] for (int k = 0; k < 4; k++)
            {
                float a = time * (0.3 + k * 0.17) + k * 1.57;
                float3 lp = float3(cos(a) * 30, 9 + k * 2, sin(a) * 30);
                float3 lc = k == 0 ? float3(1, 0.9, 0.8) : (k == 1 ? float3(0.4, 0.6, 1) : (k == 2 ? float3(1, 0.4, 0.6) : float3(0.6, 1, 0.7)));
                float3 l = lp - i.wp;
                float dist2 = dot(l, l);
                l *= rsqrt(dist2);
                float3 h = normalize(l + v);
                float att = 900 / (dist2 + 60);
                c += lc * att * (albedo * saturate(dot(n, l)) + pow(saturate(dot(n, h)), 60) * (0.2 + sticker * 0.5));
            }
            c = lerp(float3(0.02, 0.025, 0.04), c, exp(-length(cubesEye() - i.wp) * 0.006));
            return float4(pow(c / (1 + c), 1 / 2.2), 1);
        }

        // ---------- Частицы и свет: галактика из миллионов светящихся точек ----------
        VsOut VsPart(uint vid : SV_VertexID, uint iid : SV_InstanceID)
        {
            float h1 = hash11(iid * 4u + 1u), h2 = hash11(iid * 4u + 2u), h3 = hash11(iid * 4u + 3u), h4 = hash11(iid * 4u + 4u);
            float r = pow(h1, 0.6) * 24 + 0.6;
            float arm = floor(h3 * 3) * 2.0943951;
            float a = h2 * 0.9 + arm + r * 0.28 + time * (2.4 / (r + 1.5));
            float y = (h4 - 0.5) * 3.0 * exp(-r * 0.09);
            float3 w = float3(cos(a) * r, y, sin(a) * r);
            float3 eye = float3(sin(time * 0.08) * 38, 24 + sin(time * 0.2) * 5, cos(time * 0.08) * 38);
            float4 p = project(w, eye, float3(0, 0, 0));
            float2 q = QC[vid % 6u];
            float size = 0.05 + 0.15 * exp(-r * 0.6);
            float f = 1.0 / tan(0.45);
            p.xy += q * size * f * float2(1 / aspect, 1);
            VsOut o = (VsOut)0;
            o.pos = p;
            o.uv = q;
            float heat = exp(-r * 0.12);
            o.col = float4(lerp(float3(1.0, 0.45, 0.15), float3(0.7, 0.85, 1.0), heat) * (0.6 + h4 * 0.6), 1);
            return o;
        }

        float4 PsPart(VsOut i) : SV_Target
        {
            float d = dot(i.uv, i.uv);
            return float4(i.col.rgb * exp(-d * 4.5) * 0.06, 1);
        }
        """;

    /// <summary>Для законов: копировать показанный в окне кадр (с надписью) в <see cref="LastShown"/>.</summary>
    public static bool CaptureShown { get; set; }

    /// <summary>Последний кадр, показанный в окне сцены (BGRA, ширина, высота) - закон «сцену видно, FPS поверх».</summary>
    public static (byte[] Bgra, int Width, int Height)? LastShown { get; private set; }

    private const int PartBase = 2_500_000, CubeGrid = 170;

    /// <summary>Сколько кадров последний <see cref="RenderScene"/> показал в окне (закон «показ не чаще 60 Гц»).</summary>
    public int LastPresents { get; private set; }

    /// <summary>
    /// Для законов: свои часы цикла сцены (секунды от начала). Закон «показ не чаще 60 Гц» на настоящих часах зависел от
    /// скорости Warp под нагрузкой (13.12: 62 кадра за 1,8 с при Idle - нечего проверять); с часами, которые идут ровно,
    /// число кадров и показов известно заранее.
    /// </summary>
    public static Func<double>? ClockForTests { get => _clockForTests; set => _clockForTests = value; }

    [ThreadStatic] private static Func<double>? _clockForTests; // только поток закона: соседние законы видеокарты идут на своих часах

    [StructLayout(LayoutKind.Sequential)]
    private struct FrameParams
    {
        public float Time, Aspect;
        public uint Load, Grid;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint hWnd, out RawRect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint hWnd);

    [StructLayout(LayoutKind.Sequential)]
    private struct RawRect { public int Left, Top, Right, Bottom; }

    /// <summary>Показ сцены в окне: цепочка кадров, растяжение текстуры, надпись Direct2D. Ошибка показа - показ выключается, тест идёт.</summary>
    private sealed class Presenter : IDisposable
    {
        private readonly Device _dev;
        private readonly ISceneView _view;
        private IDXGISwapChain1? _swap;
        private ID3D11RenderTargetView? _backRtv;
        private ID2D1RenderTarget? _d2dTarget;
        private readonly ID2D1Factory _d2d;
        private readonly IDWriteFactory _dw;
        private readonly IDWriteTextFormat _font;
        private ID2D1SolidColorBrush? _bg, _fg;
        private readonly ID3D11VertexShader _vs;
        private readonly ID3D11PixelShader _ps;
        private readonly ID3D11SamplerState _smp;
        private uint _w, _h;
        public bool Broken { get; private set; }
        public int Presents { get; private set; }

        public Presenter(Device dev, ISceneView view)
        {
            _dev = dev;
            _view = view;
            _d2d = D2D1.D2D1CreateFactory<ID2D1Factory>(Vortice.Direct2D1.FactoryType.SingleThreaded);
            _dw = DWrite.DWriteCreateFactory<IDWriteFactory>();
            _font = _dw.CreateTextFormat("Segoe UI", Vortice.DirectWrite.FontWeight.SemiBold, Vortice.DirectWrite.FontStyle.Normal, Vortice.DirectWrite.FontStretch.Normal, 20);
            _vs = dev.D.CreateVertexShader(Compile(SceneHlsl, "VsFull", "vs_5_0"));
            _ps = dev.D.CreatePixelShader(Compile(SceneHlsl, "PsBlit", "ps_5_0"));
            _smp = dev.D.CreateSamplerState(SamplerDescription.LinearClamp);
        }

        private bool Ensure()
        {
            if (!_view.IsOpen || !IsWindow(_view.Hwnd) || !GetClientRect(_view.Hwnd, out var rc)) return false;
            uint w = (uint)Math.Max(1, rc.Right - rc.Left), h = (uint)Math.Max(1, rc.Bottom - rc.Top);
            if (_swap is null)
            {
                using var dxgiDev = _dev.D.QueryInterface<IDXGIDevice>();
                using var adapter = dxgiDev.GetAdapter();
                using var factory = adapter.GetParent<IDXGIFactory2>();
                var desc = new SwapChainDescription1(w, h, Format.B8G8R8A8_UNorm, false, Usage.RenderTargetOutput, 2, Scaling.Stretch, SwapEffect.FlipDiscard);
                _swap = factory.CreateSwapChainForHwnd(_dev.D, _view.Hwnd, desc);
                (_w, _h) = (w, h);
            }
            else if (w != _w || h != _h)
            {
                ReleaseTargets();
                _swap.ResizeBuffers(2, w, h, Format.B8G8R8A8_UNorm, SwapChainFlags.None);
                (_w, _h) = (w, h);
            }
            if (_backRtv is null)
            {
                using var back = _swap.GetBuffer<ID3D11Texture2D>(0);
                _backRtv = _dev.D.CreateRenderTargetView(back);
                using var surface = _swap.GetBuffer<IDXGISurface>(0);
                _d2dTarget = _d2d.CreateDxgiSurfaceRenderTarget(surface, new RenderTargetProperties(new Vortice.DCommon.PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied)));
                _bg = _d2dTarget.CreateSolidColorBrush(new Color4(0, 0, 0, 0.62f));
                _fg = _d2dTarget.CreateSolidColorBrush(new Color4(1, 1, 1, 1));
            }
            return true;
        }

        private void ReleaseTargets()
        {
            _bg?.Dispose(); _fg?.Dispose(); _d2dTarget?.Dispose(); _backRtv?.Dispose();
            _bg = _fg = null; _d2dTarget = null; _backRtv = null;
        }

        /// <summary>Показать кадр <paramref name="srv"/> и надпись. Окно закрыто - false (дальше без показа).</summary>
        public bool Show(ID3D11ShaderResourceView srv, double fps, double ms)
        {
            if (Broken) return false;
            try
            {
                if (!Ensure()) return false;
                var c = _dev.C;
                c.OMSetBlendState(null);
                c.OMSetDepthStencilState(null);
                c.RSSetState(null);
                c.OMSetRenderTargets(_backRtv!);
                c.RSSetViewport(new Viewport(0, 0, _w, _h));
                c.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
                c.VSSetShader(_vs);
                c.PSSetShader(_ps);
                c.PSSetShaderResource(0, srv);
                c.PSSetSampler(0, _smp);
                c.Draw(3, 0);
                c.PSSetShaderResource(0, null!);
                var text = _view.Overlay(fps, ms);
                var t = _d2dTarget!;
                t.BeginDraw();
                var lines = text.Split('\n').Length;
                t.FillRoundedRectangle(new RoundedRectangle(new System.Drawing.RectangleF(12, 12, 420, 14 + lines * 27), 8, 8), _bg!);
                t.DrawText(text, _font, new Rect(24, 18, 400, lines * 27 + 4), _fg!);
                t.EndDraw();
                if (CaptureShown) Capture();
                _swap!.Present(0, PresentFlags.None);
                Presents++;
                return true;
            }
            catch (Exception e) when (e is SharpGen.Runtime.SharpGenException or COMException or InvalidOperationException)
            {
                Broken = true;
                return false;
            }
        }

        private unsafe void Capture()
        {
            using var back = _swap!.GetBuffer<ID3D11Texture2D>(0);
            using var staging = _dev.D.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, _w, _h, 1, 1, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));
            _dev.C.CopyResource(staging, back);
            var map = _dev.C.Map(staging, 0, MapMode.Read);
            try
            {
                var img = new byte[_w * _h * 4];
                for (var y = 0; y < _h; y++)
                    new ReadOnlySpan<byte>((byte*)map.DataPointer + y * map.RowPitch, (int)_w * 4).CopyTo(img.AsSpan((int)(y * _w * 4)));
                LastShown = (img, (int)_w, (int)_h);
            }
            finally { _dev.C.Unmap(staging, 0); }
        }

        public void Dispose()
        {
            ReleaseTargets();
            _swap?.Dispose();
            _vs.Dispose(); _ps.Dispose(); _smp.Dispose();
            _font.Dispose(); _dw.Dispose(); _d2d.Dispose();
        }
    }

    public IReadOnlyList<double> RenderScene(int adapter, SceneRequest req, CancellationToken ct, Action<double>? onFrame = null, ISceneView? view = null)
    {
        if (req.Scene is < 0 or > 2) throw new ArgumentOutOfRangeException(nameof(req));
        var load = Math.Clamp(req.Load, 1, 256);
        uint w = (uint)Math.Clamp(req.Width, 16, 7680), h = (uint)Math.Clamp(req.Height, 16, 4320);
        using var dev = Device.Create(adapter);
        using var tex = dev.D.CreateTexture2D(new Texture2DDescription(Format.R8G8B8A8_UNorm, w, h, 1, 1, BindFlags.RenderTarget | BindFlags.ShaderResource));
        using var rtv = dev.D.CreateRenderTargetView(tex);
        using var srv = dev.D.CreateShaderResourceView(tex);
        using var depth = dev.D.CreateTexture2D(new Texture2DDescription(Format.D32_Float, w, h, 1, 1, BindFlags.DepthStencil));
        using var dsv = dev.D.CreateDepthStencilView(depth);
        using var depthOn = dev.D.CreateDepthStencilState(DepthStencilDescription.Default);
        using var noCull = dev.D.CreateRasterizerState(RasterizerDescription.CullNone);
        using var additive = dev.D.CreateBlendState(Vortice.Direct3D11.BlendDescription.Additive);
        var (vsName, psName) = req.Scene switch { 0 => ("VsFull", "PsCity"), 1 => ("VsCube", "PsCube"), _ => ("VsPart", "PsPart") };
        using var vs = dev.D.CreateVertexShader(Compile(SceneHlsl, vsName, "vs_5_0"));
        using var ps = dev.D.CreatePixelShader(Compile(SceneHlsl, psName, "ps_5_0"));
        var grid = (uint)Math.Round(CubeGrid * Math.Sqrt(load));
        var p = new FrameParams { Aspect = (float)w / h, Load = (uint)load, Grid = grid };
        using var cb = dev.D.CreateBuffer(new BufferDescription(16, BindFlags.ConstantBuffer, ResourceUsage.Default));
        using var presenter = view is { IsOpen: true } ? new Presenter(dev, view) : null;
        var c = dev.C;
        var times = new List<double>();
        var total = Stopwatch.StartNew();
        var frame = new Stopwatch();
        var lastShow = -1.0;
        double winFrames = 0, winMs = 0, liveFps = 0, liveMs = 0;
        var showing = presenter is not null;
        var index = 0;
        var clock = ClockForTests ?? (() => total.Elapsed.TotalSeconds);
        while (clock() < req.Seconds || times.Count < 3)
        {
            ct.ThrowIfCancellationRequested();
            frame.Restart();
            p.Time = index++ / 60f;
            c.UpdateSubresource(in p, cb);
            c.OMSetRenderTargets(rtv, req.Scene == 1 ? dsv : null);
            c.RSSetViewport(new Viewport(0, 0, w, h));
            c.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            c.VSSetShader(vs);
            c.PSSetShader(ps);
            c.VSSetConstantBuffer(0, cb);
            c.PSSetConstantBuffer(0, cb);
            c.ClearRenderTargetView(rtv, new Color4(0.012f, 0.012f, 0.02f, 1));
            switch (req.Scene)
            {
                case 0:
                    c.OMSetBlendState(null); c.RSSetState(null); c.OMSetDepthStencilState(null);
                    c.Draw(3, 0);
                    break;
                case 1:
                    c.ClearDepthStencilView(dsv, DepthStencilClearFlags.Depth, 1, 0);
                    c.OMSetBlendState(null); c.RSSetState(noCull); c.OMSetDepthStencilState(depthOn);
                    c.DrawInstanced(36, grid * grid * 27, 0, 0);
                    break;
                default:
                    c.OMSetBlendState(additive); c.RSSetState(noCull); c.OMSetDepthStencilState(null);
                    c.DrawInstanced(6, (uint)(PartBase * load), 0, 0);
                    break;
            }
            dev.Finish();
            var ms = frame.Elapsed.TotalMilliseconds;
            if (times.Count < 200_000) times.Add(ms);
            onFrame?.Invoke(ms);
            winFrames++;
            winMs += ms;
            if (winMs >= 500) { liveFps = winFrames / (winMs / 1000); liveMs = winMs / winFrames; winFrames = winMs = 0; }
            var now = clock();
            if (showing && now - lastShow >= 1.0 / 60)
            {
                lastShow = now;
                if (liveFps == 0 && winFrames > 0) { liveFps = winFrames / (winMs / 1000); liveMs = winMs / winFrames; }
                showing = presenter!.Show(srv, liveFps, liveMs);
            }
        }
        LastPresents = presenter?.Presents ?? 0;
        return times;
    }

    /// <summary>
    /// Один кадр сцены в момент <paramref name="time"/> (с) картинкой RGBA - для кадров README и закона «сцена не пустая».
    /// </summary>
    public unsafe byte[] SceneFrame(int adapter, SceneRequest req, float time)
    {
        uint w = (uint)Math.Clamp(req.Width, 16, 7680), h = (uint)Math.Clamp(req.Height, 16, 4320);
        var load = Math.Clamp(req.Load, 1, 256);
        using var dev = Device.Create(adapter);
        using var tex = dev.D.CreateTexture2D(new Texture2DDescription(Format.R8G8B8A8_UNorm, w, h, 1, 1, BindFlags.RenderTarget));
        using var rtv = dev.D.CreateRenderTargetView(tex);
        using var depth = dev.D.CreateTexture2D(new Texture2DDescription(Format.D32_Float, w, h, 1, 1, BindFlags.DepthStencil));
        using var dsv = dev.D.CreateDepthStencilView(depth);
        using var depthOn = dev.D.CreateDepthStencilState(DepthStencilDescription.Default);
        using var noCull = dev.D.CreateRasterizerState(RasterizerDescription.CullNone);
        using var additive = dev.D.CreateBlendState(Vortice.Direct3D11.BlendDescription.Additive);
        var (vsName, psName) = req.Scene switch { 0 => ("VsFull", "PsCity"), 1 => ("VsCube", "PsCube"), _ => ("VsPart", "PsPart") };
        using var vs = dev.D.CreateVertexShader(Compile(SceneHlsl, vsName, "vs_5_0"));
        using var ps = dev.D.CreatePixelShader(Compile(SceneHlsl, psName, "ps_5_0"));
        var grid = (uint)Math.Round(CubeGrid * Math.Sqrt(load));
        var p = new FrameParams { Time = time, Aspect = (float)w / h, Load = (uint)load, Grid = grid };
        using var cb = dev.D.CreateBuffer(in p, new BufferDescription(16, BindFlags.ConstantBuffer, ResourceUsage.Default));
        var c = dev.C;
        c.OMSetRenderTargets(rtv, req.Scene == 1 ? dsv : null);
        c.RSSetViewport(new Viewport(0, 0, w, h));
        c.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        c.VSSetShader(vs);
        c.PSSetShader(ps);
        c.VSSetConstantBuffer(0, cb);
        c.PSSetConstantBuffer(0, cb);
        c.ClearRenderTargetView(rtv, new Color4(0.012f, 0.012f, 0.02f, 1));
        if (req.Scene == 0) c.Draw(3, 0);
        else if (req.Scene == 1)
        {
            c.ClearDepthStencilView(dsv, DepthStencilClearFlags.Depth, 1, 0);
            c.RSSetState(noCull); c.OMSetDepthStencilState(depthOn);
            c.DrawInstanced(36, grid * grid * 27, 0, 0);
        }
        else
        {
            c.OMSetBlendState(additive); c.RSSetState(noCull);
            c.DrawInstanced(6, (uint)(PartBase * load), 0, 0);
        }
        using var staging = dev.D.CreateTexture2D(new Texture2DDescription(Format.R8G8B8A8_UNorm, w, h, 1, 1, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));
        c.CopyResource(staging, tex);
        var map = c.Map(staging, 0, MapMode.Read);
        try
        {
            var img = new byte[w * h * 4];
            for (var y = 0; y < h; y++)
                new ReadOnlySpan<byte>((byte*)map.DataPointer + y * map.RowPitch, (int)w * 4).CopyTo(img.AsSpan((int)(y * w * 4)));
            return img;
        }
        finally { c.Unmap(staging, 0); }
    }

    // ---------- Трассировка лучей на видеокарте: тот же алгоритм и генератор, что RayTracer.Trace ----------

    private static string RayHlsl()
    {
        var inv = CultureInfo.InvariantCulture;
        string F(float v) => v.ToString("0.0######", inv);
        var sph = new StringBuilder();
        var mat = new StringBuilder();
        foreach (var s in RayTracer.Scene)
        {
            sph.Append($"float4({F(s.Center.X)},{F(s.Center.Y)},{F(s.Center.Z)},{F(s.Radius)}),");
            mat.Append($"float4({F(s.Color.X)},{F(s.Color.Y)},{F(s.Color.Z)},{F(s.Fuzz)}),");
        }
        var kinds = string.Join(",", RayTracer.Scene.Select(s => s.Material.ToString(inv)));
        var n = RayTracer.Scene.Length;
        return $$"""
            cbuffer R : register(b0) { uint width; uint height; uint sampleIndex; float aspect; };
            RWStructuredBuffer<float4> acc : register(u0);
            static const float4 SPH[{{n}}] = { {{sph.ToString().TrimEnd(',')}} };
            static const float4 MAT[{{n}}] = { {{mat.ToString().TrimEnd(',')}} };
            static const int KIND[{{n}}] = { {{kinds}} };
            uint pcg(uint v) { uint state = v * 747796405u + 2891336453u; uint word = ((state >> ((state >> 28u) + 4u)) ^ state) * 277803737u; return (word >> 22u) ^ word; }
            float rnd(inout uint s) { s = pcg(s); return (s >> 8) * (1.0 / 16777216.0); }
            float3 sky(float3 d) { return lerp(float3(0.02, 0.02, 0.03), float3(0.18, 0.22, 0.32), 0.5 * (d.y + 1)); }
            float3 runit(inout uint s) { float z = rnd(s) * 2 - 1; float a = rnd(s) * 6.2831853; float r = sqrt(max(0, 1 - z * z)); return float3(r * cos(a), r * sin(a), z); }
            float3 trace(float3 ro, float3 rd, inout uint s)
            {
                float3 through = 1, color = 0;
                [loop] for (int bounce = 0; bounce <= {{RayTracer.MaxBounces}}; bounce++)
                {
                    float best = 1e30; int hit = -1;
                    [unroll] for (int i = 0; i < {{n}}; i++)
                    {
                        float3 oc = ro - SPH[i].xyz;
                        float b = dot(oc, rd), c = dot(oc, oc) - SPH[i].w * SPH[i].w, h = b * b - c;
                        if (h < 0) continue;
                        h = sqrt(h);
                        float t = -b - h;
                        if (t < 1e-3) t = -b + h;
                        if (t > 1e-3 && t < best) { best = t; hit = i; }
                    }
                    float plane = rd.y < -1e-4 ? -ro.y / rd.y : 1e30;
                    if (plane > 1e-3 && plane < best) { best = plane; hit = {{n}}; }
                    if (hit < 0) { color += through * sky(rd); break; }
                    float3 p = ro + rd * best, nrm, albedo; int m; float fuzz;
                    if (hit == {{n}})
                    {
                        nrm = float3(0, 1, 0);
                        int check = ((int)floor(p.x) + (int)floor(p.z)) & 1;
                        albedo = check == 0 ? float3(0.7, 0.7, 0.68) : float3(0.12, 0.12, 0.13);
                        m = 0; fuzz = 0;
                        if (abs(p.x) > 12 || abs(p.z) > 12) { color += through * sky(rd); break; }
                    }
                    else { nrm = normalize(p - SPH[hit].xyz); albedo = MAT[hit].xyz; m = KIND[hit]; fuzz = MAT[hit].w; }
                    if (m == 3) { color += through * albedo; break; }
                    bool front = dot(rd, nrm) < 0;
                    float3 nn = front ? nrm : -nrm;
                    if (m == 0) { float3 d = nn + runit(s); rd = dot(d, d) < 1e-8 ? nn : normalize(d); through *= albedo; }
                    else if (m == 1) { float3 r = reflect(rd, nn) + fuzz * runit(s); if (dot(r, nn) <= 0) break; rd = normalize(r); through *= albedo; }
                    else
                    {
                        float eta = front ? 1 / 1.5 : 1.5;
                        float cs = min(dot(-rd, nn), 1), sn = sqrt(max(0, 1 - cs * cs));
                        float r0 = (1 - eta) / (1 + eta); r0 *= r0;
                        float schlick = r0 + (1 - r0) * pow(1 - cs, 5);
                        bool refl = eta * sn > 1;
                        if (!refl) refl = rnd(s) < schlick;
                        if (refl) rd = reflect(rd, nn);
                        else { float3 perp = eta * (rd + cs * nn); float3 par = -sqrt(abs(1 - dot(perp, perp))) * nn; rd = normalize(perp + par); }
                    }
                    ro = p + rd * 2e-3;
                }
                return color;
            }
            [numthreads(8, 8, 1)]
            void Ray(uint3 id : SV_DispatchThreadID)
            {
                if (id.x >= width || id.y >= height) return;
                uint px = id.y * width + id.x;
                uint s = pcg(px * 9781u + sampleIndex * 6271u + 1u);
                float3 camPos = float3({{F(RayTracer.CamPos.X)}}, {{F(RayTracer.CamPos.Y)}}, {{F(RayTracer.CamPos.Z)}});
                float3 camAt = float3({{F(RayTracer.CamTarget.X)}}, {{F(RayTracer.CamTarget.Y)}}, {{F(RayTracer.CamTarget.Z)}});
                float u = (id.x + rnd(s)) / width, v = (id.y + rnd(s)) / height;
                float3 w = normalize(camPos - camAt), right = normalize(cross(float3(0, 1, 0), w)), up = cross(w, right);
                float hh = tan({{F(RayTracer.Fov)}} * 3.14159265 / 360);
                float3 d = normalize((u * 2 - 1) * hh * aspect * right + (1 - v * 2) * hh * up - w);
                float3 c = trace(camPos, d, s);
                if (!all(isfinite(c))) c = 0;
                acc[px] += float4(c, 0);
            }
            """;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RayParams
    {
        public uint Width, Height, Sample;
        public float Aspect;
    }

    public unsafe RayResult RayTrace(int adapter, RayRequest req, CancellationToken ct, Action<RayImage>? onImage = null)
    {
        uint w = (uint)Math.Clamp(req.Width, 1, 7680), h = (uint)Math.Clamp(req.Height, 1, 4320);
        var pixels = (int)(w * h);
        using var dev = Device.Create(adapter);
        var desc = new BufferDescription((uint)(pixels * 16), BindFlags.UnorderedAccess, ResourceUsage.Default, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 16);
        using var accBuf = dev.D.CreateBuffer(desc);
        using var uav = dev.D.CreateUnorderedAccessView(accBuf);
        dev.C.ClearUnorderedAccessView(uav, new Int4(0, 0, 0, 0));
        using var staging = dev.D.CreateBuffer(new BufferDescription((uint)(pixels * 16), BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read, ResourceOptionFlags.BufferStructured, 16));
        using var cs = dev.D.CreateComputeShader(Compile(RayHlsl(), "Ray", "cs_5_0"));
        using var cb = dev.D.CreateBuffer(new BufferDescription(16, BindFlags.ConstantBuffer, ResourceUsage.Default));
        var c = dev.C;
        c.CSSetShader(cs);
        c.CSSetUnorderedAccessView(0, uav);
        c.CSSetConstantBuffer(0, cb);
        var p = new RayParams { Width = w, Height = h, Aspect = (float)w / h };
        var accum = new float[pixels * 3];

        void ReadBack()
        {
            c.CopyResource(staging, accBuf);
            var map = c.Map(staging, 0, MapMode.Read);
            try
            {
                var src = new ReadOnlySpan<float>((void*)map.DataPointer, pixels * 4);
                for (var i = 0; i < pixels; i++) { accum[i * 3] = src[i * 4]; accum[i * 3 + 1] = src[i * 4 + 1]; accum[i * 3 + 2] = src[i * 4 + 2]; }
            }
            finally { c.Unmap(staging, 0); }
        }

        var sw = Stopwatch.StartNew();
        var spp = 0;
        var lastImage = -1.0;
        var max = Math.Max(1, req.MaxSamplesPerPixel);
        while (spp < max)
        {
            ct.ThrowIfCancellationRequested();
            var batch = Math.Min(4, max - spp);
            for (var b = 0; b < batch; b++)
            {
                p.Sample = (uint)spp++;
                c.UpdateSubresource(in p, cb);
                c.Dispatch((w + 7) / 8, (h + 7) / 8, 1);
            }
            dev.Finish();
            var now = sw.Elapsed.TotalSeconds;
            var done = now >= req.Seconds || spp >= max;
            if (onImage is not null && (now - lastImage >= 0.25 || done))
            {
                lastImage = now;
                ReadBack();
                onImage(new RayImage((int)w, (int)h, RayTracer.ToBgra(accum, (int)w, (int)h, spp), spp));
            }
            if (done) break;
        }
        var seconds = Math.Max(sw.Elapsed.TotalSeconds, 1e-6);
        ReadBack();
        return new RayResult((long)spp * pixels, seconds, spp, RayTracer.MeanLuminance(accum, pixels, spp));
    }
}
