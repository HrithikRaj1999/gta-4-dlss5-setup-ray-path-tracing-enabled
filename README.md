# GTA IV - DLSS 5 + path tracing, one-click setup

Installs RTX Remix path tracing with DLSS 5 into **GTA IV: The Complete Edition** (1.2.0.59) and applies tuned settings. It finds the game by itself and asks no questions.

## Install

1. Get this repo: **Code > Download ZIP** and unpack it, or:

   ```powershell
   git clone https://github.com/HrithikRaj1999/gta-4-dlss5-setup-ray-path-tracing-enabled.git
   ```

2. Double-click **`install_GTA_IV_DLSS5.exe`**. It downloads about 4.4 GB the first time.
3. Start GTA IV the normal way. The first start takes a few minutes while shaders are built.
4. Leave the installer window open during that first start. It finishes the colours when you close the game.

Windows may show "Windows protected your PC", because the exe is not signed. Choose **More info > Run anyway**, or build it yourself with `src\build.bat`.

This repo contains no mod files. The installer downloads each mod from its author's official page and keeps it in `packages`, so running it again needs no download.

## What you need

| | |
|---|---|
| Game | GTA IV: The Complete Edition 1.2.0.59 (Steam or Rockstar launcher) |
| Graphics card | RTX 50 for everything. RTX 40: no DLSS 5 neural rendering. RTX 20/30: no frame generation either. The installer switches off what the card cannot do and picks lighter settings for slower cards (an RTX 4070 gets medium, an RTX 4060 or 3060 light). These lighter settings are untested starting values. Cards with less than 10 GB of memory do not get the HD textures unless you start the exe with `--hd-textures`. |
| Free space | About 7 GB for the game folder, plus 4.4 GB for the downloads. The optional HD textures need about 17 GB more. |

Remove any GTA IV launch options in Steam. The mod uses its own `commandline.txt`.

## HD textures (optional, recommended)

The mods above improve light and reflections, but most walls still use GTA IV's own 2008 pictures. The free pack **A WARCACORTX 1.5** by Warcaco replaces many of them. Its author allows downloads only from Nexus Mods, so you fetch it once yourself:

1. Log in to Nexus Mods and download it: https://www.nexusmods.com/gta4/mods/858?tab=files
2. Leave the file in your Downloads folder. Don't unpack or rename it.
3. Run `install_GTA_IV_DLSS5.exe`. It finds the file, checks it and installs it.

The installer keeps the file in `packages`, so later installs from this folder need no download. The pack makes some cars look like mirrors, so the installer also adds a small fix of its own (`0_dlss5_hd_fixes`) that restores the paint.

To remove the pack, delete `A_WARCACORTX` and `0_dlss5_hd_fixes` in `rtx-remix\mods` in the game folder, and the `.rar` file in `packages` and Downloads.

## New Niko (optional)

**Back from Vice City 1.1** by Deezyyyy gives Niko a new head, hair, beard, hands and clothes. Download both 1.1 files (the main file and "RTX Materials") from https://www.nexusmods.com/gta4/mods/1879?tab=files, leave them in Downloads and run the installer. `--no-niko` keeps the original Niko.

To remove him, delete `playerped.rpf` and `pedprops.img` in `update\pc\models\cdimages` and `0_NikoGTA6` and `0_NikoGTA6Young` in `rtx-remix\mods` in the game folder, and the `NikoGTA6` files in `packages`. Your original game files are not changed.

## What it does

1. Finds `GTAIV.exe` through the Rockstar and Steam entries in Windows, then by searching the drives.
2. Downloads the mods and verifies them.
3. Installs the compatibility mod, its FusionFix version, the RTX Remix runtime, the base texture mod and the AutoPBR textures.
4. Writes the settings from the `settings` folder.

Files it replaces are saved in `_backup_dlss5_setup_<date>` in the game folder (except files over 64 MB). Running it again only repairs what changed and puts these settings back. If GTA IV is open, it waits until you close it.

## Changing the settings

**In the game**

