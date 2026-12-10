using System.Drawing;
using System.Text;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Noggog;

namespace GenerateFollower;

/// <summary>Construit GenerateFollower.esp (ESL) + FaceGen + body morphs + scripts, à partir de presets.csv et des têtes exportées.</summary>
public static class FollowerBuilder
{
    static readonly FormKey PlayerNpc = new(ModKey.FromFileName("Skyrim.esm"), 0x000007);

    /// <param name="offline">têtes générées hors jeu (offline\) au lieu de l'export RaceMenu</param>
    /// <param name="only">ne construire que ces ids (lot de test), null = tous les inclus</param>
    /// <param name="zipName">nom du ZIP produit dans dist\</param>
    /// <param name="diag">ajoute la page de variantes de diagnostic (voir Diagnostics)</param>
    /// <param name="fromExport">FaceGen = export RaceMenu du preset (formes renommées) quand il existe</param>
    /// <param name="pluginName">plugin produit : GF_&lt;Nom&gt;.esp pour un follower seul, GF_&lt;Pack&gt;.esp pour un pack
    /// (voir PluginFor) ; null = config.pluginName</param>
    /// <param name="title">nom affiché du pouvoir d'invocation (« Invoquer : … »)</param>
    public static void Run(Context ctx, bool offline = false, HashSet<string>? only = null, string zipName = "GenerateFollower", bool diag = false, bool fromExport = false,
        string? pluginName = null, string? title = null, bool summonPower = true, bool? placedRefs = null)
    {
        // références placées : réglage du Builder, sauf choix imposé (« Reconstruire » garde celui du pack)
        var homeRefs = placedRefs ?? ctx.Settings.UsePlacedRefs;
        var cfg = ctx.Config;
        var rows = PresetTable.Read(ctx.CsvPath).Where(r => only == null ? r.Inclure : only.Contains(r.Id)).ToList();
        if (rows.Count == 0) throw new GfException("Aucun preset à construire (inclure=oui dans presets.csv, ou ids de --only).");
        if (offline) ctx.HeadsOverride = OfflineHeads.Generate(ctx, rows);

        // Enregistrements vanilla communs, résolus par EditorID
        var cls = ctx.Need<IClassGetter>(cfg.FollowerClass, "followerClass");
        var outfit = ctx.Find<IOutfitGetter>(cfg.DefaultOutfit);
        var packages = cfg.DefaultPackages.Select(p => ctx.Need<IPackageGetter>(p, "defaultPackages")).ToList();
        var potential = ctx.Need<IFactionGetter>("PotentialFollowerFaction", "faction follower");
        var current = ctx.Need<IFactionGetter>("CurrentFollowerFaction", "faction follower");
        var voiceEquip = ctx.Need<IEquipTypeGetter>("Voice","type d'équipement du pouvoir");

        var plugin = pluginName ?? cfg.PluginName;
        var mod = new SkyrimMod(ModKey.FromFileName(plugin), SkyrimRelease.SkyrimSE);
        mod.ModHeader.Flags |= SkyrimModHeader.HeaderFlag.Small;
        mod.ModHeader.Author = "GenerateFollower";
        mod.ModHeader.Description = "Followers générés depuis les presets RaceMenu.";
        var formIds = new StableFormIds(ctx, mod);

        var pex = Packaging.CompilePapyrus(ctx);
        var modDir = Packaging.CleanModDir(ctx, zipName);
        var geomDir = Context.Dir(Path.Combine(modDir, "meshes", "actors", "character", "FaceGenData", "FaceGeom", plugin));
        var tintDir = Context.Dir(Path.Combine(modDir, "textures", "actors", "character", "FaceGenData", "FaceTint", plugin));
        // Forme du corps : plus de BodyGen (choix de l'utilisateur, 18/10) : OBody, avec ses presets « zero sliders »,
        // décide pour chaque follower. Les morphs du jslot (Jslot.BodyMorphs) ne sont plus écrits.

        var built = new List<(PresetRow Row, Npc Npc)>();
        // Lieux de départ choisis dans le Builder (Options.PlaceFor) : placés par GF_MainQuest.PlaceAll
        var placed = new List<(Npc Npc, Options.PlaceChoice Place)>();
        var report = new StringBuilder();
        var standalone = cfg.Standalone ? new Standalone(ctx, mod) : null;
        var wigs = new List<(string Id, SmpHair.Wig Wig)>();
        // bilan des cheveux SMP (rapport) : perruques d'auteur, fabriquées, followers restés rigides (avec la raison)
        int smpAuthor = 0, smpMade = 0, addedHairs = 0;
        var smpRigid = new List<string>();
        static bool pinnedBones(byte[] nif) => nif.AsSpan().IndexOf("hdtSSEPhysics_AutoRename"u8) >= 0;
        // Textures d'exports RaceMenu absentes chez l'utilisateur (preset fait avec une autre version d'un mod),
        // remplacées par leur équivalent installé : { "ancien chemin": "nouveau chemin" }, chemins depuis Data
        var remapPath = Path.Combine(ctx.WorkDir, "texture_remap.json");
        var remap = File.Exists(remapPath)
            ? new Dictionary<string, string>(System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(remapPath))!, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var slots = new Dictionary<string, Jslot>();
        foreach (var row in rows)
            try { slots[row.Id] = Jslot.Load(ctx.PresetPath(row.Preset)); }
            catch (Exception e) when (e is IOException or System.Text.Json.JsonException) { report.AppendLine(L.T("ERREUR  {0}  {1}  {2}", row.Id, row.Preset, e.Message)); }
        var overlays = new Overlays(ctx);
        overlays.Prefetch(slots.Values);
        // Skins choisis dans le Builder (work\skins_choice.json)
        var skinChoices = Skins.LoadChoices(ctx);
        var skins = rows.Any(r => skinChoices.ContainsKey(r.Id)) ? Skins.Load(ctx) : null;
        // Style de combat et classe choisis dans le Builder (work\combat_choice.json) ; sans choix, PNJ inchangé
        var combatChoices = Combat.LoadChoices(ctx);
        // Voix choisie dans le Builder (work\voice_choice.json) ; sans choix, voix de presets.csv
        var voiceChoices = Voices.LoadChoices(ctx);
        // Options (tenue, sorts, atouts, niveau…) choisies dans le Builder (work\options_choice.json)
        var optionChoices = Options.LoadAll(ctx);
        int skippedNoHead = 0;
        foreach (var row in rows.Where(r => slots.ContainsKey(r.Id)))
        {
            var j = slots[row.Id];
            var nif = ctx.HeadPath(row.ExportName + ".nif");
            var dds = ctx.HeadPath(row.ExportName + ".dds");
            // --from-export : formes de l'export, pour que l'enregistrement ait les mêmes headparts
            HashSet<string>? exportShapes = null;
            var ficheJson = Path.Combine(ctx.WorkDir, "headparts", row.Id + ".json");
            if (fromExport && File.Exists(ficheJson) && System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(ficheJson))?["import"]?.GetValue<string>() is { } exp && File.Exists(exp))
                exportShapes = NifPatcher.ReadStrings(File.ReadAllBytes(exp));
            // tête : FaceGen = export RaceMenu (--from-export), sinon la tête générée (.nif, seulement avec GF_MOTEUR=python :
            // le moteur C# n'en écrit plus, le jeu la rejetait de toute façon) ; teinte dans les deux cas
            // moteur C# : une ancienne tête générée par le moteur Python (heads_offline\GF_<id>.nif, versions 0.x) ne compte pas :
            // le jeu la rejette (tête par défaut) ; sans export, le preset est ignoré avec la raison (13/11)
            bool hasHead = (exportShapes != null || (Context.PythonEngine && File.Exists(nif))) && File.Exists(dds);
            if (!hasHead && cfg.SkipWithoutHead)
            {
                // cause précise et quoi faire, dans la langue de l'interface (signalement d'un joueur, 13/11 : le message en
                // français « tête non exportée » ne disait ni ce qui manquait ni comment le corriger)
                report.AppendLine(L.T("IGNORÉ  {0}  {1}  {2}", row.Id, row.Preset, MissingHeadReason(ctx, row, fromExport, ficheJson, dds)));
                skippedNoHead++;
                continue;
            }
            Npc npc;
            try { npc = BuildNpc(ctx, mod, row, j, cls, outfit, packages, potential, current, standalone, exportShapes, report); }
            catch (GfException e) { report.AppendLine(L.T("ERREUR  {0}  {1}  {2}", row.Id, row.Preset, e.Message)); continue; }
            if (combatChoices.TryGetValue(row.Id, out var combat)) Combat.Apply(ctx, mod, npc, row, combat, report);
            Voices.Apply(ctx, npc, row, voiceChoices.GetValueOrDefault(row.Id), report);
            foreach (var (level, text) in Options.Coherence(ctx, row))
                report.AppendLine(level == "attention" ? L.T("ATTENTION {0}  {1}", row.Id, text) : L.T("INFO    {0}  {1}", row.Id, text));
            if (optionChoices[row.Id] is System.Text.Json.Nodes.JsonObject opts)
            {
                Options.Apply(ctx, mod, npc, row, opts, report);
                if (Options.PlaceFor(ctx, row, opts, report) is { } place) placed.Add((npc, place));
            }

            var fid = npc.FormKey.ID.ToString("X8");
            // cheveux SMP portés en perruque (SmpHair, réglage GF_PERRUQUE_SMP) : trouvée sur l'export, ajoutée après le skin
            SmpHair.Wig? wig = null;
            if (hasHead)
            {
                // Avec le préfixe "textures\", comme les FaceGen exportés par le CK
                var tintPath = $@"textures\Actors\Character\FaceGenData\FaceTint\{plugin}\{fid}.dds";
                var fiche = Path.Combine(ctx.WorkDir, "headparts", row.Id + ".json");
                if (fromExport && File.Exists(fiche) && System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(fiche))?["import"] != null)
                {
                    // --from-export : l'export RaceMenu tel quel (méthode des tutoriels), modifié en binaire seulement :
                    // noms des formes -> nos EditorID, chemin de teinte. Jamais réenregistré par PyNifly : le jeu
                    // rejette un FaceGen dont le skin a été réécrit (tests 9 et 10).
                    var fj = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(fiche))!;
                    var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var h in fj["headParts"]!.AsArray())
                        map.TryAdd(h!["srcEdid"]?.GetValue<string>() ?? h["edid"]!.GetValue<string>(), h["edid"]!.GetValue<string>());
                    // headparts pris à l'export par MatchExport (absents de la fiche) et recréés chez nous : la forme doit
                    // porter le nom de notre copie, sinon le jeu rejette la tête (nyridieRd ube, test GF_Skins_Diag :
                    // cils 00UBE_LashiviousLashes6 de l'export laissés sous ce nom, PNJ avec GF_00UBE_LashiviousLashes6)
                    // (pièces annexes comprises : base des yeux Erin copiée avec les yeux)
                    foreach (var link in npc.HeadParts)
                        if (mod.HeadParts.FirstOrDefault(h => h.FormKey == link.FormKey) is { } mine)
                            foreach (var h in mod.HeadParts.Where(x => x.FormKey == mine.FormKey || mine.ExtraParts.Any(e => e.FormKey == x.FormKey)))
                                if (h.EditorID is { } ours && ours.StartsWith(Standalone.Prefix))
                                    map.TryAdd(ours[Standalone.Prefix.Length..], ours);
                    // Un nom GF_ de la fiche sans copie dans notre plugin garde son nom d'origine : pièce annexe d'un headpart
                    // d'un plugin autorisé, gardé tel quel avec ses annexes (ombre des yeux 00DZB_EyeFemaleShadow de
                    // COR-faceparts_eye.esp sous les yeux de COR_AllRace.esp). Renommée, la forme ne correspondait à aucune
                    // pièce du PNJ et le jeu refaisait une tête par défaut, visage blanc (cotr-female1, 08/12).
                    var ourNames = new HashSet<string>(mod.HeadParts.Select(h => h.EditorID ?? ""), StringComparer.OrdinalIgnoreCase);
                    foreach (var k in map.Where(m => m.Value.StartsWith(Standalone.Prefix) && !ourNames.Contains(m.Value)).Select(m => m.Key).ToList())
                    {
                        report.AppendLine(L.T("EXPORT  {0}  forme {1} gardée sous son nom (pièce non copiée : {2} n'existe pas dans le plugin)", row.Id, k, map[k]));
                        map.Remove(k);
                    }
                    // Cheveux SMP : os de physique redirigés vers la tête (cheveux rigides). Renommer ces os à leur nom
                    // d'origine pour que HDT-SMP recrée la physique sur le PNJ n'a rien changé (test 11, Luna et Anna).
                    // export abîmé (RaceMenu 0.5 b7) : textures du visage sur le gloss et les yeux humides, remises d'origine
                    var exportBytes = ExportRepair.Repair(ctx, File.ReadAllBytes(fj["import"]!.GetValue<string>()), out var repairedShapes);
                    if (repairedShapes.Count > 0)
                        report.AppendLine(L.T("EXPORT  {0}  export abîmé réparé : la texture du visage était aussi sur {1}", row.Id, string.Join(", ", repairedShapes)));
                    // os de physique des cheveux (ceux du visage de SMP Head sont seulement ramenés sur la tête, plus bas)
                    // coiffure ajoutée (option « coiffure » de la fiche) : portée en perruque ; elle remplace la coiffure de
                    // l'export, qui est alors cachée dans le FaceGen comme pour une perruque SMP
                    var hairOpts = optionChoices[row.Id] as System.Text.Json.Nodes.JsonObject;
                    if (hairOpts?[Options.HairOption] != null)
                    {
                        if (standalone == null) report.AppendLine(L.T("ATTENTION {0}  coiffure ajoutée ignorée (followers non autonomes)", row.Id));
                        else if (Options.ChosenHair(ctx, row, hairOpts) is not { } hairChoice)
                            report.AppendLine(L.T("ATTENTION {0}  coiffure ajoutée introuvable dans les mods actifs : follower construit sans elle", row.Id));
                        else
                        {
                            wig = SmpHair.FromChoice(ctx, row, hairChoice, SmpHair.ExportHairShapes(ctx, mod, npc, map, exportBytes), report,
                                $@"{Standalone.SubFolder}\Perruques\{plugin}\{fid}.nif");
                            if (wig?.Fab != null)
                                try { report.AppendLine(L.T("COIFFURE {0}  écrite : {1}", row.Id, SmpHair.BuildWig(wig, Path.Combine(modDir, "meshes", wig.Model)))); }
                                catch (GfException e) { report.AppendLine(L.T("ATTENTION {0}  coiffure ajoutée non fabriquée ({1}) : follower construit sans elle", row.Id, e.Message)); wig = null; }
                            if (wig != null) addedHairs++;
                        }
                    }
                    bool smpHair = wig == null && pinnedBones(exportBytes) && SmpHair.HasHairPhysics(exportBytes);
                    if (smpHair && (standalone == null || !SmpHair.Enabled(ctx, optionChoices[row.Id] as System.Text.Json.Nodes.JsonObject)))
                        smpRigid.Add($"{row.Nom} ({(standalone == null ? L.T("followers non autonomes") : SmpHair.Choice(optionChoices[row.Id] as System.Text.Json.Nodes.JsonObject) == false ? L.T("choix « Rigides »") : L.T("Faster HDT-SMP non détecté"))})");
                    else if (smpHair)
                    {
                        wig = SmpHair.Find(ctx, row.Id, fj, exportBytes, report, $@"{Standalone.SubFolder}\Perruques\{plugin}\{fid}.nif");
                        // perruque fabriquée (pas de perruque d'auteur pour cette coiffure) : écrite dans le mod
                        if (wig?.Fab != null)
                            try { report.AppendLine(L.T("PERRUQUE {0}  écrite : {1}", row.Id, SmpHair.BuildWig(wig, Path.Combine(modDir, "meshes", wig.Model)))); }
                            catch (GfException e) { report.AppendLine(L.T("ATTENTION {0}  perruque non fabriquée ({1}) : cheveux rigides", row.Id, e.Message)); wig = null; }
                        if (wig == null) smpRigid.Add($"{row.Nom} ({L.T("pas de .xml de physique ou perruque impossible")})");
                        else if (wig.Fab != null) smpMade++;
                        else smpAuthor++;
                    }
                    // note dans le rapport : tête exportée avec SMP Head (le joueur l'installe ou le retire et ne sait plus)
                    if (SmpHair.FacePhysics(exportBytes) is > 0 and var smpFace)
                        report.AppendLine(ctx.Bodies.SmpFor(row.Race) == false
                            ? L.T("TÊTE    {0}  exportée avec SMP Head ({1} os du visage), qui n'est plus installé : ce follower n'en a pas besoin", row.Id, smpFace)
                            : L.T("TÊTE    {0}  exportée avec SMP Head ({1} os du visage)", row.Id, smpFace));
                    var bytes = NifPatcher.PinPhysicsBones(exportBytes, out var pinned, out var approx);
                    // perruque : la coiffure du FaceGen est cachée (drapeau en place), les os restent ramenés sur la tête
                    if (wig != null)
                    {
                        bytes = SmpHair.HideShapes(bytes, wig.FaceShapes, out var hid);
                        if (hid != wig.FaceShapes.Count) report.AppendLine(L.T("ATTENTION {0}  perruque : {1} formes cachées sur {2}", row.Id, hid, wig.FaceShapes.Count));
                        // la coiffure cachée sort aussi de la fiche du PNJ : quand la tête est reconstruite depuis la
                        // fiche (ou que le drapeau « caché » est ignoré), elle réapparaissait sous la perruque, rigide
                        // (signalement d'un joueur, 02/11 : « deux couches de cheveux », réglé en la supprimant dans SSEEdit)
                        var hiddenEdids = new HashSet<string>(wig.FaceShapes.Select(s => map.TryGetValue(s, out var n) ? n : s), StringComparer.OrdinalIgnoreCase);
                        hiddenEdids.UnionWith(wig.FaceShapes);
                        // Jamais de fiche SANS coiffure : le jeu y mettrait la coiffure par défaut de la race, absente du
                        // FaceGen, et rejetterait la tête (reconstruite, yeux hors des orbites : Yueying, DarkElfRace, test du
                        // 03/11 ; les races UBE, sans coiffure par défaut, passaient). Donc, par headpart de la fiche (formes =
                        // la sienne s'il a un modèle + celles de ses pièces annexes), si une forme est cachée :
                        //  - sa propre forme visible : laissé tel quel (rapport) ;
                        //  - sinon : remplacé par une copie propre au PNJ, sans modèle si le sien est caché, sans les pièces
                        //    annexes cachées (lignes de cheveux visibles gardées). Le type (Hair) reste.
                        IHeadPartGetter? part(FormKey key) => mod.HeadParts.FirstOrDefault(h => h.FormKey == key)
                            ?? (ctx.Cache.TryResolve<IHeadPartGetter>(key, out var hp) ? hp : null);
                        List<string> shapesOf(IHeadPartGetter h, int depth = 0) =>
                            (h.Model?.File != null && h.EditorID != null ? [h.EditorID] : new List<string>())
                                .Concat(depth > 4 ? [] : h.ExtraParts.Select(x => part(x.FormKey)).OfType<IHeadPartGetter>().SelectMany(x => shapesOf(x, depth + 1)))
                                .ToList();
                        var trimmedParts = new List<string>();
                        for (int i = npc.HeadParts.Count - 1; i >= 0; i--)
                        {
                            var hp = part(npc.HeadParts[i].FormKey);
                            if (hp?.EditorID is not { } edid) continue;
                            var shapes = shapesOf(hp);
                            if (!shapes.Any(hiddenEdids.Contains)) continue;
                            bool ownShape = hp.Model?.File != null;
                            if (ownShape && !hiddenEdids.Contains(edid))
                            {
                                report.AppendLine(L.T("ATTENTION {0}  perruque : {1} gardé dans la fiche (sa forme est visible, pièces annexes en partie cachées)", row.Id, edid));
                                continue;
                            }
                            var copy = mod.HeadParts.DuplicateInAsNewRecord(hp, $"{edid}_Perruque_{fid}");
                            copy.Flags &= ~HeadPart.Flag.Playable;
                            if (ownShape) { copy.Model = null; copy.Parts.Clear(); }   // sa forme est cachée dans le FaceGen
                            var kept = hp.ExtraParts.Where(x => part(x.FormKey) is not { } e || !shapesOf(e).All(hiddenEdids.Contains)).Select(x => x.FormKey).ToList();
                            copy.ExtraParts.Clear();
                            foreach (var k in kept) copy.ExtraParts.Add(new FormLink<IHeadPartGetter>(k));
                            npc.HeadParts[i] = copy.ToLink();
                            trimmedParts.Add($"{edid} -> {copy.EditorID} ({(ownShape ? "sans modèle, " : "")}{kept.Count} pièces annexes gardées sur {hp.ExtraParts.Count})");
                        }
                        if (trimmedParts.Count > 0) report.AppendLine(L.T("PERRUQUE {0}  coiffure de la fiche vidée de ses formes cachées : {1}", row.Id, string.Join(", ", trimmedParts)));
                    }
                    // Pièces annexes absentes de l'export : le jeu rejette une tête à laquelle manque la forme d'une pièce
                    // du PNJ. MatchExport règle les pièces de la fiche (cils de l'export…), pas leurs pièces annexes : une
                    // coiffure dont le mod a gagné une pièce après l'export (VirtualHead de VirtualHairCollision) la gardait,
                    // et la tête était refusée (Yuriko #2, export de 2024, GF_Sommets_Test, 15/11). Ces pièces sont retirées
                    // de la fiche (copie propre au PNJ) : le follower a exactement les formes de son export.
                    {
                        var exportNames = NifPatcher.ReadStrings(exportBytes);
                        var present = new HashSet<string>(exportNames, StringComparer.OrdinalIgnoreCase);
                        foreach (var s in exportNames) if (map.TryGetValue(s, out var n)) present.Add(n);
                        IHeadPartGetter? anyPart(FormKey key) => mod.HeadParts.FirstOrDefault(h => h.FormKey == key)
                            ?? (ctx.Cache.TryResolve<IHeadPartGetter>(key, out var hp) ? hp : null);
                        bool hasShape(IHeadPartGetter h) => h.Model?.File is { } f && !string.IsNullOrEmpty(f.ToString());
                        bool inExport(IHeadPartGetter h) => h.EditorID is { } e && (present.Contains(e)
                            || e.StartsWith(Standalone.Prefix) && present.Contains(e[Standalone.Prefix.Length..]));
                        // une pièce annexe est complète si sa forme (quand elle en a une) et celles de ses propres annexes sont là
                        bool complete(IHeadPartGetter h, int depth = 0) => (!hasShape(h) || inExport(h))
                            && (depth > 4 || h.ExtraParts.All(x => anyPart(x.FormKey) is not { } e || complete(e, depth + 1)));
                        var dropped = new List<string>();
                        for (int i = 0; i < npc.HeadParts.Count; i++)
                        {
                            if (anyPart(npc.HeadParts[i].FormKey) is not { EditorID: { } edid } hp || hp.ExtraParts.Count == 0) continue;
                            // la pièce elle-même absente de l'export : déjà signalée par MatchExport, pas touchée ici
                            if (hasShape(hp) && !inExport(hp)) continue;
                            var missing = hp.ExtraParts.Select(x => anyPart(x.FormKey)).OfType<IHeadPartGetter>().Where(e => !complete(e)).ToList();
                            if (missing.Count == 0) continue;
                            // copie déjà propre à ce PNJ (coiffure vidée pour la perruque : …_Perruque_<fid>) : modifiée sur place
                            var copy = edid.EndsWith("_" + fid) && mod.HeadParts.FirstOrDefault(h => h.FormKey == hp.FormKey) is { } own ? own
                                : mod.HeadParts.DuplicateInAsNewRecord(hp, $"{edid}_Export_{fid}");
                            copy.Flags &= ~HeadPart.Flag.Playable;
                            var gone = missing.Select(e => e.FormKey).ToHashSet();
                            var keep = hp.ExtraParts.Where(x => !gone.Contains(x.FormKey)).Select(x => x.FormKey).ToList();
                            copy.ExtraParts.Clear();
                            foreach (var k in keep) copy.ExtraParts.Add(new FormLink<IHeadPartGetter>(k));
                            npc.HeadParts[i] = copy.ToLink();
                            dropped.Add($"{edid} : {string.Join(", ", missing.Select(e => e.EditorID))}");
                        }
                        if (dropped.Count > 0)
                            report.AppendLine($"EXPORT  {row.Id}  " + L.T("pièces annexes absentes de l'export retirées (sinon le jeu refuse la tête ; refais « Export Head » pour les garder) : {0}", string.Join(" ; ", dropped)));
                    }
                    bytes = NifPatcher.PatchStrings(bytes, s => map.TryGetValue(s, out var n) ? n : null, out var renamed);
                    var remapped = new List<string>();
                    bytes = NifPatcher.PatchTintPath(bytes, tintPath, out var tints, t =>
                    {
                        // clés de texture_remap.json avec ou sans « textures\ » (réparations ajoutées par le Builder : sans)
                        var bare = t.StartsWith(@"textures\", StringComparison.OrdinalIgnoreCase) ? t[9..] : t;
                        if (!remap.TryGetValue(t, out var n) && !remap.TryGetValue(bare, out n) && !remap.TryGetValue(@"textures\" + bare, out n)) return null;
                        remapped.Add(n);
                        standalone?.Files.Add(n);
                        return n;
                    });
                    if (remapped.Count > 0) report.AppendLine(L.T("TEXTURE {0}  {1} chemins remplacés (texture_remap.json)", row.Id, remapped.Count));
                    File.WriteAllBytes(Path.Combine(geomDir, fid + ".nif"), bytes);
                    // tête d'un autre preset (option « teteDonneur ») : forme du visage du follower écrite sur place dans
                    // l'export du donneur (garde-fou avec les curseurs du donneur, bord du cou gardé)
                    if (Options.ChosenDonor(ctx, row.Id) is not null && HeadWrite.DonorRow(ctx, row) is { } faceDonor)
                        try
                        {
                            var faceLog = HeadWrite.Run(ctx, Path.Combine(geomDir, fid + ".nif"), row.Id, row.Id, faceDonor.Id, keepCopy: false);
                            report.Append(faceLog);
                            if (!HeadWrite.FaceWritten(faceLog))
                                report.AppendLine(L.T("ATTENTION {0}  son visage n'a pas pu être écrit sur la tête de {1} : en jeu, le follower aura le visage de {1}. Choisis un autre donneur.", row.Id, faceDonor.Nom));
                        }
                        catch (GfException e) { report.AppendLine(L.T("ATTENTION {0}  visage non écrit ({1}) : visage de {2}", row.Id, e.Message, faceDonor.Nom)); }
                    report.AppendLine(L.T("EXPORT  {0}  FaceGen = export RaceMenu, {1} chaînes renommées, teinte {2}", row.Id, renamed, tints > 0 ? "OK" : L.T("NON TROUVÉE")) +
                        (pinned > 0 ? L.T(", {0} os de physique -> tête", pinned) + (approx > 0 ? L.T(" ({0} formes sans la tête : liaison d'une autre forme)", approx) : "") : ""));
                }
                else
                {
                    var patched = NifPatcher.PatchTintPath(File.ReadAllBytes(nif), tintPath, out var n);
                    if (n == 0) report.AppendLine(L.T("ATTENTION {0}  chemin de teint non trouvé dans le NIF", row.Id));
                    File.WriteAllBytes(Path.Combine(geomDir, fid + ".nif"), patched);
                }
                // race Erin : couleur de peau du preset retirée de la teinte (tête anime grisée chez Ruby, 21/10)
                var tintSrc = dds;
                if (Erin.IsRace(row.Race) && j.SkinTone is { } tone && (tone & 0xFFFFFF) != 0xFFFFFF)
                {
                    tintSrc = Erin.NeutralTint(ctx, dds, tone) ?? dds;
                    report.AppendLine(L.T("ERIN    {0}  {1}", row.Id, tintSrc != dds ? L.T("couleur de peau du preset ({0:X6}) retirée de la teinte du visage", tone & 0xFFFFFF)
                        : L.T("ATTENTION teinte du visage dans un format non pris en charge : couleur de peau du preset gardée")));
                }
                // couleur de peau choisie dans le Builder (option « couleurPeau ») : même couleur au visage qu'au corps
                // (QNAM, BuildNpc) ; la teinte du lot (work\heads_offline) n'est pas touchée, copie recolorée à part
                if (Options.ChosenSkinTone(row, Options.For(ctx, row.Id)) is { } newTone)
                {
                    tintSrc = Path.Combine(Context.Dir(Path.Combine(ctx.WorkDir, "tint_tmp")), $"build_{row.ExportName}_{newTone:X6}.dds");
                    var how = File.Exists(dds + ".teinte") ? File.ReadAllText(dds + ".teinte").Trim() : "?";
                    Tint.ApplyTone(ctx, ctx.PresetPath(row.Preset), dds, tintSrc, how, newTone);
                    report.AppendLine(L.T("PEAU    {0}  couleur #{1:X6} (preset {2}), teinte {3}", row.Id, newTone, j.SkinTone is { } t0 ? $"#{t0 & 0xFFFFFF:X6}" : L.T("sans couleur"), how));
                }
                Packaging.ConvertTint(ctx, tintSrc, tintDir, fid);
            }
            // avant les overlays : la cuisson des overlays du visage (têtes non UBE) part de la diffuse du skin
            // diagnostic : GF_SKIN_NONE=<ids> -> skin choisi ignoré (peau du jeu)
            if ((Environment.GetEnvironmentVariable("GF_SKIN_NONE") ?? "").Split(',').Contains(row.Id, StringComparer.OrdinalIgnoreCase))
                report.AppendLine(L.T("SKIN    {0}  DIAGNOSTIC : skin ignoré (GF_SKIN_NONE)", row.Id));
            else if (skins != null && skinChoices.TryGetValue(row.Id, out var skinId))
            {
                if (skins.Get(skinId) is { } skin)
                    skins.Apply(mod, npc, row, skin, modDir, hasHead ? Path.Combine(geomDir, fid + ".nif") : null, report, SkinGloss.Chosen(Options.For(ctx, row.Id)));
                else report.AppendLine(L.T("ATTENTION {0}  skin {1} absent du catalogue (work\\skins_index.json) : peau du jeu", row.Id, skinId));
            }
            // après le skin : la perruque va dans une copie de la peau du PNJ (celle du skin, sinon celle de sa race)
            if (wig != null && standalone != null)
            {
                foreach (var f in wig.Files) standalone.Files.Add(f);
                SmpHair.Apply(ctx, mod, npc, row, wig, wig.Model, standalone, report);
                wigs.Add((row.Id, wig));
            }
            if (overlays.For(j, row, hasHead ? Path.Combine(geomDir, fid + ".nif") : null, report, (modDir, plugin)) is { } ovl)
                npc.VirtualMachineAdapter = new VirtualMachineAdapter { Scripts = { ovl } };
            // transformations d'os RaceMenu (échelle de la tête, du buste…) : appliquées en jeu par NiOverride (validé sur
            // erina-tokki le 09/11 : tête ×1,3 comme le personnage) ; GF_SQUELETTE=0 pour les couper
            if (Environment.GetEnvironmentVariable("GF_SQUELETTE") != "0" && Skeleton.For(j, row, report, HeadWrite.HeadOwner(ctx, row)) is { } skel)
                (npc.VirtualMachineAdapter ??= new VirtualMachineAdapter()).Scripts.Add(skel);
            // preset de corps choisi : attribué en jeu par OBody NG (script ajouté à ceux du PNJ)
            if (optionChoices[row.Id] is System.Text.Json.Nodes.JsonObject bodyOpts && BodyPresets.ScriptFor(ctx, row, bodyOpts, report) is { } bodyScript)
                (npc.VirtualMachineAdapter ??= new VirtualMachineAdapter()).Scripts.Add(bodyScript);
            built.Add((row, npc));
            report.AppendLine($"OK      {row.Id}  {fid}  {row.Nom}  [{row.Race} {row.Sexe} {row.Voix}]{(hasHead ? "" : "  " + L.T("SANS FACEGEN"))}");
        }
        // Textures des overlays : dans le mod, comme celles des headparts recréés
        if (standalone != null) standalone.Files.UnionWith(overlays.Files);
        else if (overlays.Files.Count > 0) report.AppendLine(L.T("ATTENTION textures d'overlays non copiées (standalone=false) : {0}", overlays.Files.Count));
        if (standalone != null)
        {
            foreach (var note in standalone.TriNotes) report.AppendLine(note);
            report.AppendLine(L.T("Fichiers des headparts recréés (followers autonomes) : {0}", standalone.CopyFiles(modDir).Trim()));
            foreach (var (id, w) in wigs) report.AppendLine(L.T("PERRUQUE {0}  copie : {1}", id, SmpHair.PatchCopies(w, modDir, standalone)));
        }
        if (addedHairs > 0) report.AppendLine(L.T("Coiffures ajoutées par le Builder : {0}", addedHairs));
        if (smpAuthor + smpMade + smpRigid.Count > 0)
        {
            report.AppendLine(L.T("Cheveux SMP : {0} animés ({1} perruques d'auteur, {2} fabriquées), {3} rigides", smpAuthor + smpMade, smpAuthor, smpMade, smpRigid.Count)
                + (smpRigid.Count > 0 ? " : " + string.Join(", ", smpRigid) : ""));
        }
        if (standalone != null)
        {
            // FaceGen : les textures des pièces copiées (cheveux…) sont maintenant sous textures\GenerateFollower\
            int faces = 0, facePaths = 0;
            foreach (var faceNif in Directory.EnumerateFiles(geomDir, "*.nif"))
            {
                var bytes = NifPatcher.ReplaceTextures(File.ReadAllBytes(faceNif), standalone.TextureMap, out var n);
                if (n > 0) { File.WriteAllBytes(faceNif, bytes); faces++; facePaths += n; }
            }
            report.AppendLine(L.T("FaceGen : {0} chemins de textures vers {1}\\ dans {2} têtes", facePaths, Standalone.SubFolder, faces));
            // Overlays du corps (script NiOverride) : leurs textures copiées sont aussi sous textures\GenerateFollower\
            int ovl = 0;
            foreach (var (_, npc) in built)
                foreach (var script in npc.VirtualMachineAdapter?.Scripts.Where(s => s.Name == Overlays.Script) ?? [])
                    if (script.Properties.FirstOrDefault(p => p.Name == "OvlStrings") is ScriptStringListProperty strings)
                        for (int i = 0; i < strings.Data.Count; i++)
                            if (strings.Data[i].Length > 0 && standalone.TextureMap(strings.Data[i]) is { } moved) { strings.Data[i] = moved; ovl++; }
            if (ovl > 0) report.AppendLine(L.T("Overlays : {0} chemins de textures vers {1}\\ (script {2})", ovl, Standalone.SubFolder, Overlays.Script));
        }
        CheckFaceGen(ctx, mod, built, geomDir, report);
        if (built.Count == 0)
        {
            // pas de dossiers vides laissés dans out\ (signalement du 12/11 : « le build ne crée que des dossiers vides »)
            try { Directory.Delete(modDir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw new GfException((skippedNoHead > 0
                ? L.T("Aucun follower construit : {0} preset(s) sans tête utilisable. Pour chacun, la raison et quoi faire :", skippedNoHead)
                : L.T("Aucun follower construit (détail : work\\rapport_build.txt) :")) + "\n" + report);
        }

        // Pages du menu d'invocation (UIListMenu limité à 128 entrées)
        var pagesList = mod.FormLists.AddNew("GF_Pages");
        var pageNames = new List<string>();
        foreach (var cat in built.GroupBy(b => b.Row.Categorie).OrderBy(g => g.Key == "(racine)").ThenBy(g => g.Key))
        {
            var chunks = cat.OrderBy(b => b.Row.Nom, StringComparer.OrdinalIgnoreCase).Chunk(Math.Clamp(cfg.PageSize, 1, 127)).ToList();
            for (int i = 0; i < chunks.Count; i++)
            {
                var page = mod.FormLists.AddNew($"GF_Page_{pageNames.Count:D2}");
                foreach (var b in chunks[i]) page.Items.Add(b.Npc.ToLink());
                pagesList.Items.Add(page.ToLink());
                pageNames.Add(chunks.Count > 1 ? $"{cat.Key} {i + 1}/{chunks.Count} ({chunks[i].Length})" : $"{cat.Key} ({chunks[i].Length})");
            }
        }
        if (diag) Diagnostics.AddVariants(ctx, mod, built, geomDir, tintDir, pagesList, pageNames);
        if (pageNames.Count > 127) throw new GfException($"{pageNames.Count} pages : augmente pageSize dans config.json.");

        // Pouvoir mineur "Invoquer un follower" -> quête principale -> menu UIExtensions.
        // Skyrim garde dans la sauvegarde les propriétés d'une quête déjà démarrée : un pack reconstruit avec d'autres
        // followers ou lieux ne placerait personne (GF_Test_Mods, 28/10). L'EditorID (donc le FormID) de la quête dépend de
        // ses données : contenu changé = quête neuve, qui redémarre au chargement de la partie (OnInit, PlaceAll). Les
        // followers déjà créés sont retrouvés par leur fiche (GF_Ref, GF_Placed) : ni doublon ni déplacement.
        placed.RemoveAll(p => !built.Any(b => b.Npc == p.Npc));
        foreach (var p in placed) Options.LiveAtPlace(ctx, mod, p.Npc, p.Place);
        // pack sans pouvoir d'invocation (choix du joueur) : seulement si chaque follower a un lieu de départ, sinon il
        // n'existerait jamais en jeu ; fait partie des données de la quête (changé = quête neuve, OnInit retire le pouvoir)
        var noPower = !summonPower && built.Count > 0 && built.All(b => placed.Any(p => p.Npc == b.Npc));
        if (!summonPower && !noPower)
            report.AppendLine(L.T("Pouvoir d'invocation GARDÉ : {0} follower(s) sans lieu de départ n'existeraient pas sans lui ({1}).",
                built.Count(b => !placed.Any(p => p.Npc == b.Npc)), string.Join(", ", built.Where(b => !placed.Any(p => p.Npc == b.Npc)).Select(b => b.Npc.Name?.String))));
        else if (noPower) report.AppendLine(L.T("Sans pouvoir d'invocation : tous les followers ont un lieu de départ."));
        // « home » : références persistantes des followers (voir plus bas) ; changé = quête neuve, OnInit les adopte
        var questData = new StringBuilder("v1|" + (homeRefs ? "home|" : "") + (noPower ? "nopower|" : "")).Append(L.G(" est la. Parle-lui pour le recruter.")).Append('|').AppendJoin(';', pageNames).Append('|')
            .AppendJoin(';', pagesList.Items.Select(p => string.Join(',', mod.FormLists.First(f => f.FormKey == p.FormKey).Items.Select(i => i.FormKey.ToString())))).Append('|')
            .AppendJoin(';', placed.Select(p => FormattableString.Invariant($"{p.Npc.FormKey},{p.Place.Anchor},{p.Place.Dx:R},{p.Place.Dy:R},{p.Place.Dz:R},{p.Place.Angle:R}")));
        var questId = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(questData.ToString())))[..8];
        var quest = mod.Quests.AddNew("GF_MainQuest_" + questId);
        var mgef = mod.MagicEffects.AddNew("GF_SummonEffect");
        // textes vus en jeu : langue du Builder (builder\i18n)
        var powerName = title != null ? L.G("Invoquer : {0}", title) : L.G("Invoquer un follower");
        mgef.Name = powerName;
        mgef.Archetype = new MagicEffectArchetype(MagicEffectArchetype.TypeEnum.Script);
        mgef.CastType = CastType.FireAndForget;
        mgef.TargetType = TargetType.Self;
        mgef.Flags = MagicEffect.Flag.NoDuration | MagicEffect.Flag.NoArea | MagicEffect.Flag.Painless | MagicEffect.Flag.NoHitEvent;
        mgef.VirtualMachineAdapter = new VirtualMachineAdapter
        {
            Scripts = { new ScriptEntry { Name = "GF_SummonEffect", Properties = { new ScriptObjectProperty { Name = "Owner", Object = quest.ToLink<ISkyrimMajorRecordGetter>() } } } },
        };

