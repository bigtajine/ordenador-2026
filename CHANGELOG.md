# Changelog

## 1.0.0 — 2026-07-04

First release. A ground-up 64-bit rewrite of the classic *Optimizer Textures ("Ordenador")*.

### Added
- 64-bit, in-process parallel batch optimizer (`Parallel.ForEach` over all CPU cores).
- CPU BCn encoder (BC1 / BC1a / BC3 / BC5 / **BC7**) — no DirectX / GPU device required.
- Readers/writers for **DDS** and **KTX2**; loaders for **PNG / TGA / BMP / JPG**.
- MSFS-compatible KTX2 output: spec-compliant level layout + Data Format Descriptor, with the
  source `ASOBO_*` key/value metadata preserved on re-compression.
- Smart per-texture format decision from alpha analysis + normal-map name detection.
- High-quality Lanczos downscaling (`--max`) and full mipmap generation.
- Skip-already-optimal, only-write-if-smaller, `.bak` backups, timestamp preservation, `--dry-run`.
- Drag-and-drop WPF GUI (`Ordenador2026.exe`) and scriptable CLI (`ordenador.exe`).

### Known limitations
- BC5 / SNORM normal maps are skipped rather than re-encoded (SNORM support is on the roadmap).
- KTX2 BasisLZ/UASTC super-compression is not decoded (uncompressed + Zstandard are).
- Bethesda BSA/BA2 archive repacking is not yet reimplemented.
