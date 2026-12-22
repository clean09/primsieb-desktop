using System.Numerics;
using System.Runtime.InteropServices;
using PrimSieb.MathLab;
using Vortice.Direct3D12;
using Vortice.DXGI;

namespace PrimSieb.Singularity;

/// <summary>Bild für die Einblendung (vormultipliziertes BGRA), wird nur bei Änderung hochgeladen.</summary>
public sealed class HudImage
{
    public int W, H, X, Y, Version;
    public byte[] Pbgra = Array.Empty<byte>();
}

/// <summary>Swapchain eines Fensters (Flip-Modell). Das fertige Bild wird direkt hineinkopiert – kein Umweg über die CPU.</summary>
public sealed class SwapTarget : IDisposable
{
    public IDXGISwapChain3 Chain;
    public ID3D12Resource[] Buffers;
    public int W, H;
    public bool Tearing;
    public void Dispose() { foreach (var b in Buffers ?? Array.Empty<ID3D12Resource>()) b?.Dispose(); Chain?.Dispose(); }
}

/// <summary>
/// Der Singularitäts-Renderer (Direct3D 12). Ein Bild:
///  1. Partikel der Scheibe bewegen und in die Dichtetextur eintragen, Asteroiden-BVH neu bauen (RT-Kerne)
///  2. N Durchgänge Raytracing in interner Auflösung (gekrümmte Lichtstrahlen, Volumenscheibe, Jets, Brocken)
///  3. Hochskalieren auf die Zielauflösung: neuronales Netz über DirectML (XMX/Tensor-Kerne) oder bikubisch
///  4. Bloom-Pyramide, Linsen-Geister, anamorphe Streifen, Vignette, Filmkorn, ACES, HUD
///  5. in die Swapchain kopieren oder für die Anzeige im Programm zurücklesen
/// Zwei Bilder sind gleichzeitig in Arbeit (während die GPU Bild N rechnet, bereitet die CPU Bild N+1 vor).
/// </summary>
public sealed unsafe class SingRenderer : IDisposable
{
    public const int MaxSamples = 64, TexR = 128, TexP = 512, MaxMeteors = 16, MaxHot = 48, ParticleCount = 1_048_576, Rocks = 40_000;
    const int CbStride = 512, HudMax = 1400 * 420 * 4;
    /// <summary>Teilchen-Jets: Anzahl, Volumen (quer × Höhe × quer), Länge.</summary>
    public const int JetN = 131_072, JNX = 48, JNY = 640, JNZ = 48;
    public const float JetYMax = 160, JetW0 = 4.0f, JetW1 = 0.18f;
    /// <summary>Stern aus Teilchen: Volumen (Zellen), Teilchengitter (Kantenlänge).</summary>
    public const int SNX = 256, SNY = 96, SNZ = 256, SLat = GiantStar.Lat;

    public readonly ID3D12Device5 Device;
    public readonly ID3D12CommandQueue Queue;
    public readonly bool Rt;
    public readonly string AdapterName;
    public readonly int AdapterIndex;
    readonly ID3D12CommandAllocator _setupAlloc;
    readonly ID3D12GraphicsCommandList4 _list;
    readonly ID3D12Fence _fence;
    readonly AutoResetEvent _ev = new(false);
    ulong _fv;
    readonly ID3D12RootSignature _rs;
    readonly Dictionary<string, ID3D12PipelineState> _pso = new();
    readonly List<ID3D12Resource> _all = new();
    readonly AsteroidBelt _belt;
    readonly SrWeights _weights;
    NeuralUpscaler _sr;
    readonly LoadGovernor _gov = new(1, MaxSamples, q => q);

    sealed class Slot
    {
        public ID3D12CommandAllocator Alloc;
        public ID3D12Resource Cb, Met, Hot, Hud, RbStats, RbOut, HydroCb, SimCb, RbFlux, RbBox, Sol, SolDots;
        public bool BoxPending;
        public byte* CbPtr, MetPtr, HotPtr, HudPtr, HydroPtr, SimPtr, SolPtr, SolDotsPtr;
        public double FluxDt;
        public ulong Fence;
        public int Samples, HudVersion = -1;
        public bool Pending;
    }
    readonly Slot[] _slots = { new(), new() };
    int _slot;

    readonly ID3D12Resource _stats, _zero, _pos, _vel, _diskTex, _hotTex, _hud, _dummy;
    // Teilchen-Jets und Stern aus Teilchen (Particles.hlsl)
    readonly ID3D12Resource _jetP, _jetAcc, _flux, _starP, _starAcc, _starTab, _bricks, _starBox, _boxInit;
    ID3D12Resource _jetVol, _starVol, _starTabUp, _nebField, _nebLight, _nebFlow;
    byte* _starTabPtr;
    int _jetHead, _starTabVer = -1;
    double _jetReservoir, _starTauPrev = -1;
    bool _starReset = true;
    uint _jetSeed;
    ID3D12Resource _accum, _hi, _tIn, _tOut, _out, _skyDir;
    readonly List<(ID3D12Resource buf, int w, int h)> _bloom = new();
    public int OutW { get; private set; }
    public int OutH { get; private set; }
    public int InW { get; private set; }
    public int InH { get; private set; }
    int _pitch;                                                   // Zeilenabstand des Ausgabepuffers in uint (256-Byte-ausgerichtet)
    uint _frame;
    bool _neuralSize;

    // Meteoriten und Einschlag-Flecken des nächsten Bildes
    public readonly float[] Meteors = new float[MaxMeteors * 24], Hot = new float[MaxHot * 4];
    public int MeteorCount, HotCount;
    /// <summary>Szene-Objekte (Riesenstern bzw. Pulsar), liegen im Meteoritenpuffer ab float4-Index <see cref="ObjBase"/>.</summary>
    public const int ObjBase = MaxMeteors * 6, ObjMax = GiantStar.Node0 + GiantStar.MaxNodes * 3;
    public readonly float[] Objects = new float[ObjMax * 4];
    /// <summary>Raumschiff (4 float4), liegt hinter den Objekten.</summary>
    public const int ShipBase = ObjBase + ObjMax;
    public readonly float[] ShipData = new float[16];
    /// <summary>Jet-Knoten (Anzahl in [0], dann je Knoten 4 Werte), liegen hinter dem Raumschiff.</summary>
    public readonly float[] Knots = new float[(1 + 12) * 4];

    // ------------------------------------------------------------------ Gasströmung (Hydro.hlsl)
    /// <summary>Auflösungsstufen der Gasströmung (Zellen radial; im Winkel doppelt so viele).</summary>
    public static readonly int[] HydroLevels = { 192, 288, 384 };
    public const int HydroMaxNR = 384;
    public const double HydroRMax = 64;
    public int HydroNR { get; private set; } = 192;
    public int HydroNP => HydroNR * 2;
    public double HydroRMin { get; private set; } = 2.1;
    double _hydroRg = 1;
    byte* _hInitPtr;
    ID3D12Resource _hA, _hB, _hInit;
    bool _hydroReset = true;
    double _hydroLastTime = double.NaN, _hydroT;
    /// <summary>Stern und Quellen für die Gasströmung (vom Aufrufer je Bild gesetzt): siehe Hydro.hlsl P[1], P[2].xy, P[4…].</summary>
    public float StarX, StarZ, StarQ, StarSoft, IndX, IndZ;
    public const int MaxInj = 13;                                  // P[4 … 29] (P[31] = Gittergröße – nicht überschreiben!)
    public readonly float[] HydroInj = new float[MaxInj * 8];
    /// <summary>Gasmenge der Scheibe (Regler): skaliert Zufluss und Startdichte.</summary>
    public double HydroAmount = 1;
    public int HydroInjCount;
    /// <summary>Zeitraffer der Strömung (Riesenstern: so schnell wie seine Bahn) und Masse des Lochs im Gitter.</summary>
    public double HydroSpeed = 1, HydroMass = 1;
    public bool HydroFeed = true;
    /// <summary>Gasschub von außen (Knopf „Nachfüllen“): klingt mit der Zeit ab.</summary>
    public double HydroBurst;
    public void ResetHydro() => _hydroReset = true;

    /// <summary>Massenstrom ins Loch (Gas, das die innerste stabile Bahn unterschreitet), je r_s/c – aus der Gasströmung gemessen.</summary>
    public double LastInflow { get; private set; }
    /// <summary>Teilchen der Jets, die zuletzt neu geboren wurden (je Bild).</summary>
    public int LastJetSpawn { get; private set; }

    /// <summary>Stern aus Teilchen: vom <see cref="GiantStar"/> je Bild gesetzt (Ablauf, Tabelle, Volumen in Gitter-Einheiten).</summary>
    public sealed class StarSim
    {
        public bool On;
        public double Tau, K2 = 8, Teff, Bright, Q, Release, Wind, TearA, TearB, MassFactor = 1, L0 = 1;
        public int Kind, TableVersion = -1, TableLen;
        public float[] Table = Array.Empty<float>();
        public double TabStep = 0.5;
        public System.Numerics.Vector3 BoxMin, BoxMax;
        /// <summary>Von der GPU gemessener Hüllquader aller sichtbaren Teilchen (Gitter-Einheiten), ein, zwei Bilder alt.</summary>
        public System.Numerics.Vector3 MeasuredMin, MeasuredMax;
        public bool Measured;
    }
    public readonly StarSim Star = new();
    public void ResetStar() => _starReset = true;

    /// <summary>Sternenleben: Szenendaten (16 float4, siehe Singularity.hlsl „Sternenleben“) und Teilchen-Volumen.</summary>
    public readonly float[] Life = new float[80 * 4];          // 16 Grundwerte + Wind (16) + Begleiter (17, 18) + Nebel (19–27) + Supernova (28) + Darstellung (29) + 24 Sterne (30–77) + Planetenbahnen (78, 79)
    public bool LifeVolumeOn;
    public int LifeLook;
    public float LifeProg, LifeRs, LifeBip;
    public System.Numerics.Vector4 LifeP;
    public float LifeBox = 46;
    public const int LifeN = 262_144, LNX = 128, LNY = 96, LNZ = 128;   // Teilausschnitt des Volumens: fast würfelförmige Zellen
    /// <summary>Nebel-Engine: Würfel aus NebN³ Zellen (Feld + Licht), an = in diesem Bild neu erzeugen und zeichnen.</summary>
    public const int NebN = 256, FlowN = 64;
    public bool NebOn;
    /// <summary>Photoverdampfung: so viele Abtrag-Schritte soll das Feld insgesamt haben (wächst mit dem Alter), je Bild höchstens NebErodePerFrame.</summary>
    public int NebErodeTarget, NebErodePerFrame = 1;      // 256³: ein Abtragschritt je Bild (Licht durch das ganze Feld)
    /// <summary>Sternenleben: Strahlen erst jenseits dieses Abstands als entkommen werten (Planetenbahnen weit draußen).</summary>
    public double LifeEscape;
    int _nebIter;

    /// <summary>Sonnensystem (Solar.hlsl): Kopf + Körper + Kometen als float4 (Länge in Floats), Punkte je 2 float4.</summary>
    public const int SolarMax = 2048, SolarDotMax = 90_000;
    public readonly float[] Solar = new float[SolarMax * 4];
    public int SolarLen;
    public readonly float[] SolarDots = new float[SolarDotMax * 8];
    public int SolarDotCount;
    ID3D12Resource _solAcc, _solEarth, _solTex, _solSky;
    /// <summary>Sonnensystem: echte Karten hochgeladen (Planeten-Array, Himmel).</summary>
    public bool SolarHasTex { get; private set; }
    public bool SolarHasSky { get; private set; }

