using System.Diagnostics;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using Vortice.Direct3D12;
using Vortice.DirectML;
using Vortice.DXGI;

namespace PrimSieb.Ai;

/// <summary>
/// Praktischer KI-Benchmark: neuronale Bildgenerierung mit einem CPPN
/// (Compositional Pattern Producing Network). Jedes Pixel läuft durch ein vollständig verbundenes Netz:
///   Eingang: x, y, r und Fourier-Merkmale sin/cos(kπx), sin/cos(kπy)  →  L Schichten tanh  →  RGB (Sigmoid)
/// Die Gewichte sind zufällig (Startwert = „Motiv“), die erste Schicht wird über die Zeit leicht verschoben →
/// flüssige Animation. Auf der GPU laufen alle Schichten als FP16-GEMM mit eingebauter Aktivierung über DirectML
/// (also auf XMX / Tensor Cores / WMMA), auf der CPU als FP32-GEMM mit AVX.
/// Kontrolle: 64 zufällige Pixel werden unabhängig in doppelter Genauigkeit nachgerechnet.
/// </summary>
public sealed class NeuralArt
{
    public const int InFeatures = 32;
    /// <summary>Merkmal mit festem Wert 1 → Bias als Gewichtszeile (reine GEMM, läuft auf den KI-Kernen).</summary>
    public const int ConstFeature = 20;
    public readonly int Width, Height, Depth, Hidden, Seed;
    public int Pixels => Width * Height;
    public readonly float[] Features;              // P × InFeatures
    public readonly List<float[]> Weights = new();  // je Schicht K × N (Zeilen = Eingang)
    public readonly List<float[]> Biases = new();
    readonly float[] _bias0, _phase, _freq;

    public NeuralArt(int width, int height, int depth, int hidden, int seed)
    {
        Width = width; Height = height; Depth = depth; Hidden = hidden; Seed = seed;
        Features = new float[(long)Pixels * InFeatures];
        double aspect = (double)width / height;
        Parallel.For(0, height, y =>
        {
            for (int x = 0; x < width; x++)
            {
                double fx = ((x + 0.5) / width * 2 - 1) * aspect, fy = (y + 0.5) / height * 2 - 1;
                long o = ((long)y * width + x) * InFeatures;
                Features[o] = (float)fx; Features[o + 1] = (float)fy; Features[o + 2] = (float)Math.Sqrt(fx * fx + fy * fy);
                int k = 3;
                foreach (double f in new[] { 0.5, 1.0, 2.0, 3.0 })
                {
                    Features[o + k++] = (float)Math.Sin(f * Math.PI * fx); Features[o + k++] = (float)Math.Cos(f * Math.PI * fx);
                    Features[o + k++] = (float)Math.Sin(f * Math.PI * fy); Features[o + k++] = (float)Math.Cos(f * Math.PI * fy);
                }
                Features[o + k] = (float)Math.Cos(2 * Math.PI * Math.Sqrt(fx * fx + fy * fy));
                Features[o + ConstFeature] = 1f;
            }
        });
        var rnd = new Random(seed);
        double Gauss() => Math.Sqrt(-2 * Math.Log(1 - rnd.NextDouble())) * Math.Cos(2 * Math.PI * rnd.NextDouble());
        int kin = InFeatures;
        for (int l = 0; l <= depth; l++)
        {
            int kout = l == depth ? 4 : hidden;
            double gain = l == 0 ? 1.8 : l == depth ? 3.5 : 1.35;
            var w = new float[kin * kout];
            for (int i = 0; i < w.Length; i++) w[i] = (float)(Gauss() * gain / Math.Sqrt(kin));
            var b = new float[kout];
            for (int i = 0; i < kout; i++) b[i] = (float)(Gauss() * 0.3);
            Weights.Add(w); Biases.Add(b);
            kin = kout;
        }
        FoldBiases();
        _bias0 = (float[])Biases[0].Clone();
        _phase = Enumerable.Range(0, hidden).Select(_ => (float)(rnd.NextDouble() * Math.PI * 2)).ToArray();
        _freq = Enumerable.Range(0, hidden).Select(_ => (float)(0.3 + rnd.NextDouble() * 0.9)).ToArray();
    }

