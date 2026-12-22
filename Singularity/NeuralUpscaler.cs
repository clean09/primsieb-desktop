using Vortice.Direct3D12;
using Vortice.DirectML;

namespace PrimSieb.Singularity;

/// <summary>
/// Gewichte des Hochskalier-Netzes: 4 Faltungen (5×5, 3×3, 3×3, 3×3) mit ReLU, die letzte liefert 12 Kanäle =
/// 3 Farben × 2×2 Unterpixel (Reihenfolge wie DirectML DEPTH_TO_SPACE, „DCR“: Kanal (i·2 + j)·3 + c).
/// Das Netz sagt nur den Rest zur bikubischen Vergrößerung voraus (Residuum), gerechnet auf Reinhard-komprimiertem HDR.
/// </summary>
public sealed class SrWeights
{
    public const uint Magic = 0x314E5253;                       // „SRN1“
    public int C = 32;
    public static readonly int[] K = { 5, 3, 3, 3 };
    public int[] Cin => new[] { 3, C, C, C };
    public int[] Cout => new[] { C, C, C, 12 };
    public float[][] Wt = new float[4][], Bias = new float[4][];
    public int TrainedIterations;
    public double TrainLoss, BicubicLoss;

    public static SrWeights Random(int channels, int seed = 1)
    {
        var w = new SrWeights { C = channels };
        var rnd = new Random(seed);
        for (int l = 0; l < 4; l++)
        {
            int fan = w.Cin[l] * K[l] * K[l];
            double std = Math.Sqrt(2.0 / fan) * (l == 3 ? 0.1 : 1.0);           // He-Initialisierung, letzte Schicht klein
            w.Wt[l] = new float[w.Cout[l] * fan];
            for (int i = 0; i < w.Wt[l].Length; i++)
            {
                double u1 = 1 - rnd.NextDouble(), u2 = rnd.NextDouble();
                w.Wt[l][i] = (float)(std * Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2));
            }
            w.Bias[l] = new float[w.Cout[l]];
        }
        return w;
    }

    public void Save(string path)
    {
        using var bw = new BinaryWriter(File.Create(path));
        bw.Write(Magic); bw.Write(C); bw.Write(TrainedIterations); bw.Write(TrainLoss); bw.Write(BicubicLoss);
        for (int l = 0; l < 4; l++) { foreach (var v in Wt[l]) bw.Write(v); foreach (var v in Bias[l]) bw.Write(v); }
    }

    public static SrWeights Load(Stream s)
    {
        using var br = new BinaryReader(s);
        if (br.ReadUInt32() != Magic) throw new InvalidDataException("Keine Netz-Gewichte");
        var w = new SrWeights { C = br.ReadInt32(), TrainedIterations = br.ReadInt32(), TrainLoss = br.ReadDouble(), BicubicLoss = br.ReadDouble() };
        for (int l = 0; l < 4; l++)
        {
            w.Wt[l] = new float[w.Cout[l] * w.Cin[l] * K[l] * K[l]];
            for (int i = 0; i < w.Wt[l].Length; i++) w.Wt[l][i] = br.ReadSingle();
            w.Bias[l] = new float[w.Cout[l]];
            for (int i = 0; i < w.Bias[l].Length; i++) w.Bias[l][i] = br.ReadSingle();
        }
        return w;
    }

    /// <summary>Eingebettete, fertig trainierte Gewichte (null, wenn das Programm ohne gebaut wurde).</summary>
    public static SrWeights Embedded()
    {
        using var s = typeof(SrWeights).Assembly.GetManifestResourceStream("PrimSieb.Singularity.sr_weights.bin");
        return s == null ? null : Load(s);
    }

    public long MacsPerPixel()
    {
        long m = 0;
        for (int l = 0; l < 4; l++) m += (long)Cin[l] * Cout[l] * K[l] * K[l];
        return m;
    }
}