    /// <summary>Planetenkarten (Array mit Mip-Stufen) und Himmel einmalig hochladen. Aufruf vom Renderthread, zwischen zwei Bildern.</summary>
    public void UploadSolarTextures(PrimSieb.Solar.SolarTextures t)
    {
        if (t == null || SolarHasTex) return;
        Drain();
        if (_listOpen) { _list.Close(); _listOpen = false; }
        _setupAlloc.Reset(); _list.Reset(_setupAlloc, null); _listOpen = true;
        uint inc = Device.GetDescriptorHandleIncrementSize(DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView);
        var uploads = new List<ID3D12Resource>();
        ID3D12Resource Upload(int w, int h, int layers, Func<int, byte[][]> mipsOf)
        {
            int mips = (mipsOf(0) ?? Enumerable.Range(0, layers).Select(mipsOf).First(x => x != null)).Length;
            var tex = Device.CreateCommittedResource(new HeapProperties(HeapType.Default), HeapFlags.None,
                ResourceDescription.Texture2D(Format.R8G8B8A8_UNorm_SRgb, (uint)w, (uint)h, (ushort)layers, (ushort)mips), ResourceStates.CopyDest);
            _all.Add(tex);
            // Gesamtgröße: je Stufe Zeilen auf 256 Byte, Stufen auf 512 Byte ausgerichtet
            long total = 0;
            for (int l = 0; l < layers; l++) for (int m = 0; m < mips; m++) { int mw = Math.Max(1, w >> m), mh = Math.Max(1, h >> m); total = (total + 511) & ~511L; total += (long)((mw * 4 + 255) & ~255) * mh; }
            var up = Map(total, out byte* p); uploads.Add(up);
            long off = 0;
            for (int l = 0; l < layers; l++)
            {
                var lm = mipsOf(l);
                for (int m = 0; m < mips; m++)
                {
                    int mw = Math.Max(1, w >> m), mh = Math.Max(1, h >> m), pitch = (mw * 4 + 255) & ~255;
                    off = (off + 511) & ~511L;
                    if (lm != null) fixed (byte* src = lm[m]) for (int y = 0; y < mh; y++) Buffer.MemoryCopy(src + (long)y * mw * 4, p + off + (long)y * pitch, pitch, mw * 4);
                    else new Span<byte>(p + off, pitch * mh).Fill(0);
                    var fp = new PlacedSubresourceFootPrint { Offset = (ulong)off, Footprint = new SubresourceFootPrint(Format.R8G8B8A8_UNorm_SRgb, (uint)mw, (uint)mh, 1, (uint)pitch) };
                    _list.CopyTextureRegion(new TextureCopyLocation(tex, (uint)(l * mips + m)), 0, 0, 0, new TextureCopyLocation(up, fp), null);
                    off += (long)pitch * mh;
                }
            }
            _list.ResourceBarrier(ResourceBarrier.BarrierTransition(tex, ResourceStates.CopyDest, ResourceStates.NonPixelShaderResource));
            return tex;
        }
        var first = t.Mips.First(m => m != null);
        _solTex = Upload(PrimSieb.Solar.SolarTextures.W, PrimSieb.Solar.SolarTextures.H, t.Mips.Length, l => t.Mips[l]);      // fehlende Ebene: schwarz
        var h = _srvHeap.GetCPUDescriptorHandleForHeapStart(); h.Ptr += (nuint)(inc * 12);
        Device.CreateShaderResourceView(_solTex, new ShaderResourceViewDescription { Format = Format.R8G8B8A8_UNorm_SRgb, ViewDimension = ShaderResourceViewDimension.Texture2DArray,
            Shader4ComponentMapping = ShaderComponentMapping.Default, Texture2DArray = new Texture2DArrayShaderResourceView { MipLevels = (uint)first.Length, ArraySize = (uint)t.Mips.Length } }, h);
        if (t.SkyMips != null)
        {
            _solSky = Upload(PrimSieb.Solar.SolarTextures.SkyW, PrimSieb.Solar.SolarTextures.SkyH, 1, _ => t.SkyMips);
            h.Ptr += inc;
            Device.CreateShaderResourceView(_solSky, new ShaderResourceViewDescription { Format = Format.R8G8B8A8_UNorm_SRgb, ViewDimension = ShaderResourceViewDimension.Texture2D,
                Shader4ComponentMapping = ShaderComponentMapping.Default, Texture2D = new Texture2DShaderResourceView { MipLevels = (uint)t.SkyMips.Length } }, h);
            SolarHasSky = true;
        }
        ExecuteAndWait();
        foreach (var u in uploads) { _all.Remove(u); u.Dispose(); }
        SolarHasTex = true;
    }
    /// <summary>Weltkarte der Erde (Solar.EarthMap), einmal hochgeladen.</summary>
    public byte[] SolarEarthMap;

    // Ergebnis des zuletzt gelieferten Bildes
    public long LastSteps, LastRayQueries;
    public int LastSamples;
    public bool NeuralAvailable => _weights != null;
    public bool NeuralActive => _sr != null;
    public string NeuralInfo => _sr?.Info ?? (_weights == null ? "keine Gewichte" : "aus");
    public string NeuralError { get; private set; }
    public SrWeights Weights => _weights;
    public long NeuralMacsPerFrame => _sr?.MacsPerFrame ?? 0;

    // ------------------------------------------------------------------------------------------------ Aufbau
    /// <summary>Grafikkarte mit Direct3D 12 wählen: bevorzugt die mit Raytracing (DXR 1.1), sonst die erste.</summary>
    public static (int adapter, bool rt, string name) Pick()
    {
        int first = -1; string firstName = "";
        using var f = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (uint i = 0; f.EnumAdapters1(i, out IDXGIAdapter1 a).Success; i++)
        {
            using (a)
            {
                if ((a.Description1.Flags & AdapterFlags.Software) != 0) continue;
                if (D3D12.D3D12CreateDevice(a, Vortice.Direct3D.FeatureLevel.Level_12_0, out ID3D12Device5 d).Failure || d == null) continue;
                using (d)
                {
                    string name = a.Description1.Description.Trim();
                    if (first < 0) { first = (int)i; firstName = name; }
                    var o5 = d.CheckFeatureSupport<FeatureDataD3D12Options5>(Vortice.Direct3D12.Feature.Options5);
                    if (o5.RaytracingTier >= RaytracingTier.Tier1_1) return ((int)i, true, name);
                }
            }
        }
        return (first, false, firstName);
    }

    public SingRenderer(int adapterIndex = -1, bool allowRt = true)
    {
        bool rt = false;
        if (adapterIndex < 0) { var p = Pick(); adapterIndex = p.adapter; rt = p.rt; }
        if (adapterIndex < 0) throw new InvalidOperationException("Keine Grafikkarte mit Direct3D 12 gefunden.");
        AdapterIndex = adapterIndex;
        using (var f = DXGI.CreateDXGIFactory1<IDXGIFactory1>())
        {
            f.EnumAdapters1((uint)adapterIndex, out IDXGIAdapter1 adapter).CheckError();
            using (adapter)
            {
                AdapterName = adapter.Description1.Description.Trim();
                D3D12.D3D12CreateDevice(adapter, Vortice.Direct3D.FeatureLevel.Level_12_0, out Device).CheckError();
            }
        }
        var o5 = Device.CheckFeatureSupport<FeatureDataD3D12Options5>(Vortice.Direct3D12.Feature.Options5);
        Rt = allowRt && o5.RaytracingTier >= RaytracingTier.Tier1_1;

        Queue = Device.CreateCommandQueue(new CommandQueueDescription(CommandListType.Direct, CommandQueuePriority.High));
        _setupAlloc = Device.CreateCommandAllocator(CommandListType.Direct);
        _list = Device.CreateCommandList<ID3D12GraphicsCommandList4>(0, CommandListType.Direct, _setupAlloc, null);
        _fence = Device.CreateFence(0);

        // Root-Signatur: alles als Root-Deskriptoren, dazu 16 Root-Konstanten für die Nachbearbeitung
        var prm = new List<RootParameter1>
        {
            new(RootParameterType.ConstantBufferView, new RootDescriptor1(0, 0), ShaderVisibility.All),
            new(new RootConstants(1, 0, 16), ShaderVisibility.All),
        };
        for (uint t = 0; t < 6; t++) prm.Add(new RootParameter1(RootParameterType.ShaderResourceView, new RootDescriptor1(t, 0), ShaderVisibility.All));
        for (uint u = 0; u < 6; u++) prm.Add(new RootParameter1(RootParameterType.UnorderedAccessView, new RootDescriptor1(u, 0), ShaderVisibility.All));
        // [14] Rausch-Textur (t0, space1), Gasvolumen aus Blender (t1), Stern- und Jet-Volumen (t2, t3) mit Samplern s0 (wiederholend) und s1 (Rand)
        prm.Add(new RootParameter1(new RootDescriptorTable1(new DescriptorRange1(DescriptorRangeType.ShaderResourceView, 4, 0, 1)), ShaderVisibility.All));
        // [15] Stern- und Jet-Volumen zum Beschreiben (u0, u1, space1) · [16], [17] weitere Puffer (t6, t7)
        prm.Add(new RootParameter1(new RootDescriptorTable1(new DescriptorRange1(DescriptorRangeType.UnorderedAccessView, 2, 0, 1)), ShaderVisibility.All));
        prm.Add(new RootParameter1(RootParameterType.ShaderResourceView, new RootDescriptor1(6, 0), ShaderVisibility.All));
        prm.Add(new RootParameter1(RootParameterType.ShaderResourceView, new RootDescriptor1(7, 0), ShaderVisibility.All));
        // [18] Nebel: Feld, Licht, Strömung lesen (t4–t6, space1) · [19] beschreiben (u2–u4, space1) – Heap-Plätze 6–8 bzw. 9–11
        prm.Add(new RootParameter1(new RootDescriptorTable1(new DescriptorRange1(DescriptorRangeType.ShaderResourceView, 3, 4, 1)), ShaderVisibility.All));
        prm.Add(new RootParameter1(new RootDescriptorTable1(new DescriptorRange1(DescriptorRangeType.UnorderedAccessView, 3, 2, 1)), ShaderVisibility.All));
        // [20] Sonnensystem: Planetenkarten (Texture2DArray, t7 space1) und Himmel (Texture2D, t8 space1) – Heap-Plätze 12, 13
        prm.Add(new RootParameter1(new RootDescriptorTable1(new DescriptorRange1(DescriptorRangeType.ShaderResourceView, 2, 7, 1)), ShaderVisibility.All));
        var sampler = new StaticSamplerDescription
        {
            Filter = Filter.MinMagMipLinear, AddressU = TextureAddressMode.Wrap, AddressV = TextureAddressMode.Wrap, AddressW = TextureAddressMode.Wrap,
            MaxLOD = float.MaxValue, ShaderRegister = 0, RegisterSpace = 0, ShaderVisibility = ShaderVisibility.All, ComparisonFunction = ComparisonFunction.Never,
        };
        var clamp = sampler;
        clamp.AddressU = clamp.AddressV = clamp.AddressW = TextureAddressMode.Clamp; clamp.ShaderRegister = 1;
        _rs = Device.CreateRootSignature(new RootSignatureDescription1(RootSignatureFlags.None, prm.ToArray(), new[] { sampler, clamp }));
        foreach (var n in new[] { "trace", "trace_lean", "probe", "particles", "hydro", "deposit", "decay", "hotspots", "srIn", "srOut", "upscale", "bloomDown", "bloomUp", "composite",
                                  "hydroInflow", "jetSim", "jetResolve", "starSim", "starResolve", "lifeSim", "nebGen", "nebLight", "nebErode", "nebFlow",
                                  "solar", "solarDots", "solarClear" })
            _pso[n] = Device.CreateComputePipelineState(new ComputePipelineStateDescription { RootSignature = _rs, ComputeShader = LoadShader(n) });
        if (Rt) foreach (var n in new[] { "trace_rt", "trace_rt_lean" })
                _pso[n] = Device.CreateComputePipelineState(new ComputePipelineStateDescription { RootSignature = _rs, ComputeShader = LoadShader(n) });

        _dummy = Buf(256);
        _stats = Buf(MaxSamples * 8);
        _zero = Buf(Math.Max(MaxSamples * 8, TexR * TexP * 4), HeapType.Upload);
        void* zp; _zero.Map(0, null, &zp).CheckError(); new Span<byte>(zp, TexR * TexP * 4).Clear(); _zero.Unmap(0);
        _diskTex = Buf(TexR * TexP * 4);
        _hotTex = Buf(TexR * TexP * 16);
        _hud = Buf(HudMax);
        _pos = Buf(ParticleCount * 16L); _vel = Buf(ParticleCount * 16L);
        long hmax = HydroMaxNR * HydroMaxNR * 2 * 16L;
        _hA = Buf(hmax); _hB = Buf(hmax);
        _hInit = Map(hmax, out _hInitPtr);
        _flux = Buf(256);
        _jetP = Buf(JetN * 32L); _jetAcc = Buf((long)JNX * JNY * JNZ * 4);
        _starP = Buf((long)SLat * SLat * SLat * 32); _starAcc = Buf((long)SNX * SNY * SNZ * 12); _starBox = Buf(256);
        _boxInit = Map(256, out byte* bip); { var bu = (uint*)bip; for (int q = 0; q < 3; q++) { bu[q] = 0xFFFFFFFFu; bu[q + 3] = 0; } }
        _starTab = Buf(8192 * 32); _starTabUp = Map(8192 * 32, out _starTabPtr);
        _bricks = Buf(((SNX + 7) / 8) * ((SNY + 7) / 8) * ((SNZ + 7) / 8) * 4L);
        foreach (var s in _slots)
        {
            s.Alloc = Device.CreateCommandAllocator(CommandListType.Direct);
            s.Cb = Map(CbStride * MaxSamples, out s.CbPtr);
            s.Met = Map((ObjBase + ObjMax + 4 + 13) * 16, out s.MetPtr);
            s.Hot = Map(MaxHot * 16, out s.HotPtr);
            s.HydroCb = Map(512, out s.HydroPtr);
            s.SimCb = Map(1024, out s.SimPtr);
            s.RbFlux = Buf(256, HeapType.Readback);
            s.RbBox = Buf(256, HeapType.Readback);
            s.Hud = Map(HudMax, out s.HudPtr);
            s.RbStats = Buf(MaxSamples * 8, HeapType.Readback);
        }
        CreateNoiseTexture();
        // Anfangszustand: Dichtetextur leer, Partikel auf Kepler-Bahnen
        Copy(_diskTex, _zero, TexR * TexP * 4);
        InitParticles();
        InitJets();
        ExecuteAndWait();
        if (Rt) _belt = new AsteroidBelt(Device, _list, ExecuteAndWait, Rocks);
        try { _weights = SrWeights.Embedded(); } catch { _weights = null; }
    }

    ID3D12Resource _noise;
    ID3D12DescriptorHeap _srvHeap;