    /// <summary>Rechenoperationen pro Bild (Multiplikation + Addition = 2).</summary>
    public double FlopsPerImage
    {
        get
        {
            double s = 0; int kin = InFeatures;
            for (int l = 0; l <= Depth; l++) { int kout = l == Depth ? 4 : Hidden; s += 2.0 * kin * kout; kin = kout; }
            return s * Pixels;
        }
    }

    /// <summary>
    /// Bias → Gewichte: Zeile „Eins-Eingang“ enthält den Bias. In jeder verdeckten Schicht bleibt Einheit 0
    /// konstant 1 (Gewicht 20 vom vorigen Eins-Eingang, tanh(20) = 1 auch in FP16).
    /// </summary>
    void FoldBiases()
    {
        int kin = InFeatures, one = ConstFeature;
        for (int l = 0; l <= Depth; l++)
        {
            int kout = l == Depth ? 4 : Hidden;
            var w = Weights[l]; var b = Biases[l];
            for (int j = 0; j < kout; j++) w[one * kout + j] = b[j];
            if (l < Depth)
            {
                for (int k = 0; k < kin; k++) w[k * kout + 0] = 0f;
                w[one * kout + 0] = 20f;
            }
            one = 0;
            kin = kout;
        }
    }

    /// <summary>Animation: Bias der ersten Schicht (Zeile ConstFeature der Gewichte) wandert langsam.</summary>
    public void SetTime(double t)
    {
        var b = Biases[0];
        var w = Weights[0];
        for (int j = 1; j < Hidden; j++)
        {
            b[j] = _bias0[j] + 0.9f * MathF.Sin((float)t * _freq[j] + _phase[j]);
            w[ConstFeature * Hidden + j] = b[j];
        }
    }

    /// <summary>Referenz für ein Pixel in doppelter Genauigkeit (optional mit FP16-gerundeten Werten).</summary>
    public double[] Reference(int pixel, bool half)
    {
        double R(float v) => half ? (double)(float)(Half)v : v;
        var a = new double[InFeatures];
        for (int i = 0; i < InFeatures; i++) a[i] = R(Features[(long)pixel * InFeatures + i]);
        int kin = InFeatures;
        for (int l = 0; l <= Depth; l++)
        {
            int kout = l == Depth ? 4 : Hidden;
            var o = new double[kout];
            var w = Weights[l]; var b = Biases[l];
            for (int j = 0; j < kout; j++)
            {
                double s = 0;
                for (int k = 0; k < kin; k++) s += a[k] * R(w[k * kout + j]);
                o[j] = l == Depth ? 1 / (1 + Math.Exp(-s)) : Math.Tanh(s);
            }
            a = o; kin = kout;
        }
        return a;
    }

    /// <summary>Netzausgabe → Farbe: Ausgang 1 = Farbton, 2 = Sättigung, 3 = Helligkeit (nur Darstellung).</summary>
    public static void ToBgra(ReadOnlySpan<float> rgba4, byte[] bgra, int pixels)
    {
        for (int i = 0; i < pixels; i++)
        {
            float h = 200f + rgba4[4 * i] * 300f, s = 0.55f + 0.45f * rgba4[4 * i + 1], v = 0.15f + 0.85f * rgba4[4 * i + 2];
            h %= 360f; if (h < 0) h += 360f;
            float c = v * s, x = c * (1 - MathF.Abs(h / 60f % 2 - 1)), m = v - c;
            float r, g, b;
            if (h < 60) (r, g, b) = (c, x, 0); else if (h < 120) (r, g, b) = (x, c, 0); else if (h < 180) (r, g, b) = (0, c, x);
            else if (h < 240) (r, g, b) = (0, x, c); else if (h < 300) (r, g, b) = (x, 0, c); else (r, g, b) = (c, 0, x);
            bgra[4 * i + 2] = (byte)Math.Clamp((r + m) * 255f, 0, 255);
            bgra[4 * i + 1] = (byte)Math.Clamp((g + m) * 255f, 0, 255);
            bgra[4 * i] = (byte)Math.Clamp((b + m) * 255f, 0, 255);
            bgra[4 * i + 3] = 255;
        }
    }
}