        var spell = mod.Spells.AddNew("GF_SummonPower");
        spell.Name = powerName;
        spell.Type = SpellType.LesserPower;
        spell.CastType = CastType.FireAndForget;
        spell.TargetType = TargetType.Self;
        spell.EquipmentType.SetTo(voiceEquip);
        spell.Flags = SpellDataFlag.ManualCostCalc;
        spell.Effects.Add(new Effect { BaseEffect = mgef.ToNullableLink(), Data = new EffectData() });

        quest.Name = title ?? "GenerateFollower";
        quest.Flags = Quest.Flag.StartGameEnabled;
        quest.Priority = 50;
        quest.VirtualMachineAdapter = new QuestAdapter
        {
            Scripts =
            {
                new ScriptEntry
                {
                    Name = "GF_MainQuest",
                    Properties =
                    {
                        new ScriptObjectProperty { Name = "SummonPower", Object = spell.ToLink<ISkyrimMajorRecordGetter>() },
                        new ScriptObjectProperty { Name = "Pages", Object = pagesList.ToLink<ISkyrimMajorRecordGetter>() },
                        new ScriptStringListProperty { Name = "PageNames", Data = new ExtendedList<string>(pageNames) },
                        new ScriptStringProperty { Name = "SummonedText", Data = L.G(" est la. Parle-lui pour le recruter.") },
                        // entrée « retirer ce pouvoir » du menu (textes sans accents, comme SummonedText)
                        new ScriptStringProperty { Name = "RemoveEntry", Data = L.G("[Retirer ce pouvoir]") },
                        new ScriptStringProperty { Name = "RemoveYes", Data = L.G("Oui, retirer ce pouvoir d'invocation") },
                        new ScriptStringProperty { Name = "RemoveWarn", Data = L.G(" (les followers sans lieu de depart ne pourront plus venir)") },
                        new ScriptStringProperty { Name = "RemoveNo", Data = L.G("Annuler") },
                        new ScriptStringProperty { Name = "RemovedText", Data = L.G("Pouvoir d'invocation retire.") },
                    },
                },
            },
        };
        if (noPower) quest.VirtualMachineAdapter.Scripts[0].Properties.Add(new ScriptBoolProperty { Name = "NoPower", Data = true });
        // Lieux de départ : PNJ, porte (référence persistante du jeu), décalage et angle du point d'arrivée. Sans lieu
        // choisi, aucune propriété de plus.
        if (placed.Count > 0)
        {
            var placedList = mod.FormLists.AddNew("GF_PlacedNpcs");
            foreach (var (npc, _) in placed) placedList.Items.Add(npc.ToLink());
            var doors = new ScriptObjectListProperty { Name = "PlaceDoors" };
            foreach (var (_, p) in placed)
                doors.Objects.Add(new ScriptObjectProperty { Object = new FormLink<ISkyrimMajorRecordGetter>(p.Anchor) });
            ScriptFloatListProperty Floats(string name, Func<Options.PlaceChoice, float> f) =>
                new() { Name = name, Data = new ExtendedList<float>(placed.Select(p => f(p.Place))) };
            quest.VirtualMachineAdapter.Scripts[0].Properties.AddRange(
            [
                new ScriptObjectProperty { Name = "PlacedNpcs", Object = placedList.ToLink<ISkyrimMajorRecordGetter>() },
                doors, Floats("PlaceX", p => p.Dx), Floats("PlaceY", p => p.Dy), Floats("PlaceZ", p => p.Dz), Floats("PlaceAngle", p => p.Angle),
            ]);
            report.AppendLine(L.T("Lieux de départ : {0} follower(s) placés au démarrage de la quête (GF_MainQuest.PlaceAll)", placed.Count));
        }

