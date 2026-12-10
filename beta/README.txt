GenerateFollower 1.4.3
======================

Turns your RaceMenu presets (.jslot) into recruitable followers (one ESL plugin per pack), with the exact face that
your RaceMenu shows. Everything happens outside the game, in the "Follower Builder".

First stable version (V1), after the 0.9 to 0.14 betas. Validated in game on several setups (Vortex and MO2, 3BA,
HIMBO, High Poly Head, UBE, BHUNP, Erin race, COTR races). A problem on your side? See sections 4 and 5: your feedback helps.


1. Requirements
---------------
- Windows 10 or 11 (64-bit). Nothing else to install: GenerateFollower.exe is a single program that contains
  everything it needs.
- The Builder opens in its own Windows window (since 1.4.0: neither Microsoft Edge nor WebView2 is needed; the 3D
  preview uses OpenGL, which every graphics card has; Settings, "3D preview": No turns it off, for a small graphics
  card). The old page is still available from Tools, "Open in the old
  interface" (it opens in your browser).
- Language: French, English, Spanish, Russian, Chinese, Japanese or Korean (Settings, Language).
- Skyrim Special Edition / Anniversary Edition, with in game: SKSE, RaceMenu, PapyrusUtil, UIExtensions.
- For UBE presets: UBE (UBE_AllRace.esp). For vanilla races: preferably High Poly Head.
- For Erin presets: the Erin Race mod (ErinRace.esm and its SKSE plugin), also needed in game for those followers.
- For COTR presets (Charmers of the Reach): COTR (COR_AllRace.esp), also needed in game for those followers.
- BHUNP body: also install BHUNP feet and hands (BodySlide: "BHUNP 3BBB Advanced Feet", "BHUNP 3BBB Advanced Hands
  Ver 3"), otherwise a black band shows at the ankles with a BHUNP skin.
- Perks from mods (Adamant, Ordinator…) given to a follower: SkyPatcher in game.
- Optional, only as a fallback: 7-Zip (for a skin archive the program could not read) and ffmpeg (in the PATH, if
  Windows cannot play a voice sample). Normally, neither is needed.


2. Installation
---------------
- Unzip the folder anywhere (avoid "Program Files"), for example D:\Tools\GenerateFollower.
  DON'T RUN GenerateFollower.exe FROM INSIDE THE OPEN ZIP: Windows would run it from a temporary folder and your
  settings, reviews and packs would be lost. Right-click the ZIP > "Extract All…" first.
- Vortex: double-click GenerateFollower.exe.
- Mod Organizer 2: double-click GenerateFollower.exe too (no need to start it from MO2 anymore). In the Builder's
  Settings, choose "MO2" and enter your instance's ModOrganizer.ini file (or its "mods" folder), then restart the
  application: your mods are read directly in the MO2 folder, which is never modified. Starting it from MO2
  (Executables) still works. Started from MO2, if the Builder window closes and it opens in your browser instead: in
  MO2, add msedgewebview2.exe to the blacklist (Settings > Workarounds > Executables Blacklist); if your browser is
  Edge, add msedge.exe too.
- The first start takes one or two minutes (reading the load order and the presets). The Builder opens in its own
  window; closing it stops the application. The language follows Windows (Settings > Language to change it).
  Linux / Steam Deck (Proton), or if the window does not open: run "GenerateFollower.exe app --browser" (the Builder
  opens in your browser).
- The application is portable: it NEVER changes the game folder and only writes in its own folder (settings.json,
  work\, dist\; on the first start it also unpacks its pages and scripts into work\app\). Put it on any drive you like.
  Exception: if its folder is not writable (Program Files), the settings go to %LOCALAPPDATA%\GenerateFollower.


2b. Settings: good to know
--------------------------
- Almost everything is detected on its own: game folder (Steam/GOG), Vortex and its mods, body and head.
- A grey value starting with "auto:" is the detected value: the field is actually EMPTY. Leave it empty to keep it,
  or type your own path to replace it.
- Under each field, "Used" shows the value really used; "Not found" in red = needs fixing.
- Nothing is kept until you click "Save" (or press Enter). Changing the archives or mods folder rebuilds the skin
  catalog right away (a few seconds the first time).
- Archives folder: enter it if your mod manager downloads somewhere else than its standard folder (Vortex:
  Settings > Downloads). Otherwise you won't see skins you downloaded but didn't install.
- MO2: choose MO2 and enter your instance's ModOrganizer.ini file or "mods" folder (portable instance: next to
  ModOrganizer.exe); empty profile = the one selected in MO2. "MO2 mode": keep Automatic (mods read in the MO2 folder;
  started from MO2, Data is enough). After a change, restart the application.
- Game folder: only if the game is not found (copied install…), then restart the application.
- 7-Zip: leave empty (an installed 7-Zip is detected on its own, and only useful as a fallback).