/// <summary>Ausführung des CPPN auf der CPU (FP32, AVX-GEMM + tanh).</summary>
public sealed class NeuralArtCpu
{
    readonly NeuralArt _net;
    readonly float[][] _act;
    public NeuralArtCpu(NeuralArt net)
    {
        _net = net;
        _act = new[] { new float[(long)net.Pixels * net.Hidden], new float[(long)net.Pixels * net.Hidden] };
    }

    public float[] Output { get; private set; }

    public void Run()
    {
        var net = _net;
        float[] input = net.Features; int kin = NeuralArt.InFeatures;
        for (int l = 0; l <= net.Depth; l++)
        {
            int kout = l == net.Depth ? 4 : net.Hidden;
            var outp = l == net.Depth ? (Output ??= new float[(long)net.Pixels * 4]) : _act[l & 1];
            CpuGemm.GemmRect(input, net.Weights[l], outp, net.Pixels, kin, kout);
            var b = net.Biases[l];
            bool last = l == net.Depth;
            Parallel.For(0, (net.Pixels + 4095) / 4096, c =>
            {
                long p0 = (long)c * 4096, p1 = Math.Min(net.Pixels, p0 + 4096);
                for (long p = p0; p < p1; p++)
                    for (int j = 0; j < kout; j++)
                    {
                        float s = outp[p * kout + j];
                        outp[p * kout + j] = last ? 1f / (1f + MathF.Exp(-s)) : FastTanh(s);
                    }
            });
            input = outp; kin = kout;
        }
    }

    static float FastTanh(float x)
    {
        if (x > 4.97f) return 1f;
        if (x < -4.97f) return -1f;
        float x2 = x * x;
        return x * (135135f + x2 * (17325f + x2 * (378f + x2))) / (135135f + x2 * (62370f + x2 * (3150f + x2 * 28f)));
    }
}

/// <summary>Ausführung des CPPN auf der GPU über DirectML (FP16, GEMM mit eingebauter Aktivierung).</summary>
public sealed unsafe class NeuralArtGpu : IDisposable
{
    readonly NeuralArt _net;
    readonly ID3D12Device _dev;
    readonly ID3D12CommandQueue _queue;
    readonly ID3D12CommandAllocator _alloc;
    readonly ID3D12GraphicsCommandList _list;
    readonly ID3D12Fence _fence;
    readonly IDMLDevice _dml;
    readonly AutoResetEvent _ev = new(false);
    ulong _fv;
    readonly List<IDisposable> _trash = new();
    readonly List<(IDMLCompiledOperator op, IDMLBindingTable table, ID3D12DescriptorHeap heap)> _layers = new();
    readonly ID3D12Resource _in, _a0, _a1, _out, _tmp, _upload, _readback;
    readonly List<ID3D12Resource> _weights = new();
    readonly IDMLCommandRecorder _rec;
    readonly long _biasBytes;
    public string AdapterName { get; }

    public static string Stage = "";

