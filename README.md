# WallpaperStudio 1.0 source snapshot

This snapshot targets 64-bit Windows and .NET Framework 4.8. The C# files were reconstructed from the released `WallpaperStudioPortable.exe` using ILSpyCmd 9.1.0.7988. Decompilation recovers the program structure and behavior. Original comments, local names, and source file boundaries can differ, and the rebuilt assembly has a different SHA-256. The SDK project and portable-build script are reconstruction files.

- Original executable SHA-256 is `CD8AAB8F6DC0B5392F3F5229FEBAF81EE2C53A5957DCE22D0788F251A528302C`.
- The application manifest was extracted from the executable. `app.config`, `renderer/`, and `README-release.md` preserve the original release bytes.
- `renderer/LICENSE-WPE2M` and `licenses/` contain the shipped third-party notices. The runtime uses Python 3.12.10 (x64), Pillow 12.3.0, NumPy 2.5.1, LZ4 4.4.5, and the bundled Gyan FFmpeg build. When staging the portable app, the original runtime directory supplies these dependencies with their licenses.

## Build

Install a .NET SDK with C# 12 support (SDK 8 or newer) and the .NET Framework 4.8 Developer Pack. The build was verified with .NET SDK 10.0.302.

```powershell
dotnet build .\WallpaperStudioPortable.csproj -c Release
```

## Stage a portable folder

Run the build script from this snapshot directory with the matching release's `runtime` folder. Replace the example absolute path with the location of your extracted portable release. The script stages the rebuilt executable, release config, renderer, documentation, and runtime. It expects a new output directory.

```powershell
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\Build-Portable.ps1 -RuntimeDirectory 'C:\path\WallpaperStudio-1.0\runtime' -OutputDirectory '.\artifacts\portable'
```

Run `WallpaperStudioPortable.exe` in the new folder. Wallpaper Engine is required for native window capture. For the original release's usage instructions, see [README-release.md](README-release.md).