    /// <summary>Gitter der Zufallswerte (128³, 16 Bit) als 3D-Textur – dieselbe Hash-Funktion wie im Shader.</summary>
    void CreateNoiseTexture()
    {
        const int N = 128;
        _noise = Device.CreateCommittedResource(new HeapProperties(HeapType.Default), HeapFlags.None,
            ResourceDescription.Texture3D(Format.R16_UNorm, N, N, N, 1), ResourceStates.CopyDest);
        _all.Add(_noise);
        var up = Map(N * N * N * 2L, out byte* p);
        static uint Hash(uint x) { x ^= x >> 16; x *= 0x7feb352du; x ^= x >> 15; x *= 0x846ca68bu; x ^= x >> 16; return x; }
        var d = (ushort*)p;
        Parallel.For(0, N, z =>
        {
            for (int y = 0; y < N; y++)
                for (int x = 0; x < N; x++)
                {
                    uint h = Hash((uint)x * 73856093u ^ (uint)y * 19349663u ^ (uint)z * 83492791u) & 0xFFFFFF;
                    d[((long)z * N + y) * N + x] = (ushort)(h / 16777216.0 * 65535.0 + 0.5);
                }
        });
        var fp = new PlacedSubresourceFootPrint { Offset = 0, Footprint = new SubresourceFootPrint(Format.R16_UNorm, N, N, N, N * 2) };
        _list.CopyTextureRegion(new TextureCopyLocation(_noise, 0), 0, 0, 0, new TextureCopyLocation(up, fp), null);
        _list.ResourceBarrier(ResourceBarrier.BarrierTransition(_noise, ResourceStates.CopyDest, ResourceStates.NonPixelShaderResource));
        _srvHeap = Device.CreateDescriptorHeap(new DescriptorHeapDescription(DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView, 14, DescriptorHeapFlags.ShaderVisible));
        // Plätze 12/13: Sonnensystem (Planetenkarten-Array, Himmel) – bis zum Hochladen leere Ansichten (lesen 0)
        {
            uint inc0 = Device.GetDescriptorHandleIncrementSize(DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView);
            var hh = _srvHeap.GetCPUDescriptorHandleForHeapStart(); hh.Ptr += (nuint)(inc0 * 12);
            Device.CreateShaderResourceView(null, new ShaderResourceViewDescription { Format = Format.R8G8B8A8_UNorm_SRgb, ViewDimension = ShaderResourceViewDimension.Texture2DArray,
                Shader4ComponentMapping = ShaderComponentMapping.Default, Texture2DArray = new Texture2DArrayShaderResourceView { MipLevels = 1, ArraySize = 1 } }, hh);
            hh.Ptr += inc0;
            Device.CreateShaderResourceView(null, new ShaderResourceViewDescription { Format = Format.R8G8B8A8_UNorm_SRgb, ViewDimension = ShaderResourceViewDimension.Texture2D,
                Shader4ComponentMapping = ShaderComponentMapping.Default, Texture2D = new Texture2DShaderResourceView { MipLevels = 1 } }, hh);
        }
        Device.CreateShaderResourceView(_noise, new ShaderResourceViewDescription
        {
            Format = Format.R16_UNorm, ViewDimension = ShaderResourceViewDimension.Texture3D,
            Shader4ComponentMapping = ShaderComponentMapping.Default, Texture3D = new Texture3DShaderResourceView { MipLevels = 1 },
        }, _srvHeap.GetCPUDescriptorHandleForHeapStart());
        _noiseUpload = up;
        CreateGasTexture();
        CreateVolumes();
    }
    ID3D12Resource _noiseUpload, _gas, _gasUpload;

    /// <summary>
    /// Turbulentes Gasvolumen (in Blender mit Mantaflow simuliert, siehe Tools/gas_volume.py) als 8-Bit-3D-Textur.
    /// Fehlt es, wird ein gleichförmiges Volumen benutzt (die Szenen sehen dann glatter aus, funktionieren aber).
    /// </summary>
    void CreateGasTexture()
    {
        byte[] data = null; int n = 4;
        try
        {
            using var st = typeof(SingRenderer).Assembly.GetManifestResourceStream("PrimSieb.Singularity.gas_volume.bin");
            if (st != null)
            {
                var b = new byte[st.Length]; st.ReadExactly(b);
                if (b.Length > 8 && b[0] == 'G' && b[1] == 'A' && b[2] == 'S' && b[3] == 'V')
                {
                    int m = BitConverter.ToInt32(b, 4);
                    if (m > 0 && b.Length >= 8 + (long)m * m * m) { n = m; data = b; }
                }
            }
        }
        catch { data = null; }
        GasVolume = data != null;
        _gas = Device.CreateCommittedResource(new HeapProperties(HeapType.Default), HeapFlags.None,
            ResourceDescription.Texture3D(Format.R8_UNorm, (uint)n, (uint)n, (ushort)n, 1), ResourceStates.CopyDest);
        _all.Add(_gas);
        int pitch = (n + 255) / 256 * 256;                       // Zeilen müssen auf 256 Byte ausgerichtet sein
        _gasUpload = Map((long)pitch * n * n, out byte* p);
        for (int z = 0; z < n; z++)
            for (int y = 0; y < n; y++)
            {
                byte* row = p + ((long)z * n + y) * pitch;
                if (data != null) fixed (byte* src = &data[8 + ((long)z * n + y) * n]) Buffer.MemoryCopy(src, row, n, n);
                else new Span<byte>(row, n).Fill(128);
            }
        var fp = new PlacedSubresourceFootPrint { Offset = 0, Footprint = new SubresourceFootPrint(Format.R8_UNorm, (uint)n, (uint)n, (uint)n, (uint)pitch) };
        _list.CopyTextureRegion(new TextureCopyLocation(_gas, 0), 0, 0, 0, new TextureCopyLocation(_gasUpload, fp), null);
        _list.ResourceBarrier(ResourceBarrier.BarrierTransition(_gas, ResourceStates.CopyDest, ResourceStates.NonPixelShaderResource));
        var h = _srvHeap.GetCPUDescriptorHandleForHeapStart();
        h.Ptr += Device.GetDescriptorHandleIncrementSize(DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView);
        Device.CreateShaderResourceView(_gas, new ShaderResourceViewDescription
        {
            Format = Format.R8_UNorm, ViewDimension = ShaderResourceViewDimension.Texture3D,
            Shader4ComponentMapping = ShaderComponentMapping.Default, Texture3D = new Texture3DShaderResourceView { MipLevels = 1 },
        }, h);
    }

    /// <summary>
    /// 3D-Texturen der Teilchen-Systeme: Stern (Dichte, Temperatur; R16G16) und Jets (Dichte; R16). Beschrieben von den
    /// Auflöse-Durchgängen (UAV, Tabelle [15]), gelesen vom Raytracer mit linearem Filtern (SRV, Tabelle [14]).
    /// </summary>
    void CreateVolumes()
    {
        uint inc = Device.GetDescriptorHandleIncrementSize(DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView);
        var h0 = _srvHeap.GetCPUDescriptorHandleForHeapStart();
        ID3D12Resource Vol(Format f, int w, int h, int d, int srvSlot, int uavSlot)
        {
            var r = Device.CreateCommittedResource(new HeapProperties(HeapType.Default), HeapFlags.None,
                ResourceDescription.Texture3D(f, (uint)w, (uint)h, (ushort)d, 1, ResourceFlags.AllowUnorderedAccess), ResourceStates.NonPixelShaderResource);
            _all.Add(r);
            var hs = h0; hs.Ptr += (nuint)(inc * srvSlot);
            Device.CreateShaderResourceView(r, new ShaderResourceViewDescription
            {
                Format = f, ViewDimension = ShaderResourceViewDimension.Texture3D, Shader4ComponentMapping = ShaderComponentMapping.Default,
                Texture3D = new Texture3DShaderResourceView { MipLevels = 1 },
            }, hs);
            var hu = h0; hu.Ptr += (nuint)(inc * uavSlot);
            Device.CreateUnorderedAccessView(r, null, new UnorderedAccessViewDescription
            {
                Format = f, ViewDimension = UnorderedAccessViewDimension.Texture3D, Texture3D = new Texture3DUnorderedAccessView { MipSlice = 0, FirstWSlice = 0, WSize = (uint)d },
            }, hu);
            return r;
        }
        _starVol = Vol(Format.R16G16B16A16_Float, SNX, SNY, SNZ, 2, 4);
        _jetVol = Vol(Format.R16_Float, JNX, JNY, JNZ, 3, 5);
        _nebField = Vol(Format.R16G16B16A16_Float, NebN, NebN, NebN, 6, 9);
        _nebLight = Vol(Format.R16G16B16A16_Float, NebN, NebN, NebN, 7, 10);
        _nebFlow = Vol(Format.R16G16B16A16_Float, FlowN, FlowN, FlowN, 8, 11);
    }

    /// <summary>true, wenn das in Blender simulierte Gasvolumen eingebettet ist.</summary>
    public bool GasVolume { get; private set; }

    static byte[] LoadShader(string name)
    {
        using var s = typeof(SingRenderer).Assembly.GetManifestResourceStream($"PrimSieb.Shaders.{name}.cso")
                      ?? throw new InvalidOperationException($"Shader „{name}“ fehlt im Programm.");
        var b = new byte[s.Length];
        s.ReadExactly(b);
        return b;
    }

    ID3D12Resource Buf(long bytes, HeapType heap = HeapType.Default)
    {
        var st = heap switch { HeapType.Upload => ResourceStates.GenericRead, HeapType.Readback => ResourceStates.CopyDest, _ => ResourceStates.UnorderedAccess };
        var r = Device.CreateCommittedResource(new HeapProperties(heap), HeapFlags.None,
            ResourceDescription.Buffer((ulong)Math.Max(256, (bytes + 255) & ~255L), heap == HeapType.Default ? ResourceFlags.AllowUnorderedAccess : ResourceFlags.None), st);
        _all.Add(r);
        return r;
    }

    ID3D12Resource Map(long bytes, out byte* ptr)
    {
        var r = Buf(bytes, HeapType.Upload);
        void* p; r.Map(0, null, &p).CheckError(); ptr = (byte*)p;
        return r;
    }

    void Free(ref ID3D12Resource r) { if (r != null) { _all.Remove(r); r.Dispose(); r = null; } }

    /// <summary>Upload-/Default-Puffer → Default-Puffer im UAV-Zustand kopieren.</summary>
    void Copy(ID3D12Resource dst, ID3D12Resource src, long bytes, long srcOffset = 0)
    {
        _list.ResourceBarrier(ResourceBarrier.BarrierTransition(dst, ResourceStates.UnorderedAccess, ResourceStates.CopyDest));
        _list.CopyBufferRegion(dst, 0, src, (ulong)srcOffset, (ulong)bytes);
        _list.ResourceBarrier(ResourceBarrier.BarrierTransition(dst, ResourceStates.CopyDest, ResourceStates.UnorderedAccess));
    }

    void InitParticles()
    {
        var r = new Random(7);
        var up = Map(ParticleCount * 32L, out byte* p);
        float* f = (float*)p;
        for (int i = 0; i < ParticleCount; i++)
        {
            double rr = 3.2 + 14 * Math.Pow(r.NextDouble(), 0.8), ph = r.NextDouble() * Math.PI * 2;
            double vc = Math.Sqrt(0.5 * rr) / (rr - 1);
            f[4 * i] = (float)(rr * Math.Cos(ph)); f[4 * i + 1] = (float)((r.NextDouble() - 0.5) * 0.08); f[4 * i + 2] = (float)(rr * Math.Sin(ph)); f[4 * i + 3] = 1;
            float* v = f + ParticleCount * 4;
            v[4 * i] = (float)(-vc * Math.Sin(ph)); v[4 * i + 1] = 0; v[4 * i + 2] = (float)(vc * Math.Cos(ph)); v[4 * i + 3] = 0;
        }
        Copy(_pos, up, ParticleCount * 16L);
        Copy(_vel, up, ParticleCount * 16L, ParticleCount * 16L);
        _uploadKeep = up;
    }
    ID3D12Resource _uploadKeep;

    /// <summary>Jet-Teilchen: alle zunächst tot (Alter &lt; 0).</summary>
    void InitJets()
    {
        var up = Map(JetN * 32L, out byte* p);
        var f = (float*)p;
        for (int i = 0; i < JetN * 8; i++) f[i] = 0;
        for (int i = 0; i < JetN; i++) f[8 * i + 3] = -1;
        Copy(_jetP, up, JetN * 32L);
        _jetUpload = up;
    }
    ID3D12Resource _jetUpload;

    ulong Signal() { _fv++; Queue.Signal(_fence, _fv); return _fv; }

    void WaitFor(ulong v)
    {
        if (v == 0 || _fence.CompletedValue >= v) return;
        _fence.SetEventOnCompletion(v, _ev.SafeWaitHandle.DangerousGetHandle());
        _ev.WaitOne();
    }

    bool _listOpen = true;
    void ExecuteAndWait()
    {
        _list.Close();
        Queue.ExecuteCommandList(_list);
        WaitFor(Signal());
        _setupAlloc.Reset();
        _list.Reset(_setupAlloc, null);
        _listOpen = true;
    }

    /// <summary>Warten, bis die GPU alles abgearbeitet hat; angefangene Bilder verwerfen.</summary>
    public void Drain()
    {
        WaitFor(Signal());
        foreach (var s in _slots) { s.Fence = 0; s.Pending = false; }
        _gov.Pause();
    }