    public NeuralArtGpu(NeuralArt net, int adapterIndex)
    {
        _net = net;
        using var f = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        f.EnumAdapters1((uint)adapterIndex, out IDXGIAdapter1 adapter).CheckError();
        using (adapter)
        {
            AdapterName = adapter.Description1.Description.Trim();
            D3D12.D3D12CreateDevice(adapter, Vortice.Direct3D.FeatureLevel.Level_11_0, out _dev).CheckError();
        }
        _queue = _dev.CreateCommandQueue(new CommandQueueDescription(CommandListType.Compute));
        _alloc = _dev.CreateCommandAllocator(CommandListType.Compute);
        _list = _dev.CreateCommandList<ID3D12GraphicsCommandList>(0, CommandListType.Compute, _alloc, null);
        _fence = _dev.CreateFence(0);
        _dml = DML.DMLCreateDevice(_dev, CreateDeviceFlags.None);
        _rec = _dml.CreateCommandRecorder();

        long P = net.Pixels;
        _in = Buf(P * NeuralArt.InFeatures * 2, HeapType.Default);
        _a0 = Buf(P * net.Hidden * 2, HeapType.Default);
        _a1 = Buf(P * net.Hidden * 2, HeapType.Default);
        _out = Buf(P * 4 * 2, HeapType.Default);
        _tmp = Buf(P * net.Hidden * 2, HeapType.Default);
        _biasBytes = Align((long)net.Hidden * 2);
        long wBytes = 0;
        foreach (var w in net.Weights) wBytes += Align(w.Length * 2L);
        long upBytes = Math.Max(P * NeuralArt.InFeatures * 2, wBytes + _biasBytes);
        _upload = Buf(upBytes, HeapType.Upload);
        _readback = Buf(P * 4 * 2, HeapType.Readback);

        // Merkmale + Gewichte hochladen
        void* map;
        _upload.Map(0, null, &map).CheckError();
        var h = (Half*)map;
        for (long i = 0; i < net.Features.LongLength; i++) h[i] = (Half)net.Features[i];
        _upload.Unmap(0);
        _list.CopyBufferRegion(_in, 0, _upload, 0, (ulong)(P * NeuralArt.InFeatures * 2));
        Stage = "Merkmale hochladen";
        ExecuteAndWait();
        _upload.Map(0, null, &map).CheckError();
        h = (Half*)map;
        long off = 0;
        var offs = new List<long>();
        foreach (var w in net.Weights)
        {
            offs.Add(off);
            for (int i = 0; i < w.Length; i++) h[off / 2 + i] = (Half)w[i];
            off += Align(w.Length * 2L);
        }
        _upload.Unmap(0);
        for (int l = 0; l < net.Weights.Count; l++)
        {
            var wb = Buf(Align(net.Weights[l].Length * 2L), HeapType.Default);
            _weights.Add(wb);
            _list.CopyBufferRegion(wb, 0, _upload, (ulong)offs[l], (ulong)(net.Weights[l].Length * 2));
        }
        Stage = "Gewichte hochladen";
        ExecuteAndWait();

        // Je Schicht: GEMM (A·W, reine Matrixmultiplikation → KI-Kerne) und danach tanh bzw. Sigmoid
        int kin = NeuralArt.InFeatures;
        for (int l = 0; l <= net.Depth; l++)
        {
            int kout = l == net.Depth ? 4 : net.Hidden;
            bool last = l == net.Depth;
            var src = l == 0 ? _in : (l % 2 == 1 ? _a0 : _a1);
            var dst = last ? _out : (l % 2 == 0 ? _a0 : _a1);
            ulong srcBytes = (ulong)(P * kin * 2), tmpBytes = (ulong)(P * kout * 2);
            var gemm = new GeneralMatrixMultiplyOperatorDescription
            {
                ATensor = Tensor(P, kin), BTensor = Tensor(kin, kout), OutputTensor = Tensor(P, kout),
                TransformA = MatrixTransform.None, TransformB = MatrixTransform.None, Alpha = 1f, Beta = 0f,
            };
            AddOp(new OperatorDescription(gemm),
                  new (ID3D12Resource, ulong, ulong)[] { (src, srcBytes, 0UL), (_weights[l], (ulong)(kin * kout * 2), 0UL), (null, 0UL, 0UL) },
                  _tmp, tmpBytes);
            var t = Tensor(P, kout);
            OperatorDescription act = last
                ? new OperatorDescription(new ActivationSigmoidOperatorDescription { InputTensor = t, OutputTensor = t })
                : new OperatorDescription(new ActivationTanhOperatorDescription { InputTensor = t, OutputTensor = t });
            AddOp(act, new (ID3D12Resource, ulong, ulong)[] { (_tmp, tmpBytes, 0UL) }, dst, tmpBytes);
            kin = kout;
        }
    }

