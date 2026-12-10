# GenerateFollower

Turns Skyrim Special Edition RaceMenu presets (`.jslot`) into recruitable, standalone followers, with the exact face
RaceMenu shows (its *Export Head*). A Windows application, the **Follower Builder**, checks every preset (a bit like
the Creation Kit would), previews the head and body in 3D, lets you pick a skin per follower (UBE, CBBE/3BA, BHUNP,
HIMBO) and builds an ESL follower pack to install with Vortex or Mod Organizer 2.

Status: **1.4.3** (1.4.3: bald Erin presets get their own face in game instead of a generic one (a head part whose 3D
file exists nowhere is kept without a model); 1.4.2: a hint under the list on how to approve and build, and the diagnostic report works again;
1.4.1: COTR races (Charmers of the Reach) and other races whose body comes through their armor race,
COTR-patched skins, head check at the end of the build, "Clear cache"; fixes for a freeze at dialogue (expression files
that don't match their mesh), white face and bald COTR followers, empty script property errors in Papyrus.0.log;
1.4.0: the Builder opens in its own native Windows window, without Microsoft Edge or WebView2, with
its own OpenGL 3D preview (it can be turned off); Spanish, Russian, Chinese, Japanese and Korean; skin colour; fixed
stats; head of another preset (experimental); repair of faces damaged by the RaceMenu 0.5 export; OSkin NG and FOMOD
skin archives; optional neck shine blend; 1.3.0: the workshop (one station at a time), added hairstyle, sheets of
several followers, new version notice. Full history: `beta/CHANGELOG.txt`. Earlier: 1.1.1: weapons from the player's own mods and an outfit made of armor pieces from their mods (base
items only, one piece per slot, warning when a piece has no model for the follower's race); 1.1.0: physics (SMP) hair animated on followers with Faster HDT-SMP, worn as a wig (the hair author's
wig when it is the same hairstyle, otherwise one made from the hairstyle itself); spells and starting locations from the player's
own mods (spell tomes, interior cells with a door to the outside), plus the game's player homes; fixes: hair, eyes and
eyebrows copied for the followers no longer show up in RaceMenu for the player, and a rebuilt pack places its new followers
on an ongoing playthrough (the pack quest gets a new identity when its content changes); 1.0.0, V1, first stable version: a single program, `GenerateFollower.exe`, with nothing else to install: no more Python,
PyNifly, 7-Zip, texconv or bundled WebView2 engine, everything they did is now done in C#; one download instead of two,
the Builder opens in its own window with the WebView2 engine already in Windows, or in the default browser; lossless face
tint; voices played by Windows; skin archives read without 7-Zip; nothing written outside the program's folder; HIMBO
skins from an archive use the normal and specular maps of the same option, the race's face normal map, and are applied to
the genitals (TNG) too; 0.14.0: Mod Organizer 2 without going through MO2; 0.13.0: starting location; 0.12.0: Erin race
support, BHUNP skins). Download: [Releases](https://github.com/858e-byte/GenerateFollower/releases) or
[Nexus Mods](https://www.nexusmods.com/skyrimspecialedition/mods/196050). Earlier versions (betas): tags `0.9.0` to `0.14.0` (tag `0.15.0` = the code of 1.0.0 before it was renamed);
the code of 0.9.0 is also kept in the `archive/0.9.0` branch.
For players, see `beta/README.txt` (English) or `beta/LISEZMOI.txt` (French).

## How it works

- `src/` - C# (.NET 10) application using [Mutagen](https://github.com/Mutagen-Modding/Mutagen) to read the load order
  and write the follower plugins, [NiflySharp](https://github.com/ousnius/NiflySharp) for the `.nif` meshes,
  BCnEncoder.Net for the `.dds` textures, SharpCompress for skin archives and Vortice.XAudio2 for the voice samples.
  Entry point `Program.cs`; with no argument it shows a loading window, then the Follower Builder in its native
  window (`Native/`: WinForms, `HeadView.cs` = OpenGL preview), which talks to the local API of `Builder.cs` (localhost
  only). The former web page is still served and can be opened in WebView2 or the default browser (`app --page`,
  `AppWindow.cs`). The Builder pages, the compiled Papyrus scripts and `config.json` are built into the exe and unpacked
  once next to it, in `work/app/<version>/` (`AppResources.cs`).
- `builder/` - the former Follower Builder page (HTML/JS, three.js for the 3D preview) and the translations used by both
  interfaces (`i18n/*.json`).
- `papyrus/` - in-game scripts (summon power, menu, overlays) and their compiled `.pex`.
- `beta/` - packaging script, icon script, privacy check, player guides and changelog.

Up to 0.14 the application also shipped Python scripts (`offline/`) and third-party tools (`deps/`); they are no longer
used and were removed from this repository in 1.0.0 (they remain in the earlier tags).

## License

GPL-3 (see [LICENSE.txt](LICENSE.txt)), because GenerateFollower uses Mutagen and NiflySharp, which are GPL-3.
Third-party components and their licenses: [LICENCES.md](LICENCES.md).

Modified versions must be clearly marked as modified and must not be presented as the original GenerateFollower.
Followers generated with the application contain assets from other mods and preset authors: they are not covered by
this license and are meant for personal use.
