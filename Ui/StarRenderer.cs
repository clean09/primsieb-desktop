using PrimSieb.Core;

namespace PrimSieb.Ui;

/// <summary>
/// Zeichnet die N-Körper-Sterne auf der GPU (OpenCL): jeder Stern ist ein weicher, leuchtender Punkt (Gauß-Profil,
/// nahe Sterne größer), dazu zweistufiges Leuchten (Gauß-Filter auf ¼ Auflösung), Sternenhimmel nach Blickrichtung
/// und optional Nachleuchten (Spuren) bei stehender Kamera.
/// </summary>
public sealed class StarRenderer : IDisposable
{
    const string Src = @"
#define SCALE 65536.0f
inline uint hash(uint x) { x ^= x >> 16; x *= 0x7feb352du; x ^= x >> 15; x *= 0x846ca68bu; x ^= x >> 16; return x; }
inline float rnd(uint x) { return (float)(hash(x) & 0xFFFFFF) / 16777216.0f; }

inline void addPx(__global uint* acc, int W, int H, int x, int y, float3 c) {
    if (x < 0 || y < 0 || x >= W || y >= H) return;
    int o = (y * W + x) * 3;
    uint r = (uint)min(c.x * SCALE, 1.0e7f), g = (uint)min(c.y * SCALE, 1.0e7f), b = (uint)min(c.z * SCALE, 1.0e7f);
    if (r) atomic_add(&acc[o], r);
    if (g) atomic_add(&acc[o + 1], g);
    if (b) atomic_add(&acc[o + 2], b);
}

inline void bilinear(__global uint* acc, int W, int H, float sx, float sy, float3 c) {
    int px = (int)floor(sx), py = (int)floor(sy);
    float fx = sx - px, fy = sy - py;
    addPx(acc, W, H, px, py, c * (1.0f - fx) * (1.0f - fy));
    addPx(acc, W, H, px + 1, py, c * fx * (1.0f - fy));
    addPx(acc, W, H, px, py + 1, c * (1.0f - fx) * fy);
    addPx(acc, W, H, px + 1, py + 1, c * fx * fy);
}

__constant float3 groupCol[6] = {
    (float3)(1.0f, 0.55f, 0.25f), (float3)(0.35f, 0.65f, 1.0f), (float3)(0.55f, 1.0f, 0.55f),
    (float3)(1.0f, 0.4f, 0.85f), (float3)(1.0f, 0.9f, 0.45f), (float3)(1.0f, 1.0f, 1.0f) };

inline float3 hsv(float h, float s, float v) {
    float3 k = (float3)(5.0f, 3.0f, 1.0f);
    float3 p = fabs(fmod(k + h / 60.0f, 6.0f) - 3.0f) - 1.0f;
    return v * mix((float3)(1.0f), clamp(p, 0.0f, 1.0f), s);
}

__kernel void splat(__global const float4* pos, __global const float4* vel, const int n, __global uint* acc, const int W, const int H,
                    const float4 cP, const float4 cF, const float4 cR, const float4 cU,
                    const float4 pP, const float4 pF, const float4 pR, const float4 pU,
                    const float focal, const float gain, const float dist2, const int colorMode, const int streak, const float starSize)
{
    int i = get_global_id(0);
    if (i >= n) return;
    float4 p4 = pos[i];
    float3 d = p4.xyz - cP.xyz;
    float depth = dot(d, cF.xyz);
    if (depth < 0.05f) return;
    float sx = W * 0.5f + focal * dot(d, cR.xyz) / depth - 0.5f;
    float sy = H * 0.5f - focal * dot(d, cU.xyz) / depth - 0.5f;
    float k = gain * clamp(dist2 / (depth * depth), 0.15f, 8.0f);
    if (p4.w > 0.05f) k *= 25.0f;                                   // Schwarzes Loch / schwere Masse
    float4 v4 = vel[i];
    float3 col;
    if (colorMode == 1) {
        float sp = length(v4.xyz);
        col = hsv(240.0f - 240.0f * clamp(sp / 1.2f, 0.0f, 1.0f), 0.85f, 1.0f);
    } else if (colorMode == 2) {
        float h = rnd((uint)i * 747796405u);
        col = mix((float3)(1.0f, 0.35f, 0.08f), (float3)(1.0f, 0.75f, 0.35f), h);
    } else col = groupCol[clamp((int)v4.w, 0, 5)];
    // natürliche Helligkeitsverteilung: wenige helle, viele schwache Sterne
    float bv = 0.35f + 1.6f * pow(rnd((uint)i * 2654435761u + 17u), 4.0f);
    float3 c = col * k * bv;
    // Bewegungsschliere: Strich von der Position im früheren Kamerabild zur jetzigen
    if (streak) {
        float3 d2 = p4.xyz - pP.xyz;
        float dp = dot(d2, pF.xyz);
        if (dp > 0.05f) {
            float qx = W * 0.5f + focal * dot(d2, pR.xyz) / dp - 0.5f;
            float qy = H * 0.5f - focal * dot(d2, pU.xyz) / dp - 0.5f;
            float dx = sx - qx, dy = sy - qy;
            float len = sqrt(dx * dx + dy * dy);
            if (len > 1.2f && len < 4000.0f) {
                if ((sx < -8 && qx < -8) || (sy < -8 && qy < -8) || (sx > W + 8 && qx > W + 8) || (sy > H + 8 && qy > H + 8)) return;
                int ns = min((int)len + 1, 100);
                float3 e = c * 0.45f;                              // bewusst kräftig: Lichtstreifen wie beim Warp-Sprung
                for (int s = 0; s < ns; ++s) {
                    float t = (float)s / (float)max(ns - 1, 1);
                    bilinear(acc, W, H, qx + dx * t, qy + dy * t, e * (0.35f + 0.65f * t));
                }
                return;
            }
        }
    }
    if (sx < -8 || sy < -8 || sx > W + 8 || sy > H + 8) return;
    float rad = clamp(starSize * focal / depth, 0.6f, 6.0f);
    if (rad <= 1.0f) { bilinear(acc, W, H, sx, sy, c); return; }
    int R = (int)ceil(rad * 1.8f);
    float norm = 1.0f / (3.14159f * rad * rad);
    int cx = (int)floor(sx + 0.5f), cy = (int)floor(sy + 0.5f);
    for (int yy = -R; yy <= R; ++yy)
        for (int xx = -R; xx <= R; ++xx) {
            float ddx = cx + xx - sx, ddy = cy + yy - sy;
            float w = exp(-(ddx * ddx + ddy * ddy) / (rad * rad)) * norm;
            if (w > 1e-4f) addPx(acc, W, H, cx + xx, cy + yy, c * w);
        }
}

__kernel void resolve(__global uint* acc, __global float4* hdr, const int W, const int H, const float keep)
{
    int x = get_global_id(0), y = get_global_id(1);
    if (x >= W || y >= H) return;
    int o = y * W + x;
    float3 a = (float3)((float)acc[o * 3], (float)acc[o * 3 + 1], (float)acc[o * 3 + 2]) / SCALE;
    acc[o * 3] = 0; acc[o * 3 + 1] = 0; acc[o * 3 + 2] = 0;
    hdr[o] = (float4)(hdr[o].xyz * keep + a, 0.0f);
}

__kernel void down4(__global const float4* hdr, __global float4* dst, const int W, const int H, const int w4, const int h4)
{
    int x = get_global_id(0), y = get_global_id(1);
    if (x >= w4 || y >= h4) return;
    float3 s = (float3)(0.0f);
    for (int j = 0; j < 4; ++j)
        for (int i = 0; i < 4; ++i) s += hdr[min(y * 4 + j, H - 1) * W + min(x * 4 + i, W - 1)].xyz;
    dst[y * w4 + x] = (float4)(s / 16.0f, 0.0f);
}

__kernel void blur(__global const float4* src, __global float4* dst, const int w4, const int h4, const int horizontal, const float sigma)
{
    int x = get_global_id(0), y = get_global_id(1);
    if (x >= w4 || y >= h4) return;
    float3 s = (float3)(0.0f);
    float ws = 0.0f;
    int R = (int)(sigma * 3.0f);
    for (int k = -R; k <= R; ++k) {
        int sx = horizontal ? clamp(x + k, 0, w4 - 1) : x, sy = horizontal ? y : clamp(y + k, 0, h4 - 1);
        float w = exp(-(float)(k * k) / (2.0f * sigma * sigma));
        s += src[sy * w4 + sx].xyz * w;
        ws += w;
    }
    dst[y * w4 + x] = (float4)(s / ws, 0.0f);
}

inline float3 sampleB(__global const float4* b, int w4, int h4, float fx, float fy) {
    fx = clamp(fx, 0.0f, (float)(w4 - 1)); fy = clamp(fy, 0.0f, (float)(h4 - 1));
    int x0 = (int)fx, y0 = (int)fy, x1 = min(x0 + 1, w4 - 1), y1 = min(y0 + 1, h4 - 1);
    float tx = fx - x0, ty = fy - y0;
    return mix(mix(b[y0 * w4 + x0].xyz, b[y0 * w4 + x1].xyz, tx), mix(b[y1 * w4 + x0].xyz, b[y1 * w4 + x1].xyz, tx), ty);
}

inline float skyStars(float3 d) {
    float3 a = fabs(d);
    int face; float2 uv;
    if (a.x >= a.y && a.x >= a.z) { face = d.x > 0 ? 0 : 1; uv = d.yz / a.x; }
    else if (a.y >= a.z) { face = d.y > 0 ? 2 : 3; uv = d.xz / a.y; }
    else { face = d.z > 0 ? 4 : 5; uv = d.xy / a.z; }
    float2 g = uv * 260.0f;
    float2 cell = floor(g);
    uint h = hash((uint)(int)cell.x * 1973u ^ (uint)(int)cell.y * 9277u ^ (uint)face * 26699u);
    if ((h & 1023u) >= 10u) return 0.0f;
    float2 c = cell + (float2)(rnd(h ^ 1u), rnd(h ^ 2u));
    float dist = length(g - c);
    return (0.05f + 0.5f * pow(rnd(h ^ 3u), 6.0f)) * exp(-dist * dist * 10.0f);
}

__kernel void tonemap(__global const float4* hdr, __global const float4* b1, __global const float4* b2, __global uchar4* out,
                      const int W, const int H, const int w4, const int h4, const int glow, const float exposure,
                      const float4 cF, const float4 cR, const float4 cU, const float focal)
{
    int x = get_global_id(0), y = get_global_id(1);
    if (x >= W || y >= H) return;
    float3 c = hdr[y * W + x].xyz;
    if (glow) {
        float fx = (x + 0.5f) / 4.0f - 0.5f, fy = (y + 0.5f) / 4.0f - 0.5f;
        c += sampleB(b1, w4, h4, fx, fy) * 0.9f + sampleB(b2, w4, h4, fx, fy) * 0.6f;
    }
    float3 dir = normalize(cF.xyz + ((x + 0.5f - W * 0.5f) / focal) * cR.xyz - ((y + 0.5f - H * 0.5f) / focal) * cU.xyz);
    float st = skyStars(dir);
    c += (float3)(st * 0.9f, st * 0.95f, st * 1.1f) + (float3)(0.012f, 0.013f, 0.02f);
    c = 1.0f - exp(-c * exposure);
    // leichte Vignette
    float vx = (x - W * 0.5f) / W, vy = (y - H * 0.5f) / H;
    c *= 1.0f - 0.35f * (vx * vx + vy * vy);
    c = pow(clamp(c, 0.0f, 1.0f), (float3)(0.9f));
    out[y * W + x] = (uchar4)((uchar)(c.z * 255.0f), (uchar)(c.y * 255.0f), (uchar)(c.x * 255.0f), 255);
}
";