/// <summary>
/// Führt das Netz mit DirectML auf der Grafikkarte aus (FP16 → Matrix-Einheiten: Intel XMX, NVIDIA Tensor Cores,
/// AMD WMMA). Eingang/Ausgang sind Puffer des Renderers (FP16, NCHW); aufgezeichnet wird in dessen Befehlsliste.
/// </summary>
public sealed unsafe class NeuralUpscaler : IDisposable
{
    readonly IDMLDevice _dml;
    readonly IDMLCompiledOperator[] _ops;
    readonly IDMLBindingTable[] _tables;
    readonly IDMLCommandRecorder _rec;
    readonly ID3D12DescriptorHeap _heap;
    readonly List<ID3D12Resource> _res = new();
    readonly ID3D12Resource[] _act = new ID3D12Resource[4];
    readonly ID3D12Resource _temp;
    public readonly int InW, InH;
    public readonly long MacsPerFrame;
    public string Info { get; }

    static TensorDescription T(int n, int c, int h, int w) => new(new BufferTensorDescription
    {
        DataType = TensorDataType.Float16, Sizes = new[] { (uint)n, (uint)c, (uint)h, (uint)w },
        TotalTensorSizeInBytes = (ulong)(((long)n * c * h * w * 2 + 3) & ~3L),
    });

