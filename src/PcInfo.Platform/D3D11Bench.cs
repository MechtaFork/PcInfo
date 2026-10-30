using System.Diagnostics;
using System.Runtime.InteropServices;
using PcInfo.Core.Gpu;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace PcInfo.Platform;

/// <summary>
/// Тест видеокарты на DirectX 11 через Vortice (MIT): рисует в текстуру 1280×720 без окна, вычислительные шейдеры
/// для FP32/FP64, копирование буфера для памяти. Устройство создаётся на тест и освобождается в конце (закон: 20
/// прогонов без роста хэндлов). Ничего не устанавливает: DirectX и компилятор шейдеров есть в Windows.
/// </summary>
public sealed class D3D11Bench : IGpuBench
{
    public const int Width = 1280, Height = 720;

    public IReadOnlyList<GpuAdapterInfo> Adapters()
    {
        var list = new List<GpuAdapterInfo>();
        try
        {
            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            for (uint i = 0; factory.EnumAdapters1(i, out var adapter).Success; i++)
            {
                using (adapter)
                {
                    var d = adapter.Description1;
                    var software = (d.Flags & AdapterFlags.Software) != 0;
                    list.Add(new GpuAdapterInfo((int)i, d.Description.Trim(), (long)(nuint)d.DedicatedVideoMemory, software));
                }
            }
        }
        catch (Exception) { /* нет DXGI или ответ не прочитался - что успели */ }
        return list;
    }

    private sealed class Device : IDisposable
    {
        public ID3D11Device D = null!;
        public ID3D11DeviceContext C = null!;
        private ID3D11Query? _query;

        public static Device Create(int adapter)
        {
            var levels = new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 };
            IDXGIAdapter1? a = null;
            try
            {
                if (adapter >= 0)
                {
                    using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
                    if (factory.EnumAdapters1((uint)adapter, out a).Failure) throw new GpuUnavailableException("adapter " + adapter);
                }
                var r = D3D11.D3D11CreateDevice(a, a is null ? DriverType.Warp : DriverType.Unknown, DeviceCreationFlags.None, levels,
                    out ID3D11Device? device, out ID3D11DeviceContext? context);
                if (r.Failure || device is null || context is null) throw new GpuUnavailableException("D3D11CreateDevice " + r.Code.ToString("X8"));
                return new Device { D = device, C = context };
            }
            catch (Exception e) when (e is COMException or SharpGen.Runtime.SharpGenException or DllNotFoundException)
            {
                throw new GpuUnavailableException(e.Message);
            }
            finally { a?.Dispose(); }
        }

        /// <summary>Дождаться, пока видеокарта доделает всё отправленное.</summary>
        public void Finish()
        {
            _query ??= D.CreateQuery(new QueryDescription(QueryType.Event));
            C.End(_query);
            C.Flush();
            var sw = Stopwatch.StartNew();
            while (!C.IsDataAvailable(_query))
            {
                if (sw.Elapsed.TotalSeconds > 10) throw new GpuUnavailableException("GPU timeout");
                Thread.Yield();
            }
        }

