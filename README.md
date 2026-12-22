# PrimSieb Desktop

A science playground and hardware benchmark for Windows: sieve prime numbers on CPU and GPU, fly through the solar system at true scale, watch a star live and die, and bend light around a black hole. Built with C#, WPF and Direct3D 12.

The phone version lives in [prim-ipa](https://github.com/clean09/prim-ipa).

![Solar system page showing Saturn with its rings, moon orbits and live data](docs/saturn.jpg)

## What is inside

- **Benchmarks** – segmented prime sieve (CPU, GPU via OpenCL, or both), AI matrix maths (DirectML), storage, and memory bandwidth, latency and stability.
- **Singularity** – a ray-traced black hole with a volumetric accretion disk, plus a giant star and a pulsar. Uses hardware ray tracing and a small neural upscaler where the GPU supports them.
- **Star life** – a stellar model in which radius, temperature, colour, surface and wind are derived from the star's inner state. Includes nebulae, supernovae and companion stars.
- **Solar system** – planets, moons and small bodies on orbits from JPL elements, real eclipses, a view from the surface, and ten space missions from Apollo 11 to James Webb.
- **Math lab** – pi, Fibonacci, n-body and Collatz with live visuals, and a prime checker (Miller-Rabin, Lucas-Lehmer).
- **System check** – looks for common PC problems such as missing memory profiles or thermal throttling. It only reports and changes nothing.

![Apollo 11 mission on its way to the Moon, with timeline and mission panel](docs/apollo.jpg)

The interface is German and English. The English translation is not complete yet, and code comments are in German.

## Download

Get the ZIP from the [latest release](https://github.com/clean09/primsieb-desktop/releases/latest), unpack it and start `PrimSieb.exe`. Nothing needs to be installed. The program is not code-signed, so Windows SmartScreen may show a warning on the first start.

## Requirements

- Windows 10 or 11, 64-bit
- A Direct3D 12 graphics card. Ray tracing (Shader Model 6.5) is optional.
- [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0) to build (not needed for the download)

## Build

```sh
git clone https://github.com/clean09/primsieb-desktop.git
cd primsieb-desktop
dotnet build -c Release
```

The program is then at `bin/Release/net9.0-windows/win-x64/PrimSieb.exe`.

`Programm_bauen.cmd` creates a single self-contained `PrimSieb.exe` in the folder `PrimSieb_Programm` **next to** the repository. It needs no installed .NET.

**Shaders:** compiled shaders are included in `Shaders/bin`. If you change a file in `Shaders/`, you need the Windows SDK 10.0.19041.0 (for `dxc.exe`); the build then recompiles them. For another SDK version, pass its path: `dotnet build -c Release -p:DxcExe="C:\path\to\dxc.exe"`.

## Test

```sh
bin/Release/net9.0-windows/win-x64/PrimSieb.exe --selftest result.txt
```

This checks the CPU and GPU sieves against known prime counts and writes the result to `result.txt`.

## CPU temperature

Reading the CPU temperature needs administrator rights and the separate [PawnIO](https://pawnio.eu) driver. Everything else works without them.

## Contribute

New here? Pick a [good first issue](https://github.com/clean09/primsieb-desktop/labels/good%20first%20issue) or a [help wanted](https://github.com/clean09/primsieb-desktop/labels/help%20wanted) task and read [CONTRIBUTING.md](CONTRIBUTING.md).

## Licence

The source code is released under the [MIT Licence](LICENSE).

Third-party content keeps its own licence and is **not** covered by MIT:

| Content | Source | Licence |
| --- | --- | --- |
| Planet maps and Milky Way (`Solar/Daten/2k_*`, `8k_*`), unmodified | [Solar System Scope](https://www.solarsystemscope.com/textures/) | [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/) |
| Star catalogue (`Solar/Daten/bsc5_*`) | Yale Bright Star Catalogue, 5th ed. (CDS V/50) | public data |

The mission images in `Solar/Bilder` and the screenshots in `docs` are renders from this program and show the planet maps listed above.

NuGet packages, downloaded during the build: [Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows) (MIT) and [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (MPL-2.0). Vortice.DirectML brings in Microsoft's DirectML library, which has its own licence.

Orbit data: JPL. Pole orientations: IAU.