3. How to use (short)
---------------------
1) In game, RaceMenu: load a preset, then "Export Head" with the EXACT name of the preset.
2) In the Builder: "Rescan", open the preset; the verdict says whether it is ready (green), needs fixing (orange) or
   misses a part (red). Follow the advice shown.
3) "Approve" the followers you want, then "Build a pack of approved followers": a ZIP is created in dist\.
4) Install this ZIP with your mod manager like any mod. In game: power "Summon: <pack name>".
   Test on a NEW save or a test save.


3b. Customizing a follower (new in 0.10)
----------------------------------------
On a follower's sheet, everything is optional (without a choice, the follower stays as before):
- Archetype: one click sets combat style, class, outfit, weapons, spells and perks (warrior, archer, assassin, mages…).
- Combat (style and class), Voice (with the available follower dialogue and a "Listen" button), Outfit, Starting
  weapons, Spells, Perks, Advanced settings (level, essential, behavior, height), Marriage, Starting location.
- "Several followers": copy choices or an archetype to every preset shown in the list.
A follower only casts spells from the schools they are good at: also pick a mage class.
New in 0.11: the "Consistency of choices" box flags what will not work (archer without a bow, mage without spells…).
New in 0.11: the Builder window no longer needs Microsoft Edge (WebView2 engine included), and the console window is
replaced by a loading window. Lite version: the Builder in your browser, smaller download.
New in 0.12: Erin race (Erin config and skin for each follower), BHUNP skins, and Erin in BHUNP with the rest of the game
in 3BA (each follower gets the skins of its body). For an Erin, keep "Game skin" or her Erin skin: a realistic skin
doesn't match her anime head.
A pack takes your game's body (3BA, BHUNP…): build your followers on the game where you will use them.
New in 0.13: starting location. Pick in the preset's sheet where the follower waits for you (inn, shop, temple, palace,
town square): they are there from the start of the game, or as soon as you install the pack. Summoning still works.
New in 0.14: Mod Organizer 2 without going through MO2. GenerateFollower reads your mods directly in the MO2 folder
(priorities, enabled mods, overwrite, the profile's plugin order), like the game started from MO2.
New in 1.0: a single program, GenerateFollower.exe, with no Python or tools shipped next to it (75 MB package instead of
400 MB, no more Lite version). Lossless face tint, voices played by Windows (no ffmpeg), skin archives read without
7-Zip. HIMBO skins taken from an archive (BnP male…) are more consistent, genitals (TNG) included.
New in 1.1: physics (SMP) hair is animated on followers, with Faster HDT-SMP (see "Known limitations").
Spells and starting locations from your mods (houses, inns…) in the sheet, and the game's player homes; a spell or a
place from a mod makes that mod required by the pack (the sheet says so). Fixes: hairstyles, eyes and eyebrows copied
for the followers no longer show up twice in RaceMenu; a pack rebuilt on an ongoing playthrough now places its new
followers.
New in 1.1.1: weapons from your mods, and an outfit made of armor pieces from your mods (one piece per slot; the sheet
flags a piece with no model for the follower's race, for example a CBBE armor on a UBE race).
New in 1.2: replace an NPC of the game or of a mod with a preset ("Replace an NPC" tab of the sheet, GF_Remplacements
package); OBody body preset per follower; voices from installed voice packs; life at the starting location; pack
with or without a summon power, and "Remove this power" in the menu; a placed reference for each follower (visible
in xEdit and Are You There, optional); tabbed sheet, "My packs", sheet sharing, "Requirements" window; more
faithful 3D preview of the whole body, outfit and height (tattoos, normal maps, pose); RaceMenu proportions (head
size, chest, legs); Erin race: the chosen eyes are kept; the Builder names the missing plugin of eyes, brows and other
face parts; perks from your mods (Adamant, Ordinator…), given by SkyPatcher.
New in 1.3: the Builder becomes a workshop: one station per topic (Face, Body and skin, Hairstyle, Outfit and weapons,
Combat, Spells and perks, Voice and life, Finish), the preview in the centre framing what you are editing, previous / next
preset without going back to the list (the classic layout stays available); added hairstyle: give the follower a
hairstyle or wig from your mods; sheets of a whole pack to share; notice when a new version is available (can be
turned off); complete RaceMenu proportions and neck seam fix for UBE bodies.
New in 1.4: the Builder in its own window (no Edge or WebView2), 3D preview can be turned off; Spanish, Russian, Chinese,
Japanese and Korean; skin colour, fixed stats, head of another preset; repair of faces damaged by the RaceMenu 0.5
export; OSkin NG skins and FOMOD installers.
New in 1.4.1: COTR races (Charmers of the Reach) and other races whose body comes through their "armor race": body
skin, full-body preview, visible SMP wigs; "COTR-patched" skins (Sapphire…) recognized; Settings, "Clear cache"; head
check at the end of the build (a WARNING line when the game may rebuild a default head, for example a part from a mod
that is no longer installed). Fixes: game frozen at dialogue (expressions of a beard or hairstyle that don't match its
mesh), white face on some COTR followers, bald follower on COTR races, "MorphNames / MorphValues" errors in
Papyrus.0.log, face tint and preview of an old preset with the same name reused, tattoo glow in the preview, Windows
display scaling above 150%.
New in 1.4.2: as long as no follower is approved, a line under the list explains how to build ("Approve", then "Build
a pack of approved followers"); the "Diagnostic report" works again (it failed on app.log), and its "Export…"
button copies the ZIP wherever you want.
New in 1.4.3: fixed the default face in game when the preset keeps a head part whose 3D file doesn't exist (bald Erin
presets: Erin Race's default hair). Rebuild the followers concerned.
Fixed in 1.2.1: frozen face with a "SMP Head" head; readable names with a translated game or translated mods (Chinese, Russian, Japanese…), "Plugin text
encoding" setting as a fallback; clearer fallback window when the WebView2 component is missing (address to copy,
install link); clear message instead of empty folders when a preset has no usable head.

Updating from 0.9.0: unzip the new version over the old one (your settings, approvals and choices are kept), then rebuild
your packs. Since 1.0, the old deps\, offline\, builder\ and papyrus\ folders are no longer used: you can delete them. Uninstall the old pack before installing the new one: copied files moved to a new folder
(meshes\GenerateFollower\, textures\GenerateFollower\). Saves stay valid.


4. What we'd like to know
-------------------------
- Your setup: mod manager (Vortex / MO2), body (3BA, CBBE, BHUNP…), head (HPH, vanilla…), UBE or not.
- Does the Builder start? Are the messages clear?
- In game, for 2 or 3 followers: is the face the same as in RaceMenu? Same face / body color? Hair, eyes, brows
  right? No grey face or purple texture?
- Does a skin chosen in the Builder apply?
- Any crash, error message or odd behavior.


5. Sending feedback
-------------------
- In the Builder: Settings > "Diagnostic report". A GF_Diagnostic_<date>.zip file is created in dist\ (setup, tools,
  presets, latest errors; your Windows user name is hidden). Nothing is sent automatically: you attach it yourself.
- If GenerateFollower stops on an error, it writes crash.txt next to GenerateFollower.exe (otherwise in
  %LOCALAPPDATA%\GenerateFollower): attach it too. If it doesn't open at all, not even the loading window, check your
  antivirus quarantine and, in GenerateFollower.exe's Properties, tick "Unblock" if the box is there (downloaded,
  unsigned file).
- Please add screenshots too: RaceMenu and in game, for the same follower.
- Where to send it: on the mod's Nexus page, "Bugs" tab (problem) or "Posts" tab (opinion). Nexus doesn't allow
  attachments: paste the content of diagnostic.txt (inside the ZIP) into your message, or link to the ZIP (Google
  Drive, Dropbox…). For screenshots, an imgur link or the mod's "Images" tab.


6. Known limitations
--------------------
- The face comes from RaceMenu's "Export Head": a preset without an export can't be built.
- Hair with physics (SMP): with Faster HDT-SMP installed, it moves on the follower. The hairstyle is worn as a wig: the
  one the hair pack's author provides if it is installed (BDOr, KS Wigs, Tullius "SMP Wig" wigs…), otherwise a wig made
  from the hairstyle itself. A helmet hides it. Per-follower choice in the follower sheet, "Advanced settings" section:
  Automatic (animated if Faster HDT-SMP is detected), Animated or Static. Limits: if no physics file (.xml) is found for
  the hairstyle, it stays static; without Faster HDT-SMP, the wig doesn't move.
- Validated in game with 3BA + HIMBO + High Poly Head (+ UBE), with BHUNP and with the Erin race; other bodies (CBBE
  without 3BA, UUNP, vanilla) are detected but untested.
- In one game, normal characters all share the same body (3BA OR BHUNP): only races with their own body (UBE, Erin) can
  have another one.
- COTR races: the COTR head doesn't have the same texture layout as the game's heads. A regular skin goes on the body
  only and the head keeps its COTR textures (a small colour difference at the neck is possible). A "COTR-patched" skin
  (Sapphire's Skin 3BA-Patched CotR…) dresses the head too.
- A head part that RaceMenu doesn't export (often a mod whose mesh doesn't match its expressions) is missing from the
  head: the sheet and the build check say so; pick another part in RaceMenu and redo "Export Head".
- No more console window: a small loading window appears, then the Builder. The startup log is in work\app.log
  (or %LOCALAPPDATA%\GenerateFollower\app.log). The build reports are in French.


7. Important: personal use
--------------------------
A generated follower contains files from other mods (hair, eyes, skins, makeup…) and the work of preset authors.
Keep the generated ZIPs for YOUR game: don't publish them (Nexus, etc.) without those authors' permission.

GenerateFollower is distributed under the GPL-3 license (it uses Mutagen and NiflySharp, both GPL-3): text in
LICENSE.txt, source code in the source\ folder and on https://github.com/858e-byte/GenerateFollower. Components built
into the program and their licenses: LICENCES.md.