    public NeuralUpscaler(ID3D12Device dev, ID3D12GraphicsCommandList list, Action executeAndWait, SrWeights w, int inW, int inH)
    {
        InW = inW; InH = inH;
        MacsPerFrame = w.MacsPerPixel() * inW * inH;
        _dml = DML.DMLCreateDevice(dev, CreateDeviceFlags.None);
        ID3D12Resource Buf(long bytes, HeapType heap = HeapType.Default)
        {
            var r = dev.CreateCommittedResource(new HeapProperties(heap), HeapFlags.None,
                ResourceDescription.Buffer((ulong)Math.Max(256, (bytes + 255) & ~255L), heap == HeapType.Default ? ResourceFlags.AllowUnorderedAccess : ResourceFlags.None),
                heap == HeapType.Default ? ResourceStates.UnorderedAccess : ResourceStates.GenericRead);
            _res.Add(r);
            return r;
        }

        // --- Operatoren: 4 Faltungen (ReLU in den ersten drei), dann Tiefe → Raum
        var ops = new List<IDMLOperator>();
        var flags = ExecutionFlags.AllowHalfPrecisionComputation;
        var compiled = new List<IDMLCompiledOperator>();
        for (int l = 0; l < 4; l++)
        {
            int k = SrWeights.K[l], p = k / 2;
            var desc = new ConvolutionOperatorDescription
            {
                InputTensor = T(1, w.Cin[l], inH, inW), FilterTensor = T(w.Cout[l], w.Cin[l], k, k), BiasTensor = T(1, w.Cout[l], 1, 1),
                OutputTensor = T(1, w.Cout[l], inH, inW), Mode = ConvolutionMode.CrossCorrelation, Direction = ConvolutionDirection.Forward,
                Strides = new[] { 1, 1 }, Dilations = new[] { 1, 1 }, StartPadding = new[] { p, p }, EndPadding = new[] { p, p }, OutputPadding = new[] { 0, 0 },
                GroupCount = 1,
            };
            var op = _dml.CreateOperator(new OperatorDescription(desc));
            ops.Add(op);
            compiled.Add(_dml.CompileOperator(op, flags));
            if (l < 3)
            {
                // ReLU als eigener Operator, direkt im selben Puffer (fusionierte Aktivierung scheitert an der Vortice-Anbindung)
                var t = T(1, w.Cout[l], inH, inW);
                var relu = _dml.CreateOperator(new OperatorDescription(new ActivationReluOperatorDescription { InputTensor = t, OutputTensor = t }));
                ops.Add(relu);
                compiled.Add(_dml.CompileOperator(relu, flags));
            }
        }
        var d2s = _dml.CreateOperator(new OperatorDescription(new DepthToSpaceOperatorDescription
        {
            InputTensor = T(1, 12, inH, inW), OutputTensor = T(1, 3, inH * 2, inW * 2), BlockSize = 2,
        }));
        ops.Add(d2s);
        compiled.Add(_dml.CompileOperator(d2s, flags));
        _ops = compiled.ToArray();
        foreach (var o in ops) o.Dispose();

        // --- Gewichte als FP16 hochladen
        var wBuf = new ID3D12Resource[4]; var bBuf = new ID3D12Resource[4];
        var up = new List<ID3D12Resource>();
        for (int l = 0; l < 4; l++)
        {
            wBuf[l] = Buf(w.Wt[l].Length * 2L); bBuf[l] = Buf(w.Bias[l].Length * 2L);
            foreach (var (dst, src) in new[] { (wBuf[l], w.Wt[l]), (bBuf[l], w.Bias[l]) })
            {
                var u = Buf(src.Length * 2L, HeapType.Upload); up.Add(u);
                void* m; u.Map(0, null, &m).CheckError();
                var h = (Half*)m;
                for (int i = 0; i < src.Length; i++) h[i] = (Half)src[i];
                u.Unmap(0);
                list.ResourceBarrier(ResourceBarrier.BarrierTransition(dst, ResourceStates.UnorderedAccess, ResourceStates.CopyDest));
                list.CopyBufferRegion(dst, 0, u, 0, (ulong)(src.Length * 2));
                list.ResourceBarrier(ResourceBarrier.BarrierTransition(dst, ResourceStates.CopyDest, ResourceStates.UnorderedAccess));
            }
        }
        // Zwischenergebnisse: act[0..2] = C Kanäle, act[3] = 12 Kanäle
        for (int l = 0; l < 4; l++) _act[l] = Buf((long)w.Cout[l] * inW * inH * 2);

        // --- Deskriptoren, Initialisierung, Bindungstabellen
        using var init = _dml.CreateOperatorInitializer(_ops);
        var ib = init.GetBindingProperties();
        var eb = _ops.Select(o => o.GetBindingProperties()).ToArray();
        int descTotal = (int)Math.Max(ib.RequiredDescriptorCount, 1) + eb.Sum(b => (int)b.RequiredDescriptorCount);
        _heap = dev.CreateDescriptorHeap(new DescriptorHeapDescription(DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView, (uint)descTotal, DescriptorHeapFlags.ShaderVisible));
        uint inc = dev.GetDescriptorHandleIncrementSize(DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView);
        ulong tempSize = Math.Max(ib.TemporaryResourceSize, eb.Max(b => b.TemporaryResourceSize));
        _temp = tempSize > 0 ? Buf((long)tempSize) : null;
        var pers = eb.Select(b => b.PersistentResourceSize > 0 ? Buf((long)b.PersistentResourceSize) : null).ToArray();

        int off = 0;
        BindingTableDescription Desc(IDMLDispatchable d, int count)
        {
            var bt = new BindingTableDescription
            {
                Dispatchable = d,
                CPUDescriptorHandle = _heap.GetCPUDescriptorHandleForHeapStart().Offset(off, inc),
                GPUDescriptorHandle = _heap.GetGPUDescriptorHandleForHeapStart().Offset(off, inc),
                SizeInDescriptors = (uint)count,
            };
            off += count;
            return bt;
        }
        _rec = _dml.CreateCommandRecorder();
        using (var initTable = _dml.CreateBindingTable(Desc(init, (int)Math.Max(ib.RequiredDescriptorCount, 1))))
        {
            if (_temp != null && ib.TemporaryResourceSize > 0)
                initTable.BindTemporaryResource(new BindingDescription(new BufferBinding { Buffer = _temp, Offset = 0, SizeInBytes = tempSize }));
            BindRaw(initTable, 9, pers);                               // IDMLBindingTable::BindOutputs, leere Einträge erlaubt
            list.SetDescriptorHeaps(_heap);
            _rec.RecordDispatch(list, init, initTable);
            executeAndWait();
        }
        foreach (var u in up) { _res.Remove(u); u.Dispose(); }

        _tables = new IDMLBindingTable[_ops.Length];
        for (int i = 0; i < _ops.Length; i++)
        {
            _tables[i] = _dml.CreateBindingTable(Desc(_ops[i], (int)Math.Max(eb[i].RequiredDescriptorCount, 1)));
            if (_temp != null && eb[i].TemporaryResourceSize > 0) _tables[i].BindTemporaryResource(new BindingDescription(new BufferBinding { Buffer = _temp, Offset = 0, SizeInBytes = tempSize }));
            if (pers[i] != null) _tables[i].BindPersistentResource(new BindingDescription(new BufferBinding { Buffer = pers[i], Offset = 0, SizeInBytes = pers[i].Description.Width }));
        }
        _wBuf = wBuf; _bBuf = bBuf;
        Info = $"{w.C} Kanäle · {w.MacsPerPixel() / 1000.0:0.#} k MAC/Pixel · {MacsPerFrame * 2 / 1e9:0.#} GFLOP/Bild";
    }

