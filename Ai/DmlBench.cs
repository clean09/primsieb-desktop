using System.Diagnostics;
using Vortice.Direct3D;
using Vortice.Direct3D12;
using Vortice.DirectML;
using Vortice.DXGI;

namespace PrimSieb.Ai;

public sealed record AiAdapter(int Index, string Name, ulong Vram, uint VendorId)
{
    public string Vendor => VendorId switch
    {
        0x8086 => "Intel", 0x10DE => "NVIDIA", 0x1002 or 0x1022 => "AMD", 0x5143 => "Qualcomm", _ => $"0x{VendorId:X4}",
    };
    public override string ToString() => $"{Name}  ({Vendor}, {Vram / (1024.0 * 1024 * 1024):0.#} GB)";
}

public sealed record AiResult(string Precision, bool MatrixUnits, double Tops, bool Verified, string Error, double Seconds);

/// <summary>
/// KI-Benchmark über DirectML (herstellerunabhängig: Intel XMX, NVIDIA Tensor Cores,
/// AMD WMMA). DirectML nutzt für GEMM die Metacommands des Treibers, die auf die
/// Matrix-Einheiten gehen. Mit „DisableMetaCommands“ läuft dieselbe Rechnung als
/// normaler Shader – der Unterschied zeigt, was die KI-Kerne bringen.
/// </summary>
public static class DmlBench
{
    public static List<AiAdapter> Adapters()
    {
        var list = new List<AiAdapter>();
        try
        {
            using var f = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            for (uint i = 0; f.EnumAdapters1(i, out IDXGIAdapter1 a).Success; i++)
            {
                using (a)
                {
                    var d = a.Description1;
                    if ((d.Flags & AdapterFlags.Software) != 0) continue;
                    list.Add(new AiAdapter((int)i, d.Description.Trim(), (ulong)d.DedicatedVideoMemory, d.VendorId));
                }
            }
        }
        catch { }
        return list;
    }

    public static AiResult Run(int adapterIndex, string precision, bool matrixUnits, int n, double seconds,
                               Func<bool> stop, Action<double, double> progress)
    {
        try
        {
            using var ctx = new DmlContext(adapterIndex);
            return ctx.Gemm(precision, matrixUnits, n, seconds, stop, progress);
        }
        catch (Exception ex)
        {
            return new AiResult(precision, matrixUnits, 0, false, ex.Message.Split('\n')[0].Trim(), 0);
        }
    }

    sealed class DmlContext : IDisposable
    {
        readonly ID3D12Device _dev;
        readonly ID3D12CommandQueue _queue;
        readonly ID3D12CommandAllocator _alloc;
        readonly ID3D12GraphicsCommandList _list;
        readonly ID3D12Fence _fence;
        readonly IDMLDevice _dml;
        readonly AutoResetEvent _ev = new(false);
        ulong _fv;
        readonly List<IDisposable> _trash = new();

        public DmlContext(int adapterIndex)
        {
            using var f = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            f.EnumAdapters1((uint)adapterIndex, out IDXGIAdapter1 adapter).CheckError();
            using (adapter)
                D3D12.D3D12CreateDevice(adapter, Vortice.Direct3D.FeatureLevel.Level_11_0, out _dev).CheckError();
            _queue = _dev.CreateCommandQueue(new CommandQueueDescription(CommandListType.Compute));
            _alloc = _dev.CreateCommandAllocator(CommandListType.Compute);
            _list = _dev.CreateCommandList<ID3D12GraphicsCommandList>(0, CommandListType.Compute, _alloc, null);
            _fence = _dev.CreateFence(0);
            _dml = DML.DMLCreateDevice(_dev, CreateDeviceFlags.None);
        }

