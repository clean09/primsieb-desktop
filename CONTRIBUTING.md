# Contributing to PrimSieb Desktop

Thanks for helping. Small, clear changes are the easiest to review. Look for issues labelled `good first issue` or `help wanted`, and say in the issue that you want to take it.

## Set up

You need Windows 10 or 11 (64-bit), git and the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0). A Direct3D 12 graphics card is needed to run the whole program; many changes (translations, docs, maths) can be built and checked without special hardware.

```sh
git clone https://github.com/clean09/primsieb-desktop.git
cd primsieb-desktop
dotnet build -c Release
```

The program is then at `bin/Release/net9.0-windows/win-x64/PrimSieb.exe`. Compiled shaders are already in `Shaders/bin`. Only if you change a `.hlsl` file do you need the Windows SDK 10.0.19041.0 (`dxc.exe`), see the README.

## Check your change

```sh
bin/Release/net9.0-windows/win-x64/PrimSieb.exe --selftest result.txt
```

This checks the CPU and GPU sieves against known prime counts and writes a report to `result.txt`. A good run shows `ok` or `OK` on every line and no line with `FALSCH` or `AUSNAHME`. It takes a few seconds on a recent PC. (At the moment the exit code is always 0, so read the file.)

Also start the program and look at the page you changed, in German and in English (Settings, language).

## Where things are

| Path | What is in it |
| --- | --- |
| `App.xaml(.cs)`, `MainWindow.xaml`, `MainWindow.*.cs` | Start-up, command line modes, the main window. One `MainWindow.<Page>.cs` per page |
| `Core/` | Prime sieve (CPU, OpenCL GPU), engine and jobs, number theory, disk and RAM benchmarks, sensors, system check |
| `Ai/`, `MathLab/` | Matrix benchmark (DirectML), pi, Fibonacci, n-body, Collatz |
| `Singularity/`, `StarLife/`, `Solar/` | Black hole, star life and solar system (Direct3D 12) |
| `Shaders/` | HLSL compute shaders (`Shaders/bin` holds the compiled files) |
| `Ui/` | Shared controls, theme, animations |
| `Loc.cs`, `Loc.En.cs`, `Loc.Solar*.cs` | German to English translation tables |
| `Help.cs` | Texts of the "?" help panels |
| `SelfTest.cs` | `--selftest` and the other command line modes |
| `Tools/` | Helper scripts used by the author |

## Language

German is the base language of the interface. English is added by tables: add a line `("German text", "English text"),` to `Loc.En.cs`. A text with a value uses `{0}`, for example `("Läuft auf {0} …", "Running on {0} …")`. The German text must match the one in the code exactly. Code comments are in German; English comments are fine in new code.

## Pull requests

- One topic per pull request. Mention the issue (`Fixes #12`).
- Keep the diff small. No reformatting of files you did not change.
- Write what you changed and how you tried it. A screenshot helps for visible changes.
- Do not add images, textures or other files unless you can show their licence; add them to the table in the README.
- Your contribution is released under the MIT licence of the project.

## Using AI tools

AI help is welcome. If an AI tool wrote a large part of your change, say so in the pull request. You are still responsible for the result: read it, run it, and be ready to explain it.