        public void Dispose()
        {
            _query?.Dispose();
            C?.ClearState();
            C?.Flush();
            C?.Dispose();
            D?.Dispose();
        }
    }

    private static byte[] Compile(string src, string entry, string profile)
    {
        try { return Compiler.Compile(src, entry, "pcinfo.hlsl", profile, ShaderFlags.OptimizationLevel3).ToArray(); }
        catch (Exception e) { throw new GpuUnavailableException("shader " + entry + ": " + e.Message); }
    }

    // Геометрия без буферов вершин: треугольники строятся из SV_VertexID / SV_InstanceID.
    private const string SceneHlsl = """
        struct VsOut { float4 pos : SV_Position; float3 n : NORMAL; float2 uv : TEXCOORD0; };
        VsOut VsObjects(uint vid : SV_VertexID, uint iid : SV_InstanceID)
        {
            float a = iid * 0.61803398875 * 6.2831853;
            float r = frac(iid * 0.0001234 + 0.5);
            float2 c = float2(cos(a), sin(a)) * r;
            float2 corner = float2(vid == 1, vid == 2) * 0.02 - 0.01;
            VsOut o;
            o.pos = float4(c + corner, frac(iid * 0.37), 1);
            o.n = normalize(float3(corner, 0.05 + r));
            o.uv = corner * 50 + 0.5;
            return o;
        }
        VsOut VsFull(uint vid : SV_VertexID, uint iid : SV_InstanceID)
        {
            float2 uv = float2((vid << 1) & 2, vid & 2);
            VsOut o;
            o.pos = float4(uv * float2(2, -2) + float2(-1, 1), 0.5, 1);
            o.n = float3(0, 0, 1);
            o.uv = uv + iid * 0.01;
            return o;
        }
        float4 PsObjects(VsOut i) : SV_Target
        {
            float l = saturate(dot(i.n, normalize(float3(0.3, 0.5, 0.8))));
            return float4(i.uv * l, l, 1);
        }
        float4 PsLighting(VsOut i) : SV_Target
        {
            float3 c = 0;
            [loop] for (int k = 0; k < 24; k++)
            {
                float2 p = float2(sin(k * 1.7), cos(k * 2.3)) * 0.8;
                float d = length(i.uv - p * 0.5 - 0.5) + 0.05;
                float3 n = normalize(float3(i.uv - 0.5, 0.4));
                c += saturate(dot(n, normalize(float3(p, 1)))) / (d * d * 40) * float3(frac(k * 0.3), frac(k * 0.7), frac(k * 0.11));
            }
            return float4(c, 1);
        }
        float4 PsEffects(VsOut i) : SV_Target
        {
            float2 p = i.uv * 8;
            float v = 0;
            [loop] for (int k = 0; k < 48; k++)
            {
                p = float2(p.x * 0.8 - p.y * 0.6, p.x * 0.6 + p.y * 0.8) * 1.07 + 0.31;
                v += sin(p.x) * cos(p.y);
            }
            return float4(frac(v), frac(v * 1.3), frac(v * 1.7), 1);
        }
        """;

    public IReadOnlyList<double> RenderScene(int adapter, int scene, double seconds, CancellationToken ct, Action<double>? onFrame = null, int load = 1)
    {
        load = Math.Clamp(load, 1, 256);
        if (scene is < 0 or > 2) throw new ArgumentOutOfRangeException(nameof(scene));
        using var dev = Device.Create(adapter);
        using var tex = dev.D.CreateTexture2D(new Texture2DDescription(Format.R8G8B8A8_UNorm, Width, Height, 1, 1, BindFlags.RenderTarget));
        using var rtv = dev.D.CreateRenderTargetView(tex);
        var full = scene != 0;
        using var vs = dev.D.CreateVertexShader(Compile(SceneHlsl, full ? "VsFull" : "VsObjects", "vs_5_0"));
        using var ps = dev.D.CreatePixelShader(Compile(SceneHlsl, scene switch { 0 => "PsObjects", 1 => "PsLighting", _ => "PsEffects" }, "ps_5_0"));
        var c = dev.C;
        c.OMSetRenderTargets(rtv);
        c.RSSetViewport(new Viewport(0, 0, Width, Height));
        c.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        c.VSSetShader(vs);
        c.PSSetShader(ps);
        var times = new List<double>();
        var total = Stopwatch.StartNew();
        var frame = new Stopwatch();
        while (total.Elapsed.TotalSeconds < seconds || times.Count < 3)
        {
            ct.ThrowIfCancellationRequested();
            frame.Restart();
            c.ClearRenderTargetView(rtv, new Color4(0.05f, 0.05f, 0.08f, 1));
            if (full) c.DrawInstanced(3, (uint)(4 * load), 0, 0);   // 4 слоя на весь кадр (стресс - больше)
            else c.DrawInstanced(3, (uint)(200_000 * load), 0, 0);  // много мелких объектов
            dev.Finish();
            var ms = frame.Elapsed.TotalMilliseconds;
            if (times.Count < 200_000) times.Add(ms); // долгий стресс: времена дальше не копим, только сообщаем
            onFrame?.Invoke(ms);
        }
        return times;
    }

    private const string ComputeHlsl = """
        RWStructuredBuffer<float> outF : register(u0);
        [numthreads(256, 1, 1)]
        void Fp32(uint3 id : SV_DispatchThreadID)
        {
            float4 a = float4(id.x, 1, 2, 3) * 1e-6, b = a + 0.5, c = a + 0.25, d = a + 0.125;
            float4 m = 0.999999, k = 1e-7;
            [loop] for (int i = 0; i < 1024; i++) { a = a * m + k; b = b * m + k; c = c * m + k; d = d * m + k; }
            outF[id.x] = dot(a + b + c + d, 1);
        }
        StructuredBuffer<float> inF : register(t0);
        cbuffer P : register(b0) { float pa; float pb; uint iterations; uint count; };
        [numthreads(64, 1, 1)]
        void Check(uint3 id : SV_DispatchThreadID)
        {
            if (id.x >= count) return;
            float v = inF[id.x];
            [loop] for (uint i = 0; i < iterations; i++) v = mad(v, pa, pb);
            outF[id.x] = v;
        }
        """;

    private const uint CopyGroups = 16384;

    private const string CopyHlsl = """
        StructuredBuffer<uint4> src : register(t1);
        RWStructuredBuffer<uint4> dst : register(u1);
        [numthreads(256, 1, 1)]
        void Copy(uint3 id : SV_DispatchThreadID)
        {
            uint n, stride;
            src.GetDimensions(n, stride);
            for (uint i = id.x; i < n; i += 16384 * 256) dst[i] = src[i];
        }
        """;

    private const string Fp64Hlsl = """
        RWStructuredBuffer<float> outF : register(u0);
        [numthreads(256, 1, 1)]
        void Fp64(uint3 id : SV_DispatchThreadID)
        {
            double a = id.x * 1e-6, b = a + 0.5, m = 0.999999, k = 1e-7;
            [loop] for (int i = 0; i < 1024; i++) { a = a * m + k; b = b * m + k; }
            outF[id.x] = (float)(a + b);
        }
        """;

    public GpuComputeResult Compute(int adapter, double secondsPerTest, CancellationToken ct)
    {
        using var dev = Device.Create(adapter);
        const int groups = 1024, threads = groups * 256;
        using var outBuf = dev.D.CreateBuffer(new BufferDescription(threads * 4, BindFlags.UnorderedAccess, ResourceUsage.Default,
            CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 4));
        using var uav = dev.D.CreateUnorderedAccessView(outBuf);
        dev.C.CSSetUnorderedAccessView(0, uav);

        double Flops(byte[] code, double flopsPerThread)
        {
            using var cs = dev.D.CreateComputeShader(code);
            dev.C.CSSetShader(cs);
            dev.C.Dispatch(groups, 1, 1);
            dev.Finish(); // прогрев
            var sw = Stopwatch.StartNew();
            long dispatches = 0;
            while (sw.Elapsed.TotalSeconds < secondsPerTest)
            {
                ct.ThrowIfCancellationRequested();
                for (var i = 0; i < 4; i++) dev.C.Dispatch(groups, 1, 1);
                dev.Finish();
                dispatches += 4;
            }
            return dispatches * (double)threads * flopsPerThread / sw.Elapsed.TotalSeconds / 1e9;
        }

        var fp32 = Flops(Compile(ComputeHlsl, "Fp32", "cs_5_0"), 1024.0 * 4 * 4 * 2);
        double? fp64 = null;
        try
        {
            var doubles = dev.D.CheckFeatureSupport<FeatureDataDoubles>(Vortice.Direct3D11.Feature.Doubles);
            if (doubles.DoublePrecisionFloatShaderOps) fp64 = Flops(Compile(Fp64Hlsl, "Fp64", "cs_5_0"), 1024.0 * 2 * 2);
        }
        catch (GpuUnavailableException) { fp64 = null; }

        // Память: вычислительный шейдер копирует буфер 256 МБ в другой (чтение + запись видеопамяти). CopyResource
        // на этой карте шёл заметно медленнее (34 ГБ/с вместо сотен) - мерим шейдером, как AIDA64 GPGPU.
        const int size = 256 << 20;
        var desc = new BufferDescription(size, BindFlags.ShaderResource | BindFlags.UnorderedAccess, ResourceUsage.Default,
            CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 16);
        using var src = dev.D.CreateBuffer(desc);
        using var dst = dev.D.CreateBuffer(desc);
        using var srcView = dev.D.CreateShaderResourceView(src);
        using var dstView = dev.D.CreateUnorderedAccessView(dst);
        using var copy = dev.D.CreateComputeShader(Compile(CopyHlsl, "Copy", "cs_5_0"));
        dev.C.CSSetShader(copy);
        dev.C.CSSetShaderResource(1, srcView);
        dev.C.CSSetUnorderedAccessView(1, dstView);
        dev.C.Dispatch(CopyGroups, 1, 1);
        dev.Finish();
        var swm = Stopwatch.StartNew();
        long copies = 0;
        while (swm.Elapsed.TotalSeconds < secondsPerTest)
        {
            ct.ThrowIfCancellationRequested();
            for (var i = 0; i < 4; i++) dev.C.Dispatch(CopyGroups, 1, 1);
            dev.Finish();
            copies += 4;
        }
        var mem = copies * 2.0 * size / swm.Elapsed.TotalSeconds / 1e9;
        return new GpuComputeResult(fp32, fp64, mem);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CheckParams
    {
        public float A, B;
        public uint Iterations, Count;
    }

    public unsafe float[] ComputeCheck(int adapter, float[] x, float a, float b, int iterations)
    {
        using var dev = Device.Create(adapter);
        var n = Math.Max(1, x.Length);
        using var inBuf = dev.D.CreateBuffer((ReadOnlySpan<float>)(x.Length == 0 ? new float[1] : x), new BufferDescription((uint)(n * 4), BindFlags.ShaderResource,
            ResourceUsage.Default, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 4));
        using var outBuf = dev.D.CreateBuffer(new BufferDescription((uint)(n * 4), BindFlags.UnorderedAccess, ResourceUsage.Default,
            CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 4));
        var p = new CheckParams { A = a, B = b, Iterations = (uint)Math.Max(0, iterations), Count = (uint)x.Length };
        using var cb = dev.D.CreateBuffer(in p, new BufferDescription(16, BindFlags.ConstantBuffer, ResourceUsage.Default));
        using var srv = dev.D.CreateShaderResourceView(inBuf);
        using var uav = dev.D.CreateUnorderedAccessView(outBuf);
        using var cs = dev.D.CreateComputeShader(Compile(ComputeHlsl, "Check", "cs_5_0"));
        var c = dev.C;
        c.CSSetShader(cs);
        c.CSSetShaderResource(0, srv);
        c.CSSetUnorderedAccessView(0, uav);
        c.CSSetConstantBuffer(0, cb);
        c.Dispatch((uint)((n + 63) / 64), 1, 1);
        using var staging = dev.D.CreateBuffer(new BufferDescription((uint)(n * 4), BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read,
            ResourceOptionFlags.BufferStructured, 4));
        c.CopyResource(staging, outBuf);
        var map = c.Map(staging, 0, MapMode.Read);
        try
        {
            var result = new float[x.Length];
            new Span<float>((void*)map.DataPointer, x.Length).CopyTo(result);
            return result;
        }
        finally { c.Unmap(staging, 0); }
    }
}
