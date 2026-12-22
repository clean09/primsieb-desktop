# ============================================================================================================
# Turbulentes Gasvolumen für die Singularität – mit Blender (Mantaflow) gerechnet.
#
#   blender.exe -b --factory-startup --python Tools/gas_volume.py -- <Ausgabe.bin> [Kantenlänge] [Bilder]
#
# Eine Rauchsimulation in einem geschlossenen Würfel: 28 Quellen blasen Gas mit zufälliger Richtung hinein, die
# Strahlen prallen aufeinander und zerfallen in Wirbel. Nach dem Ausklingen der Quellen bleibt echtes, fadenförmiges
# Strömungsmuster (Wirbel, Schlieren, Lücken) – das kann Fraktalrauschen nicht. Der Rand an den Wänden wird verworfen. Das Dichtefeld des letzten Bildes wird
# nahtlos kachelbar gemacht (schmale Überblendzone am Rand, innen unverändert), auf 0…1 normiert und als 8-Bit-Volumen
# gespeichert: Kopf "GASV", N (uint32), dann N³ Bytes (x schnell, dann y, dann z).
# ============================================================================================================
import bpy, sys, os, random, numpy as np, tempfile

def make_tileable(f, size):
    """Würfel der Kantenlänge size ausschneiden (Wände verwerfen) und nahtlos kachelbar machen: am Anfang jeder Achse
    wird über B Voxel vom Stück hinter dem Ende auf den Anfang übergeblendet – innen bleibt das Feld unverändert."""
    n = f.shape[0]
    margin = (n - size) // 4
    B = n - 2 * margin - size
    f = f[margin:margin + size + B, margin:margin + size + B, margin:margin + size + B]
    for ax in range(3):
        a = np.moveaxis(f, ax, 0)
        t = np.array(a[:size], copy=True)
        s = ((np.arange(B) + 0.5) / B)
        s = (s * s * (3 - 2 * s)).reshape(-1, 1, 1)
        t[:B] = a[size:size + B] * (1 - s) + a[:B] * s
        f = np.moveaxis(t, 0, ax)
    # leicht glätten (Treppen der semi-Lagrange-Advektion), periodisch
    for ax in range(3):
        f = 0.25 * np.roll(f, 1, ax) + 0.5 * f + 0.25 * np.roll(f, -1, ax)
    return f

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
out = argv[0] if argv else "gas_volume.bin"
size = int(argv[1]) if len(argv) > 1 else 128      # Kantenlänge des gespeicherten Volumens
res = size * 5 // 4                                 # gerechnet wird größer, der Rand (Wände) wird abgeschnitten
frames = int(argv[2]) if len(argv) > 2 else 110
random.seed(11)

for o in list(bpy.data.objects): bpy.data.objects.remove(o, do_unlink=True)
scn = bpy.context.scene
scn.frame_start, scn.frame_end = 1, frames

# Quellen: kleine Kugeln, die nur in den ersten Bildern Gas mit Anfangsgeschwindigkeit ausstoßen
for i in range(28):
    loc = [random.uniform(-0.75, 0.75) for _ in range(3)]
    bpy.ops.mesh.primitive_uv_sphere_add(radius=random.uniform(0.07, 0.15), location=loc, segments=12, ring_count=6)
    s = bpy.context.active_object
    fm = s.modifiers.new("Fluid", "FLUID"); fm.fluid_type = "FLOW"
    fs = fm.flow_settings
    fs.flow_type = "SMOKE"; fs.flow_behavior = "INFLOW"; fs.flow_source = "MESH"
    fs.density = random.uniform(0.6, 1.0)
    fs.use_initial_velocity = True
    v = [random.uniform(-1, 1) for _ in range(3)]
    fs.velocity_coord = [c * 1.2 for c in v]
    fs.use_plane_init = False
    end = random.randint(25, 55)
    fs.keyframe_insert("density", frame=end)
    fs.density = 0.0
    fs.keyframe_insert("density", frame=end + 1)
    s.hide_render = True

# Gebiet (zuletzt anlegen, sonst stürzt Mantaflow beim Hinzufügen weiterer Objekte ab)
bpy.ops.mesh.primitive_cube_add(size=2.0)
dom = bpy.context.active_object
mod = dom.modifiers.new("Fluid", "FLUID"); mod.fluid_type = "DOMAIN"
ds = mod.domain_settings
ds.domain_type = "GAS"
ds.resolution_max = res
ds.use_adaptive_domain = False
ds.vorticity = 0.08                              # mehr verstärkt nur Gitterrauschen
ds.alpha, ds.beta = 0.0, 0.0                    # kein Auftrieb: im All gibt es kein „oben“
ds.use_dissolve_smoke = False
ds.cache_type = "REPLAY"                         # rechnet beim Weiterschalten der Bilder (Backen läuft im Hintergrund nicht)
ds.cache_frame_start, ds.cache_frame_end = 1, frames
ds.cache_directory = os.path.join(tempfile.gettempdir(), "primsieb_gas_cache")
for side in ("front", "back", "right", "left", "top", "bottom"):
    setattr(ds, f"use_collision_border_{side}", True)

# Simulieren: Bild für Bild weiterschalten
for fr in range(1, frames + 1):
    scn.frame_set(fr)
    if fr % 10 == 0: print(f"GAS Bild {fr}/{frames}", flush=True)
dg = bpy.context.evaluated_depsgraph_get()
dset = dom.evaluated_get(dg).modifiers["Fluid"].domain_settings
dens = np.array(dset.density_grid[:], dtype=np.float32)
n = round(len(dens) ** (1 / 3))
print(f"GAS Dichtefeld {n}³, Mittel {dens.mean():.4f}, max {dens.max():.4f}")
f = dens.reshape(n, n, n)                        # [z][y][x]
np.save(os.path.splitext(out)[0] + "_raw.npy", f)    # Rohfeld (zum Nachbearbeiten ohne neue Simulation)
f = make_tileable(f, size)
n = size

# Normieren: Ränge → 0…1 (gleichverteilt), dann leicht zu den hellen Fäden hin gewichtet
flat = f.ravel()
ranks = np.empty_like(flat); ranks[np.argsort(flat, kind="stable")] = np.linspace(0, 1, flat.size, dtype=np.float32)
g = (ranks ** 1.6).reshape(n, n, n)
with open(out, "wb") as fo:
    fo.write(b"GASV"); fo.write(np.uint32(n).tobytes())
    fo.write((g * 255 + 0.5).astype(np.uint8).tobytes())
print(f"GAS gespeichert: {out}")
