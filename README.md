# Titan: Veiled Tempest

**WARNING:** This is a Plugin Mod. It requires BepInEx to be installed with the StationeersLaunchPad plugin. Without it the weather and the methane seas don't work.
See: [StationeersLaunchPad](https://github.com/StationeersLaunchPad/StationeersLaunchPad)

## Description
"Titan: Veiled Tempest" is my attempt at creating a more challenging alternative to Europa, inspired by other Titan versions by *Vivien* and *murk*. This version features two different weather events:
- **Methane Tempest** - cryogenic downpours of liquid methane. Most commonly occurring.
- **Dust Storms** - less frequent but far more dangerous: they slow you to a crawl, damage structures and can overload wind turbines. **Strong Winds** always blow first, so you can hear one coming.

## Weather
- The **first weather event** occurs **after 3 days** instead of 7.
- For the **first 7 days** every weather event is a **Methane Tempest**.
- Storms come as a chain: **Strong Winds** (a light dust haze and a rising wind, harmless) turn into a **Dust Storm**, and its **Methane Tempest** follows the moment the dust clears. Neither event triggers the game's forced follow-up events (e.g., 'Regular' rain).
- **Visible Methane Rain** - Rainfall eases and builds throughout a tempest. Gusts sweep fine droplets sideways while heavier drops fall faster in longer, brighter streaks. Drops fade as they approach the visor, and distant streaks disappear into the haze. Rain splashes on terrain, structures and the sea. Roofs keep it out, and you can watch it through windows from inside a sealed room.
- **Methane waves** lap against the shore beneath the fine ripples. Stronger winds raise the crests and speed them up. Swimming and flooding still use the mean sea level.

## Gameplay Tips
- **Mining can expand the methane seas.** Cut a channel through a beach below the waterline and the sea extends into it. A tunnel under the seabed stays dry until you open a path to the sea. The path must run through adjoining 1 m terrain voxels below the waterline. Plugging the last opening cuts off the refill. Liquid already in local atmosphere cells can remain.
- **Wind power is a reliable source of power** on this world due to the frequent weather events, while **solar power is ineffective**.
- **Prepare early!** Weather events will start quickly, so prioritize creating a **safe storage space**.
- **Beware of airlocks!** Methane Tempests leave **liquid methane puddles**: they do *not* count towards room pressure, and they are **flammable** once they meet your base's oxygen. Use a **custom airlock script** or a **manual airlock with a liquid drain**.
- **Coal is plentiful**, but **gold, silver and lead are scarce** on the surface: find them with **deep miners**. The sea beds hold **coal and iron together**, everything for steel in one drill.
- **There is no Oxite on Titan**, but **Nitric ice can substitute** for furnace usage.
- **Leverage the cold atmosphere**—**Gas Fuel Generators** are easier to set up.
- **Cables can cross the sea floor** safely, of any type, but **keep transformers, batteries and APCs out of the methane**: a running one with a submerged connector shorts out and **ruptures the cable plugged into it**. Fabricators with a submerged power input just stop with an error.

## The Map
Titan has its own terrain, modelled on features of the real moon:
- **Kraken Mare** and **Ligeia Mare** - seas of liquid methane over flat floors, ringed by terraced old shorelines, with **Mayda Insula** (the first island named on another world) and the **Magic Islands** standing out of them.
- **Winnipeg Lacus** - a cluster of raised-rim blast pits, most of them holding a small, deep methane lake.
- **Belet Dune Sea** - long east-west dunes over a flat sand plain.
- **Mithrim Montes** - a ridged mountain chain in the north-west, drained by the **Vid Flumina**: gorges whose lower reaches are drowned by Kraken Mare, flat arms of liquid methane winding into the mountains.
- **Menrva** - the largest crater on Titan, an old basin worn down to a broken rim and a ring of hills, drained by the braided **Elivagar Flumina**.
- **Doom Mons** - a cryovolcano with a summit caldera and frozen flows down its flanks, and beside it **Sotra Patera**, the deepest pit on Titan.
- **Selk** and **Ksa Craters**, the rugged **Xanadu Highlands** and the **Sikun Labyrinthus**, a plateau dissolved into a maze of canyons.

There are six start locations (Mayda Insula, Ligeia Shore, Winnipeg Pits, Selk Crater, Dragonfly Fields, Doom Mons Flank), a Round Robin start that sends each player to a different one, plus new named regions, points of interest and deep mining regions.

## Rocket map
From **Titan Orbit**, follow the A, B and C rings to Saturn, or fly via **Enceladus** and **Mimas** to Phoebe and Fornjot. Look for water in the polar plumes of Enceladus and cobalt in the debris from Herschel crater on Mimas.

Older Titan saves that still use the Mimas rocket map no longer migrate charted locations or mining sites automatically.

## Project layout
Open [`TitanVT.slnx`](TitanVT.slnx) to work on the mod, both test projects and both build tools. [`TitanPlugin.cs`](src/TitanPlugin.cs) defines the mod ID, name and version, which must match `About.xml`. It is the StationeersLaunchPad entry point: it applies the Harmony patches, connects the rain effects to the sea surface and makes the mod required in multiplayer, with the same version on the server and every player.

| Area | Where to start |
| --- | --- |
| [Sea](src/Sea/) | [Simulation](src/Sea/Simulation/) handles sea levels, flooding, shelter and atmosphere. [Rendering](src/Sea/Rendering/) draws the waves and underwater tint. [Patches](src/Sea/Patches/) connects them to the game. |
| [Methane Tempest](src/MethaneTempest/) | [WeatherConstants.cs](src/MethaneTempest/WeatherConstants.cs) defines event IDs and timing. [Patches](src/MethaneTempest/Patches/) controls storms and pressure. [Rain](src/MethaneTempest/Rain/) contains particles, sound and the shader. |
| [Shared code](src/Shared/) | [World identifiers](src/Shared/TitanWorld.Ids.cs), shelter checks, logging, [shader asset paths](src/Shared/ShaderAssets.cs) and the [surface interface](src/Shared/IRainSurface.cs) that rain uses for splashes and underwater audio. |
| [Tests](Tests/) | [TitanVT.Tests](Tests/TitanVT.Tests/) runs without Stationeers. [TitanVT.GameTests](Tests/TitanVT.GameTests/) checks against the installed game. Both group tests by feature and use [Shared](Tests/Shared/) for repository paths. |
| [Terrain generator](Tools/TerrainGen/) | [Program.cs](Tools/TerrainGen/Program.cs) handles commands. [Generation](Tools/TerrainGen/Generation/) splits the world generator by task. [Terrain](Tools/TerrainGen/Terrain/) handles noise, water and voxel chunks. [Imaging](Tools/TerrainGen/Imaging/) handles textures and PNG files. |
| [Shader builder](Tools/ShaderBuilder/) | The command-line tool stages the two feature shaders and runs the [Unity editor script](Tools/ShaderBuilder/Editor/BuildShaders.cs). |
| [Vanilla package](Tools/VanillaPackage/) | Builds the plugin-free version from [GameData](GameData/) and the overrides in [Vanilla](Vanilla/). |
| [Build settings](build/) | [Stationeers.props](build/Stationeers.props) supplies game references to the plugin and game tests. [DeployMod.targets](build/DeployMod.targets) packages the DLL, mod metadata, [About](About/) and [GameData](GameData/). [BuildCommit.targets](build/BuildCommit.targets) stamps the DLL with the git commit, which the mod writes to `Player.log` with its version at startup. |

Runtime namespaces follow the folders under `src`. For example, a patch in `src/Sea/Patches/` uses `TitanVT.Sea.Patches`. The two features compile into one DLL and each depends only on shared code and external libraries. Keep their integration in `TitanPlugin` so either feature can move into a separate project.

Keep C# and shader lines within 100 characters. The offline test suite checks the limit in
[`.editorconfig`](.editorconfig) across `src`, `Tests` and `Tools`.

## Building the mod
Use the .NET 10 SDK for development. The plugin targets .NET Framework 4.8 for the Mono runtime bundled with Stationeers. Set `StationeersDirectory` in [TitanVeiledTempest.VS.props](TitanVeiledTempest.VS.props) to your Stationeers installation with BepInEx and StationeersLaunchPad.

Build everything without changing your installed mod and run both test suites from the repository root.

```powershell
dotnet build TitanVT.slnx -p:DeployMod=false
dotnet test TitanVT.slnx --no-build
```

To build only the plugin, use `dotnet build src/TitanVeiledTempest.csproj -p:DeployMod=false`. The DLL is written to `src/bin/Debug/net48/` by default.

**Deployment** replaces the local `Documents/My Games/Stationeers/mods/TitanVeiledTempest` folder. Close the game and run `dotnet build TitanVT.slnx` to deploy. The default VS Code **Build & deploy mod** task also rebuilds the shaders and regenerates terrain before deployment, and deploys the [vanilla version](#building-the-vanilla-version) as well. The task deploys a Release build; the plain `dotnet build` command deploys a Debug build with a `.pdb`, unless you add `-c Release`.

### Building the vanilla version
**Titan: Veiled Tempest (Vanilla)** is a second mod that is only data, for players without BepInEx and StationeersLaunchPad. It has the same map with dry sea beds, and no rain drops, storm chain or other plugin features. Its world ID is `TitanVTV`, and every ID, text key and file path of its own differs from the main mod's, so both can be installed at once.

There is no second copy of the data in the repository. The tool copies `GameData`, renames everything and applies the overrides in [`Vanilla`](Vanilla/): its own weather, `About.xml`, texts and world entries. Changes to the terrain or ores reach both versions. Changes to `weather.xml` or `About.xml` have to be made in both places. Texts that mention the seas need an override in `Vanilla/english.xml`.

```powershell
dotnet run -c Release --project Tools/VanillaPackage -- deploy
```

This replaces `Documents/My Games/Stationeers/mods/TitanVeiledTempestVanilla`. Use `build <folder>` instead of `deploy` to write it somewhere else. Building the solution does not deploy this version; the default VS Code task does.

### Rebuilding the sea and rain shaders
The mod embeds [`src/Shared/shaders.bundle`](src/Shared/shaders.bundle). After editing either shader, use the VS Code **Build shaders** task or run

```powershell
dotnet run -c Release --project Tools/ShaderBuilder
```

The tool uses Unity 2022.3.7f1 from the default Unity Hub installation. For a custom location, set `UNITY_EDITOR_PATH` to the full path of `Unity.exe` before starting VS Code or append `-- --unity "C:\path\to\Unity.exe"` to the command. Include the updated `shaders.bundle` with shader source changes.

### Regenerating the terrain
Run the following command to generate the terrain chunks, macro textures, minimap and region maps.

```powershell
dotnet run -c Release --project Tools/TerrainGen -- generate GameData/Worlds/TitanVT 1337
```

TerrainGen also writes previews and inputs for the game's `terraineditor` importer to `Tools/TerrainGen/preview/`. The first run on .NET 10 can change the compressed bytes of `.dat` and `.png` files in Git LFS even when the terrain and texture pixels are identical.

### Running tests separately
Run the offline suite after regenerating terrain. It requires the shipped GameData from Git LFS. It checks the generator, [SeaGrid](src/Sea/Simulation/SeaGrid.cs), the sea file format, terrain, spawn locations and XML references.

```powershell
dotnet test Tests/TitanVT.Tests
```

Run the game suite after a Stationeers update. It checks Harmony targets and arguments, private game fields, sea chemistry, flooding, waves, weather temperatures and the rocket map. It compiles the plugin sources into the test assembly. Rendering and other behavior that requires a running Unity engine still need in-game testing.

```powershell
dotnet test Tests/TitanVT.GameTests
```

## Development note
I built this mod with the help of an AI coding assistant, the same way I use it in my day job as a software engineer. I designed the features, directed and reviewed the work, and test it in game. The assistant helped write the code, including the procedural generator that builds the terrain and sand textures, and helped draft the descriptions. No AI model generated the images, terrain or sounds directly. They come from that generator's code or from the game itself.

## Credits
- [Vivien](https://steamcommunity.com/profiles/76561198187662981/) and [murk](https://steamcommunity.com/id/iammurk) for the original inspiration
- **pardeike** - Creator of [Harmony](https://github.com/pardeike)
- And all the awesome maintainers of [StationeersLaunchPad](https://github.com/StationeersLaunchPad/StationeersLaunchPad)
- **NASA** and **ESA** for actually going to Titan: **Cassini**'s radar mapped the seas, dunes and mountains this map is based on, **Huygens** landed there in 2005, and **Dragonfly** is due to start flying around in 2034. Until then, this will have to do.

---
Enjoy the challenge! Feel free to contribute or provide feedback!