    void AddOp(OperatorDescription desc, (ID3D12Resource buf, ulong size, ulong offset)[] inputs, ID3D12Resource output, ulong outBytes)
    {
        using var op = _dml.CreateOperator(desc);
        var compiled = _dml.CompileOperator(op, ExecutionFlags.AllowHalfPrecisionComputation);
        _trash.Add(compiled);
        using var init = _dml.CreateOperatorInitializer(new[] { compiled });
        var bpI = init.GetBindingProperties(); var bpE = compiled.GetBindingProperties();
        uint descCount = Math.Max(1, Math.Max(bpI.RequiredDescriptorCount, bpE.RequiredDescriptorCount));
        var heap = _dev.CreateDescriptorHeap(new DescriptorHeapDescription(DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView, descCount, DescriptorHeapFlags.ShaderVisible));
        _trash.Add(heap);
        ulong temp = Math.Max(bpI.TemporaryResourceSize, bpE.TemporaryResourceSize);
        var tempBuf = temp > 0 ? Buf((long)temp, HeapType.Default) : null;
        var pers = bpE.PersistentResourceSize > 0 ? Buf((long)bpE.PersistentResourceSize, HeapType.Default) : null;
        var td = new BindingTableDescription
        {
            Dispatchable = init, CPUDescriptorHandle = heap.GetCPUDescriptorHandleForHeapStart(),
            GPUDescriptorHandle = heap.GetGPUDescriptorHandleForHeapStart(), SizeInDescriptors = descCount,
        };
        var table = _dml.CreateBindingTable(td);
        _trash.Add(table);
        if (tempBuf != null && bpI.TemporaryResourceSize > 0) table.BindTemporaryResource(new BindingDescription(new BufferBinding { Buffer = tempBuf, SizeInBytes = temp }));
        if (pers != null) table.BindOutputs(new[] { new BindingDescription(new BufferBinding { Buffer = pers, SizeInBytes = bpE.PersistentResourceSize }) });
        _list.SetDescriptorHeaps(1, new[] { heap });
        _rec.RecordDispatch(_list, init, table);
        Stage = "Initialisierung";
        ExecuteAndWait();
        td.Dispatchable = compiled;
        table.Reset(td);
        BindInputsRaw(table, inputs);
        table.BindOutputs(new[] { new BindingDescription(new BufferBinding { Buffer = output, SizeInBytes = outBytes }) });
        if (tempBuf != null && bpE.TemporaryResourceSize > 0) table.BindTemporaryResource(new BindingDescription(new BufferBinding { Buffer = tempBuf, SizeInBytes = temp }));
        if (pers != null) table.BindPersistentResource(new BindingDescription(new BufferBinding { Buffer = pers, SizeInBytes = bpE.PersistentResourceSize }));
        _layers.Add((compiled, table, heap));
    }

    static long Align(long b) => (b + 255) & ~255L;

    static TensorDescription Tensor(long rows, int cols) => new(new BufferTensorDescription
    {
        DataType = TensorDataType.Float16, Sizes = new uint[] { 1, 1, (uint)rows, (uint)cols },
        TotalTensorSizeInBytes = (ulong)((rows * cols * 2 + 3) & ~3L),
    });

    ID3D12Resource Buf(long size, HeapType heap)
    {
        var state = heap switch { HeapType.Upload => ResourceStates.GenericRead, HeapType.Readback => ResourceStates.CopyDest, _ => ResourceStates.Common };
        var flags = heap == HeapType.Default ? ResourceFlags.AllowUnorderedAccess : ResourceFlags.None;
        var r = _dev.CreateCommittedResource(new HeapProperties(heap), HeapFlags.None, ResourceDescription.Buffer((ulong)Math.Max(size, 256), flags), state);
        _trash.Add(r);
        return r;
    }