    // ------------------------------------------------------------------------------------------------ Größe
    /// <summary>
    /// Zielauflösung setzen. neural = true: intern halbe Auflösung, das Netz verdoppelt sie wieder.
    /// renderScale (nur ohne Netz): Anteil der Zielauflösung, der wirklich gerechnet wird (1 = nativ).
    /// </summary>
    public void Resize(int outW, int outH, bool neural, double renderScale = 1.0)
    {
        outW = Math.Max(64, outW / 4 * 4); outH = Math.Max(64, outH / 4 * 4);
        bool useNet = neural && _weights != null;
        int inW = useNet ? outW / 2 : Math.Max(32, (int)(outW * renderScale) / 2 * 2);
        int inH = useNet ? outH / 2 : Math.Max(32, (int)(outH * renderScale) / 2 * 2);
        if (outW == OutW && outH == OutH && inW == InW && inH == InH && useNet == _neuralSize) return;
        Drain();
        if (_listOpen) { _list.Close(); _listOpen = false; }
        _setupAlloc.Reset(); _list.Reset(_setupAlloc, null); _listOpen = true;
        _sr?.Dispose(); _sr = null;
        Free(ref _accum); Free(ref _solAcc); Free(ref _hi); Free(ref _tIn); Free(ref _tOut); Free(ref _out); Free(ref _skyDir);
        foreach (var b in _bloom) { _all.Remove(b.buf); b.buf.Dispose(); }
        _bloom.Clear();
        foreach (var s in _slots) { var r = s.RbOut; Free(ref r); s.RbOut = null; }

        OutW = outW; OutH = outH; InW = inW; InH = inH; _neuralSize = useNet;
        _accum = Buf((long)InW * InH * 16);
        _skyDir = Buf((long)InW * InH * 16);
        _hi = Buf((long)OutW * OutH * 16);
        _pitch = (OutW * 4 + 255) / 256 * 64;
        _out = Buf((long)_pitch * OutH * 4);
        foreach (var s in _slots) s.RbOut = Buf((long)_pitch * OutH * 4, HeapType.Readback);
        int bw = OutW / 2, bh = OutH / 2;
        while (_bloom.Count < 5 && bw >= 8 && bh >= 8) { _bloom.Add((Buf((long)bw * bh * 16), bw, bh)); bw /= 2; bh /= 2; }
        if (useNet)
        {
            _tIn = Buf(3L * InW * InH * 2);
            _tOut = Buf(3L * OutW * OutH * 2);
            try { _sr = new NeuralUpscaler(Device, _list, ExecuteAndWait, _weights, InW, InH); }
            catch (Exception ex) { _sr = null; _neuralSize = false; NeuralError = ex.ToString(); }
        }
        ExecuteAndWait();
        _frame = 0;
    }

    public void ResetAccumulation() => _frame = 0;

    // ------------------------------------------------------------------------------------------------ Swapchain
    public SwapTarget CreateSwapChain(IntPtr hwnd, int w, int h)
    {
        using var f = DXGI.CreateDXGIFactory2<IDXGIFactory4>(false);
        bool tearing = false;
        try { using var f5 = f.QueryInterface<IDXGIFactory5>(); tearing = f5.PresentAllowTearing; } catch { }
        var desc = new SwapChainDescription1
        {
            Width = (uint)w, Height = (uint)h, Format = Format.B8G8R8A8_UNorm, BufferCount = 3, BufferUsage = Usage.RenderTargetOutput,
            SampleDescription = new SampleDescription(1, 0), SwapEffect = SwapEffect.FlipDiscard, Scaling = Scaling.Stretch,
            Flags = tearing ? SwapChainFlags.AllowTearing : SwapChainFlags.None,
        };
        using var sc1 = f.CreateSwapChainForHwnd(Queue, hwnd, desc);
        f.MakeWindowAssociation(hwnd, WindowAssociationFlags.IgnoreAltEnter);
        var t = new SwapTarget { Chain = sc1.QueryInterface<IDXGISwapChain3>(), W = w, H = h, Tearing = tearing };
        t.Buffers = Enumerable.Range(0, 3).Select(i => t.Chain.GetBuffer<ID3D12Resource>((uint)i)).ToArray();
        return t;
    }

    public void ResizeSwapChain(SwapTarget t, int w, int h)
    {
        Drain();
        foreach (var b in t.Buffers) b.Dispose();
        t.Chain.ResizeBuffers(3, (uint)w, (uint)h, Format.B8G8R8A8_UNorm, t.Tearing ? SwapChainFlags.AllowTearing : SwapChainFlags.None).CheckError();
        t.Buffers = Enumerable.Range(0, 3).Select(i => t.Chain.GetBuffer<ID3D12Resource>((uint)i)).ToArray();
        t.W = w; t.H = h;
    }

    // ------------------------------------------------------------------------------------------------ Bild
    void Pso(string n) => _list.SetPipelineState(_pso[n]);
    void Uav(int u, ID3D12Resource r) => _list.SetComputeRootUnorderedAccessView((uint)(8 + u), (r ?? _dummy).GPUVirtualAddress);
    void Srv(int t, ulong va) => _list.SetComputeRootShaderResourceView((uint)(2 + t), va == 0 ? _dummy.GPUVirtualAddress : va);
    void Barrier() => _list.ResourceBarrier(ResourceBarrier.BarrierUnorderedAccessView(null));
    void Transition(ID3D12Resource r, ResourceStates a, ResourceStates b) => _list.ResourceBarrier(ResourceBarrier.BarrierTransition(r, a, b));

    void Consts(uint u0 = 0, uint u1 = 0, uint u2 = 0, uint u3 = 0, uint v0 = 0, uint v1 = 0, uint v2 = 0, uint v3 = 0,
                float f0 = 0, float f1 = 0, float f2 = 0, float f3 = 0, float g0 = 0, float g1 = 0, float g2 = 0, uint g3 = 0)
    {
        uint* c = stackalloc uint[16];
        c[0] = u0; c[1] = u1; c[2] = u2; c[3] = u3; c[4] = v0; c[5] = v1; c[6] = v2; c[7] = v3;
        c[8] = BitConverter.SingleToUInt32Bits(f0); c[9] = BitConverter.SingleToUInt32Bits(f1); c[10] = BitConverter.SingleToUInt32Bits(f2); c[11] = BitConverter.SingleToUInt32Bits(f3);
        c[12] = BitConverter.SingleToUInt32Bits(g0); c[13] = BitConverter.SingleToUInt32Bits(g1); c[14] = BitConverter.SingleToUInt32Bits(g2); c[15] = g3;
        _list.SetComputeRoot32BitConstants(1, 16, c, 0);
    }

    static uint Groups(int n, int g) => (uint)((n + g - 1) / g);

    static float Halton(uint i, uint b) { float f = 1, r = 0; while (i > 0) { f /= b; r += f * (i % b); i /= b; } return r; }

