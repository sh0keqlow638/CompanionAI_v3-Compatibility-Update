# Companion AI v3 — Compatibility Update

An updated build of Companion AI v3 for **Warhammer 40,000: Rogue Trader**. The mod lets selected companions and the Rogue Trader use AI-controlled actions during turn-based combat.

This project is based on the open-source [CompanionAI_v3 source](https://github.com/seyelive5/CompanionAI_v3) by **veria**. This release adds compatibility fixes and tactical planning changes. It is an independent update and is not an official release from the original author.

## Features

- Role-based combat plans for DPS, Tank, Support, and Balanced characters.
- Tactical movement and ranged or melee positioning.
- Attack, buff, debuff, support, and ability-combo planning.
- Area buff planning when multiple allies can benefit.
- Evaluation of reliable sequences that can defeat the remaining enemies.

## Installation

1. Install [Unity Mod Manager 0.23.0 or newer](https://www.nexusmods.com/site/mods/21).
2. Download the ZIP from the [Releases](https://github.com/sh0keqlow638/CompanionAI_v3-Compatibility-Update/releases) page.
3. Drag the ZIP into Unity Mod Manager, or extract its contents into the mod folder under:

   `%USERPROFILE%\AppData\LocalLow\Owlcat Games\Warhammer 40000 Rogue Trader\UnityModManager\CompanionAI_v3\`

4. If prompted to replace existing files, choose **Replace**. Do not run two copies of Companion AI v3 at the same time.
5. Launch the game and enable the mod in UMM with **Ctrl+F10**.

The ZIP contains `CompanionAI_v3.dll` and `Info.json` at its root.

## Build from source

Requirements: .NET Framework 4.8.1 targeting pack, Unity Mod Manager, and Rogue Trader's managed game assemblies.

From PowerShell, pass your game installation path to MSBuild:

```powershell
dotnet build .\CompanionAI_v3.csproj -c Release -p:GamePath="C:\Program Files (x86)\Steam\steamapps\common\Warhammer 40,000 Rogue Trader"
```

The output is written to the sibling `build` folder. Change the `GamePath` value to match your installation.

## Status

Version **1.0** compiles successfully and has been observed in combat. Testing is limited. The AI can make imperfect decisions, and compatibility may vary with game updates, character builds, and other mods. Please report the game version, combat situation, and relevant `GameLogFull.txt` entries when reporting a problem.

## Credits and AI use

- Original Companion AI v3 source by [veria](https://github.com/seyelive5/CompanionAI_v3).
- Compatibility update maintained by [sh0keqlow638](https://github.com/sh0keqlow638).
- AI tools assisted with source and log analysis and with implementation of compatibility and tactical changes.
- The original author gave permission to work on the mod.

## License

The upstream project declares the MIT License. See [LICENSE](LICENSE).