    readonly ClRuntime _cl;
    IntPtr _pos, _vel, _acc, _hdr, _b1, _b2, _bt, _out;
    int _n, _cap, _w, _h, _w4, _h4;
    public string DeviceName => _cl.Dev.Name;

    public StarRenderer(ClDevice dev) => _cl = new ClRuntime(dev, Src, "-cl-fast-relaxed-math");

    public void Upload(float[] pos, float[] vel, int n)
    {
        if (n > _cap)
        {
            _cl.Finish();
            _cl.Release(_pos); _cl.Release(_vel);
            _pos = _cl.Buffer(n * 16L); _vel = _cl.Buffer(n * 16L);
            _cap = n;
        }
        _n = n;
        _cl.Write(_pos, pos);
        _cl.Write(_vel, vel);
    }

    void Size(int w, int h)
    {
        if (w == _w && h == _h) return;
        _cl.Finish();
        foreach (var b in new[] { _acc, _hdr, _b1, _b2, _bt, _out }) _cl.Release(b);
        _w = w; _h = h; _w4 = (w + 3) / 4; _h4 = (h + 3) / 4;
        _acc = _cl.Buffer((long)w * h * 12); _cl.Write(_acc, new uint[w * h * 3]);
        _hdr = _cl.Buffer((long)w * h * 16); _cl.Write(_hdr, new float[w * h * 4]);
        _b1 = _cl.Buffer((long)_w4 * _h4 * 16); _b2 = _cl.Buffer((long)_w4 * _h4 * 16); _bt = _cl.Buffer((long)_w4 * _h4 * 16);
        _out = _cl.Buffer((long)w * h * 4);
    }