        ID3D12Resource Buffer(ulong size, HeapType heap)
        {
            var state = heap switch { HeapType.Upload => ResourceStates.GenericRead, HeapType.Readback => ResourceStates.CopyDest, _ => ResourceStates.Common };
            var flags = heap == HeapType.Default ? ResourceFlags.AllowUnorderedAccess : ResourceFlags.None;
            var r = _dev.CreateCommittedResource(new HeapProperties(heap), HeapFlags.None,
                ResourceDescription.Buffer(Math.Max(size, 256UL), flags), state);
            _trash.Add(r);
            return r;
        }

        void ExecuteAndWait()
        {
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
            if (_fence.CompletedValue < _fv)
            {
                _fence.SetEventOnCompletion(_fv, _ev.SafeWaitHandle.DangerousGetHandle());
                _ev.WaitOne();
            }
        }

        static TensorDescription Tensor(TensorDataType dt, uint rows, uint cols)
        {
            var sizes = new uint[] { 1, 1, rows, cols };
            var b = new BufferTensorDescription
            {
                DataType = dt,
                Sizes = sizes,
                TotalTensorSizeInBytes = (BufferTensorDescription.CalculateMinimumImpliedSize(dt, sizes) + 3) & ~3UL,
            };
            return new TensorDescription(b);
        }

