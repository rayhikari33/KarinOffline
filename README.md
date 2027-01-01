# Maou Karin-chan RPGX Story Viewer

A lightweight, non-commercial **offline in-game story & scene viewer** for the PC/DMM version of ***Maou Karin-chan RPG X* (魔王カリンちゃんRPG X)**.

### What Is This?
This project is a **BepInEx 6 (IL2CPP)** plugin + helper scripts inspired by [Luo-Lio/dotabyss](https://github.com/Luo-Lio/dotabyss). It lets you browse and replay **every story and character scene in the game** (Main Story, Events, Seasonal, Character, Dress, Interaction, Recollection — both R-18 and non-R-18) directly inside the game's native Unity `AdventurePlayer` **without needing a DMM login or character unlocks**, and lets you archive all scene bundles locally so everything remains playable offline even after End of Service (EoS).

> **AI Disclosure:** This project was **vibecoded using Gemini in Antigravity**.
>
> **Disclaimer & Credits:**
> * *Maou Karin-chan RPG X* (魔王カリンちゃんRPG X) is developed by **Think & Feel** and published by **EXNOA / DMM GAMES / FANZA GAMES**. All rights to the game, its characters, artwork, scripts, and audio belong solely to their respective owners.
> * **This project is strictly non-commercial — I take no profit from it.** No game binaries, assets, bundles, catalogs, or copyrighted game data are distributed in this repository. You must use your own legally installed copy of the game.

### Preview

![Maou Karin-chan RPGX Story Viewer](docs/preview_menu.png)

---

## Features

* **Access All Scenes Freely (No Account / Unlock Required):** Indexes every scene in your local Unity Addressables catalog (Main Story, Events, Seasonal, Character, Dress, Interaction, Recollection, and Promotion — both R-18 and non-R-18) and plays them natively using the game's own `AdventurePlayer` (full Spine animations, CGs, URP effects, BGM, SE, and voices).
* **True Standalone Offline Mode:** Suppresses the standalone DMM boot terminate error and reads a portable local `catalog.json` + local `Caches/`, so you can archive and replay scenes offline even without an active connection.
* **Portrait Thumbnails & Smart Categories:** Lazy-loads exact character/dress portrait icons (`Seasonal`, `Chara`, `Dress`, `Main`, `Event`, `Interact`, `Tsuioku`, `All`) with **Newest / Name / Oldest** sorting, search, and **R-18 / Spine / Cached** filters.
* **Readable Titles + Japanese Titles + Reading History:**
  * Structured titles for all scenes (e.g. `Part 2 Ch.10 - Ep. 5B (Post)`, `Airi (New Year) - Ep. 3 [R-18]`).
  * Optional script (`tools/extract_all_titles.py`) extracts the real Japanese scene/event titles from your local `script.txt` cache (plus live auto-capture when playing).
  * Persistent **`[Read]`** badges and a **`Last Read` / `Last Main`** one-click **`Resume`** bar.
* **Working In-Game Settings (`F10` or in-scene Settings button):** Live sliders for **BGM**, **SE**, **Voice** volume, and **Textbox Opacity** (saved persistently), with automatic pause/click-through protection so adjusting settings never advances dialogue.
* **Offline Archive & Live-Game Sync Tools:** Multi-threaded, resumable missing-bundle pre-downloader (`Download_All_Offline_Bundles.bat`) and live-game catalog sync (`Sync_From_Live_Game.bat`).

---

## Controls

| Key / Button | Action |
|---|---|
| **`F9`** | Toggle the **StoryViewer** window anytime (including mid-scene) |
| **`F10`** (or in-scene **Settings** button) | Toggle **Viewer Settings** (BGM / SE / Voice / Textbox Opacity) |

---

## Requirements

* PC/DMM installation of *Maou Karin-chan RPG X* (Unity `2021.3.45f2` IL2CPP x64)
* [**BepInEx 6 Bleeding Edge (`BepInEx-Unity.IL2CPP-win-x64`)**](https://builds.bepinex.dev/projects/bepinex_be) *(Bleeding Edge is required for IL2CPP metadata v31)*
* *(Optional, for offline bundle pre-downloader & JP title extractor)* Python 3.10+ (`pip install UnityPy` for `extract_all_titles.py`)
* *(Optional, for building from source)* .NET 8 SDK (targets `net6.0`)

---

## Installation (Users)

You can use this viewer in two ways:
* **Quick Mode (existing live install):** Just install BepInEx 6 BE IL2CPP into your existing `karinrpgx` folder and drop `KarinStoryViewer.dll` into `BepInEx\plugins\`. Press **`F9`** in-game — works immediately.
* **Portable Offline Mode (recommended, EoS-proof):** Follow the steps below on a separate copy of the game folder so your live install stays untouched and all bundles/catalogs are archived locally.

### Step-by-Step Portable Offline Setup

1. Copy your `karinrpgx` game folder to a separate folder (e.g. `KarinOffline\`) so your main live-service installation stays untouched.
2. Download the latest **`BepInEx-Unity.IL2CPP-win-x64-*.zip`** from [builds.bepinex.dev](https://builds.bepinex.dev/projects/bepinex_be) and extract it into your `KarinOffline\` folder (next to `karinrpgx.exe`).
3. Launch `karinrpgx.exe` once and wait ~30–60 seconds for BepInEx to generate `BepInEx\interop\`, then close it.
4. Download the latest release zip from the **Releases** tab and extract it into `KarinOffline\` (this places `KarinStoryViewer.dll` into `BepInEx\plugins\` and the helper scripts in the root folder).
5. Run **`Sync_From_Live_Game.bat`** — this automatically copies your latest `catalog_*.json` into `StreamingAssets\aa\catalog.json`, patches `settings.json` via `setup_offline_catalog.py` for portable offline loading, downloads all missing bundles into `Caches\`, and extracts Japanese scene titles.
6. Run **`Launch_Offline_Viewer.bat`** (or `karinrpgx.exe`) and press **`F9`**!

### Archiving All Bundles / Syncing After Live-Game Updates
* **`Download_All_Offline_Bundles.bat`:** Downloads any remaining uncached bundles from your local `catalog.json` directly into `karinrpgx_Data\Caches\` using Unity's native `__data` + `__info` cache layout (12 threads, resumable).
* **`Sync_From_Live_Game.bat`:** After updating your live game via DMM Game Player, run this inside `KarinOffline\`. It copies the latest `catalog_*.json`, ensures `settings.json` stays configured for offline mode, downloads only newly added bundles, and extracts any new Japanese titles without touching your reading history or settings.

---

## Building from Source (Developers)

1. Install BepInEx 6 BE IL2CPP into your game copy and run it once so `BepInEx\core\` and `BepInEx\interop\` are generated.
2. Build with `GameDir` pointing to that folder:
   ```powershell
   dotnet build src/KarinStoryViewer/KarinStoryViewer.csproj -c Release -p:GameDir="C:\path\to\KarinOffline"
   ```
   *(You can also set the `KARIN_GAME_DIR` environment variable instead of passing `-p:GameDir`.)*
3. Copy `src/KarinStoryViewer/bin/Release/net6.0/KarinStoryViewer.dll` into `<GameDir>\BepInEx\plugins\`.

---

## Troubleshooting

* **Logs:** Check `<GameDir>\BepInEx\LogOutput.log` for plugin startup, catalog indexing, and Harmony patch logs.
* **No scenes found:** Ensure `catalog.json` exists in `karinrpgx_Data\StreamingAssets\aa\catalog.json` (or `catalog_*.json` in `%USERPROFILE%\AppData\LocalLow\EXNOA\maokarinx_ap\com.unity.addressables\`).
* **Plugin not loading:** Make sure you used **BepInEx 6 Bleeding Edge (`Unity.IL2CPP-win-x64`)**, not BepInEx 5 or 6.0.0-pre.2.

---

## Credits

* **Game Developer & Publisher:** **Think & Feel** / **EXNOA / DMM GAMES / FANZA GAMES** (*Maou Karin-chan RPG X*)
* **Inspiration:** [Luo-Lio/dotabyss](https://github.com/Luo-Lio/dotabyss)
* **Libraries & Frameworks:** [BepInEx](https://github.com/BepInEx/BepInEx), [HarmonyX](https://github.com/BepInEx/HarmonyX), [Il2CppInterop](https://github.com/BepInEx/Il2CppInterop), [UnityPy](https://github.com/K0lb3/UnityPy)
* **Development:** Vibecoded using **Gemini** in **Antigravity**

## License

Code in this repository is licensed under the [MIT License](LICENSE).