        // Une référence persistante (ACHR) par follower, dans une cellule intérieure du pack que personne ne visite :
        // visible dans xEdit et par les mods qui lisent les plugins (Are You There). L'invocation et le lieu de départ
        // déplacent cette référence (GF_MainQuest.AdoptHomeRefs, GF_Ref) au lieu d'en créer une avec PlaceAtMe. Aucune
        // cellule du jeu n'est modifiée.
        if (built.Count > 0 && homeRefs)
        {
            var cell = new Cell(mod.GetNextFormKey("GF_Cell"), SkyrimRelease.SkyrimSE)
            {
                EditorID = "GF_Cell",
                Name = title ?? "GenerateFollower",
                Flags = Cell.Flag.IsInteriorCell,
            };
            int blockNo = (int)(cell.FormKey.ID % 10), subNo = (int)(cell.FormKey.ID / 10 % 10);
            var block = new CellBlock { BlockNumber = blockNo, GroupType = GroupTypeEnum.InteriorCellBlock };
            var sub = new CellSubBlock { BlockNumber = subNo, GroupType = GroupTypeEnum.InteriorCellSubBlock };
            sub.Cells.Add(cell);
            block.SubBlocks.Add(sub);
            mod.Cells.Records.Add(block);
            var homes = new ScriptObjectListProperty { Name = "HomeRefs" };
            int n = 0;
            foreach (var (_, npc) in built)
            {
                var r = new PlacedNpc(mod.GetNextFormKey("GF_Ref_" + npc.EditorID), SkyrimRelease.SkyrimSE)
                {
                    EditorID = "GF_Ref_" + npc.EditorID,
                    MajorFlags = PlacedNpc.MajorFlag.Persistent,
                    Placement = new Placement { Position = new Noggog.P3Float(n++ * 100f, 0, 0), Rotation = new Noggog.P3Float(0, 0, 0) },
                };
                r.Base.SetTo(npc);
                cell.Persistent.Add(r);
                homes.Objects.Add(new ScriptObjectProperty { Object = r.ToLink<ISkyrimMajorRecordGetter>() });
            }
            quest.VirtualMachineAdapter.Scripts[0].Properties.Add(homes);
            report.AppendLine(L.T("Références placées : {0} follower(s) dans la cellule {1} du pack (xEdit, Are You There).", n, cell.EditorID));
        }

