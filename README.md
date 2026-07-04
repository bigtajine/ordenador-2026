# Ordenador 2026

**A fast, 64-bit texture optimizer for game & flight-sim mods.** Compresses and resizes
`DDS`, `KTX2`, `PNG`, `TGA` and `BMP` textures to modern block formats (BC1/BC3/BC5/**BC7**)
with mipmaps — shrinking download size and, more importantly, **VRAM usage**, which cuts
stutter and out-of-memory crashes in MSFS, Skyrim, Fallout and friends.

It is a from-scratch 2026 rewrite of the classic *Optimizer Textures ("Ordenador")* by
AdPipino. The original was a 32-bit tool built on the deprecated DirectX 9 `D3DX` library:
it topped out at a 2 GB address space (so it threw `E_OUTOFMEMORY` on 8K textures while
your RAM sat idle), spawned a fresh child process **and a new Direct3D device per texture**,
and could not read modern MSFS `.KTX2` files at all. Ordenador 2026 fixes all of that.

---

## Why it's better than the classic tool

| | Classic Ordenador (2012) | **Ordenador 2026** |
|---|---|---|
| Process model | 32-bit, 2 GB cap → OOM on big textures | **64-bit**, uses all your RAM |
| Work dispatch | one child process + new D3D9 device **per file** | one process, **`Parallel.ForEach` across all cores** |
| Compressor | DirectX 9 `D3DX` (deprecated, GPU device required) | pure-CPU BCn encoder, no GPU/DirectX needed |
| Formats in | BMP/TGA/DDS | BMP/TGA/PNG/JPG/**DDS**/**KTX2** |
| Formats out | DXT1/3/5 | BC1/BC3/BC5/**BC7**, DDS **or KTX2** |
| MSFS `.KTX2` | ✗ *"unknow file"* — skipped | ✓ reads & writes, **preserves ASOBO metadata** |
| Quality | DXT only | **BC7** high-quality RGBA |

## Features

- **Smart format choice** per texture: opaque → BC1, cut-out alpha → BC1a/BC3, translucent → BC7,
  `*_n` normal maps handled separately.
- **KTX2 that MSFS accepts** — the original Data Format Descriptor and `ASOBO_*` engine flags are
  copied through verbatim on re-compression, and new files use canonical DFDs.
- **Resize** ("downscale so the longest edge ≤ N") with high-quality Lanczos, plus full mipmap
  regeneration.
- **Skips work it doesn't need to do** — a texture already stored in the target format with mipmaps
  is left untouched (no needless recompression, no quality loss).
- **Safe by default** — only overwrites when the result is actually smaller, optional `.bak` backups,
  keeps original timestamps, and a `--dry-run` that writes nothing.
- **Two front-ends**: a drag-and-drop GUI and a scriptable CLI, both on the same core.

---

## Download & run

Grab the latest release from the [Releases](../../releases) page. Two self-contained executables,
**no .NET install required**:

- `Ordenador2026.exe` — drag a folder onto the window, pick a preset, hit **Start**.
- `ordenador.exe` — the command-line version.

## CLI usage

```
ordenador <folder-or-file> [options]

  --preset max|med|min|safe   Starting point (default: safe = recompress in place)
  --to dds|ktx2|keep          Output container (default: keep source)
  --max <pixels>              Downscale so the longest edge <= pixels
  --no-mips                   Do not generate mipmaps
  --quality fast|balanced|best
  --backup                    Write <file>.bak before overwriting
  --jobs <n>                  Parallel workers (default: CPU count)
  --convert-loose             Also convert loose png/tga/bmp into .dds
  --normals-bc5               Encode *_n normal maps as BC5
  --preserve <glob>           Never touch matching files (repeatable)
  --dry-run                   Analyze and report only; write nothing
  -v, --verbose  /  -q, --quiet
```

**Examples**

```bash
# See what would happen to an MSFS airport, without changing anything
ordenador "D:\Community\my-airport" --dry-run -v

# Halve VRAM: cap everything at 4K, keep KTX2/DDS containers, make backups
ordenador "D:\Community\my-airport" --preset med --max 4096 --backup

# Skyrim: crunch a mod's loose textures to DDS
ordenador "MyMod\textures" --to dds --convert-loose
```

> **Tip:** start with `--dry-run` and, for irreplaceable content, `--backup`. Optimization is
> lossy and cannot be perfectly undone.

## Presets

| Preset | Opaque | Alpha | Normals | Quality | Resize |
|---|---|---|---|---|---|
| `safe` (default) | keep-format recompress in place | — | — | balanced | none |
| `max` | BC1 | BC7 | BC7 | best | none |
| `med` | BC1 | BC7 | BC7 | balanced | ≤ 2048 |
| `min` | BC1 | BC3 | BC3 | fast | ≤ 1024 |

---

## Build from source

Requires the [.NET 8 SDK](https://dotnet.microsoft.com/download).

```bash
git clone https://github.com/<you>/ordenador-2026
cd ordenador-2026
dotnet build -c Release

# Self-contained single-file executables (no runtime needed on the target PC):
dotnet publish src/Ordenador.Gui -c Release -r win-x64 -o publish/gui
dotnet publish src/Ordenador.Cli -c Release -r win-x64 -o publish/cli
```

### Project layout

```
src/
  Ordenador.Core   class library — codecs, analysis, optimizer, parallel batch runner
  Ordenador.Cli    console front-end  (ordenador.exe)
  Ordenador.Gui    WPF drag-drop UI   (Ordenador2026.exe)
```

## How it works

1. **Probe** – read only the header to learn the container, existing BCn format, size and mip count
   (cheap; lets already-optimal files be skipped without decoding).
2. **Decode** – DDS/KTX2 via the BCn decoder, PNG/TGA/BMP via ImageSharp, all to RGBA8.
3. **Analyze** – one pass classifies alpha (none / 1-bit / smooth) and flat fills; the filename flags
   normal maps.
4. **Fix geometry** – optional downscale to a max edge, round odd sizes up to a multiple of 4.
5. **Encode** – BCn with a full mip chain, written to DDS or a spec-compliant KTX2 (level data
   smallest-mip-first, `lcm(4, blockSize)` aligned, DFD + key/value metadata intact).
6. **Commit** – overwrite only if smaller, optional backup, preserve timestamps.

Steps 1–6 run for every file across all CPU cores in a single 64-bit process.

## Limitations (v1)

- **BC5 / SNORM normal maps** already stored as BC5 are left untouched. Correct SNORM re-encoding
  (needed to resize them safely) is on the roadmap; today they are skipped rather than risked.
- KTX2 **BasisLZ / UASTC** super-compression is not read (Zstandard and uncompressed are). MSFS
  content in the wild is uncompressed BCn, which is fully supported.
- Bethesda **BSA/BA2 archive** repacking from the classic tool is not (yet) reimplemented — this
  release works on loose textures.

## Credits

- Original *Optimizer Textures / Ordenador* concept and decision heuristics: **AdPipino**.
- BCn encoding/decoding: [BCnEncoder.NET](https://github.com/Nominom/BCnEncoder.NET) (MIT).
- Image loading/resizing: [ImageSharp](https://github.com/SixLabors/ImageSharp) 3.1 (Apache-2.0).
- Zstandard: [ZstdSharp](https://github.com/oleg-st/ZstdSharp) (MIT).

## License

[MIT](LICENSE).
