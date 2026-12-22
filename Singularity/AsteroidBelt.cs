using System.Numerics;
using System.Runtime.InteropServices;
using Vortice.Direct3D12;
using Vortice.DXGI;

namespace PrimSieb.Singularity;

/// <summary>
/// Asteroidengürtel für die Raytracing-Kerne: 8 Felsformen (unregelmäßige Ikosphären) als Bottom-Level-BVH,
/// jeder Brocken eine Instanz der Top-Level-BVH. Die TLAS wird jedes Bild neu gebaut, weil alle Brocken mit
/// Kepler-Geschwindigkeit umlaufen und sich drehen. Instanzdaten gibt es doppelt (zwei Bilder gleichzeitig in Arbeit).
/// </summary>
public sealed unsafe class AsteroidBelt : IDisposable
{
    const int Shapes = 8;
    public const float In = 30f, Out = 42f, Height = 2.8f;
    public static readonly Matrix4x4 Tilt = Matrix4x4.CreateRotationX(9f * MathF.PI / 180f);
    public static readonly Vector3 Normal = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, Tilt));

    struct Rock { public float R, Phi0, Y, Scale, SpinSpeed; public Vector3 Axis; public int Shape; }

    readonly List<ID3D12Resource> _all = new();
    readonly ID3D12Resource[] _blas = new ID3D12Resource[Shapes];
    readonly ulong[] _blasVa = new ulong[Shapes];
    readonly int[] _triOffset = new int[Shapes];
    readonly ID3D12Resource[] _inst = new ID3D12Resource[2];
    readonly byte*[] _instPtr = new byte*[2];
    readonly Rock[] _rock;
    public readonly ID3D12Resource Verts, Tris, Tlas, Scratch;
    public int Count => _rock.Length;

    public AsteroidBelt(ID3D12Device5 dev, ID3D12GraphicsCommandList4 list, Action executeAndWait, int rocks)
    {
        ID3D12Resource Buf(ulong size, HeapType heap, ResourceStates st, bool uav = false)
        {
            var r = dev.CreateCommittedResource(new HeapProperties(heap), HeapFlags.None,
                ResourceDescription.Buffer(Math.Max(size, 256UL), uav ? ResourceFlags.AllowUnorderedAccess : ResourceFlags.None), st);
            _all.Add(r);
            return r;
        }
        ID3D12Resource Upload(ReadOnlySpan<byte> data)
        {
            var up = Buf((ulong)data.Length, HeapType.Upload, ResourceStates.GenericRead);
            void* p; up.Map(0, null, &p).CheckError();
            data.CopyTo(new Span<byte>(p, data.Length));
            up.Unmap(0);
            var dst = Buf((ulong)data.Length, HeapType.Default, ResourceStates.CopyDest);
            list.CopyBufferRegion(dst, 0, up, 0, (ulong)data.Length);
            list.ResourceBarrier(ResourceBarrier.BarrierTransition(dst, ResourceStates.CopyDest, ResourceStates.NonPixelShaderResource));
            return dst;
        }

        var verts = new List<Vector3>();
        var tris = new List<uint>();
        var rnd = new Random(2024);
        for (int k = 0; k < Shapes; k++) { _triOffset[k] = tris.Count / 3; Icosphere(verts, tris, rnd); }
        Verts = Upload(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(verts)));
        Tris = Upload(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(tris)));
        for (int k = 0; k < Shapes; k++)
        {
            int count = (k + 1 < Shapes ? _triOffset[k + 1] : tris.Count / 3) - _triOffset[k];
            var geo = new RaytracingGeometryDescription(new RaytracingGeometryTrianglesDescription(
                new GpuVirtualAddressAndStride(Verts.GPUVirtualAddress, 12), Format.R32G32B32_Float, (uint)verts.Count,
                0, Tris.GPUVirtualAddress + (ulong)_triOffset[k] * 12, Format.R32_UInt, (uint)count * 3), RaytracingGeometryFlags.Opaque);
            var inputs = new BuildRaytracingAccelerationStructureInputs
            {
                Type = RaytracingAccelerationStructureType.BottomLevel, Flags = RaytracingAccelerationStructureBuildFlags.PreferFastTrace,
                Layout = ElementsLayout.Array, DescriptorsCount = 1, GeometryDescriptions = new[] { geo },
            };
            var pre = dev.GetRaytracingAccelerationStructurePrebuildInfo(inputs);
            _blas[k] = Buf(pre.ResultDataMaxSizeInBytes, HeapType.Default, ResourceStates.RaytracingAccelerationStructure, true);
            var scratch = Buf(pre.ScratchDataSizeInBytes, HeapType.Default, ResourceStates.UnorderedAccess, true);
            list.BuildRaytracingAccelerationStructure(new BuildRaytracingAccelerationStructureDescription
            {
                DestinationAccelerationStructureData = _blas[k].GPUVirtualAddress, Inputs = inputs, ScratchAccelerationStructureData = scratch.GPUVirtualAddress,
            });
            list.ResourceBarrier(ResourceBarrier.BarrierUnorderedAccessView(_blas[k]));
            _blasVa[k] = _blas[k].GPUVirtualAddress;
        }
        executeAndWait();

        // Brocken: viele kleine, wenige große (Potenzgesetz), Gürtel leicht gekippt
        _rock = new Rock[rocks];
        for (int i = 0; i < rocks; i++)
        {
            double u = rnd.NextDouble();
            float r = (float)(In + (Out - In) * (0.5 + 0.5 * Math.Sin((u - 0.5) * Math.PI)));
            var ax = Vector3.Normalize(new Vector3((float)rnd.NextDouble() - 0.5f, (float)rnd.NextDouble() - 0.5f, (float)rnd.NextDouble() - 0.5f));
            float g = (float)(rnd.NextDouble() + rnd.NextDouble() + rnd.NextDouble() - 1.5) / 1.5f;
            _rock[i] = new Rock
            {
                R = r, Phi0 = (float)(rnd.NextDouble() * Math.PI * 2), Y = g * 1.0f,
                Scale = (float)(0.04 + 0.45 * Math.Pow(rnd.NextDouble(), 7)), SpinSpeed = (float)(rnd.NextDouble() * 2 - 1),
                Axis = ax, Shape = rnd.Next(Shapes),
            };
        }
        for (int s = 0; s < 2; s++)
        {
            _inst[s] = Buf((ulong)(rocks * sizeof(RaytracingInstanceDescription)), HeapType.Upload, ResourceStates.GenericRead);
            void* ip; _inst[s].Map(0, null, &ip).CheckError(); _instPtr[s] = (byte*)ip;
        }
        var pre2 = dev.GetRaytracingAccelerationStructurePrebuildInfo(TlasInputs(0));
        Tlas = Buf(pre2.ResultDataMaxSizeInBytes, HeapType.Default, ResourceStates.RaytracingAccelerationStructure, true);
        Scratch = Buf(pre2.ScratchDataSizeInBytes, HeapType.Default, ResourceStates.UnorderedAccess, true);
    }

    BuildRaytracingAccelerationStructureInputs TlasInputs(int slot) => new()
    {
        Type = RaytracingAccelerationStructureType.TopLevel, Flags = RaytracingAccelerationStructureBuildFlags.PreferFastBuild,
        Layout = ElementsLayout.Array, DescriptorsCount = (uint)_rock.Length, InstanceDescriptions = _inst[slot].GPUVirtualAddress,
    };

    /// <summary>Bahnen und Eigendrehung zur Zeit t (Kepler) in die Instanzliste der Stufe schreiben.</summary>
    public void Update(double time, int slot)
    {
        var d = (RaytracingInstanceDescription*)_instPtr[slot];
        Parallel.For(0, _rock.Length, i =>
        {
            ref var r = ref _rock[i];
            double omega = Math.Sqrt(0.5 / (r.R * r.R * r.R));
            float ph = (float)(r.Phi0 + omega * time * 3.0);
            var pos = Vector3.Transform(new Vector3(r.R * MathF.Cos(ph), r.Y, r.R * MathF.Sin(ph)), Tilt);
            var rot = Matrix4x4.CreateFromAxisAngle(r.Axis, (float)(r.SpinSpeed * time * 0.4)) * Matrix4x4.CreateScale(r.Scale);
            float* m = (float*)&d[i];
            m[0] = rot.M11; m[1] = rot.M21; m[2] = rot.M31; m[3] = pos.X;
            m[4] = rot.M12; m[5] = rot.M22; m[6] = rot.M32; m[7] = pos.Y;
            m[8] = rot.M13; m[9] = rot.M23; m[10] = rot.M33; m[11] = pos.Z;
            *(uint*)((byte*)&d[i] + 48) = (uint)_triOffset[r.Shape] | (0xFFu << 24);     // InstanceID = erster Dreiecksindex, Maske
            *(uint*)((byte*)&d[i] + 52) = 0;
            *(ulong*)((byte*)&d[i] + 56) = _blasVa[r.Shape];
        });
    }

    public void RecordBuild(ID3D12GraphicsCommandList4 list, int slot)
    {
        list.BuildRaytracingAccelerationStructure(new BuildRaytracingAccelerationStructureDescription
        {
            DestinationAccelerationStructureData = Tlas.GPUVirtualAddress, Inputs = TlasInputs(slot), ScratchAccelerationStructureData = Scratch.GPUVirtualAddress,
        });
        list.ResourceBarrier(ResourceBarrier.BarrierUnorderedAccessView(Tlas));
    }

    static void Icosphere(List<Vector3> verts, List<uint> tris, Random rnd)
    {
        float t = (1f + MathF.Sqrt(5f)) / 2f;
        var v = new List<Vector3>
        {
            new(-1, t, 0), new(1, t, 0), new(-1, -t, 0), new(1, -t, 0), new(0, -1, t), new(0, 1, t),
            new(0, -1, -t), new(0, 1, -t), new(t, 0, -1), new(t, 0, 1), new(-t, 0, -1), new(-t, 0, 1),
        };
        var f = new List<(int, int, int)>
        {
            (0,11,5),(0,5,1),(0,1,7),(0,7,10),(0,10,11),(1,5,9),(5,11,4),(11,10,2),(10,7,6),(7,1,8),
            (3,9,4),(3,4,2),(3,2,6),(3,6,8),(3,8,9),(4,9,5),(2,4,11),(6,2,10),(8,6,7),(9,8,1),
        };
        // zweimal unterteilen (320 Dreiecke) → rundere, detailreichere Brocken
        for (int level = 0; level < 2; level++)
        {
            var mid = new Dictionary<long, int>();
            int Mid(int a, int b)
            {
                long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
                if (mid.TryGetValue(key, out int m)) return m;
                v.Add(Vector3.Normalize(v[a] + v[b]));
                return mid[key] = v.Count - 1;
            }
            var f2 = new List<(int, int, int)>();
            foreach (var (a, b, c) in f)
            {
                int ab = Mid(a, b), bc = Mid(b, c), ca = Mid(c, a);
                f2.Add((a, ab, ca)); f2.Add((b, bc, ab)); f2.Add((c, ca, bc)); f2.Add((ab, bc, ca));
            }
            f = f2;
        }
        // unregelmäßig: gestreckt, dazu mehrere Einschlagkrater (Dellen) und feine Zufallshöcker
        var stretch = new Vector3(0.8f + (float)rnd.NextDouble() * 0.6f, 0.6f + (float)rnd.NextDouble() * 0.4f, 0.8f + (float)rnd.NextDouble() * 0.5f);
        var craters = Enumerable.Range(0, 5).Select(_ => (dir: Vector3.Normalize(new Vector3((float)rnd.NextDouble() - 0.5f, (float)rnd.NextDouble() - 0.5f, (float)rnd.NextDouble() - 0.5f)),
                                                          size: 0.3f + 0.4f * (float)rnd.NextDouble())).ToArray();
        int baseIdx = verts.Count;
        foreach (var p in v)
        {
            var n = Vector3.Normalize(p);
            float h = 0.85f + 0.2f * (float)rnd.NextDouble();
            foreach (var (dir, size) in craters)
            {
                float d = Vector3.Distance(n, dir) / size;
                if (d < 1) h -= 0.18f * (1 - d * d) * size;
            }
            verts.Add(n * h * stretch);
        }
        foreach (var (a, b, c) in f) { tris.Add((uint)(baseIdx + a)); tris.Add((uint)(baseIdx + b)); tris.Add((uint)(baseIdx + c)); }
    }

    public void Dispose() { foreach (var r in _all) r.Dispose(); }
}
