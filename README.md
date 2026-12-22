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

For an added challenge, consider using **Free Lunch's Structure Thermodynamics mod** alongside this world:  
[Steam Workshop - Structure Thermodynamics](https://steamcommunity.com/sharedfiles/filedetails/?id=3336803492)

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
- **Winnipeg Lacus** - a cluster of raised-rim blast pits, each holding a small, deep methane lake.
- **Belet Dune Sea** - long east-west dunes over a flat sand plain.
- **Mithrim Montes** - a ridged mountain chain in the north-west, drained by the **Vid Flumina**: gorges whose lower reaches are drowned by Kraken Mare, flat arms of liquid methane winding into the mountains.
- **Menrva** - the largest crater on Titan, an old basin worn down to a broken rim and a ring of hills, drained by the braided **Elivagar Flumina**.
- **Doom Mons** - a cryovolcano with a summit caldera and frozen flows down its flanks, and beside it **Sotra Patera**, the deepest pit on Titan.
- **Selk** and **Ksa Craters**, the rugged **Xanadu Highlands** and the **Sikun Labyrinthus**, a plateau dissolved into a maze of canyons.

There are six start locations (Mayda Insula, Ligeia Shore, Winnipeg Pits, Selk Crater, Dragonfly Fields, Huygens Rest), plus new named regions, points of interest and deep mining regions.

## Rocket map
From **Titan Orbit**, follow the A, B and C rings to Saturn, or fly via **Enceladus** and **Mimas** to Phoebe and Fornjot. Look for water in the polar plumes of Enceladus and cobalt in the debris from Herschel crater on Mimas.

If you already play on the current Titan terrain, the plugin carries your charted locations and mining sites over from the Mimas rocket map when you load the world. The old "Titian" destination is now Mimas. Rocket addresses, distances and resource yields stay the same.

## Source layout
[`src/TitanVT.cs`](src/TitanVT.cs) starts the plugin and applies the Harmony patches. Each feature keeps its patches in a local `Patches/` folder alongside its code and shader.

- [`src/Sea/`](src/Sea/) contains sea levels, flooding, atmosphere, movement, waves and rendering.
- [`src/MethaneTempest/`](src/MethaneTempest/) contains the storm sequence, atmospheric pressure adjustments, rain and audio.
- [`src/Shared/`](src/Shared/) contains the world ID, shelter check, shader loader and `IRainSurface` interface.
- [`src/Patches/`](src/Patches/) contains the plugin's rocket map save migration.

The mod builds as one DLL. Both features depend on `Shared` and can compile independently of each other. The plugin passes `SeaRainSurface` to `RainEffect.Create` for wave splashes and underwater effects. Calling `RainEffect.Create()` without a surface also works.

## Building the mod

Use the .NET 10 SDK for development. TerrainGen, ShaderBuilder and both test projects run on .NET 10. The mod DLL targets .NET Framework 4.8 (`net48`) for the Mono runtime bundled with Stationeers. Players do not need to install .NET 10.

Set `StationeersDirectory` in `TitanVeiledTempest.VS.props` to your Stationeers installation with BepInEx and StationeersLaunchPad. This command builds the DLL without changing your installed mod.
```
dotnet build TitanVT.sln -p:DeployMod=false
```

To deploy, close the game and run `dotnet build TitanVT.sln`. This replaces the local `Documents/My Games/Stationeers/mods/TitanVeiledTempest` folder with the newly built DLL, mod metadata and game data. The default VS Code **Build & deploy mod** task first rebuilds the sea and rain shaders with Unity and regenerates the terrain, then builds and deploys the mod.

### Rebuilding the sea and rain shaders
Plain `dotnet build` embeds the existing Windows shader bundle from `Tools/ShaderBuilder`. To rebuild both shaders, use the VS Code **Build shaders** task or run
```
dotnet run -c Release --project Tools/ShaderBuilder
```
The tool uses Unity 2022.3.7f1 from the default Unity Hub installation. For a custom location, set `UNITY_EDITOR_PATH` to the full path of `Unity.exe` before starting VS Code or append `-- --unity "C:\path\to\Unity.exe"` to the command. Include the updated `shaders.bundle` with shader source changes.

### Regenerating the terrain
Run the following command to generate the terrain chunks, macro textures, minimap and region maps.
```
dotnet run -c Release --project Tools/TerrainGen -- generate GameData/Worlds/TitanVT 1337
```
TerrainGen also writes previews and the inputs for the game's own importer (console command `terraineditor`) to `Tools/TerrainGen/preview/`.

The first run on .NET 10 can change the compressed bytes of `.dat` and `.png` files in Git LFS even when the terrain and texture pixels are identical.

### Tests
Regression tests, no game install needed (the shipped GameData must be pulled from Git LFS):
```
dotnet test Tests/TitanVT.Tests
```
They cover the terrain generator (chunk format, methane fill, noise, PNG), the mod's sea geometry ([`src/Sea/SeaGrid.cs`](src/Sea/SeaGrid.cs), the part of the sea code with no game types), the sea data file as the generator writes it and the mod reads it, and the shipped world: chunks intact, sea data matching the terrain, start locations dry and in the play area, and GameData cross references. After regenerating the terrain, run them before shipping.

A second set runs against the installed game (the `StationeersDirectory` in `TitanVeiledTempest.VS.props`), with the mod's sources compiled into it; run it after every game update:
```
dotnet test Tests/TitanVT.GameTests
```
It checks that every Harmony patch still finds its method and that its arguments bind, that the private fields the mod reads by name still exist, and the sea against the game's own chemistry: the sea stays liquid at the surface pressures it sees, sea cells hold their cover gas at the planet's pressure, drain pipes read the sea pressure without boiling, and the night air stays above methane's condensation point. Every weather event in `weather.xml` is run over a full day against the game's phase curves: none may freeze the methane or liquefy the nitrogen, dry ones must not rain methane, and the Methane Tempest must. Unity itself is not running, so game code that needs the engine is not covered.

The game tests also load the rocket map with the game's XML types and check its routes, deposits, icons and save compatibility against the installed Saturn system.

## Development note
I built this mod with the help of an AI coding assistant, the same way I use it in my day job as a software engineer. I designed the features, directed and reviewed the work, and test it in game. The assistant helped write the code, including the procedural generator that builds the terrain and sand textures, and helped draft the descriptions. No AI model generated the images, terrain or sounds directly. They come from that generator's code or from the game itself.

## Credits
- [Vivien](https://steamcommunity.com/profiles/76561198187662981/) and [murk](https://steamcommunity.com/id/iammurk) for the original inspiration
- **pardeike** - Creator of [Harmony](https://github.com/pardeike)
- And all the awesome maintainers of [StationeersLaunchPad](https://github.com/StationeersLaunchPad/StationeersLaunchPad)

---
Enjoy the challenge! Feel free to contribute or provide feedback!