    readonly ID3D12Resource[] _wBuf, _bBuf;
    ID3D12Resource _boundIn, _boundOut;


    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct NativeBufferBinding { public IntPtr Buffer; public ulong Offset, Size; }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct NativeBindingDesc { public int Type; public void* Desc; }

    /// <summary>BindInputs (Slot 8) bzw. BindOutputs (Slot 9) direkt über die Vtable – null = leere Bindung (DML_BINDING_TYPE_NONE).</summary>
    static void BindRaw(IDMLBindingTable table, int slot, ID3D12Resource[] bufs)
    {
        int n = bufs.Length;
        var bb = stackalloc NativeBufferBinding[Math.Max(1, n)];
        var dd = stackalloc NativeBindingDesc[Math.Max(1, n)];
        for (int i = 0; i < n; i++)
        {
            if (bufs[i] == null) { dd[i] = new NativeBindingDesc { Type = 0, Desc = null }; continue; }
            bb[i] = new NativeBufferBinding { Buffer = bufs[i].NativePointer, Offset = 0, Size = bufs[i].Description.Width };
            dd[i] = new NativeBindingDesc { Type = 1, Desc = &bb[i] };
        }
        void** vtbl = *(void***)table.NativePointer;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint, NativeBindingDesc*, void>)vtbl[slot];
        fn(table.NativePointer, (uint)n, dd);
        GC.KeepAlive(bufs);
    }

    /// <summary>Netz aufzeichnen: input = FP16 [1,3,H,W], output = FP16 [1,3,2H,2W] (Residuum).</summary>
    public void Record(ID3D12GraphicsCommandList list, ID3D12Resource input, ID3D12Resource output)
    {
        if (!ReferenceEquals(input, _boundIn) || !ReferenceEquals(output, _boundOut))
        {
            int op = 0;
            for (int l = 0; l < 4; l++)
            {
                BindRaw(_tables[op], 8, new[] { l == 0 ? input : _act[l - 1], _wBuf[l], _bBuf[l] });
                BindRaw(_tables[op], 9, new[] { _act[l] });
                op++;
                if (l < 3)
                {
                    BindRaw(_tables[op], 8, new[] { _act[l] });
                    BindRaw(_tables[op], 9, new[] { _act[l] });
                    op++;
                }
            }
            BindRaw(_tables[op], 8, new[] { _act[3] });
            BindRaw(_tables[op], 9, new[] { output });
            _boundIn = input; _boundOut = output;
        }
        list.SetDescriptorHeaps(_heap);
        for (int i = 0; i < _ops.Length; i++)
        {
            _rec.RecordDispatch(list, _ops[i], _tables[i]);
            list.ResourceBarrier(ResourceBarrier.BarrierUnorderedAccessView(null));
        }
    }

    public void Dispose()
    {
        foreach (var t in _tables ?? Array.Empty<IDMLBindingTable>()) t?.Dispose();
        foreach (var o in _ops ?? Array.Empty<IDMLCompiledOperator>()) o?.Dispose();
        _rec?.Dispose(); _heap?.Dispose();
        foreach (var r in _res) r.Dispose();
        _dml?.Dispose();
    }
}
