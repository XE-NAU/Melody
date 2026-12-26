---
name: windows-exe-builder
description: Build, package, and verify standalone Windows .exe desktop applications and installers.
---

# Windows .exe App Builder

## Stack & Packaging Rules
- Ask or confirm target app type first: GUI app (Tauri, Electron, PySide6/Tkinter, C#/WPF) or CLI/background service (Rust, Go, C#, PyInstaller, or `astra-cli` for JS/TS).
- Keep all paths Windows-safe (`path.join` / `pathlib.Path`), handle high-DPI scaling, and store user data in `%APPDATA%` rather than the install directory.
- Bundle all runtime dependencies, icons (`.ico`), and assets so the output runs cleanly on a fresh Windows 10/11 x64 machine.

## Build & Verification Gate
1. Run static checks and unit/integration tests before packaging.
2. Compile the release binary/installer (e.g., `cargo tauri build`, `pyinstaller --onefile --windowed`, `dotnet publish -r win-x64 --self-contained`, or `astra build`).
3. Verify the generated `.exe` exists in `dist/` or `release/`, check its file size, and launch it in a smoke test to confirm zero missing DLL or asset errors.
4. Note whether the binary is unsigned (expected SmartScreen warning for local dev builds).
5. Optionally, sign the binary with a code-signing certificate to avoid SmartScreen warnings for production releases.