        if (diag) Diagnostics.AddDiagPower(ctx, mod, pagesList, modDir);

        var dupes = mod.EnumerateMajorRecords().GroupBy(r => r.FormKey).Where(g => g.Count() > 1)
            .Select(g => $"{g.Key.ID:X6} : " + string.Join(", ", g.Select(r => $"{r.EditorID} ({r.GetType().Name})"))).ToList();
        if (dupes.Count > 0) throw new GfException("FormID en double (EditorID identiques ?) :\n" + string.Join("\n", dupes));
        int records = mod.EnumerateMajorRecords().Count();
        if (records > 2048) throw new GfException($"{records} enregistrements : trop pour un ESL (max 2048). Réduis le nombre de presets inclus.");
        mod.ModHeader.Stats.NextFormID = formIds.NextFree;
        formIds.Save();
        mod.BeginWrite.ToPath(Path.Combine(modDir, plugin)).WithLoadOrder(ctx.Env.LoadOrder).WithEmbeddedEncodings(PluginText.Write).Write();
        // masters du pack relus dans le plugin écrit : le joueur doit garder ces mods (sorts et lieux de mods compris)
        using (var written = SkyrimMod.CreateFromBinaryOverlay(Path.Combine(modDir, plugin), SkyrimRelease.SkyrimSE, PluginText.Read))
        {
            var needed = written.ModHeader.MasterReferences.Select(m => m.Master.FileName.String)
                .Where(m => !Options.Masters.Contains(m, StringComparer.OrdinalIgnoreCase)).ToList();
            report.AppendLine(L.T("MASTERS du pack : {0}", needed.Count > 0 ? string.Join(", ", needed) : L.T("jeu de base et DLC seulement")));
        }
        Packaging.CopyPex(pex, modDir, "GF_MainQuest", "GF_SummonEffect");
        bool Uses(string script) => built.Any(b => b.Npc.VirtualMachineAdapter?.Scripts.Any(s => s.Name == script) == true);
        if (Uses(Overlays.Script)) Packaging.CopyPex(pex, modDir, Overlays.Script);
        if (Uses(BodyPresets.Script)) Packaging.CopyPex(pex, modDir, BodyPresets.Script);
        if (Uses(Skeleton.Script)) Packaging.CopyPex(pex, modDir, Skeleton.Script);
        if (diag) Packaging.CopyPex(pex, modDir, "GF_DiagQuest", "GF_DiagEffect");
        // race Erin : config du plugin SKSE d'Erin Race pour chaque follower Erin
        Erin.WriteActorConfigs(ctx, built, plugin, modDir, report);
        // atouts de mods : SkyPatcher (pas de master ajouté au pack)
        Options.WriteModPerks(ctx, built, plugin, modDir, report);