    public struct Cam { public float[] P, F, R, U; }

    static System.Numerics.Vector4 V(float[] a) => new(a[0], a[1], a[2], 0);
    static long Rnd(long n, int m) => (n + m - 1) / m * m;

    /// <summary>Ein Bild zeichnen (blockierend) und als BGRA in bgra ablegen.</summary>
    public void Render(Cam cam, Cam prev, bool streak, int w, int h, byte[] bgra, float focal, float gain, float dist2,
                       int colorMode, float keep, bool glow, float starSize, float exposure)
    {
        Size(w, h);
        if (_n > 0)
        {
            _cl.Arg("splat", 0, _pos); _cl.Arg("splat", 1, _vel); _cl.Arg("splat", 2, _n); _cl.Arg("splat", 3, _acc);
            _cl.Arg("splat", 4, w); _cl.Arg("splat", 5, h);
            _cl.Arg("splat", 6, V(cam.P)); _cl.Arg("splat", 7, V(cam.F)); _cl.Arg("splat", 8, V(cam.R)); _cl.Arg("splat", 9, V(cam.U));
            _cl.Arg("splat", 10, V(prev.P)); _cl.Arg("splat", 11, V(prev.F)); _cl.Arg("splat", 12, V(prev.R)); _cl.Arg("splat", 13, V(prev.U));
            _cl.Arg("splat", 14, focal); _cl.Arg("splat", 15, gain); _cl.Arg("splat", 16, dist2); _cl.Arg("splat", 17, colorMode);
            _cl.Arg("splat", 18, streak ? 1 : 0); _cl.Arg("splat", 19, starSize);
            _cl.Run("splat", Rnd(_n, 256), 256);
        }
        _cl.Arg("resolve", 0, _acc); _cl.Arg("resolve", 1, _hdr); _cl.Arg("resolve", 2, w); _cl.Arg("resolve", 3, h); _cl.Arg("resolve", 4, keep);
        _cl.Run2D("resolve", Rnd(w, 16), Rnd(h, 8), 16, 8);
        if (glow)
        {
            long gx = Rnd(_w4, 16), gy = Rnd(_h4, 8);
            _cl.Arg("down4", 0, _hdr); _cl.Arg("down4", 1, _b1); _cl.Arg("down4", 2, w); _cl.Arg("down4", 3, h); _cl.Arg("down4", 4, _w4); _cl.Arg("down4", 5, _h4);
            _cl.Run2D("down4", gx, gy, 16, 8);
            void Blur(IntPtr s, IntPtr d, int hor, float sigma)
            {
                _cl.Arg("blur", 0, s); _cl.Arg("blur", 1, d); _cl.Arg("blur", 2, _w4); _cl.Arg("blur", 3, _h4); _cl.Arg("blur", 4, hor); _cl.Arg("blur", 5, sigma);
                _cl.Run2D("blur", gx, gy, 16, 8);
            }
            Blur(_b1, _bt, 1, 1.5f); Blur(_bt, _b1, 0, 1.5f);
            Blur(_b1, _bt, 1, 6f); Blur(_bt, _b2, 0, 6f);
        }
        _cl.Arg("tonemap", 0, _hdr); _cl.Arg("tonemap", 1, _b1); _cl.Arg("tonemap", 2, _b2); _cl.Arg("tonemap", 3, _out);
        _cl.Arg("tonemap", 4, w); _cl.Arg("tonemap", 5, h); _cl.Arg("tonemap", 6, _w4); _cl.Arg("tonemap", 7, _h4);
        _cl.Arg("tonemap", 8, glow ? 1 : 0); _cl.Arg("tonemap", 9, exposure);
        _cl.Arg("tonemap", 10, V(cam.F)); _cl.Arg("tonemap", 11, V(cam.R)); _cl.Arg("tonemap", 12, V(cam.U)); _cl.Arg("tonemap", 13, focal);
        _cl.Run2D("tonemap", Rnd(w, 16), Rnd(h, 8), 16, 8);
        _cl.Read(_out, bgra);
    }

    public void Dispose() => _cl.Dispose();
}