    /// <summary>
    /// Gibt ein Bild in Auftrag und liefert das vorige fertige (Pipeline). bgra: Zielpuffer für die Anzeige im Programm
    /// (OutW × OutH × 4) oder null; swap: Swapchain, in die direkt kopiert und präsentiert wird, oder null.
    /// Rückgabe: Integrationsschritte des gelieferten Bildes, −1 wenn noch keins fertig ist.
    /// </summary>
    public long Render(SingScene s, byte[] bgra, SwapTarget swap = null, HudImage hud = null)
    {
        if (_accum == null) throw new InvalidOperationException("Zuerst Resize aufrufen.");
        int k = _slot;
        var sl = _slots[k];
        WaitFor(sl.Fence);                                            // Puffer dieser Stufe sind frei
        if (sl.Pending) Collect(k, null);                             // (nur nach Größenwechseln o. Ä.)
        bool refine = s.Accumulate < 0.999f;
        int samples = s.FullLoad && !refine ? _gov.Next(s.TargetFrame) : Math.Clamp(s.Samples, 1, MaxSamples);
        bool giant = s.Mode == SingScene.ModeGiant, pulsar = s.Mode == SingScene.ModePulsar, life = s.Mode == SingScene.ModeLife, solar = s.Mode == SingScene.ModeSolar;
        bool kerr = s.Spin > 1e-4 && !pulsar;
        double a = kerr ? s.Spin * 0.5 : 0, rin = SingScene.Isco(kerr ? s.Spin : 0), rplus = 0.5 + Math.Sqrt(Math.Max(0.25 - a * a, 0));
        var (fw, right, up) = s.Basis();
        bool belt = Rt && s.Belt && !giant && !pulsar && !life && !solar;              // der Gürtel läge mitten in der Sternbahn
        bool disk = s.Disk && !pulsar && !life && !solar, hydro = s.Hydro && disk, particles = s.Particles && !pulsar && !hydro && !life && !solar;
        uint flags = (s.Doppler ? 1u : 0) | (disk ? 2u : 0) | (s.Stars ? 4u : 0) | (kerr ? 16u : 0) | (belt ? 64u : 0) | 128u   // 128: Sterne erst in Zielauflösung
                   | (giant ? 256u : 0) | (pulsar ? 512u : 0) | (s.Ship && !pulsar && !life && !solar ? 1024u : 0) | (life ? 2048u | 4096u : 0);
        double escape = Math.Max(Math.Max(pulsar ? 420 : giant ? 175 : life ? 160 : 70, s.CamPos.Length() + 5), life ? LifeEscape : 0);
        bool lifeVol = life && LifeVolumeOn;
        bool starOn = giant && Star.On && Star.TableLen > 1;
        if (starOn)
        {
            // Trümmer können weit hinausfliegen: Strahlen erst jenseits des Teilchenvolumens als entkommen werten
            var bm = System.Numerics.Vector3.Max(System.Numerics.Vector3.Abs(Star.BoxMin), System.Numerics.Vector3.Abs(Star.BoxMax)) / (float)Math.Max(Star.MassFactor, 1e-3);
            escape = Math.Max(escape, Math.Min(bm.Length() + 5, 320));
        }
        bool jetOn = hydro && (s.Jet > 0 || giant);
        int nMet = Math.Clamp(MeteorCount, 0, MaxMeteors), nHot = Math.Clamp(HotCount, 0, MaxHot);
        fixed (float* m = Meteors) Buffer.MemoryCopy(m, sl.MetPtr, MaxMeteors * 96, nMet * 96);
        fixed (float* h = Hot) Buffer.MemoryCopy(h, sl.HotPtr, MaxHot * 16, nHot * 16);
        if (giant || pulsar) fixed (float* o = Objects) Buffer.MemoryCopy(o, sl.MetPtr + ObjBase * 16, ObjMax * 16, ObjMax * 16);
        if (life) fixed (float* o = Life) Buffer.MemoryCopy(o, sl.MetPtr + ObjBase * 16, ObjMax * 16, Life.Length * 4);
        if (solar)
        {
            if (sl.Sol == null) { sl.Sol = Map(SolarMax * 16, out sl.SolPtr); sl.SolDots = Map((long)SolarDotMax * 32, out sl.SolDotsPtr); }
            if (_solAcc == null) _solAcc = Buf((long)InW * InH * 16);
            if (_solEarth == null && SolarEarthMap != null) { _solEarth = Map(SolarEarthMap.Length, out byte* ep); fixed (byte* src = SolarEarthMap) Buffer.MemoryCopy(src, ep, SolarEarthMap.Length, SolarEarthMap.Length); }
            fixed (float* o = Solar) Buffer.MemoryCopy(o, sl.SolPtr, SolarMax * 16, Math.Clamp(SolarLen, 0, SolarMax * 4) * 4L);
            fixed (float* o = SolarDots) Buffer.MemoryCopy(o, sl.SolDotsPtr, (long)SolarDotMax * 32, Math.Clamp(SolarDotCount, 0, SolarDotMax) * 32L);
        }
        if (s.Ship && !pulsar && !solar) { Singularity.Ship.Fill(ShipData, s.Time); fixed (float* o = ShipData) Buffer.MemoryCopy(o, sl.MetPtr + ShipBase * 16, 64, 64); }
        fixed (float* o = Knots) Buffer.MemoryCopy(o, sl.MetPtr + (ShipBase + 4) * 16, Knots.Length * 4, Knots.Length * 4);
        double n0 = refine ? Math.Round(1.0 / s.Accumulate - 1) * samples : 0;
        for (int j = 0; j < samples; j++)
        {
            float alpha = refine ? (float)(1.0 / (n0 + j + 1)) : 1f / (j + 1);         // alle Durchgänge eines Bildes gleich gewichtet
            // zeitliche Glättung: neues Bild nur mit Gewicht T ins Mittel (Rest = vorige Bilder) → weniger Rauschen bei 1–2 Strahlen
            if (!refine && s.Temporal < 0.999f && _frame > 0)
            {
                float T = Math.Clamp(s.Temporal, 0.05f, 1f), tn = T / samples;
                alpha = tn / (1 - T + (j + 1) * tn);
            }
            float* c = (float*)(sl.CbPtr + CbStride * j);
            uint* u = (uint*)c;
            c[0] = s.CamPos.X; c[1] = s.CamPos.Y; c[2] = s.CamPos.Z; c[3] = 0;
            c[4] = fw.X; c[5] = fw.Y; c[6] = fw.Z; c[7] = 0;
            c[8] = right.X; c[9] = right.Y; c[10] = right.Z; c[11] = 0;
            c[12] = up.X; c[13] = up.Y; c[14] = up.Z; c[15] = 0;
            c[16] = (float)Math.Tan(s.Fov * Math.PI / 360); c[17] = (float)InW / InH; c[18] = (float)s.Time; c[19] = (float)s.Temperature;
            u[20] = (uint)InW; u[21] = (uint)InH; u[22] = _frame; u[23] = (uint)Math.Max(s.MaxSteps, 200);
            u[24] = flags; u[25] = (uint)(_frame * MaxSamples + j) * 7919u + 17u; u[26] = (uint)nMet; u[27] = (uint)nHot;
            c[28] = (float)a; c[29] = (float)rin; c[30] = (float)rplus; c[31] = (float)escape;
            c[32] = pulsar ? 0f : (float)s.Jet; c[33] = particles ? 1f / (64f * 8 * 32) : 0f; c[34] = alpha; c[35] = (float)s.Density;   // Partikel: ≈ 16 je Texel → Dichte um 0,5
            u[36] = TexR; u[37] = TexP; u[38] = (uint)Math.Clamp(s.Quality, 0, 2); u[39] = (uint)j;
            c[40] = AsteroidBelt.Normal.X; c[41] = AsteroidBelt.Normal.Y; c[42] = AsteroidBelt.Normal.Z; c[43] = 0;
            c[44] = AsteroidBelt.In; c[45] = AsteroidBelt.Out; c[46] = AsteroidBelt.Height; c[47] = (float)s.Glow;
            // Sternenleben: Subpixel-Versatz je Strahl fest, nicht je Bild – sonst verschiebt sich das (hochskalierte) Bild
            // jedes Bild um bis zu einen Pixel und Kanten zittern sichtbar; Kantenglättung bleibt über die Strahlen pro Pixel
            uint hi = life || solar ? (uint)(j + 1) : (uint)(_frame * samples + j + 1);
            c[52] = (float)Math.Clamp(s.DiskThick, 0.1, 2.0); c[53] = (float)HydroMass; c[54] = hydro ? 1 : 0; c[55] = 0;
            // Gravitationsgitter: Höhe, Trichtertiefe, Linienabstand, Ausdehnung je Szene
            var gp = !s.Grid ? (0f, 0f, 1f, 1f) : pulsar ? (-18f, 22f, 10f, 380f) : giant ? (-26f, 34f, 8f, 230f) : (-6f, 13f, 2.5f, 75f);
            c[56] = HydroNR; c[57] = HydroNP; c[58] = (float)_hydroRg; c[59] = (float)HydroRMin;
            c[60] = gp.Item1; c[61] = gp.Item2; c[62] = gp.Item3; c[63] = gp.Item4;
            c[48] = Halton(hi, 2) - 0.5f; c[49] = Halton(hi, 3) - 0.5f; c[50] = giant || pulsar ? 3.0f : life ? 2.2f : solar ? 1.5f : 1.0f; c[51] = (float)Math.Clamp(s.DiskOuter, 5, 70);   // Himmel, Scheibenrand
            // Stern aus Teilchen: Volumen in Einheiten des (gewachsenen) Lochs
            float mfk = (float)(1 / Math.Max(Star.MassFactor, 1e-3));
            c[64] = Star.BoxMin.X * mfk; c[65] = Star.BoxMin.Y * mfk; c[66] = Star.BoxMin.Z * mfk; c[67] = starOn ? 1 : 0;
            c[68] = (Star.BoxMax.X - Star.BoxMin.X) * mfk; c[69] = (Star.BoxMax.Y - Star.BoxMin.Y) * mfk; c[70] = (Star.BoxMax.Z - Star.BoxMin.Z) * mfk; c[71] = (float)Star.L0 * mfk;
            u[72] = SNX; u[73] = SNY; u[74] = SNZ; u[75] = 0;
            if (life) { c[64] = c[65] = c[66] = -LifeBox; c[67] = lifeVol ? 1 : 0; c[68] = c[69] = c[70] = 2 * LifeBox; c[71] = 1; u[72] = LNX; u[73] = LNY; u[74] = LNZ; }
            c[76] = JetYMax; c[77] = JetW0; c[78] = JetW1; c[79] = jetOn ? (float)(JetGain * Math.Max(s.Jet, giant ? 1.0 : 0.0)) : 0;
        }
        if (belt) _belt.Update(s.Time, k);
        bool hudOn = hud != null && hud.W > 0 && hud.Pbgra.Length >= hud.W * hud.H * 4 && hud.W * hud.H * 4 <= HudMax;
        if (hudOn && sl.HudVersion != hud.Version)
            fixed (byte* hp = hud.Pbgra) Buffer.MemoryCopy(hp, sl.HudPtr, HudMax, hud.W * hud.H * 4);

        // --- Befehle
        if (_listOpen) { _list.Close(); _listOpen = false; }
        sl.Alloc.Reset();
        _list.Reset(sl.Alloc, null);
        _list.SetComputeRootSignature(_rs);
        for (int t = 0; t < 6; t++) Srv(t, 0);
        for (int uu = 0; uu < 6; uu++) Uav(uu, null);
        _list.ResourceBarrier(ResourceBarrier.BarrierTransition(_stats, ResourceStates.UnorderedAccess, ResourceStates.CopyDest));
        _list.CopyBufferRegion(_stats, 0, _zero, 0, (ulong)(samples * 8));
        _list.ResourceBarrier(ResourceBarrier.BarrierTransition(_stats, ResourceStates.CopyDest, ResourceStates.UnorderedAccess));
        if (hudOn && sl.HudVersion != hud.Version) { Copy(_hud, sl.Hud, hud.W * hud.H * 4); sl.HudVersion = hud.Version; }

        // 1. Partikel
        if (particles && !refine && !s.FreezeParticles)
        {
            Pso("particles"); Uav(0, _pos); Uav(1, _vel);
            Consts(ParticleCount, _frame, f0: 0.08f, f1: (float)rin);
            _list.Dispatch(Groups(ParticleCount, 256), 1, 1); Barrier();
            Pso("decay"); Uav(2, _diskTex); Consts(TexR * TexP);
            _list.Dispatch(Groups(TexR * TexP, 256), 1, 1); Barrier();
            Pso("deposit"); Uav(3, _pos); Uav(2, _diskTex);
            Consts(ParticleCount, 0, TexR, TexP, f1: (float)rin);
            _list.Dispatch(Groups(ParticleCount, 256), 1, 1); Barrier();
        }
        if (belt) _belt.RecordBuild(_list, k);
        if (hydro) RecordHydro(s, sl, refine);
        if (hydro) RecordInflow(sl, s);
        if (jetOn) RecordJets(sl, s, refine);
        if (starOn) RecordStar(sl, s, refine);
        if (lifeVol) RecordLife(sl);
        if (life && NebOn) RecordNebula(sl);
        if (nHot > 0)
        {
            Pso("hotspots"); Srv(4, sl.Hot.GPUVirtualAddress); Uav(0, _hotTex);
            Consts(TexR, TexP, (uint)nHot, f0: (float)s.Time, f1: (float)rin);
            _list.Dispatch(Groups(TexP, 64), Groups(TexR, 4), 1); Barrier();
        }

        // 2. Raytracing
        if (solar) RecordSolar(sl, samples);
        else
        {
        _list.SetDescriptorHeaps(_srvHeap);
        _list.SetComputeRootDescriptorTable(14, _srvHeap.GetGPUDescriptorHandleForHeapStart());
        _list.SetComputeRootDescriptorTable(18, Heap(6));
        // schlanke Variante, wenn weder Teilchen-Stern, Teilchen-Jets noch Gitter gebraucht werden (normales Loch, Benchmark)
        bool lean = !starOn && !jetOn && !s.Grid && !life;
        Pso((belt ? "trace_rt" : "trace") + (lean ? "_lean" : ""));
        if (belt) { Srv(0, _belt.Tlas.GPUVirtualAddress); Srv(1, _belt.Verts.GPUVirtualAddress); Srv(2, _belt.Tris.GPUVirtualAddress); }
        Srv(3, sl.Met.GPUVirtualAddress); Srv(4, sl.Hot.GPUVirtualAddress);
        Uav(0, _accum); Uav(1, _stats); Uav(2, _diskTex); Uav(3, _skyDir); Uav(4, _hotTex); Uav(5, _hA);
        bool vol = starOn || lifeVol;
        if (vol) Transition(_bricks, ResourceStates.UnorderedAccess, ResourceStates.NonPixelShaderResource);
        _list.SetComputeRootShaderResourceView(16, (vol ? _bricks : _dummy).GPUVirtualAddress);
        _list.SetComputeRootShaderResourceView(17, _dummy.GPUVirtualAddress);
        for (int j = 0; j < samples; j++)
        {
            _list.SetComputeRootConstantBufferView(0, sl.Cb.GPUVirtualAddress + (ulong)(CbStride * j));
            _list.Dispatch(Groups(InW, 8), Groups(InH, 8), 1);
            Barrier();
        }
        if (vol) Transition(_bricks, ResourceStates.NonPixelShaderResource, ResourceStates.UnorderedAccess);
        }

        // 3. Hochskalieren (belichtetes HDR in Zielauflösung)
        float exposure = (float)s.Exposure;
        for (int t = 0; t < 6; t++) Srv(t, 0);
        if (_sr != null && s.Neural)
        {
            Pso("srIn"); Uav(3, _accum); Uav(2, _tIn);
            Consts((uint)InW, (uint)InH, f0: exposure);
            _list.Dispatch(Groups(InW / 2, 8), Groups(InH, 8), 1); Barrier();
            _sr.Record(_list, _tIn, _tOut);
            _list.SetComputeRootSignature(_rs);                      // DirectML verändert Pipeline und Root-Signatur
            for (int t = 0; t < 6; t++) Srv(t, 0);
            Pso("srOut"); Uav(0, _hi); Uav(1, null); Uav(2, null); Uav(3, _accum); Uav(4, _skyDir); Uav(5, _tOut);
            Consts((uint)InW, (uint)InH, (uint)OutW, (uint)OutH, f0: exposure, f1: s.Stars ? (giant || pulsar ? 2.5f : 1f) : 0);
            _list.Dispatch(Groups(OutW / 2, 8), Groups(OutH, 8), 1); Barrier();
        }
        else
        {
            Pso("upscale"); Uav(0, _hi); Uav(3, _accum); Uav(4, _skyDir);
            Consts((uint)InW, (uint)InH, (uint)OutW, (uint)OutH, f0: exposure, f1: s.Stars ? (giant || pulsar ? 2.5f : 1f) : 0);
            _list.Dispatch(Groups(OutW, 8), Groups(OutH, 8), 1); Barrier();
        }

        // 4. Bloom: verkleinern (erste Stufe mit Schwelle), dann aufsteigend zurück addieren
        Pso("bloomDown");
        for (int i = 0; i < _bloom.Count; i++)
        {
            var (src, sw, sh) = i == 0 ? (_hi, OutW, OutH) : _bloom[i - 1];
            var (dst, dw, dh) = _bloom[i];
            Uav(3, src); Uav(0, dst);
            Consts((uint)sw, (uint)sh, (uint)dw, (uint)dh, i == 0 ? 1u : 0u, f0: (float)s.BloomThreshold);
            _list.Dispatch(Groups(dw, 8), Groups(dh, 8), 1); Barrier();
        }
        Pso("bloomUp");
        for (int i = _bloom.Count - 2; i >= 0; i--)
        {
            var (src, sw, sh) = _bloom[i + 1];
            var (dst, dw, dh) = _bloom[i];
            Uav(3, src); Uav(0, dst);
            Consts((uint)sw, (uint)sh, (uint)dw, (uint)dh, f0: 0.6f);               // große Stufen schwächer → Bloom bleibt nah an den hellen Stellen
            _list.Dispatch(Groups(dw, 8), Groups(dh, 8), 1); Barrier();
        }

        // 5. Endbild
        Pso("composite");
        Uav(3, _hi); Uav(4, _bloom[0].buf); Uav(5, _hud); Uav(2, _out);
        fixed (uint* cc = CompositeConsts(s, hudOn ? hud : null)) _list.SetComputeRoot32BitConstants(1, 16, cc, 0);
        _list.Dispatch(Groups(OutW, 8), Groups(OutH, 8), 1);
        _list.ResourceBarrier(ResourceBarrier.BarrierTransition(_out, ResourceStates.UnorderedAccess, ResourceStates.CopySource));
        _list.ResourceBarrier(ResourceBarrier.BarrierTransition(_stats, ResourceStates.UnorderedAccess, ResourceStates.CopySource));
        _list.CopyBufferRegion(sl.RbStats, 0, _stats, 0, (ulong)(samples * 8));
        if (hydro)
        {
            Transition(_flux, ResourceStates.UnorderedAccess, ResourceStates.CopySource);
            _list.CopyBufferRegion(sl.RbFlux, 0, _flux, 0, 16);
            Transition(_flux, ResourceStates.CopySource, ResourceStates.UnorderedAccess);
        }
        else sl.FluxDt = 0;
        if (swap != null)
        {
            var bb = swap.Buffers[swap.Chain.CurrentBackBufferIndex];
            _list.ResourceBarrier(ResourceBarrier.BarrierTransition(bb, ResourceStates.Present, ResourceStates.CopyDest));
            var fp = new PlacedSubresourceFootPrint { Offset = 0, Footprint = new SubresourceFootPrint(Format.B8G8R8A8_UNorm, (uint)OutW, (uint)OutH, 1, (uint)(_pitch * 4)) };
            int cw = Math.Min(OutW, swap.W), ch = Math.Min(OutH, swap.H);
            _list.CopyTextureRegion(new TextureCopyLocation(bb, 0), 0, 0, 0, new TextureCopyLocation(_out, fp), new Vortice.Mathematics.Box(0, 0, 0, cw, ch, 1));
            _list.ResourceBarrier(ResourceBarrier.BarrierTransition(bb, ResourceStates.CopyDest, ResourceStates.Present));
        }
        if (bgra != null) _list.CopyBufferRegion(sl.RbOut, 0, _out, 0, (ulong)((long)_pitch * OutH * 4));
        _list.ResourceBarrier(ResourceBarrier.BarrierTransition(_out, ResourceStates.CopySource, ResourceStates.UnorderedAccess));
        _list.ResourceBarrier(ResourceBarrier.BarrierTransition(_stats, ResourceStates.CopySource, ResourceStates.UnorderedAccess));
        _list.Close();
        Queue.ExecuteCommandList(_list);
        if (swap != null) swap.Chain.Present(0, swap.Tearing ? PresentFlags.AllowTearing : PresentFlags.None);
        sl.Fence = Signal();
        sl.Samples = samples;
        sl.Pending = true;
        _frame++;
        _slot ^= 1;

        // vorheriges Bild abholen (die GPU rechnet währenddessen am neuen)
        int prev = _slot;
        if (!_slots[prev].Pending) return -1;
        return Collect(prev, bgra);
    }