| Key | What you get |
|---|---|
| **Alt+X** | Graphics. A blue dot marks values that differ from the Remix defaults. Press **Save Settings** to keep your changes. |
| **F4** | Mod menu |
| **Esc > Controls** | Camera |

| Setting | Value | Where |
|---|---|---|
| DLSS Mode | Quality | Alt+X, General |
| DLSS RR Preset | E | Alt+X, General |
| Frame generation | DLSS, 2x | Alt+X, General |
| DLSS-NR (DLSS 5) | On, Model B, intensities 1.0, skin structure -1 (natural faces) | Alt+X, General |
| Texture memory | 90% of VRAM | Alt+X, Developer Settings Menu, Texture Streaming |
| Max Anisotropy Samples | 16 | Alt+X, Developer Settings Menu, Material Filtering |
| Sharpness | 0.4 | Alt+X, General |
| Upscaling LOD Bias (texture detail) | -0.5 | Alt+X, Developer Settings Menu, Material Filtering |
| Saturation | 1.0 | Alt+X, Developer Settings Menu, Post-Processing, Tonemapping |
| Purity Scale (vividness) | 1.1 | Same place |
| Exposure, highlights, shadows, contrast | Natural, a little brighter | Same place |
| Colour fading by weather and time of day | Off (`timecycle_desaturation_enabled`) | `rtx_comp\comp_settings.toml` in the game folder |
| Colour by weather and time of day | 2.00, the mod's default; lower is darker and 0 gives a black screen (`timecycle_colorcorrection_influence`) | `rtx_comp\comp_settings.toml` in the game folder |
| Sky | Less haze and whiter sunlight in the three sunny presets (`settings\sky.conf`) | `rtx_comp\weather_presets` in the game folder |
| Cars | Light dirt no longer dulls the paint (`vehicle_dirt_expo`) | `rtx_comp\addon_settings\a_dlss5_cars.toml` in the game folder |
| Light bounces | 1 to 4 | Alt+X, Developer Settings Menu, Pathtracing |
| Centered Vehicle Camera | On | Esc, Controls |
| Vehicle Camera Turn Speed | 7 (fastest) | Esc, Controls |
| Vehicle Camera Centering Delay | 0 | Esc, Controls |

**Before installing:** edit `settings\user.conf` (graphics), `settings\FusionFix.cfg` (camera) or `settings\mod_colours.toml` (colour fading and tint).

**Picture too sharp, or flickering textures?** Lower Sharpness and set Upscaling LOD Bias back to 0.

**Closed the installer window too early, or colours look faded?** Close the game and run the installer once more.

**Stutter or freezes?** Lower the texture memory from 90% to 60% first.

**Play without the mod:** run `_toggle-gta4-rtx.bat` in the game folder. Run it again to switch back.

## Options

```powershell
.\install_GTA_IV_DLSS5.exe --dry-run
.\install_GTA_IV_DLSS5.exe --game "D:\Games\Grand Theft Auto IV\GTAIV"
```

`--dry-run` checks everything and changes nothing. `--game` skips the search. `--no-pause` closes the window at the end.

## Credits

The mods are other people's work. All rights stay with them:

- [gta4-rtx compatibility mod, Remix runtime build](https://github.com/xoxor4d/gta4-rtx) and [base mod](https://github.com/xoxor4d/gta4-rtx-base-mod) by xoxor4d and contributors
- [FusionFix](https://github.com/ThirteenAG/GTAIV.EFLC.FusionFix) by ThirteenAG and contributors
- Back from Vice City Niko by [Deezyyyy](https://www.nexusmods.com/gta4/mods/1879) (not included, downloaded by you)
- AutoPBR texture pack, from the links of the gta4-rtx project
- A WARCACORTX HD textures by [Warcaco](https://www.nexusmods.com/gta4/mods/858) (not included, downloaded by you)
- RTX Remix and DLSS by NVIDIA

Do not add the downloaded mod files to a copy of this repo. The licence of gta4-rtx only allows downloads from its official page.

This project is not affiliated with Rockstar Games, Take-Two Interactive, NVIDIA or the mod authors.