        File.WriteAllText(Path.Combine(ctx.WorkDir, "rapport_build.txt"), report.ToString(), new UTF8Encoding(true));
        var zip = Packaging.Zip(ctx, modDir, zipName);
        Console.WriteLine(L.T("{0} followers ({1} enregistrements, {2} pages) -> {3}", built.Count, records, pageNames.Count, zip));
        Console.WriteLine(L.T("Ignorés/erreurs : {0} (détail : work\\rapport_build.txt)", rows.Count - built.Count));
    }

    /// <summary>
    /// FaceGen = export RaceMenu : le moteur rejette le FaceGen s'il manque la forme d'un headpart du PNJ (Asagi au
    /// test 8). Quand l'export ne contient pas un headpart attendu mais en contient un autre du même type (Tavexa :
    /// cils par défaut UBE au lieu de LashiviousLashes6, absents chez l'utilisateur au moment de l'export), le PNJ
    /// prend celui de l'export.
    /// </summary>
    /// <summary>
    /// Pourquoi un preset n'a pas de tête utilisable au build, et quoi faire : pas d'export RaceMenu trouvé (ou import
    /// désactivé à la main), export choisi disparu, ou teinte du visage non créée.
    /// </summary>
    static string MissingHeadReason(Context ctx, PresetRow row, bool fromExport, string ficheJson, string dds)
    {
        var name = Path.GetFileName(row.Preset);
        string? import = null;
        try { import = File.Exists(ficheJson) ? System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(ficheJson))?["import"]?.GetValue<string>() : null; }
        catch (System.Text.Json.JsonException) { }
        if (fromExport && import != null && !File.Exists(import))
            return L.T("(tête non exportée) l'export RaceMenu choisi n'existe plus : {0}. Refais « Export Head » sous le nom « {1} », puis « Rescanner » dans le Builder.", import, name);
        if (fromExport && import == null)
        {
            string why;
            try
            {
                var effective = HeadParts.Effective(ctx, Jslot.Load(ctx.PresetPath(row.Preset)), ctx.Find<IRaceGetter>(row.Race), row.Female);
                why = HeadImports.Resolve(ctx, row, effective).Reason;
            }
            catch (Exception e) when (e is GfException or IOException or System.Text.Json.JsonException) { why = e.Message; }
            return L.T("(tête non exportée) aucun export RaceMenu utilisable pour ce preset ({0}). En jeu : RaceMenu, charge le preset, « Export Head » sous le nom exact « {1} » ; puis « Rescanner » dans le Builder et vérifie que la fiche ne dit plus « Pas d'export RaceMenu ».", why, name);
        }
        if (!File.Exists(dds))
            return L.T("(tête non exportée) la teinte du visage n'a pas été créée ({0}) : voir les lignes « ECHEC teinte » de la console ou de work\\app.log.", Path.GetFileName(dds));
        return L.T("(tête non exportée) aucun export RaceMenu trouvé : « Export Head » sous le nom exact « {0} », puis « Rescanner ».", name);
    }

    /// <summary>
    /// Dernier contrôle des têtes livrées : chaque forme du FaceGen doit porter le nom (EditorID) d'une pièce du PNJ ou
    /// d'une de ses pièces annexes, et chaque pièce visible du PNJ doit avoir sa forme. Sinon le jeu rejette le FaceGen
    /// et refait une tête par défaut (visage blanc de cotr-female1, 08/12 : forme renommée GF_ sans pièce de ce nom).
    /// Lecture seule ; une ligne ATTENTION par défaut, une ligne de bilan.
    /// </summary>
    static void CheckFaceGen(Context ctx, SkyrimMod mod, IEnumerable<(PresetRow Row, Npc Npc)> built, string geomDir, StringBuilder report)
    {
        IHeadPartGetter? Resolve(FormKey key) =>
            mod.HeadParts.FirstOrDefault(h => h.FormKey == key) ?? (ctx.Cache.TryResolve<IHeadPartGetter>(key, out var hp) ? hp : null);
        static bool HasModel(IHeadPartGetter hp) => hp.Model?.File is { } f && !string.IsNullOrEmpty(f.ToString());
        int checkedHeads = 0, bad = 0;
        foreach (var (row, npc) in built)
        {
            var path = Path.Combine(geomDir, npc.FormKey.ID.ToString("X8") + ".nif");
            if (!File.Exists(path)) continue;
            // pièces du PNJ et leurs annexes (récursif), par EditorID
            var parts = new Dictionary<string, IHeadPartGetter>(StringComparer.OrdinalIgnoreCase);
            var todo = new Stack<FormKey>(npc.HeadParts.Select(l => l.FormKey));
            var seen = new HashSet<FormKey>();
            while (todo.Count > 0)
            {
                var key = todo.Pop();
                if (!seen.Add(key) || Resolve(key) is not { } hp) continue;
                parts.TryAdd(hp.EditorID ?? "", hp);
                foreach (var e in hp.ExtraParts) todo.Push(e.FormKey);
            }
            List<string> shapes;
            // formes cachées (coiffure sous une perruque, SmpHair.HideShapes) : leur pièce est sortie de la fiche, le
            // jeu les accepte (cotr-female1 validée en jeu le 08/12)
            try
            {
                var hidden = SmpHair.HiddenShapes(File.ReadAllBytes(path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                shapes = Nif.Load(path).Shapes.Select(s => s.Name).Where(n => n.Length > 0 && !hidden.Contains(n)).ToList();
            }
            catch (GfException e) { report.AppendLine(L.T("ATTENTION {0}  {1}", row.Id, e.Message)); bad++; continue; }
            checkedHeads++;
            var shapeSet = new HashSet<string>(shapes, StringComparer.OrdinalIgnoreCase);
            var unknown = shapes.Where(s => !parts.ContainsKey(s)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var missing = parts.Values.Where(h => HasModel(h) && !shapeSet.Contains(h.EditorID ?? "")).Select(h => h.EditorID).ToList();
            if (unknown.Count > 0)
                report.AppendLine(L.T("ATTENTION {0}  {1}", row.Id, L.T("tête rejetée en jeu probable (visage pâle ou tête par défaut) : forme(s) du FaceGen sans pièce de ce nom sur le PNJ : {0}", string.Join(", ", unknown))));
            if (missing.Count > 0)
                report.AppendLine(L.T("ATTENTION {0}  {1}", row.Id, L.T("tête rejetée en jeu probable (visage pâle ou tête par défaut) : pièce(s) du PNJ absentes du FaceGen : {0}", string.Join(", ", missing))));
            if (unknown.Count + missing.Count > 0) bad++;
        }
        report.AppendLine(L.T("CONTRÔLE FaceGen : {0} têtes vérifiées, {1} en défaut", checkedHeads, bad));
    }

    /// <summary>Nom de plugin GF_&lt;nom&gt;.esp : lettres, chiffres, _ et - seulement.</summary>
    public static string PluginFor(string name)
    {
        var clean = new string(name.Trim().Select(ch => char.IsLetterOrDigit(ch) && ch < 128 || ch is '-' or '_' ? ch : '_').ToArray()).Trim('_');
        while (clean.Contains("__")) clean = clean.Replace("__", "_");
        if (clean.Length == 0) throw new GfException($"Nom inutilisable pour un plugin : « {name} »");
        return "GF_" + clean + ".esp";
    }

    /// <summary>
    /// Headpart dont le modèle n'existe ni en fichier libre ni dans un BSA : RaceMenu ne peut pas l'exporter et le jeu ne
    /// peut pas l'afficher, mais sa présence sur le PNJ fait rejeter le FaceGen (« goth », 09/12 : coiffure par défaut
    /// HairErinFemale00N d'Erin Race, hair00.nif jamais livré par le mod ; visage Erin générique en jeu).
    /// </summary>
    static bool ModelMissing(Context ctx, IHeadPartGetter hp) =>
        hp.Model?.File is { } f && !string.IsNullOrEmpty(f.ToString()) && ctx.FindMesh(f.DataRelativePath.Path) == null;

    /// <param name="erinPart">race Erin : pièce de notre plugin qui remplace la pièce par défaut quand l'export porte une
    /// pièce créée par le plugin Erin (pièce par défaut, nom de la forme de l'export) ; null : la pièce est seulement retirée</param>
    internal static List<IHeadPartGetter> MatchExport(Context ctx, List<IHeadPartGetter> effective, HashSet<string> shapes, PresetRow row, StringBuilder report,
        Func<IHeadPartGetter, string, IHeadPartGetter?>? erinPart = null)
    {
        var used = new HashSet<string>(effective.Select(h => h.EditorID ?? ""), StringComparer.OrdinalIgnoreCase);
        var spare = new List<IHeadPartGetter>();
        foreach (var s in shapes.Where(s => !used.Contains(s)))
            if (ctx.Cache.TryResolve<IHeadPartGetter>(s, out var hp) && hp.Model?.File is { } f && !string.IsNullOrEmpty(f.ToString()))
                spare.Add(hp);
        var result = new List<IHeadPartGetter>();
        foreach (var hp in effective)
        {
            bool shown = hp.Model?.File is { } f && !string.IsNullOrEmpty(f.ToString());
            if (!shown || shapes.Contains(hp.EditorID ?? "")) { result.Add(hp); continue; }
            // Parent absent de l'export mais toutes ses pièces extra présentes : le PNJ porte directement les pièces extra
            // (oreilles Viera de Bunnu : le parent VieraEarsSMP pointe vers un mesh absent du mod, RaceMenu ne l'exporte pas ;
            // tête rejetée au test GF_Skins_Diag)
            var extras = hp.ExtraParts.Select(e => ctx.Cache.TryResolve<IHeadPartGetter>(e.FormKey, out var x) ? x : null).ToList();
            if (extras.Count > 0 && extras.All(x => x != null && shapes.Contains(x.EditorID ?? "")))
            {
                result.AddRange(extras!);
                spare.RemoveAll(s => extras.Contains(s));
                report.AppendLine($"EXPORT  {row.Id}  " + L.T("{0} (absent de l'export) -> ses pièces : {1}", hp.EditorID, string.Join(", ", extras.Select(x => x!.EditorID))));
                continue;
            }
            // race Erin : pièce du même type créée en jeu par le plugin SKSE d'Erin Race et présente dans l'export (yeux
            // « ErinEyesF_erin3deyecolorset.ini_… ») : la pièce par défaut n'est pas dans le FaceGen, elle est retirée
            if (Erin.IsRace(row.Race) && shapes.FirstOrDefault(s => Erin.DynamicShapeType(s) == hp.Type) is { } dyn)
            {
                // pièce absente de tout plugin : le plugin Erin ne la donne pas à un PNJ et remettait la pièce par défaut
                // (Erin 0 : yeux rouges de l'export, pâles en jeu, 09/11) ; une copie chez nous porte celle de l'export
                if (erinPart?.Invoke(hp, dyn) is { } own)
                {
                    result.Add(own);
                    report.AppendLine($"EXPORT  {row.Id}  " + L.T("{0} -> {1} : copie avec la pièce du plugin Erin Race de l'export ({2})", hp.EditorID, own.EditorID, dyn));
                }
                else if (erinPart == null && hp.Type == HeadPart.TypeEnum.Eyes)   // analyse du Builder : ce que fera le build
                    report.AppendLine($"EXPORT  {row.Id}  " + L.T("{0} : remplacé au build par une copie qui porte les yeux de l'export ({1})", hp.EditorID, dyn));
                else report.AppendLine($"EXPORT  {row.Id}  " + L.T("{0} retiré : remplacé en jeu par une pièce du plugin Erin Race ({1}, dans l'export)", hp.EditorID, dyn));
                continue;
            }
            var alt = spare.FirstOrDefault(x => x.Type == hp.Type);
            if (alt == null && ModelMissing(ctx, hp))
            {
                result.Add(hp);   // vidée de son modèle par BuildNpc
                report.AppendLine($"EXPORT  {row.Id}  " + L.T("{0} : son fichier 3D n'existe pas dans le jeu, pièce gardée sans modèle (sinon le jeu refuse la tête)", hp.EditorID));
                continue;
            }
            if (alt == null) { result.Add(hp); report.AppendLine(L.T("ATTENTION {0}  {1}", row.Id, L.T("{0} absent de l'export RaceMenu", hp.EditorID))); continue; }
            spare.Remove(alt);
            result.Add(alt);
            report.AppendLine($"EXPORT  {row.Id}  " + L.T("{0} -> {1} (headpart de l'export)", hp.EditorID, alt.EditorID));
        }
        return result;
    }

    static Npc BuildNpc(Context ctx, SkyrimMod mod, PresetRow row, Jslot j, IClassGetter cls, IOutfitGetter? outfit,
        List<IPackageGetter> packages, IFactionGetter potential, IFactionGetter current, Standalone? standalone,
        HashSet<string>? exportShapes = null, StringBuilder? report = null)
    {
        var race = ctx.Need<IRaceGetter>(row.Race, $"race de {row.Preset}");
        var voice = ctx.Need<IVoiceTypeGetter>(row.Voix, $"voix de {row.Preset}");

        var npc = mod.Npcs.AddNew("GF_" + row.Id);
        npc.Name = row.Nom;
        npc.Race.SetTo(race);
        npc.Voice.SetTo(voice);
        npc.Class.SetTo(cls);
        if (outfit != null) npc.DefaultOutfit.SetTo(outfit);
        foreach (var p in packages) npc.Packages.Add(p.ToLink());
        npc.Height = 1f;
        npc.Weight = Math.Clamp(j.Weight, 0f, 100f);
        // tête exportée par un autre preset (gabarit, export choisi à la main) : poids de ce preset, sinon le corps ne
        // raccorde pas au cou de l'export (validé en jeu le 17/11 sur Airon, Tatio, Pike)
        if (HeadWrite.HeadOwner(ctx, row) is { } owner && Math.Abs(owner.J.Weight - j.Weight) > 0.01f)
        {
            npc.Weight = Math.Clamp(owner.J.Weight, 0f, 100f);
            report?.AppendLine($"COU     {row.Id}  poids {npc.Weight:0.#} de {owner.Row.Nom} ({owner.Row.Id}), dont vient la tête (preset : {j.Weight:0.#})");
        }

        var flags = NpcConfiguration.Flag.Unique | NpcConfiguration.Flag.Protected | NpcConfiguration.Flag.AutoCalcStats;
        if (row.Female) flags |= NpcConfiguration.Flag.Female;
        npc.Configuration = new NpcConfiguration
        {
            Flags = flags,
            Level = new PcLevelMult { LevelMult = 1f },
            CalcMinLevel = 1,
            CalcMaxLevel = 81,
            SpeedMultiplier = 100,
            DispositionBase = 35,
        };
        npc.AIData = new AIData
        {
            Aggression = Aggression.Unaggressive,
            Confidence = Confidence.Brave,
            Assistance = Assistance.HelpsAllies,
            EnergyLevel = 50,
        };
        npc.Factions.Add(new RankPlacement { Faction = potential.ToLink(), Rank = 0 });
        npc.Factions.Add(new RankPlacement { Faction = current.ToLink(), Rank = -1 });

        // Mêmes headparts que le FaceGen, défauts de la race compris : sinon le jeu ignore le FaceGen.
        // En mode autonome, ceux qui ne viennent pas du mod de la race ou de la tête sont recréés chez nous.
        // essai « gabarit » (HeadWrite, GF_GABARIT) : les pièces sont celles du preset donneur de l'export
        var effective = HeadParts.Effective(ctx, HeadWrite.DonorJslot(ctx, row.Preset, report) ?? j, race, row.Female);
        if (exportShapes != null) effective = MatchExport(ctx, effective, exportShapes, row, report ?? new StringBuilder(),
            Erin.IsRace(row.Race) ? (def, shape) => Erin.OwnPart(ctx, mod, row, def, shape, exportShapes) : null);
        var face = Standalone.Face(effective);
        var allowed = standalone != null ? Standalone.Allowed(ctx, race, face) : null;
        var validRaces = face?.ValidRaces ?? new FormLinkNullable<IFormListGetter>();
        foreach (var hp in effective)
        {
            var mine = standalone != null ? standalone.Localize(hp, allowed!, validRaces, race) : hp;
            // modèle introuvable et forme absente de l'export : copie sans modèle. Jamais retirée de la fiche : le jeu
            // remettrait la pièce par défaut de la race (ici la même) et rejetterait encore la tête
            if (exportShapes != null && !exportShapes.Contains(hp.EditorID ?? "") && ModelMissing(ctx, hp) && hp.FormKey.ModKey != mod.ModKey)
            {
                var name = $"{mine.EditorID}_SansModele";
                if (mod.HeadParts.FirstOrDefault(h => h.EditorID == name) is not { } empty)
                {
                    empty = mod.HeadParts.DuplicateInAsNewRecord(mine, name);
                    empty.Flags &= ~HeadPart.Flag.Playable;
                    empty.Model = null;
                    empty.Parts.Clear();
                }
                mine = empty;
            }
            npc.HeadParts.Add(mine.ToLink());
        }
        if (j.HeadTexture is { } tex && ctx.TryResolveRm<ITextureSetGetter>(tex, out var ts))
            npc.HeadTexture.SetTo(standalone != null ? standalone.LocalizeTextureSet(ts, allowed!) : ts);
        if (j.HairColor is { } hc)
        {
            var color = mod.Colors.AddNew($"GF_Hair_{row.Id}");
            color.Color = Rgb(hc);
            npc.HairColor.SetTo(color);
        }
        // race Erin : couleur de peau gérée par son plugin SKSE (teintes Erin) ; une couleur non blanche du preset assombrit le
        // corps (teinte de peau du shader) sans toucher la tête anime (Ruby, 21/10) : peau neutre, comme les presets Erin
        // couleur de peau choisie dans le Builder (option « couleurPeau », jamais pour Erin) : elle remplace celle du preset
        if (Options.ChosenSkinTone(row, Options.For(ctx, row.Id)) is { } chosenTone) npc.TextureLighting = Rgb(chosenTone);
        else if (j.SkinTone is { } st) npc.TextureLighting = Rgb(Erin.IsRace(row.Race) ? 0xFFFFFF : st);

        if (j.FaceMorphs.Count >= 18)
        {
            var m = j.FaceMorphs;
            npc.FaceMorph = new NpcFaceMorph
            {
                NoseLongVsShort = m[0], NoseUpVsDown = m[1], JawUpVsDown = m[2], JawNarrowVsWide = m[3], JawForwardVsBack = m[4],
                CheeksUpVsDown = m[5], CheeksForwardVsBack = m[6], EyesUpVsDown = m[7], EyesInVsOut = m[8], BrowsUpVsDown = m[9],
                BrowsInVsOut = m[10], BrowsForwardVsBack = m[11], LipsUpVsDown = m[12], LipsInVsOut = m[13], ChinNarrowVsWide = m[14],
                ChinUpVsDown = m[15], ChinUnderbiteVsOverbite = m[16], EyesForwardVsBack = m[17],
            };
        }
        if (j.FaceParts.Count >= 4)
            npc.FaceParts = new NpcFaceParts { Nose = (uint)j.FaceParts[0], Unknown = (uint)j.FaceParts[1], Eyes = (uint)j.FaceParts[2], Mouth = (uint)j.FaceParts[3] };

        var rel = mod.Relationships.AddNew($"GF_Rel_{row.Id}");
        rel.Parent.SetTo(npc);
        rel.Child.SetTo(PlayerNpc);
        rel.Rank = Relationship.RankType.Ally;
        return npc;
    }

    static Color Rgb(int argb) => Color.FromArgb(255, (argb >> 16) & 0xFF, (argb >> 8) & 0xFF, argb & 0xFF);
}