    /// <summary>Jet-Teilchen je Masseneinheit, die ins Loch stürzt (ein fester Anteil wird ausgestoßen), und Helligkeit je Teilchen.</summary>
    public static double JetSpawnPerMass = 4000, JetGain = 0.03;
    double _hydroSimDt, _hydroMassInit = 1;

    /// <summary>Massenstrom durch die innerste stabile Bahn messen (Ergebnis zwei Bilder später in <see cref="LastInflow"/>).</summary>
    void RecordInflow(Slot sl, SingScene s)
    {
        _list.ResourceBarrier(ResourceBarrier.BarrierTransition(_flux, ResourceStates.UnorderedAccess, ResourceStates.CopyDest));
        _list.CopyBufferRegion(_flux, 0, _zero, 0, 16);
        _list.ResourceBarrier(ResourceBarrier.BarrierTransition(_flux, ResourceStates.CopyDest, ResourceStates.UnorderedAccess));
        double isco = SingScene.Isco(s.Spin > 1e-4 ? s.Spin : 0) * Math.Max(1, HydroMass);
        double dx = Math.Log(HydroRMax / HydroRMin) / HydroNR;
        int i = Math.Clamp((int)(Math.Log(isco * 1.02 / HydroRMin) / dx), 1, HydroNR - 2);
        Pso("hydroInflow");
        _list.SetComputeRootConstantBufferView(0, sl.HydroCb.GPUVirtualAddress);
        Uav(1, _flux); Uav(3, _hA);
        Consts(0, (uint)i);
        _list.Dispatch(Groups(HydroNP, 64), 1, 1); Barrier();
        Uav(1, null); Uav(3, null);
        sl.FluxDt = _hydroSimDt;
    }

    /// <summary>Jet-Teilchen gebären (aus dem gemessenen Zufluss), bewegen, ins Volumen eintragen und in die 3D-Textur auflösen.</summary>
    void RecordJets(Slot sl, SingScene s, bool refine)
    {
        bool frozen = refine || s.FreezeParticles;
        // höchstens so viele, dass der Ring nicht überläuft, bevor ein Teilchen das Ende des Jets erreicht hat
        double simDt = Math.Max(_hydroSimDt, 0.05);
        double wanted = frozen ? 0 : Math.Floor(_jetReservoir);
        int count = (int)Math.Min(wanted, JetN * 0.8 * 0.85 * simDt / JetYMax);
        _jetReservoir -= wanted;
        LastJetSpawn = count;
        double rin = SingScene.Isco(s.Spin > 1e-4 ? s.Spin : 0);
        uint* u = (uint*)sl.SimPtr; float* f = (float*)sl.SimPtr;
        u[0] = JetN; u[1] = (uint)_jetHead; u[2] = (uint)count; u[3] = ++_jetSeed;
        // sehr starker Zufluss (Stern wird gefressen): mehr Teilchen, aber jedes etwas schwächer → Jets heller, aber nicht grell
        float bright = (float)Math.Min(3.0, Math.Sqrt(Math.Max(wanted, 1) / Math.Max(count, 1)) * Math.Sqrt(300.0 / Math.Max(wanted, 300)));
        f[4] = frozen ? 0 : (float)Math.Min(_hydroSimDt, 2.0); f[5] = (float)rin; f[6] = bright; f[7] = (float)s.Time;
        f[8] = JetYMax; f[9] = JetW0; f[10] = JetW1; f[11] = 1;
        u[12] = JNX; u[13] = JNY; u[14] = JNZ; u[15] = 0;
        _jetHead = (_jetHead + count) % JetN;
        _list.SetComputeRootConstantBufferView(0, sl.SimCb.GPUVirtualAddress);
        Transition(_jetVol, ResourceStates.NonPixelShaderResource, ResourceStates.UnorderedAccess);
        _list.SetDescriptorHeaps(_srvHeap);
        var gpu = _srvHeap.GetGPUDescriptorHandleForHeapStart();
        gpu.Ptr += 4 * Device.GetDescriptorHandleIncrementSize(DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView);
        _list.SetComputeRootDescriptorTable(15, gpu);
        Pso("jetSim"); Uav(0, _jetP); Uav(1, _jetAcc);
        _list.Dispatch(Groups(JetN, 256), 1, 1); Barrier();
        Pso("jetResolve");
        _list.Dispatch(Groups(JNX, 4), Groups(JNY, 8), Groups(JNZ, 4)); Barrier();
        Transition(_jetVol, ResourceStates.UnorderedAccess, ResourceStates.NonPixelShaderResource);
        Uav(0, null); Uav(1, null);
    }

    /// <summary>Stern aus Teilchen: Teilchen frei geben und bewegen, ins Volumen eintragen, auflösen (Belegungsblöcke).</summary>
    void RecordStar(Slot sl, SingScene s, bool refine)
    {
        var st = Star;
        if (st.TableVersion != _starTabVer)
        {
            int n = Math.Min(st.Table.Length, 8192 * 8);
            fixed (float* t = st.Table) Buffer.MemoryCopy(t, _starTabPtr, 8192 * 32, n * 4);
            Copy(_starTab, _starTabUp, n * 4L);
            _starTabVer = st.TableVersion; _starReset = true;
        }
        double tau = st.Tau;
        bool reset = _starReset || _starTauPrev < 0 || tau < _starTauPrev - 1e-6;
        if (refine || s.FreezeParticles) tau = Math.Max(_starTauPrev, 0);
        double tauPrev = reset ? 0 : _starTauPrev;
        _starReset = false;
        if (reset) Star.Measured = false;
        float* f = (float*)(sl.SimPtr + 256); uint* u = (uint*)f;
        f[0] = (float)tauPrev; f[1] = (float)tau; f[2] = (float)st.K2; f[3] = 0.5f;
        f[4] = (float)st.Teff; f[5] = (float)st.Bright; f[6] = st.Kind; f[7] = (float)st.Q;
        f[8] = st.BoxMin.X; f[9] = st.BoxMin.Y; f[10] = st.BoxMin.Z; f[11] = reset ? 1 : 0;
        var ext = st.BoxMax - st.BoxMin;
        f[12] = SNX / Math.Max(ext.X, 1e-3f); f[13] = SNY / Math.Max(ext.Y, 1e-3f); f[14] = SNZ / Math.Max(ext.Z, 1e-3f); f[15] = (float)st.TabStep;
        f[16] = st.TableLen; f[17] = (float)st.Release; f[18] = 9; f[19] = 2.2f;
        u[20] = SNX; u[21] = SNY; u[22] = SNZ; u[23] = SLat;
        f[24] = (float)st.Wind; f[25] = (float)st.TearA; f[26] = (float)st.TearB; f[27] = 90;    // eingefangenes Gas wickelt sich erst ums Loch, bevor es in der Scheibe aufgeht
        _starTauPrev = tau;
        _list.SetComputeRootConstantBufferView(0, sl.SimCb.GPUVirtualAddress + 256);
        Transition(_starVol, ResourceStates.NonPixelShaderResource, ResourceStates.UnorderedAccess);
        _list.SetDescriptorHeaps(_srvHeap);
        var gpu = _srvHeap.GetGPUDescriptorHandleForHeapStart();
        gpu.Ptr += 4 * Device.GetDescriptorHandleIncrementSize(DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView);
        _list.SetComputeRootDescriptorTable(15, gpu);
        Transition(_starBox, ResourceStates.UnorderedAccess, ResourceStates.CopyDest);
        _list.CopyBufferRegion(_starBox, 0, _boxInit, 0, 24);
        Transition(_starBox, ResourceStates.CopyDest, ResourceStates.UnorderedAccess);
        Pso("starSim"); Uav(0, _starP); Uav(1, _starAcc); Uav(2, _starTab); Uav(3, _bricks); Uav(4, _starBox);
        _list.Dispatch(Groups(Math.Max(SLat * SLat * SLat, ((SNX + 7) / 8) * ((SNY + 7) / 8) * ((SNZ + 7) / 8)), 256), 1, 1); Barrier();
        Pso("starResolve");
        _list.Dispatch(Groups(SNX, 8), Groups(SNY, 4), Groups(SNZ, 8)); Barrier();
        Transition(_starVol, ResourceStates.UnorderedAccess, ResourceStates.NonPixelShaderResource);
        Transition(_starBox, ResourceStates.UnorderedAccess, ResourceStates.CopySource);
        _list.CopyBufferRegion(sl.RbBox, 0, _starBox, 0, 24);
        Transition(_starBox, ResourceStates.CopySource, ResourceStates.UnorderedAccess);
        sl.BoxPending = true;
        for (int k = 0; k < 5; k++) Uav(k, null);
    }

    /// <summary>Sternenleben: Teilchen (Wolke, Protosternscheibe, Nebel, Supernova) erzeugen, eintragen, auflösen.</summary>
    /// <summary>Sonnensystem: Punktpuffer leeren, Punkte eintragen, dann N Durchgänge Solar.hlsl.</summary>
    void RecordSolar(Slot sl, int samples)
    {
        _list.SetDescriptorHeaps(_srvHeap);
        _list.SetComputeRootDescriptorTable(14, _srvHeap.GetGPUDescriptorHandleForHeapStart());
        _list.SetComputeRootDescriptorTable(18, Heap(6));
        _list.SetComputeRootShaderResourceView(16, _dummy.GPUVirtualAddress);
        _list.SetComputeRootShaderResourceView(17, _dummy.GPUVirtualAddress);
        _list.SetComputeRootConstantBufferView(0, sl.Cb.GPUVirtualAddress);
        Srv(3, sl.Sol.GPUVirtualAddress); Srv(4, sl.SolDots.GPUVirtualAddress); Srv(5, _solEarth?.GPUVirtualAddress ?? 0);
        _list.SetComputeRootDescriptorTable(20, Heap(12));
        Uav(0, _accum); Uav(1, _stats); Uav(2, _solAcc); Uav(3, _skyDir);
        Pso("solarClear"); _list.Dispatch(Groups(InW * InH, 256), 1, 1); Barrier();
        int nd = Math.Clamp(SolarDotCount, 0, SolarDotMax);
        if (nd > 0) { Pso("solarDots"); _list.Dispatch(Groups(nd, 256), 1, 1); Barrier(); }
        Pso("solar");
        for (int j = 0; j < samples; j++)
        {
            _list.SetComputeRootConstantBufferView(0, sl.Cb.GPUVirtualAddress + (ulong)(CbStride * j));
            _list.Dispatch(Groups(InW, 8), Groups(InH, 8), 1);
            Barrier();
        }
    }

    void RecordLife(Slot sl)
    {
        float* f = (float*)(sl.SimPtr + 256); uint* u = (uint*)f;
        new Span<float>(f, 64).Clear();
        u[20] = LNX; u[21] = LNY; u[22] = LNZ;
        float* g = (float*)(sl.SimPtr + 512); uint* v = (uint*)g;
        v[0] = LifeN; v[1] = (uint)LifeLook; v[2] = 0; v[3] = 0;
        g[4] = LifeProg; g[5] = (float)(_frame * 0.016); g[6] = LifeRs; g[7] = LifeBip;
        g[8] = g[9] = g[10] = -LifeBox; g[11] = 0;
        g[12] = LNX / (2 * LifeBox); g[13] = LNY / (2 * LifeBox); g[14] = LNZ / (2 * LifeBox); g[15] = LifeBox;
        g[16] = LifeP.X; g[17] = LifeP.Y; g[18] = LifeP.Z; g[19] = LifeP.W;
        v[20] = LNX; v[21] = LNY; v[22] = LNZ; v[23] = 0;
        Transition(_starVol, ResourceStates.NonPixelShaderResource, ResourceStates.UnorderedAccess);
        _list.SetDescriptorHeaps(_srvHeap);
        var gpu = _srvHeap.GetGPUDescriptorHandleForHeapStart();
        gpu.Ptr += 4 * Device.GetDescriptorHandleIncrementSize(DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView);
        _list.SetComputeRootDescriptorTable(15, gpu);
        _list.SetComputeRootConstantBufferView(0, sl.SimCb.GPUVirtualAddress + 512);
        Pso("lifeSim"); Uav(1, _starAcc); Uav(3, _bricks);
        _list.Dispatch(Groups(LifeN, 256), 1, 1); Barrier();
        _list.SetComputeRootConstantBufferView(0, sl.SimCb.GPUVirtualAddress + 256);
        Pso("starResolve"); Uav(1, _starAcc); Uav(3, _bricks);
        _list.Dispatch(Groups(SNX, 8), Groups(SNY, 4), Groups(SNZ, 8)); Barrier();
        Transition(_starVol, ResourceStates.UnorderedAccess, ResourceStates.NonPixelShaderResource);
        for (int k = 0; k < 5; k++) Uav(k, null);
    }

    readonly float[] _nebLast = new float[9 * 4];
    uint _nebFrame;
    /// <summary>
    /// Was hat sich an den Nebel-Parametern geändert? form = Feld neu erzeugen (Größe, Gestalt, Seed …), licht = nur die
    /// Ionisation neu rechnen (Photonenbudget, Staub, Lichtquelle – der Abtrag bleibt erhalten). Helligkeit und
    /// Linienanteile wirken erst beim Zeichnen. Ohne Abtrag wird die Form spätestens alle 6 Bilder aufgefrischt (Ausströmen).
    /// </summary>
    (bool form, bool licht) NebChanges()
    {
        // kein periodisches Neuerzeugen mehr: Bewegung kommt aus der Strömung (Flow-Map); Neuerzeugen ließ den Nebel zucken
        bool form = _frame < _nebFrame, licht = false;
        for (int i = 0; i < _nebLast.Length; i++)
        {
            if (i is 3 or 13 or 14 or 17 or 18 or 24 or 25 or 32) continue;
            float a = Life[19 * 4 + i], b = _nebLast[i];
            if (Math.Abs(a - b) <= 0.003f * Math.Max(Math.Abs(a), Math.Abs(b)) + 1e-6f) continue;
            if (i is 12 or 15 or 28 or 29 or 30) licht = true; else form = true;
        }
        if (form) _nebFrame = _frame;
        if (form || licht) Array.Copy(Life, 19 * 4, _nebLast, 0, _nebLast.Length);
        return (form, licht);
    }

