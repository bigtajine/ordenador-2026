# Ordenador 2026

64-bit rewrite of the classic Optimizer Textures ("Ordenador") by AdPipino.
Compresses/resizes DDS, KTX2, PNG, TGA, BMP to BC1/BC3/BC5/BC7 with mipmaps.
Cuts VRAM usage and stutter in MSFS, Skyrim, Fallout and similar.

The original was 32-bit DirectX 9, capped at a 2GB address space (OOM on big
textures), spawned a new D3D9 device per file, and couldn't read MSFS KTX2.
This fixes all of that: pure-CPU encoder, parallel across all cores, no GPU
required, reads/writes KTX2 with ASOBO metadata intact.

## Usage

**GUI**: run `Ordenador2026.exe`, drag a folder on, pick a preset, Start.

**CLI**:
```
ordenador <folder-or-file> [options]

  --preset max|med|min|safe   default: safe (recompress in place)
  --to dds|ktx2|keep          default: keep source container
  --max <pixels>              downscale so longest edge <= pixels
  --no-mips                   skip mipmap generation
  --quality fast|balanced|best
  --backup                    write <file>.bak before overwriting
  --jobs <n>                  parallel workers, default CPU count
  --convert-loose             also convert loose png/tga/bmp to .dds
  --normals-bc5               encode *_n normal maps as BC5
  --preserve <glob>           never touch matching files (repeatable)
  --dry-run                   analyze and report only, writes nothing
  -v, --verbose  /  -q, --quiet
```

Examples:
```bash
ordenador "D:\Community\my-airport" --dry-run -v
ordenador "D:\Community\my-airport" --preset med --max 4096 --backup
ordenador "MyMod\textures" --to dds --convert-loose
```

Start with `--dry-run`, use `--backup` for anything irreplaceable. This is
lossy compression, not reversible.

Presets: `safe` = keep-format recompress, no resize. `max` = BC1/BC7/BC7,
best quality, no resize. `med` = same formats, balanced, cap 2048. `min` =
BC1/BC3/BC3, fast, cap 1024.

## Limitations

- BC5/SNORM normal maps already in BC5 are left as-is (resizing them
  correctly needs SNORM-aware re-encoding, not done yet).
- KTX2 BasisLZ/UASTC super-compression isn't read (Zstd and raw are). MSFS
  content in the wild is uncompressed BCn anyway.
- No BSA/BA2 repacking — loose textures only for now.

## Build

Needs [.NET 8 SDK](https://dotnet.microsoft.com/download).

```bash
git clone https://github.com/bigtajine/ordenador-2026
cd ordenador-2026
dotnet build -c Release
dotnet publish src/Ordenador.Gui -c Release -r win-x64 -o publish/gui
dotnet publish src/Ordenador.Cli -c Release -r win-x64 -o publish/cli
```

```
src/
  Ordenador.Core   codecs, analysis, optimizer, batch runner
  Ordenador.Cli    ordenador.exe
  Ordenador.Gui    Ordenador2026.exe (WPF drag-drop)
```

## Credits

Original Optimizer Textures / Ordenador concept: AdPipino.
BCn codec: [BCnEncoder.NET](https://github.com/Nominom/BCnEncoder.NET) (MIT).
Image I/O: [ImageSharp](https://github.com/SixLabors/ImageSharp) (Apache-2.0).
Zstandard: [ZstdSharp](https://github.com/oleg-st/ZstdSharp) (MIT).

## License

[MIT](LICENSE).