        public unsafe AiResult Gemm(string precision, bool matrixUnits, int n, double seconds, Func<bool> stop, Action<double, double> progress)
        {
            uint N = (uint)n;
            TensorDataType inT, outT;
            int inSize, outSize;
            switch (precision)
            {
                case "fp16": inT = outT = TensorDataType.Float16; inSize = outSize = 2; break;
                case "fp32": inT = outT = TensorDataType.Float32; inSize = outSize = 4; break;
                case "int8": inT = TensorDataType.Int8; outT = TensorDataType.Int32; inSize = 1; outSize = 4; break;
                default: throw new ArgumentException(precision);
            }
            var aDesc = Tensor(inT, N, N);
            var bDesc = Tensor(inT, N, N);
            var cDesc = Tensor(outT, N, N);
            IOperatorDescription opDesc = precision == "int8"
                ? new MatrixMultiplyIntegerOperatorDescription { ATensor = aDesc, BTensor = bDesc, OutputTensor = cDesc }
                : new GeneralMatrixMultiplyOperatorDescription
                {
                    ATensor = aDesc, BTensor = bDesc, OutputTensor = cDesc,
                    TransformA = MatrixTransform.None, TransformB = MatrixTransform.None, Alpha = 1f, Beta = 0f,
                };
            using var op = _dml.CreateOperator(new OperatorDescription(opDesc));
            var flags = (precision == "fp16" ? ExecutionFlags.AllowHalfPrecisionComputation : ExecutionFlags.None)
                        | (matrixUnits ? ExecutionFlags.None : ExecutionFlags.DisableMetaCommands);
            using var compiled = _dml.CompileOperator(op, flags);
            using var init = _dml.CreateOperatorInitializer(new[] { compiled });

            var bpInit = init.GetBindingProperties();
            var bpExec = compiled.GetBindingProperties();
            uint descCount = Math.Max(1, Math.Max(bpInit.RequiredDescriptorCount, bpExec.RequiredDescriptorCount));
            using var heap = _dev.CreateDescriptorHeap(new DescriptorHeapDescription(
                DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView, descCount, DescriptorHeapFlags.ShaderVisible));
            ulong tempSize = Math.Max(bpInit.TemporaryResourceSize, bpExec.TemporaryResourceSize);
            ulong persSize = bpExec.PersistentResourceSize;
            var temp = tempSize > 0 ? Buffer(tempSize, HeapType.Default) : null;
            var pers = persSize > 0 ? Buffer(persSize, HeapType.Default) : null;

            // --- Daten: Werte aus {-1, 0, 1} → Ergebnisse sind exakt prüfbar
            ulong inBytes = (ulong)N * N * (ulong)inSize, outBytes = (ulong)N * N * (ulong)outSize;
            var rnd = new Random(12345);
            var hostA = new sbyte[N * N];
            var hostB = new sbyte[N * N];
            for (int i = 0; i < hostA.Length; i++) { hostA[i] = (sbyte)rnd.Next(-1, 2); hostB[i] = (sbyte)rnd.Next(-1, 2); }
            var bufA = Buffer(inBytes, HeapType.Default);
            var bufB = Buffer(inBytes, HeapType.Default);
            var bufC = Buffer(outBytes, HeapType.Default);
            var up = Buffer(inBytes * 2, HeapType.Upload);
            void* pm; up.Map(0, null, &pm).CheckError(); byte* p = (byte*)pm;
            for (int m = 0; m < 2; m++)
            {
                var src = m == 0 ? hostA : hostB;
                byte* dst = p + (ulong)m * inBytes;
                for (int i = 0; i < src.Length; i++)
                {
                    switch (precision)
                    {
                        case "fp16": ((Half*)dst)[i] = (Half)src[i]; break;
                        case "fp32": ((float*)dst)[i] = src[i]; break;
                        default: ((sbyte*)dst)[i] = src[i]; break;
                    }
                }
            }
            up.Unmap(0);
            _list.CopyBufferRegion(bufA, 0, up, 0, inBytes);
            _list.CopyBufferRegion(bufB, 0, up, inBytes, inBytes);
            ExecuteAndWait();

            // --- Initialisieren
            var tableDesc = new BindingTableDescription
            {
                Dispatchable = init,
                CPUDescriptorHandle = heap.GetCPUDescriptorHandleForHeapStart(),
                GPUDescriptorHandle = heap.GetGPUDescriptorHandleForHeapStart(),
                SizeInDescriptors = descCount,
            };
            using var table = _dml.CreateBindingTable(tableDesc);
            if (temp != null && bpInit.TemporaryResourceSize > 0)
                table.BindTemporaryResource(new BindingDescription(new BufferBinding { Buffer = temp, SizeInBytes = tempSize }));
            if (pers != null)
                table.BindOutputs(new[] { new BindingDescription(new BufferBinding { Buffer = pers, SizeInBytes = persSize }) });
            using var rec = _dml.CreateCommandRecorder();
            _list.SetDescriptorHeaps(1, new[] { heap });
            rec.RecordDispatch(_list, init, table);
            ExecuteAndWait();

            // --- Rechnen: Kommandoliste mit R GEMMs, beliebig oft ausführbar
            tableDesc.Dispatchable = compiled;
            table.Reset(tableDesc);
            // Optionale Tensoren (C bzw. Zero-Points) bleiben leer
            var inputs = precision == "int8"
                ? new[] { (bufA, inBytes), ((ID3D12Resource)null, 0UL), (bufB, inBytes), (null, 0UL) }
                : new[] { (bufA, inBytes), (bufB, inBytes), ((ID3D12Resource)null, 0UL) };
            BindInputsRaw(table, inputs);
            table.BindOutputs(new[] { new BindingDescription(new BufferBinding { Buffer = bufC, SizeInBytes = outBytes }) });
            if (temp != null && bpExec.TemporaryResourceSize > 0)
                table.BindTemporaryResource(new BindingDescription(new BufferBinding { Buffer = temp, SizeInBytes = tempSize }));
            if (pers != null)
                table.BindPersistentResource(new BindingDescription(new BufferBinding { Buffer = pers, SizeInBytes = persSize }));

            double opsPerGemm = 2.0 * N * N * N;
            int reps = 1;
            RecordReps(rec, compiled, table, heap, reps);
            var sw = Stopwatch.StartNew();
            _list.Close();
            _queue.ExecuteCommandList(_list); Wait();            // Warm-up + Kalibrierung
            double t1 = sw.Elapsed.TotalSeconds;
            reps = (int)Math.Clamp(0.2 / Math.Max(t1, 1e-4), 1, 512);
            _alloc.Reset(); _list.Reset(_alloc, null);
            RecordReps(rec, compiled, table, heap, reps);
            _list.Close();

            double total = 0, ops = 0;
            sw.Restart();
            while (total < seconds && !stop())
            {
                var t0 = sw.Elapsed.TotalSeconds;
                _queue.ExecuteCommandList(_list);
                Wait();
                double dt = sw.Elapsed.TotalSeconds - t0;
                ops += opsPerGemm * reps;
                total = sw.Elapsed.TotalSeconds;
                progress?.Invoke(Math.Min(1, total / seconds), opsPerGemm * reps / dt / 1e12);
            }
            double tops = total > 0 ? ops / total / 1e12 : 0;

            // --- Prüfen: 256 Stichproben gegen die CPU
            _alloc.Reset(); _list.Reset(_alloc, null);
            var rb = Buffer(outBytes, HeapType.Readback);
            _list.CopyBufferRegion(rb, 0, bufC, 0, outBytes);
            ExecuteAndWait();
            bool ok = true;
            void* qm; rb.Map(0, null, &qm).CheckError(); byte* q = (byte*)qm;
            var vr = new Random(7);
            for (int s = 0; s < 256 && ok; s++)
            {
                int r = vr.Next((int)N), c = vr.Next((int)N);
                long exp = 0;
                for (int k = 0; k < N; k++) exp += hostA[r * N + k] * hostB[k * N + c];
                long idx = (long)r * N + c;
                double got = precision switch
                {
                    "fp16" => (double)((Half*)q)[idx],
                    "fp32" => ((float*)q)[idx],
                    _ => ((int*)q)[idx],
                };
                if (Math.Abs(got - exp) > 0.5) ok = false;
            }
            rb.Unmap(0);
            return new AiResult(precision, matrixUnits, tops, ok, ok ? null : "Ergebnis falsch", total);
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct NativeBufferBinding { public IntPtr Buffer; public ulong Offset, Size; }
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        unsafe struct NativeBindingDesc { public int Type; public void* Desc; }

        /// <summary>
        /// IDMLBindingTable::BindInputs direkt aufrufen (Vtable-Slot 8), weil Vortice keine
        /// leeren Bindungen (DML_BINDING_TYPE_NONE) für optionale Tensoren erlaubt.
        /// </summary>
        static unsafe void BindInputsRaw(IDMLBindingTable table, (ID3D12Resource buf, ulong size)[] inputs)
        {
            int n = inputs.Length;
            var bufs = stackalloc NativeBufferBinding[n];
            var descs = stackalloc NativeBindingDesc[n];
            for (int i = 0; i < n; i++)
            {
                if (inputs[i].buf == null) { descs[i] = new NativeBindingDesc { Type = 0, Desc = null }; continue; }
                bufs[i] = new NativeBufferBinding { Buffer = inputs[i].buf.NativePointer, Offset = 0, Size = inputs[i].size };
                descs[i] = new NativeBindingDesc { Type = 1, Desc = &bufs[i] };
            }
            void** vtbl = *(void***)table.NativePointer;
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint, NativeBindingDesc*, void>)vtbl[8];
            fn(table.NativePointer, (uint)n, descs);
            GC.KeepAlive(inputs);
        }

        void RecordReps(IDMLCommandRecorder rec, IDMLCompiledOperator op, IDMLBindingTable table, ID3D12DescriptorHeap heap, int reps)
        {
            _list.SetDescriptorHeaps(1, new[] { heap });
            for (int i = 0; i < reps; i++)
            {
                rec.RecordDispatch(_list, op, table);
                _list.ResourceBarrier(ResourceBarrier.BarrierUnorderedAccessView(null));
            }
        }

        public void Dispose()
        {
            try { Wait(); } catch { }
            foreach (var t in _trash) t.Dispose();
            _dml?.Dispose(); _fence?.Dispose(); _list?.Dispose(); _alloc?.Dispose(); _queue?.Dispose(); _dev?.Dispose();
            _ev.Dispose();
        }
    }
}