    /// <summary>GPU-Handle eines Platzes im Descriptor-Heap.</summary>
    GpuDescriptorHandle Heap(int slot)
    {
        var g = _srvHeap.GetGPUDescriptorHandleForHeapStart();
        g.Ptr += (ulong)(slot * Device.GetDescriptorHandleIncrementSize(DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView));
        return g;
    }

    /// <summary>
    /// Nebel-Engine: 1. Feld aus den Formparametern erzeugen (Gas, Staub, Stoßfront, Synchrotron), 2. Licht vom Stern aus
    /// (Photonenbilanz → ionisierter Anteil, Staub-Durchlässigkeit, Ionisationsparameter). Gelesen vom Raytracer (lifeNebula).
    /// </summary>
    void RecordNebula(Slot sl)
    {
        var (form, licht) = NebChanges();
        bool regen = form || NebErodeTarget < _nebIter;                   // zurückgespult: von vorn abtragen
        if (regen) _nebIter = 0;
        int steps = Math.Clamp(NebErodeTarget - _nebIter, 0, NebErodePerFrame);
        if (!regen && !licht && steps == 0) return;
        _list.SetDescriptorHeaps(_srvHeap);
        _list.SetComputeRootConstantBufferView(0, sl.Cb.GPUVirtualAddress);
        Srv(3, sl.Met.GPUVirtualAddress);
        _list.SetComputeRootDescriptorTable(14, Heap(0));
        uint g = Groups(NebN, 8), gz = Groups(NebN, 4);
        Transition(_nebField, ResourceStates.NonPixelShaderResource, ResourceStates.UnorderedAccess);
        Transition(_nebLight, ResourceStates.NonPixelShaderResource, ResourceStates.UnorderedAccess);
        _list.SetComputeRootDescriptorTable(19, Heap(9));
        if (regen)
        {
            Pso("nebGen"); _list.Dispatch(g, g, gz); Barrier();
            // Strömungsfeld (Curl-Noise + Ausströmen) neu, wenn sich die Form ändert – gezeichnet wird es jedes Bild per Flow-Map
            Transition(_nebFlow, ResourceStates.NonPixelShaderResource, ResourceStates.UnorderedAccess);
            Pso("nebFlow"); uint fg = Groups(FlowN, 8), fgz = Groups(FlowN, 4); _list.Dispatch(fg, fg, fgz); Barrier();
            Transition(_nebFlow, ResourceStates.UnorderedAccess, ResourceStates.NonPixelShaderResource);
        }
        Transition(_nebField, ResourceStates.UnorderedAccess, ResourceStates.NonPixelShaderResource);
        _list.SetComputeRootDescriptorTable(18, Heap(6));
        // Abtrag: Licht (Photonenbilanz) → Verdampfen, mehrmals; zum Schluss das Licht zum gezeichneten Feld
        for (int k = 0; k < steps; k++, _nebIter++)
        {
            Pso("nebLight"); _list.Dispatch(g, g, gz); Barrier();
            Transition(_nebLight, ResourceStates.UnorderedAccess, ResourceStates.NonPixelShaderResource);
            Transition(_nebField, ResourceStates.NonPixelShaderResource, ResourceStates.UnorderedAccess);
            Pso("nebErode"); _list.Dispatch(g, g, gz); Barrier();
            Transition(_nebField, ResourceStates.UnorderedAccess, ResourceStates.NonPixelShaderResource);
            Transition(_nebLight, ResourceStates.NonPixelShaderResource, ResourceStates.UnorderedAccess);
        }
        Pso("nebLight");
        _list.Dispatch(g, g, gz); Barrier();
        Transition(_nebLight, ResourceStates.UnorderedAccess, ResourceStates.NonPixelShaderResource);
    }

    /// <summary>Anfangszustand: Scheibe Σ ∝ r^-0,6 zwischen innerster Bahn und r = 18, Kreisbahnen, Gleichgewichtstemperatur.</summary>
    void HydroInitial(float* f, double isco)
    {
        double m = Math.Max(1, HydroMass), dx = Math.Log(HydroRMax / HydroRMin) / HydroNR, rg = _hydroRg * m;
        for (int i = 0; i < HydroNR; i++)
        {
            double r = HydroRMin * Math.Exp((i + 0.5) * dx);
            double vK = Math.Sqrt(0.5 * m * r) / Math.Max(r - rg, 0.05), h = 0.05;
            double taper = Smooth(isco * 0.97, isco * 1.2, r) * (1 - Smooth(15, 21, r));
            double S = Math.Max(1e-4, Math.Pow(r / 4, -0.6) * taper);
            double e0 = h * vK * h * vK / (5.0 / 3 * 2.0 / 3);
            for (int j = 0; j < HydroNP; j++)
            {
                // kleine Störung, damit die Turbulenz sofort Strukturen bildet
                double pert = 1 + 0.08 * Math.Sin(j * 0.31 + i * 0.7) * Math.Sin(j * 0.05 + i * 0.11);
                long o = ((long)i * HydroNP + j) * 4;
                f[o] = (float)(S * pert); f[o + 1] = 0; f[o + 2] = (float)(S * pert * r * vK); f[o + 3] = (float)(S * pert * e0);
            }
        }
        static double Smooth(double a, double b, double x) { double t = Math.Clamp((x - a) / (b - a), 0, 1); return t * t * (3 - 2 * t); }
    }

    /// <summary>Gasströmung um die seit dem letzten Bild vergangene Zeit weiterrechnen (mehrere kleine Schritte, Heun).</summary>
    void RecordHydro(SingScene s, Slot sl, bool refine)
    {
        // Auflösung oder Spin geändert → Gitter neu anlegen (Kerr: innerste stabile Bahn näher am Loch)
        double isco = SingScene.Isco(s.Spin > 1e-4 ? s.Spin : 0);
        int nr = HydroLevels[Math.Clamp(s.HydroLevel, 0, HydroLevels.Length - 1)];
        if (nr != HydroNR || Math.Abs(isco / 3 - _hydroRg) > 0.02) { HydroNR = nr; _hydroRg = isco / 3; _hydroReset = true; }
        // Lochgröße (Regler) deutlich geändert: Anfangsscheibe zur neuen Masse passend neu anlegen
        if (s.Mode == SingScene.ModeHole && Math.Abs(HydroMass - _hydroMassInit) > 0.08) _hydroReset = true;
        // Gitter bis kurz vor den Horizont (Gas stürzt sichtbar hinein), aber außerhalb des Pol des Potentials bei rg
        double horizon = 0.5 + Math.Sqrt(Math.Max(0.25 - Math.Pow(s.Spin * 0.5, 2), 0));
        HydroRMin = Math.Max(1.25 * _hydroRg, 1.05 * horizon);
        if (_hydroReset)
        {
            _hydroMassInit = HydroMass;
            HydroInitial((float*)_hInitPtr, isco * Math.Max(1, HydroMass));
            _list.ResourceBarrier(ResourceBarrier.BarrierTransition(_hA, ResourceStates.UnorderedAccess, ResourceStates.CopyDest));
            _list.CopyBufferRegion(_hA, 0, _hInit, 0, (ulong)(HydroNR * HydroNP * 16L));
            _list.ResourceBarrier(ResourceBarrier.BarrierTransition(_hA, ResourceStates.CopyDest, ResourceStates.UnorderedAccess));
            _hydroReset = false; _hydroLastTime = double.NaN; _hydroT = 0;
        }
        double simDt = double.IsNaN(_hydroLastTime) || s.Time < _hydroLastTime || refine || s.FreezeParticles ? 0 : (s.Time - _hydroLastTime) * 2 * HydroSpeed;
        _hydroLastTime = s.Time;
        simDt = Math.Min(simDt, 1.5);
        _hydroSimDt = Math.Max(simDt, 0);
        if (simDt <= 0) return;
        double DtMax = 0.4 * HydroRMin * Math.Log(HydroRMax / HydroRMin) / HydroNR;   // Courant-Bedingung an der innersten Zelle
        int n = Math.Clamp((int)Math.Ceiling(simDt / DtMax), 1, 400);
        double dt = simDt / n;
        float* p = (float*)sl.HydroPtr;
        new Span<float>(p, 128).Clear();
        p[0] = (float)dt; p[1] = (float)_hydroT; p[2] = (float)Math.Max(1, HydroMass); p[3] = 2;
        p[4] = StarX; p[5] = StarZ; p[6] = StarQ; p[7] = Math.Max(StarSoft, 1);
        p[8] = IndX; p[9] = IndZ; p[10] = 0.005f; p[11] = (float)((HydroFeed ? 4e-4 * HydroAmount : 0) + HydroBurst * 6e-3);
        HydroBurst *= Math.Exp(-simDt / 40);
        p[12] = 0.05f; p[13] = 1e-4f; p[14] = 17; p[15] = Math.Min(HydroInjCount, MaxInj);
        for (int i = 0; i < Math.Min(HydroInjCount, MaxInj) * 8; i++) p[16 + i] = HydroInj[i];
        p[124] = HydroNR; p[125] = HydroNP; p[126] = (float)_hydroRg; p[127] = (float)HydroRMin;
        _hydroT += simDt;
        Pso("hydro");
        _list.SetComputeRootConstantBufferView(0, sl.HydroCb.GPUVirtualAddress);
        for (int k = 0; k < n; k++)
        {
            Uav(0, _hB); Uav(3, _hA); Uav(4, _hA); Consts(0);
            _list.Dispatch(Groups(HydroNP, 64), Groups(HydroNR, 4), 1); Barrier();
            Uav(0, _hA); Uav(3, _hB); Uav(4, _hA); Consts(1);
            _list.Dispatch(Groups(HydroNP, 64), Groups(HydroNR, 4), 1); Barrier();
        }
        for (int uu = 0; uu < 6; uu++) Uav(uu, null);
    }

    /// <summary>Diagnose: Jet-Teilchen zählen (lebend, größter Weg) und Summe des Jet-Volumens.</summary>
    public string DebugJets()
    {
        Drain();
        float[] Read(ID3D12Resource r, long bytes, bool tex = false)
        {
            var rb = Buf(bytes, HeapType.Readback);
            if (_listOpen) { _list.Close(); _listOpen = false; }
            _setupAlloc.Reset(); _list.Reset(_setupAlloc, null); _listOpen = true;
            _list.ResourceBarrier(ResourceBarrier.BarrierTransition(r, ResourceStates.UnorderedAccess, ResourceStates.CopySource));
            _list.CopyBufferRegion(rb, 0, r, 0, (ulong)bytes);
            _list.ResourceBarrier(ResourceBarrier.BarrierTransition(r, ResourceStates.CopySource, ResourceStates.UnorderedAccess));
            ExecuteAndWait();
            var o = new float[bytes / 4];
            void* p; rb.Map(0, null, &p).CheckError();
            fixed (float* d = o) Buffer.MemoryCopy(p, d, bytes, bytes);
            rb.Unmap(0); Free(ref rb);
            return o;
        }
        var jp = Read(_jetP, JetN * 32L);
        int alive = 0; double maxS = 0, sumB = 0;
        for (int i = 0; i < JetN; i++) if (jp[8 * i + 3] >= 0) { alive++; maxS = Math.Max(maxS, jp[8 * i]); sumB += jp[8 * i + 5]; }
        return $"Jet-Teilchen lebend {alive}, größter Weg {maxS:F1}, Ø Helligkeit {(alive > 0 ? sumB / alive : 0):F2}, Kopf {_jetHead}, Vorrat {_jetReservoir:F1}";
    }

    /// <summary>Diagnose: Gitterzustand zurücklesen (je Zelle Σ, Σ·v_r, ℓ, Σ·e).</summary>
    public float[] ReadHydro()
    {
        Drain();
        long bytes = HydroNR * HydroNP * 16L;
        var rb = Buf(bytes, HeapType.Readback);
        if (_listOpen) { _list.Close(); _listOpen = false; }
        _setupAlloc.Reset(); _list.Reset(_setupAlloc, null); _listOpen = true;
        _list.ResourceBarrier(ResourceBarrier.BarrierTransition(_hA, ResourceStates.UnorderedAccess, ResourceStates.CopySource));
        _list.CopyBufferRegion(rb, 0, _hA, 0, (ulong)bytes);
        _list.ResourceBarrier(ResourceBarrier.BarrierTransition(_hA, ResourceStates.CopySource, ResourceStates.UnorderedAccess));
        ExecuteAndWait();
        var o = new float[HydroNR * HydroNP * 4];
        void* pp; rb.Map(0, null, &pp).CheckError();
        fixed (float* d = o) Buffer.MemoryCopy(pp, d, bytes, bytes);
        rb.Unmap(0); Free(ref rb);
        return o;
    }

    /// <summary>Gasströmung ohne Bild weiterrechnen (Testbilder, Vorspulen): phys = Zeit in r_s/c.</summary>
    public void AdvanceHydro(SingScene s, double phys)
    {
        Drain();
        var sl = _slots[_slot];
        double t = s.Time;
        while (phys > 0)
        {
            double step = Math.Min(phys, 1.5);
            if (_listOpen) { _list.Close(); _listOpen = false; }
            _setupAlloc.Reset(); _list.Reset(_setupAlloc, null); _listOpen = true;
            _list.SetComputeRootSignature(_rs);
            for (int k = 0; k < 6; k++) Srv(k, 0);
            if (double.IsNaN(_hydroLastTime) || _hydroReset) { var s0 = s.Clone(); s0.Time = t; RecordHydro(s0, sl, false); }
            t += step / (2 * HydroSpeed);
            var s1 = s.Clone(); s1.Time = t;
            RecordHydro(s1, sl, false);
            ExecuteAndWait();
            phys -= step;
        }
        s.Time = t;
    }

