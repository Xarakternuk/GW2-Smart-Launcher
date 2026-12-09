# GW2 Smart Launcher (Auto-Patcher for `-shareArchive`)

A lightweight, zero-console Windows wrapper for **Guild Wars 2** (Steam or standalone) that eliminates the `ApExe.cpp(231): Assertion: Client needs to be patched first` crash when launching with `-shareArchive` (for example, `-provider Portal -shareArchive`).

## Why this exists

When `Gw2-64.exe` is launched with `-shareArchive` while a game update is pending, the client immediately crashes with `ApExe.cpp(231)` instead of patching.

**GW2 Smart Launcher** solves this automatically:
1. Queries ArenaNet's live `assetcdn` endpoint (`latest64/101`) in ~0.2s.
2. Compares the live build & manifest against `gw2-smart-launch.state.json` and the local `Gw2-64.exe` binary.
3. **If up to date:** launches `Gw2-64.exe` immediately with your configured `LaunchArgs`.
4. **If an update is available:** runs `Gw2-64.exe` with `-image` (without `-shareArchive`), waits cleanly through any launcher self-restart, saves the new state, and then launches the game normally.
5. Keeps **Steam Overlay** and **Steam playtime tracking** working.

---

## Quick Setup

### Option A: Build locally from source (recommended — avoids Windows SmartScreen warnings)
1. Double-click **`build.bat`**. It compiles `gw2-smart-launch.cs` using the built-in Windows .NET Framework compiler (`csc.exe`) into `gw2-smart-launch.exe` (~16 KB, no external SDK needed).
2. Copy `gw2-smart-launch.exe` and `gw2-smart-launch.ini` into your Guild Wars 2 folder (next to `Gw2-64.exe`), or any folder you prefer.

### Option B: Use the pre-built `gw2-smart-launch.exe`
1. Copy `gw2-smart-launch.exe` and `gw2-smart-launch.ini` into your Guild Wars 2 folder.

### Configure Steam Launch Options
In Steam: **Guild Wars 2 → Right-click → Properties → General → Launch Options**, paste:

```text
"C:\Path\To\Guild Wars 2\gw2-smart-launch.exe" %command%
```

*(Replace `C:\Path\To\Guild Wars 2\` with your actual path.)*

> **Note on first run:** On the very first launch (when `gw2-smart-launch.state.json` does not exist yet), the launcher runs a quick `-image` check once to verify your client and initialize `state.json`. Every subsequent launch without a new patch skips `-image` completely.

---

## Configuration (`gw2-smart-launch.ini`)

Edit `gw2-smart-launch.ini` next to `gw2-smart-launch.exe`:

```ini
[Settings]
LaunchArgs=-provider Portal -shareArchive
PatchArgs=
Gw2Path=
ShowErrorPopups=true
CdnUrl=http://assetcdn.101.arenanetworks.com/latest64/101
```

- **`LaunchArgs`**: Flags passed when starting the game.
  - ArenaNet account via Steam: `-provider Portal -shareArchive`
  - Add extra flags as needed, e.g. `-provider Portal -shareArchive -mapLoadInfo`
- **`PatchArgs`**: Leave empty to auto-derive from `LaunchArgs` (strips `-shareArchive` and `-autologin`, adds `-image`).
- **`Gw2Path`**: Optional full path to `Gw2-64.exe` if you run `gw2-smart-launch.exe` directly without Steam `%command%` and outside the GW2 directory.
- **`ShowErrorPopups`**: `true` shows a Windows dialog if patching fails, is cancelled, or another `Gw2-64.exe` instance is running during an update.

---

## Troubleshooting & Diagnostics

- **Check status without launching the game:**
  ```cmd
  gw2-smart-launch.exe -CheckOnly
  ```
- **Force an update check (`-image`) on next launch:**
  ```cmd
  gw2-smart-launch.exe -ForceUpdate
  ```
- **Logs:** Check `gw2-smart-launch.log` in your Guild Wars 2 directory.
# GW2-Smart-Launcher