    void ExecuteAndWait()
    {
        var reason = _dev.DeviceRemovedReason;
        if (reason.Failure) throw new InvalidOperationException($"Gerät entfernt vor „{Stage}“: 0x{reason.Code:X8}");
        _list.Close();
        _queue.ExecuteCommandList(_list);
        Wait();
        _alloc.Reset();
        _list.Reset(_alloc, null);
    }

    void Wait()
    {
        _fv++;
        _queue.Signal(_fence, _fv);
        if (_fence.CompletedValue < _fv) { _fence.SetEventOnCompletion(_fv, _ev.SafeWaitHandle.DangerousGetHandle()); _ev.WaitOne(); }
    }

    /// <summary>Animierte Bias-Zeile der ersten Schicht hochladen (wenige hundert Byte pro Bild).</summary>
    public void UploadBiases()
    {
        void* map;
        _upload.Map(0, null, &map).CheckError();
        var h = (Half*)map;
        var w = _net.Weights[0];
        int row = NeuralArt.ConstFeature * _net.Hidden;
        for (int j = 0; j < _net.Hidden; j++) h[j] = (Half)w[row + j];
        _upload.Unmap(0);
        _list.CopyBufferRegion(_weights[0], (ulong)(row * 2), _upload, 0, (ulong)(_net.Hidden * 2));
        // Kopierziel → wieder als UAV nutzbar
        _list.ResourceBarrier(ResourceBarrier.BarrierTransition(_weights[0], ResourceStates.CopyDest, ResourceStates.UnorderedAccess));
    }

    /// <summary>Ein Bild berechnen (inkl. Bias-Upload); optional Ergebnis nach rgba4 lesen.</summary>
    public void Run(float[] rgba4)
    {
        UploadBiases();
        foreach (var (op, table, heap) in _layers)
        {
            _list.SetDescriptorHeaps(1, new[] { heap });
            _rec.RecordDispatch(_list, op, table);
            _list.ResourceBarrier(ResourceBarrier.BarrierUnorderedAccessView(null));
        }
        if (rgba4 != null) _list.CopyBufferRegion(_readback, 0, _out, 0, (ulong)(_net.Pixels * 4L * 2));
        ExecuteAndWait();
        if (rgba4 != null)
        {
            void* map;
            _readback.Map(0, null, &map).CheckError();
            var h = (Half*)map;
            int n = _net.Pixels * 4;
            for (int i = 0; i < n; i++) rgba4[i] = (float)h[i];
            _readback.Unmap(0);
        }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct NativeBufferBinding { public IntPtr Buffer; public ulong Offset, Size; }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct NativeBindingDesc { public int Type; public void* Desc; }

    static void BindInputsRaw(IDMLBindingTable table, (ID3D12Resource buf, ulong size, ulong offset)[] inputs)
    {
        int n = inputs.Length;
        var bufs = stackalloc NativeBufferBinding[n];
        var descs = stackalloc NativeBindingDesc[n];
        for (int i = 0; i < n; i++)
        {
            if (inputs[i].buf == null) { descs[i] = new NativeBindingDesc { Type = 0, Desc = null }; continue; }
            bufs[i] = new NativeBufferBinding { Buffer = inputs[i].buf.NativePointer, Offset = inputs[i].offset, Size = inputs[i].size };
            descs[i] = new NativeBindingDesc { Type = 1, Desc = &bufs[i] };
        }
        void** vtbl = *(void***)table.NativePointer;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint, NativeBindingDesc*, void>)vtbl[8];
        fn(table.NativePointer, (uint)n, descs);
        GC.KeepAlive(inputs);
    }

    public void Dispose()
    {
        try { Wait(); } catch { }
        foreach (var t in Enumerable.Reverse(_trash)) t.Dispose();
        _rec?.Dispose(); _dml?.Dispose(); _fence?.Dispose(); _list?.Dispose(); _alloc?.Dispose(); _queue?.Dispose(); _dev?.Dispose();
        _ev.Dispose();
    }
}