    uint[] CompositeConsts(SingScene s, HudImage hud)
    {
        var bl = _bloom[0];
        // Riesenstern und Pulsar sind große, sehr helle Flächen: Linsen-Geister und Streifen würden sie als Flecken quer
        // durchs Bild spiegeln → dort stark abgeschwächt
        double lens = s.Mode == SingScene.ModeHole ? 1.0 : 0.2;
        return new uint[]
        {
            (uint)OutW, (uint)OutH, (uint)bl.w, (uint)bl.h,
            (uint)(hud?.W ?? 0), (uint)(hud?.H ?? 0), (uint)(hud?.X ?? 0), (uint)(hud?.Y ?? 0),
            F(s.Bloom * 0.04), F(s.Flare * 0.5 * lens), F(s.Grain), F(s.Vignette),
            F(s.Chroma * 0.0035), F(s.Streak * 0.5 * (0.5 + 0.5 * lens)), (_frame & 0x3FFFFFFFu) | (s.Mode != SingScene.ModeHole ? 0x80000000u : 0) | (s.Mode == SingScene.ModePulsar ? 0x40000000u : 0), (uint)_pitch,   // Bit 31: AgX statt ACES
        };
        static uint F(double v) => BitConverter.SingleToUInt32Bits((float)v);
    }

    long Collect(int k, byte[] bgra)
    {
        var sl = _slots[k];
        WaitFor(sl.Fence);
        sl.Pending = false;
        if (bgra != null)
        {
            void* p; sl.RbOut.Map(0, null, &p).CheckError();
            fixed (byte* d = bgra)
            {
                int row = OutW * 4;
                for (int y = 0; y < OutH && (long)(y + 1) * row <= bgra.Length; y++)
                    Buffer.MemoryCopy((byte*)p + (long)y * _pitch * 4, d + (long)y * row, row, row);
            }
            sl.RbOut.Unmap(0);
        }
        void* sp; sl.RbStats.Map(0, null, &sp).CheckError();
        long steps = 0, rq = 0;
        for (int j = 0; j < sl.Samples; j++) { steps += ((uint*)sp)[2 * j]; rq += ((uint*)sp)[2 * j + 1]; }
        sl.RbStats.Unmap(0);
        LastSteps = steps; LastRayQueries = rq; LastSamples = sl.Samples;
        if (sl.BoxPending)
        {
            sl.BoxPending = false;
            void* bp; sl.RbBox.Map(0, null, &bp).CheckError();
            var bu = (uint*)bp;
            static float Un(uint u) => BitConverter.UInt32BitsToSingle((u & 0x80000000u) != 0 ? u & 0x7FFFFFFFu : ~u);
            if (bu[0] != 0xFFFFFFFFu)
            {
                Star.MeasuredMin = new(Un(bu[0]), Un(bu[1]), Un(bu[2]));
                Star.MeasuredMax = new(Un(bu[3]), Un(bu[4]), Un(bu[5]));
                Star.Measured = true;
            }
            sl.RbBox.Unmap(0);
        }
        if (sl.FluxDt > 0)
        {
            void* fp; sl.RbFlux.Map(0, null, &fp).CheckError();
            LastInflow = *(uint*)fp / 1e6;
            sl.RbFlux.Unmap(0);
            _jetReservoir = Math.Min(_jetReservoir + LastInflow * sl.FluxDt * JetSpawnPerMass, JetN / 4.0);
        }
        else LastInflow = 0;
        return steps;
    }

    /// <summary>
    /// Rohes HDR-Bild (belichtet, planar [3][h][w]) in genau w × h ohne Hochskalieren: frames × spp Strahlen je Pixel gemittelt.
    /// Für Trainingsdaten des Netzes und Vergleiche.
    /// </summary>
    public float[] RenderHdr(SingScene scene, int w, int h, int spp, int frames)
    {
        Resize(w, h, false, 1.0);
        if (InW != w || InH != h) throw new ArgumentException($"Größe {w} × {h} nicht möglich (Vielfache von 4 verwenden).");
        var s = scene.Clone();
        s.FullLoad = false; s.Samples = spp;
        for (int i = 0; i < frames; i++) { s.Accumulate = 1f / (i + 1); Render(s, null); }
        Drain();
        long bytes = (long)InW * InH * 16;
        var rb = Buf(bytes, HeapType.Readback);
        if (_listOpen) { _list.Close(); _listOpen = false; }
        _setupAlloc.Reset(); _list.Reset(_setupAlloc, null); _listOpen = true;
        _list.ResourceBarrier(ResourceBarrier.BarrierTransition(_accum, ResourceStates.UnorderedAccess, ResourceStates.CopySource));
        _list.CopyBufferRegion(rb, 0, _accum, 0, (ulong)bytes);
        _list.ResourceBarrier(ResourceBarrier.BarrierTransition(_accum, ResourceStates.CopySource, ResourceStates.UnorderedAccess));
        ExecuteAndWait();
        var o = new float[3 * InW * InH];
        void* p; rb.Map(0, null, &p).CheckError();
        var f = (float*)p; float e = (float)s.Exposure; int n = InW * InH;
        for (int i = 0; i < n; i++) { o[i] = f[4 * i] * e; o[n + i] = f[4 * i + 1] * e; o[2 * n + i] = f[4 * i + 2] * e; }
        rb.Unmap(0);
        Free(ref rb);
        return o;
    }

    /// <summary>Diagnose: internes HDR (Eingang des Netzes) und hochskaliertes HDR (Ausgang) zurücklesen, jeweils float4 je Pixel.</summary>
    public (float[] lr, float[] hr) ReadAccumAndHi()
    {
        Drain();
        float[] One(ID3D12Resource r, long px)
        {
            var rb = Buf(px * 16, HeapType.Readback);
            if (_listOpen) { _list.Close(); _listOpen = false; }
            _setupAlloc.Reset(); _list.Reset(_setupAlloc, null); _listOpen = true;
            _list.ResourceBarrier(ResourceBarrier.BarrierTransition(r, ResourceStates.UnorderedAccess, ResourceStates.CopySource));
            _list.CopyBufferRegion(rb, 0, r, 0, (ulong)(px * 16));
            _list.ResourceBarrier(ResourceBarrier.BarrierTransition(r, ResourceStates.CopySource, ResourceStates.UnorderedAccess));
            ExecuteAndWait();
            var o = new float[px * 4];
            void* p; rb.Map(0, null, &p).CheckError();
            fixed (float* d = o) Buffer.MemoryCopy(p, d, px * 16, px * 16);
            rb.Unmap(0);
            Free(ref rb);
            return o;
        }
        return (One(_accum, (long)InW * InH), One(_hi, (long)OutW * OutH));
    }

    /// <summary>Diagnose: Zwischenpuffer zurücklesen (Mittelwert, NaN-Anzahl, Mitte).</summary>
    public string DebugBuffers()
    {
        Drain();
        string One(string name, ID3D12Resource r, int w, int h)
        {
            long bytes = (long)w * h * 16;
            var rb = Buf(bytes, HeapType.Readback);
            if (_listOpen) { _list.Close(); _listOpen = false; }
            _setupAlloc.Reset(); _list.Reset(_setupAlloc, null); _listOpen = true;
            _list.ResourceBarrier(ResourceBarrier.BarrierTransition(r, ResourceStates.UnorderedAccess, ResourceStates.CopySource));
            _list.CopyBufferRegion(rb, 0, r, 0, (ulong)bytes);
            _list.ResourceBarrier(ResourceBarrier.BarrierTransition(r, ResourceStates.CopySource, ResourceStates.UnorderedAccess));
            ExecuteAndWait();
            void* p; rb.Map(0, null, &p).CheckError();
            var f = (float*)p; double sum = 0; long nan = 0;
            for (long i = 0; i < (long)w * h * 4; i++) { float v = f[i]; if (float.IsNaN(v) || float.IsInfinity(v)) nan++; else if ((i & 3) != 3) sum += v; }
            long c = ((long)(h / 2) * w + w / 2) * 4;
            string s = $"{name}: Ø {sum / (w * (long)h * 3):G4}, NaN/Inf {nan}, Mitte ({f[c]:G3}, {f[c + 1]:G3}, {f[c + 2]:G3})";
            rb.Unmap(0);
            Free(ref rb);
            return s;
        }
        return string.Join(" | ", One("accum", _accum, InW, InH), One("hi", _hi, OutW, OutH), One("bloom0", _bloom[0].buf, _bloom[0].w, _bloom[0].h));
    }

    // ------------------------------------------------------------------------------------------------ Physik-Kontrolle
    /// <summary>
    /// Mit demselben Integrator wie beim Rendern:
    ///  • Schwarzschild: kritischer Stoßparameter 2,598 (b = 2,55 fällt hinein, 2,65 entkommt), Ablenkung bei b = 50
    ///    gegen α = 2/b + 15π/(16 b²).
    ///  • Kerr χ = 0,9: kritische Stoßparameter für mit- und gegenläufige Photonen.
    /// </summary>
    public (bool ok, string text) Check()
    {
        Drain();
        float[] Run(float[] bs, bool kerr, double chi)
        {
            var bIn = Map(bs.Length * 4, out byte* bp);
            fixed (float* f = bs) Buffer.MemoryCopy(f, bp, bs.Length * 4, bs.Length * 4);
            var res = Buf(bs.Length * 16);
            var rb = Buf(bs.Length * 16, HeapType.Readback);
            var cb = Map(256, out byte* cp);
            new Span<byte>(cp, 256).Clear();
            double a = chi * 0.5;
            ((uint*)cp)[20] = (uint)bs.Length; ((uint*)cp)[24] = kerr ? 16u : 0u;
            ((float*)cp)[28] = (float)a; ((float*)cp)[30] = (float)(0.5 + Math.Sqrt(0.25 - a * a));
            if (_listOpen) { _list.Close(); _listOpen = false; }
            _setupAlloc.Reset(); _list.Reset(_setupAlloc, null); _listOpen = true;
            _list.SetComputeRootSignature(_rs);
            for (int t = 0; t < 6; t++) Srv(t, 0);
            for (int u = 0; u < 6; u++) Uav(u, null);
            Pso("probe");
            _list.SetComputeRootConstantBufferView(0, cb.GPUVirtualAddress);
            Srv(5, bIn.GPUVirtualAddress); Uav(0, res);
            _list.Dispatch(1, 1, 1);
            _list.ResourceBarrier(ResourceBarrier.BarrierTransition(res, ResourceStates.UnorderedAccess, ResourceStates.CopySource));
            _list.CopyBufferRegion(rb, 0, res, 0, (ulong)(bs.Length * 16));
            _list.ResourceBarrier(ResourceBarrier.BarrierTransition(res, ResourceStates.CopySource, ResourceStates.UnorderedAccess));
            ExecuteAndWait();
            var r = new float[bs.Length * 4];
            void* p; rb.Map(0, null, &p).CheckError();
            fixed (float* d = r) Buffer.MemoryCopy(p, d, r.Length * 4, r.Length * 4);
            rb.Unmap(0);
            foreach (var x in new[] { bIn, res, rb, cb }) { var y = x; Free(ref y); }
            return r;
        }
        var s = Run(new[] { 2.55f, 2.65f, 50f, 100f }, false, 0);
        bool capture = s[3] == 0f, escape = s[7] == 1f;
        double Defl(int i) => Math.Acos(Math.Clamp(s[4 * i], -1f, 1f));
        double a50 = Defl(2), e50 = 2.0 / 50 + 15 * Math.PI / 16 / 2500;
        double err50 = Math.Abs(a50 - e50) / e50;
        var (bp, br) = SingScene.CriticalB(0.9);
        var k = Run(new[] { (float)(-bp + 0.04), (float)(-bp - 0.04), (float)(br - 0.04), (float)(br + 0.04) }, true, 0.9);
        bool okP = k[3] == 0 && k[7] == 1, okR = k[11] == 0 && k[15] == 1;
        bool ok = capture && escape && err50 < 0.01 && okP && okR;
        string text = $"Photonensphäre: b = 2,55 {(capture ? "fällt hinein ✓" : "✗")}, b = 2,65 {(escape ? "entkommt ✓" : "✗")} (exakt 2,598) · "
                    + $"Ablenkung b = 50: {a50 * 180 / Math.PI:0.0000}° (Theorie {e50 * 180 / Math.PI:0.0000}°, {err50 * 100:0.00} %) {(err50 < 0.01 ? "✓" : "✗")} · "
                    + $"Kerr χ = 0,9: mitläufig b = {bp:0.000} {(okP ? "✓" : "✗")}, gegenläufig b = {br:0.000} {(okR ? "✓" : "✗")}";
        return (ok, text);
    }

    public void Dispose()
    {
        try { Drain(); } catch { }
        _sr?.Dispose();
        _belt?.Dispose();
        foreach (var r in _all) r.Dispose();
        foreach (var s in _slots) s.Alloc?.Dispose();
        foreach (var p in _pso.Values) p.Dispose();
        _srvHeap?.Dispose();
        _rs?.Dispose(); _list?.Dispose(); _setupAlloc?.Dispose(); Queue?.Dispose(); _fence?.Dispose(); Device?.Dispose();
        _ev.Dispose();
    }
}
