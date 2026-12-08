using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Noggog;

namespace GenerateFollower;

/// <summary>
/// Skins (textures de peau du corps, des mains, des pieds et du visage) choisis par follower dans le Builder.
/// Catalogue : offline\skins_index.py → work\skins_index.json (mods de skin du gestionnaire, activés ou non, et archives du
/// dossier des Réglages, listées avec 7-Zip). Choix : work\skins_choice.json { "id du preset": "id du skin" }.
/// Au build : textures copiées dans le mod (taille d'origine), TextureSets, ArmorAddons et Armor de peau propres au
/// follower (champ WNAM : les autres PNJ et le joueur ne changent pas), diffuse du visage remplacée dans le FaceGen.
/// </summary>
public class Skins
{
    public record Skin(string Id, string Name, string Body, string Sex, string Source, string Path, string Prefix,
        Dictionary<string, string> Files, Dictionary<string, long> Sizes);

    readonly Context ctx;
    string SevenZip => ctx.Settings.ResolvedSevenZip();
    public List<Skin> All { get; }

    Skins(Context ctx, List<Skin> all) { this.ctx = ctx; All = all; }

    static string IndexPath(Context ctx) => System.IO.Path.Combine(ctx.WorkDir, "skins_index.json");
    static string ChoicePath(Context ctx) => System.IO.Path.Combine(ctx.WorkDir, "skins_choice.json");
    static string ExcludePath(Context ctx) => System.IO.Path.Combine(ctx.WorkDir, "skins_exclus.txt");

    /// <summary>Charge le catalogue ; <paramref name="refresh"/> le refait (archives en cache : quelques secondes).</summary>
    public static Skins Load(Context ctx, bool refresh = false)
    {
        // corps changés depuis le catalogue (Erin passée en BHUNP…) : catalogue refait
        string[] families = [ctx.Bodies.Female, ctx.Bodies.Male, ctx.Bodies.ErinFemale];
        if (refresh || !File.Exists(IndexPath(ctx))
            || JsonNode.Parse(File.ReadAllText(IndexPath(ctx)))?["familles"]?.AsArray().Select(f => f?.GetValue<string>()).SequenceEqual(families) != true)
        {
            ModIndex.Load(ctx, refresh: true);    // work\mods_index.json à jour (incrémental : skins installés depuis)
            // sans dossier d'archives ou sans 7-Zip, seuls les mods installés sont lus
            // familles de corps installées : seuls les skins de ces corps sont gardés (les UV diffèrent)
            if (Context.PythonEngine)
                Py.Run(ctx, "skins_index.py", ModIndex.IndexPath(ctx), ModIndex.ModsDir(ctx),
                    ctx.Settings.ResolvedArchivesDir(), ctx.Settings.ResolvedSevenZip(), IndexPath(ctx), ctx.Bodies.Female, ctx.Bodies.Male, ctx.Bodies.ErinFemale);
            else
                // moteur C# : archives listées avec SharpCompress (plus besoin de 7-Zip)
                SkinsIndex.Build(ModIndex.IndexPath(ctx), ModIndex.ModsDir(ctx), ctx.Settings.ResolvedArchivesDir(), ctx.Settings.ResolvedSevenZip(),
                    IndexPath(ctx), ctx.Bodies.Female, ctx.Bodies.Male, ctx.Bodies.ErinFemale);
        }
        var list = new List<Skin>();
        // skins écartés par l'utilisateur : work\skins_exclus.txt, un morceau de nom par ligne (« The New Gentleman »)
        var exclus = File.Exists(ExcludePath(ctx))
            ? File.ReadAllLines(ExcludePath(ctx)).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).ToList() : [];
        foreach (var s in JsonNode.Parse(File.ReadAllText(IndexPath(ctx)))!["skins"]!.AsArray())
            if (!exclus.Any(x => s!["name"]!.GetValue<string>().Contains(x, StringComparison.OrdinalIgnoreCase)))
            list.Add(new Skin(s!["id"]!.GetValue<string>(), s["name"]!.GetValue<string>(), s["body"]!.GetValue<string>(),
                s["sex"]!.GetValue<string>(), s["source"]!.GetValue<string>(), s["path"]!.GetValue<string>(), s["prefix"]?.GetValue<string>() ?? "",
                s["files"]!.AsObject().ToDictionary(kv => kv.Key, kv => kv.Value!.GetValue<string>()),
                s["sizes"]!.AsObject().ToDictionary(kv => kv.Key, kv => kv.Value?.GetValue<long>() ?? 0)));
        return new Skins(ctx, list);
    }

    /// <summary>Type de corps du follower : UBE (race 00UBE_*), sinon la famille du corps installé (voir Bodies) :
    /// CBBE, UNP ou VANILLA pour les femmes, HIMBO ou MALE pour les hommes.</summary>
    public static string BodyOf(Context ctx, PresetRow row) =>
        row.Race.StartsWith("00UBE_", StringComparison.OrdinalIgnoreCase) ? "UBE"
        // race Erin : son propre corps (Meshes\Actors\Erin : CBBE 3BA ou BHUNP), quel que soit le corps installé ; homme : aucun skin
        : Erin.IsRace(row.Race) ? (row.Female ? ctx.Bodies.ErinFemale : "ERIN")
        : row.Female ? ctx.Bodies.Female : ctx.Bodies.Male;

    public static string BodyLabel(string body) => Bodies.Label(body);

    /// <summary>Skins compatibles avec le corps et le sexe du follower (les UV diffèrent d'un corps à l'autre).</summary>
    public IEnumerable<Skin> For(PresetRow row) => All.Where(s => s.Body == BodyOf(ctx, row) && s.Sex == row.Sexe);

    public Skin? Get(string? id) => id == null ? null : All.FirstOrDefault(s => s.Id == id);

    public static Dictionary<string, string> LoadChoices(Context ctx) =>
        File.Exists(ChoicePath(ctx))
            ? new(JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(ChoicePath(ctx)))!, StringComparer.OrdinalIgnoreCase)
            : new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Mémorise le skin d'un preset (null : peau du jeu).</summary>
    public static void SaveChoice(Context ctx, string presetId, string? skinId)
    {
        var choices = LoadChoices(ctx);
        if (string.IsNullOrEmpty(skinId)) choices.Remove(presetId); else choices[presetId] = skinId;
        File.WriteAllText(ChoicePath(ctx), JsonSerializer.Serialize(choices, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
    }

    // ------------------------------------------------------------------ fichiers

    /// <summary>
    /// Fichier prêt à livrer pour un rôle du skin (body_d, head_n…) : lu dans le dossier du mod, ou extrait de l'archive
    /// (work\archives\skins\&lt;id&gt;\). Livré à sa taille d'origine : la réduction 8K → 4K (texconv, 2 passes BC7) faussait
    /// les normal maps (zones plus claires et marbrées sur Anna et Asagi, 21/10). Null si le skin n'a pas ce rôle.
    /// </summary>
    public string? SourceFile(Skin s, string role)
    {
        if (!s.Files.TryGetValue(role, out var inner)) return null;
        string src;
        if (s.Source is "mod" or "vortex") src = System.IO.Path.Combine(s.Path, inner);
        else
        {
            var dir = Context.Dir(System.IO.Path.Combine(ctx.WorkDir, "archives", "skins", s.Id));
            src = System.IO.Path.Combine(dir, inner);
            // moteur C# : SharpCompress (7-Zip du joueur seulement en secours, s'il est installé)
            if (!File.Exists(src) && !Context.PythonEngine && SkinsIndex.Extract(s.Path, inner, src) is { } failure && !File.Exists(SevenZip))
                throw new GfException($"extraction impossible : {inner} de {s.Path}\n{failure}");
            if (!File.Exists(src))
            {
                if (!File.Exists(SevenZip)) throw new GfException("7-Zip introuvable : indique 7z.exe dans les Réglages du Builder (skin pris dans une archive).");
                var psi = new ProcessStartInfo(SevenZip) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
                foreach (var a in new[] { "x", "-y", "-sccUTF-8", "-o" + dir, s.Path, inner }) psi.ArgumentList.Add(a);
                using var p = Process.Start(psi)!;
                var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                p.WaitForExit();
                if (!File.Exists(src)) throw new GfException($"extraction impossible : {inner} de {s.Path}\n{output}");
            }
        }
        if (!File.Exists(src)) throw new GfException($"texture du skin introuvable : {src}");
        return src;
    }

    /// <summary>Largeur et hauteur d'un .dds (en-tête).</summary>
    public static (int W, int H) DdsSize(string path)
    {
        using var fs = File.OpenRead(path);
        var b = new byte[20];
        fs.ReadExactly(b);
        return (BitConverter.ToInt32(b, 16), BitConverter.ToInt32(b, 12));
    }

    // ------------------------------------------------------------------ build

    // diffuse générique des formes de peau, par corps : seules ces formes reçoivent le skin (pas les parties
    // génitales ni les accessoires d'un mesh de corps)
    static readonly Dictionary<string, (string Body, string? Hands)> BaseDiffuse = new()
    {
        ["UBE F"] = ("femalebody_1_d.dds", null), ["UBE M"] = ("malebody_1_d.dds", null),
        ["CBBE F"] = ("femalebody_1.dds", "femalehands_1.dds"), ["HIMBO M"] = ("malebody_1.dds", "malehands_1.dds"),
        // autres corps (non testés en jeu) : mêmes chemins de textures que CBBE / HIMBO
        ["UNP F"] = ("femalebody_1.dds", "femalehands_1.dds"), ["VANILLA F"] = ("femalebody_1.dds", "femalehands_1.dds"),
        ["MALE M"] = ("malebody_1.dds", "malehands_1.dds"),
    };

    /// <summary>Partie qui reçoit le skin (« body », « hands ») d'après la diffuse d'origine d'une forme, comme au build ;
    /// null pour les autres formes (sexe, accessoires) ou un corps sans skins.</summary>
    public static string? SkinPart(string body, string sex, string diffuse, bool erin)
    {
        if (!BaseDiffuse.TryGetValue(body + " " + sex, out var bases)) return null;
        var file = System.IO.Path.GetFileName(diffuse.Replace('/', '\\')).ToLowerInvariant();
        if (erin) file = file.Replace("femalebody.dds", "femalebody_1.dds").Replace("femalehands.dds", "femalehands_1.dds");
        return file == bases.Body ? "body" : bases.Hands != null && file == bases.Hands ? "hands" : null;
    }

    readonly Dictionary<string, TextureSet> textureSets = [];
    readonly Dictionary<string, ArmorAddon> addons = [];
    readonly Dictionary<string, Armor> armors = [];
    readonly Dictionary<string, JsonArray?> shapes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Dossier du skin dans le mod (sous textures\), commun à tous les followers qui le portent.</summary>
    static string Folder(Skin s)
    {
        var clean = new string(s.Name.Select(ch => char.IsLetterOrDigit(ch) && ch < 128 ? ch : '_').ToArray());
        while (clean.Contains("__")) clean = clean.Replace("__", "_");
        clean = clean.Trim('_');
        if (clean.Length > 40) clean = clean[..40].TrimEnd('_');
        return $@"GenerateFollower\Skins\{clean}_{s.Id[..6]}";
    }

    /// <summary>Copie un rôle du skin dans le mod ; renvoie son chemin depuis textures\ (null si absent du skin).</summary>
    string? Deliver(Skin s, string role, string modDir, StringBuilder report)
    {
        var file = SourceFile(s, role);
        if (file == null) return null;
        var rel = $@"{Folder(s)}\{role}.dds";
        var dst = System.IO.Path.Combine(modDir, "textures", rel);
        if (!File.Exists(dst))
        {
            Context.Dir(System.IO.Path.GetDirectoryName(dst)!);
            File.Copy(file, dst, true);
            var (w, h) = DdsSize(dst);
            report.AppendLine(L.T("SKIN    {0} : {1} {2}x{3}", s.Name, role, w, h));
        }
        return rel;
    }

    JsonArray? Shapes(string mesh)
    {
        if (shapes.TryGetValue(mesh, out var known)) return known;
        var list = System.IO.Path.Combine(ctx.WorkDir, "nif_shapes.json");
        File.WriteAllText(list, JsonSerializer.Serialize(new[] { mesh }));
        var res = (Context.PythonEngine ? JsonNode.Parse(Py.Run(ctx, "nif_shapes.py", list))! : NativeTools.NifShapes(ctx, [mesh]))[mesh]?.AsArray();
        shapes[mesh] = res;
        return res;
    }

    static string Bare(string? t)
    {
        var p = (t ?? "").Replace('/', '\\').TrimStart('\\');
        return p.StartsWith(@"textures\", StringComparison.OrdinalIgnoreCase) ? p[9..] : p;
    }

    /// <summary>TextureSet du skin pour une partie (body, hands, head, genitals) : rôles du skin, sinon textures d'origine.
    /// <paramref name="normalRole"/> : autre rôle pour la normal map (visage propre à une race : head_n_redguardmale).</summary>
    /// <param name="normalFile">normal map refaite (SkinGloss : fondu de brillance au cou), livrée à la place de celle du skin</param>
    /// <param name="diffuseRole">autre rôle pour la diffuse (tête COTR : corhead_femalehead_0001) ; les autres textures
    /// sont alors celles d'origine (le skin n'en a pas pour cette disposition)</param>
    TextureSet Txst(SkyrimMod mod, Skin s, string part, string modDir, JsonNode origin, StringBuilder report, string? normalRole = null, string? normalFile = null,
        string? diffuseRole = null)
    {
        var key = s.Id + "|" + part + (normalRole == null ? "" : "|" + normalRole) + (normalFile == null ? "" : "|fondu") + (diffuseRole == null ? "" : "|" + diffuseRole);
        if (textureSets.TryGetValue(key, out var done)) return done;
        var t = mod.TextureSets.AddNew($"GF_Skin_{s.Id[..6]}_{part}" + (normalRole == null ? "" : "_" + normalRole[(part.Length + 3)..]) + (normalFile == null ? "" : "_fondu")
            + (diffuseRole == null ? "" : "_" + diffuseRole));
        string Pick(string role, string originKey) =>
            (diffuseRole != null ? role == "d" ? Deliver(s, diffuseRole, modDir, report) : null
                : Deliver(s, role == "n" && normalRole != null ? normalRole : $"{part}_{role}", modDir, report)) ?? Bare(origin[originKey]?.GetValue<string>());
        t.Diffuse = Pick("d", "diffuse");
        if (normalFile != null)
        {
            var rel = $@"{Folder(s)}\{part}_n_fondu.dds";
            var dst = System.IO.Path.Combine(modDir, "textures", rel);
            Context.Dir(System.IO.Path.GetDirectoryName(dst)!);
            if (!File.Exists(dst)) File.Copy(normalFile, dst);
            t.NormalOrGloss = rel;
        }
        else if (Pick("n", "normal") is { Length: > 0 } n) t.NormalOrGloss = n;
        // _sk : TX03 (comme les TextureSets de peau d'Alenye, Mel Medarda, des têtes UBE)
        if (Pick("sk", "subsurface") is { Length: > 0 } sk) t.GlowOrDetailMap = sk;
        if (Pick("s", "specular") is { Length: > 0 } sp) t.BacklightMaskOrSpecular = sp;
        // Drapeaux des TextureSets de peau du jeu et des followers (SkinBodyFemale_1, Mel Medarda, Alenye…) :
        // FaceGenTextures = la teinte de peau du PNJ (QNAM) s'applique ; HasModelSpaceNormalMap pour une normal map _msn.
        // Sans eux (test GF_Skins_CBBE du 19/10) : corps 3BA blanc bleuté, sans teinte, normal map _msn lue comme tangente.
        t.Flags = TextureSet.Flag.FaceGenTextures;
        // type de normal map = celui de la forme d'origine (nos fichiers s'appellent body_n.dds) : 3BA/HIMBO et têtes HPH
        // en _msn, UBE en tangent (_n)
        if (origin["normal"]?.GetValue<string>()?.EndsWith("_msn.dds", StringComparison.OrdinalIgnoreCase) == true)
            t.Flags |= TextureSet.Flag.HasModelSpaceNormalMap;
        textureSets[key] = t;
        return t;
    }

    /// <summary>
    /// Donne le skin au PNJ : Armor de peau (WNAM) = copie de la peau de sa race, où les ArmorAddons du corps, des mains
    /// et des pieds (même mesh installé : OBody garde la main) ont la TextureSet du skin (SkinTexture + textures
    /// alternatives) ; visage : FaceGen et TextureSet de tête (FTST) vers les textures du skin.
    /// </summary>
    public void Apply(SkyrimMod mod, Npc npc, PresetRow row, Skin s, string modDir, string? faceGen, StringBuilder report, bool fadeGloss = false)
    {
        var race = ctx.Need<IRaceGetter>(row.Race, "race");
        if (s.Body != BodyOf(ctx, row) || s.Sex != row.Sexe)
        {
            report.AppendLine(L.T("ATTENTION {0}  skin {1} ({2} {3}) incompatible avec le corps {4} {5} : ignoré", row.Id, s.Name, s.Body, s.Sex, BodyOf(ctx, row), row.Sexe));
            return;
        }
        var allowed = Standalone.Allowed(ctx, race, null);
        var bases = BaseDiffuse[s.Body + " " + s.Sex];

        // ---- corps, mains, pieds
        if (!ctx.Cache.TryResolve<IArmorGetter>(race.Skin.FormKey, out var raceSkin))
            report.AppendLine(L.T("ATTENTION {0}  peau de la race {1} introuvable : corps non modifié", row.Id, race.EditorID));
        else
        {
            var armoKey = $"{s.Id}|{race.FormKey}|{row.Sexe}";
            if (!armors.TryGetValue(armoKey, out var armo))
            {
                armo = mod.Armors.DuplicateInAsNewRecord(raceSkin, $"GF_Skin_{s.Id[..6]}_{race.EditorID}_{row.Sexe}");
                int replaced = 0;
                var dropped = new List<string>();
                for (int i = armo.Armature.Count - 1; i >= 0; i--)
                {
                    var link = armo.Armature[i];
                    if (!allowed.Contains(link.FormKey.ModKey)) { dropped.Add(link.FormKey.ToString()); armo.Armature.RemoveAt(i); continue; }
                    if (!ctx.Cache.TryResolve<IArmorAddonGetter>(link.FormKey, out var aa)) continue;
                    if (SkinAddon(mod, raceSkin, aa, race, row, s, bases, modDir, report) is { } copy) { armo.Armature[i] = copy.ToLink(); replaced++; }
                }
                if (Genitals(mod, race, row, s, modDir, report) is { } genitals)
                {
                    armo.Armature.Add(genitals.ToLink());
                    if (armo.BodyTemplate != null) armo.BodyTemplate.FirstPersonFlags |= GenitalSlot;
                }
                armo.Keywords?.RemoveWhere(k => !allowed.Contains(k.FormKey.ModKey));
                // références restantes hors du jeu et de la race (follower autonome) : signalées. Seulement cette peau et SES
                // pièces : les pièces créées pour un autre follower du pack (UBE, qui dépend légitimement d'UBE_AllRace)
                // donnaient une fausse alerte aux followers CBBE d'un pack mixte (pack Demo_Video, 20/10)
                var mine = armo.Armature.Select(l => addons.Values.FirstOrDefault(a => a.FormKey == l.FormKey)).Where(a => a != null);
                var foreign = armo.EnumerateFormLinks().Concat(mine.SelectMany(a => a!.EnumerateFormLinks()))
                    .Where(l => !l.IsNull && l.FormKey.ModKey != mod.ModKey && !allowed.Contains(l.FormKey.ModKey))
                    .Select(l => l.FormKey.ModKey.FileName.String).Distinct().ToList();
                if (foreign.Count > 0) report.AppendLine(L.T("ATTENTION {0}  la peau dépend encore de : {1}", row.Id, string.Join(", ", foreign)));
                if (dropped.Count > 0) report.AppendLine(L.T("SKIN    {0}  ArmorAddons d'autres mods retirés de la peau : {1}", row.Id, string.Join(", ", dropped)));
                if (replaced == 0) report.AppendLine(L.T("ATTENTION {0}  aucune pièce de corps reconnue dans {1} : corps non modifié", row.Id, raceSkin.EditorID));
                armors[armoKey] = armo;
            }
            npc.WornArmor.SetTo(armo);
        }

        // ---- visage
        // diagnostic (tête rejetée au test GF_Skins_Test) : GF_SKIN_NOFACE=<ids> -> visage non modifié (corps seulement) ;
        // GF_SKIN_NOFTST=<ids> -> FaceGen modifié, mais pas la TextureSet de tête (FTST) du PNJ
        static bool In(string env, string id) => (Environment.GetEnvironmentVariable(env) ?? "").Split(',').Contains(id, StringComparer.OrdinalIgnoreCase);
        bool noFtst = In("GF_SKIN_NOFTST", row.Id);
        if (In("GF_SKIN_NOFACE", row.Id)) report.AppendLine(L.T("SKIN    {0}  DIAGNOSTIC : visage non modifié (GF_SKIN_NOFACE)", row.Id));
        else if (Erin.IsRace(row.Race)) report.AppendLine(L.T("SKIN    {0}  race Erin : tête anime (autres UV), visage non modifié", row.Id));
        else if (!s.Files.ContainsKey("head_d") && !s.Files.Keys.Any(k => k.StartsWith("corhead_"))) report.AppendLine(L.T("SKIN    {0}  {1} n'a pas de texture de visage : visage non modifié", row.Id, s.Name));
        else if (faceGen == null || !File.Exists(faceGen)) report.AppendLine(L.T("ATTENTION {0}  pas de FaceGen : visage du skin non appliqué", row.Id));
        else
        {
            var head = Context.PythonEngine ? JsonNode.Parse(Py.Run(ctx, "head_shader.py", faceGen))! : NativeTools.HeadShader(faceGen);
            if (head["diffuse"] == null) { report.AppendLine(L.T("ATTENTION {0}  tête introuvable dans le FaceGen : visage non modifié", row.Id)); return; }
            // Tête COTR (textures\!COR\…, !COR_Male\…) : autre disposition de texture (UV) que les têtes du jeu, HPH et UBE pour
            // lesquelles les skins sont faits ; le visage du skin y serait posé de travers (build d'essai de Mia, 06/12). Le skin
            // va au corps seulement ; la tête garde ses textures COTR (et leur « neck seam fix »).
            var cotrDiffuse = Bare(head["diffuse"]!.GetValue<string>());
            bool cotrHead = cotrDiffuse.StartsWith("!cor", StringComparison.OrdinalIgnoreCase);
            // skin « patché COTR » (têtes rangées comme celles de COTR) : la tête du même nom que celle du follower, sinon la
            // première du skin (Sapphire : 0001, visage sans marque ; COTR FemaleHead.dds n'y est pas)
            var corheads = s.Files.Keys.Where(k => k.StartsWith("corhead_")).Order(StringComparer.Ordinal).ToList();
            if (cotrHead && corheads.Count > 0)
            {
                var want = "corhead_" + System.IO.Path.GetFileNameWithoutExtension(cotrDiffuse).ToLowerInvariant();
                var role = corheads.Contains(want) ? want : corheads[0];
                var ct = Txst(mod, s, "head", modDir, head, report, diffuseRole: role);
                var cd = ct.Diffuse?.DataRelativePath.Path is { } cdp ? @"textures\" + Bare(cdp) : null;
                var cb = cd == null ? File.ReadAllBytes(faceGen) : NifPatcher.ReplaceTextures(File.ReadAllBytes(faceGen),
                    t => Bare(t).Equals(cotrDiffuse, StringComparison.OrdinalIgnoreCase) ? cd : null, out _);
                File.WriteAllBytes(faceGen, cb);
                if (!noFtst) npc.HeadTexture.SetTo(ct);
                report.AppendLine(L.T("SKIN    {0}  tête COTR : visage {1} du skin (tête du follower : {2})", row.Id, role["corhead_".Length..], System.IO.Path.GetFileName(cotrDiffuse)));
                report.AppendLine(L.T("SKIN    {0}  {1} ({2}) appliqué", row.Id, s.Name, BodyLabel(s.Body)));
                return;
            }
            if (cotrHead)
            {
                report.AppendLine(L.T("SKIN    {0}  tête COTR : le visage du skin n'est pas fait pour elle, visage COTR gardé (corps seulement)", row.Id));
                report.AppendLine(L.T("SKIN    {0}  {1} ({2}) appliqué", row.Id, s.Name, BodyLabel(s.Body)));
                return;
            }
            if (!s.Files.ContainsKey("head_d"))   // skin COTR sur une tête qui n'est pas de COTR
            {
                report.AppendLine(L.T("SKIN    {0}  {1} n'a pas de texture de visage : visage non modifié", row.Id, s.Name));
                report.AppendLine(L.T("SKIN    {0}  {1} ({2}) appliqué", row.Id, s.Name, BodyLabel(s.Body)));
                return;
            }
            // normal map du visage propre à la race, si le skin la fournit (BnP male : redguardmale\malehead_msn.dds pour
            // un Rougegarde, bretonmale\… pour un Nordique dont le FaceGen lit celle des Bretons)
            var raceNormal = Bare(head["normal"]?.GetValue<string>()).Split('\\') is [.., var dir, _] ? $"head_n_{dir.ToLowerInvariant()}" : null;
            // option « brillanceCou » : normal map de la tête dont la brillance rejoint celle du corps au cou
            var faded = fadeGloss ? SkinGloss.FadedHeadNormal(ctx, row, this, s, report) : null;
            var txst = Txst(mod, s, "head", modDir, head, report, raceNormal != null && s.Files.ContainsKey(raceNormal) ? raceNormal : null, faded);
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            void Map(string key, string? ours)
            {
                if (head[key]?.GetValue<string>() is { Length: > 0 } old && !string.IsNullOrEmpty(ours)) map[Bare(old)] = @"textures\" + ours;
            }
            Map("diffuse", txst.Diffuse?.DataRelativePath.Path is { } d ? Bare(d) : null);
            Map("normal", txst.NormalOrGloss?.DataRelativePath.Path is { } n ? Bare(n) : null);
            Map("subsurface", txst.GlowOrDetailMap?.DataRelativePath.Path is { } sk ? Bare(sk) : null);
            Map("specular", txst.BacklightMaskOrSpecular?.DataRelativePath.Path is { } sp ? Bare(sp) : null);
            var bytes = NifPatcher.ReplaceTextures(File.ReadAllBytes(faceGen), t => map.TryGetValue(Bare(t), out var o) && !o.Equals(t, StringComparison.OrdinalIgnoreCase) ? o : null, out var count);
            File.WriteAllBytes(faceGen, bytes);
            if (!noFtst) npc.HeadTexture.SetTo(txst);
            report.AppendLine(L.T("SKIN    {0}  visage : {1} chemins du FaceGen remplacés, {2}", row.Id, count, noFtst ? L.T("FTST inchangée (DIAGNOSTIC GF_SKIN_NOFTST)") : $"FTST {txst.EditorID}"));
        }
        report.AppendLine(L.T("SKIN    {0}  {1} ({2}) appliqué", row.Id, s.Name, BodyLabel(s.Body)));
    }

    /// <summary>L'ArmorAddon couvre cette race (race principale ou races additionnelles).</summary>
    public static bool Covers(IArmorAddonGetter aa, FormKey race)
        => aa.Race.FormKeyNullable == race || aa.AdditionalRaces.Any(r => r.FormKey == race);

    /// <summary>
    /// L'ArmorAddon d'une peau (ou armure) s'applique-t-il au follower, comme dans le jeu : il couvre sa race ; sinon, pour
    /// ses emplacements, aucun ArmorAddon de la même pièce ne couvre sa race et celui-ci couvre sa race d'armure (RNAM).
    /// COTR (Charmers of the Reach) : les pièces de corps de 00DZB_SkinNaked ne listent que DefaultRace et la Brétonne
    /// COTR ; les 15 autres races COTR les reçoivent par leur race d'armure. Sans cette règle, aperçu sans corps et skin
    /// non appliqué (« aucune pièce de corps reconnue ») pour une Nordique COTR (06/12).
    /// </summary>
    public static bool AppliesTo(Context ctx, IArmorGetter piece, IArmorAddonGetter aa, IRaceGetter race)
    {
        if (Covers(aa, race.FormKey)) return true;
        if (race.ArmorRace.IsNull || !Covers(aa, race.ArmorRace.FormKey)) return false;
        var slots = aa.BodyTemplate?.FirstPersonFlags ?? 0;
        return !piece.Armature.Any(l => l.FormKey != aa.FormKey && ctx.Cache.TryResolve<IArmorAddonGetter>(l.FormKey, out var other)
            && Covers(other, race.FormKey) && ((other.BodyTemplate?.FirstPersonFlags ?? 0) & slots) != 0);
    }

    /// <summary>Copie d'un ArmorAddon de peau de la race pour le skin, ou null s'il ne porte pas une forme de peau du
    /// corps ou des mains (loup-garou, seigneur vampire, enfant, autre race…).</summary>
    ArmorAddon? SkinAddon(SkyrimMod mod, IArmorGetter raceSkin, IArmorAddonGetter aa, IRaceGetter race, PresetRow row, Skin s,
        (string Body, string? Hands) bases, string modDir, StringBuilder report)
    {
        bool forRace = AppliesTo(ctx, raceSkin, aa, race);
        var flags = aa.BodyTemplate?.FirstPersonFlags ?? 0;
        if (!forRace || (flags & (BipedObjectFlag.Body | BipedObjectFlag.Hands | BipedObjectFlag.Feet)) == 0
            || (flags & (BipedObjectFlag.Head | BipedObjectFlag.Hair | BipedObjectFlag.Tail)) != 0) return null;
        var model = row.Female ? aa.WorldModel?.Female : aa.WorldModel?.Male;
        var mesh = model?.File?.DataRelativePath.Path;
        if (string.IsNullOrEmpty(mesh)) return null;
        var key = $"{s.Id}|{aa.FormKey}|{row.Sexe}";
        if (addons.TryGetValue(key, out var done)) return done;

        var shp = Shapes(mesh);
        if (shp == null) { report.AppendLine(L.T("ATTENTION {0}  mesh de peau introuvable : {1}", row.Id, mesh)); return null; }
        var alts = new List<(string Name, int Index, TextureSet T)>();
        TextureSet? main = null;
        foreach (var sh in shp)
        {
            var file = System.IO.Path.GetFileName(sh!["diffuse"]!.GetValue<string>()).ToLowerInvariant();
            // race Erin : textures de son corps aussi sans « _1 » (textures\actors\Erin\femalebody.dds) selon le mesh
            if (Erin.IsRace(row.Race)) file = file.Replace("femalebody.dds", "femalebody_1.dds").Replace("femalehands.dds", "femalehands_1.dds");
            string? part = file == bases.Body ? "body" : bases.Hands != null && file == bases.Hands ? "hands" : null;
            if (part == null) continue;
            // UBE : mains et pieds prennent la texture du corps ; CBBE/HIMBO sans texture de mains : mains d'origine
            if (part == "hands" && !s.Files.ContainsKey("hands_d")) continue;
            var t = Txst(mod, s, part, modDir, sh, report);
            alts.Add((sh["name"]!.GetValue<string>(), sh["index"]!.GetValue<int>(), t));
            main ??= t;
        }
        if (main == null) return null;

        var copy = mod.ArmorAddons.DuplicateInAsNewRecord(aa, $"GF_Skin_{s.Id[..6]}_{aa.EditorID}");
        Dress(copy, race, row, main, alts, report);
        addons[key] = copy;
        return copy;
    }

    /// <summary>Copie d'ArmorAddon habillée du skin : SkinTexture du sexe du follower = <paramref name="main"/>, textures
    /// alternatives par forme ; références hors du jeu et de la race retirées.</summary>
    void Dress(ArmorAddon copy, IRaceGetter race, PresetRow row, TextureSet main, List<(string Name, int Index, TextureSet T)> alts, StringBuilder report)
    {
        // follower autonome : la version gagnante de l'ArmorAddon peut venir d'un autre mod (MaleSkinImprovements pour
        // NakedTorso) ; ses références hors du jeu et de la race sont retirées (l'autre sexe garde le reste)
        var allowed = Standalone.Allowed(ctx, race, null);
        bool Ok(IFormLinkGetter l) => l.IsNull || allowed.Contains(l.FormKey.ModKey);
        copy.AdditionalRaces.RemoveWhere(r => !Ok(r));
        foreach (var m in new[] { copy.WorldModel?.Male, copy.WorldModel?.Female, copy.FirstPersonModel?.Male, copy.FirstPersonModel?.Female })
            m?.AlternateTextures?.RemoveWhere(t => !Ok(t.NewTexture));
        if (!Ok(copy.FootstepSound)) copy.FootstepSound.Clear();
        if (!Ok(copy.ArtObject)) copy.ArtObject.Clear();
        if (copy.TextureSwapList is { } tsl && (!Ok(tsl.Male) || !Ok(tsl.Female)))
            copy.TextureSwapList = new GenderedItem<IFormLinkNullableGetter<IFormListGetter>>(
                Ok(tsl.Male) ? tsl.Male : new FormLinkNullable<IFormListGetter>(), Ok(tsl.Female) ? tsl.Female : new FormLinkNullable<IFormListGetter>());
        var male = copy.SkinTexture?.Male is { } sm && Ok(sm) ? sm : new FormLinkNullable<ITextureSetGetter>();
        var female = copy.SkinTexture?.Female is { } sf && Ok(sf) ? sf : new FormLinkNullable<ITextureSetGetter>();
        copy.SkinTexture = row.Female
            ? new GenderedItem<IFormLinkNullableGetter<ITextureSetGetter>>(male, main.ToNullableLink())
            : new GenderedItem<IFormLinkNullableGetter<ITextureSetGetter>>(main.ToNullableLink(), female);
        // diagnostic (corps blanc, teinte de peau perdue au test GF_Skins_CBBE) : GF_SKIN_NOALT=<ids> -> SkinTexture seulement,
        // sans textures alternatives (comme Mel Medarda / Skogul)
        if (!(Environment.GetEnvironmentVariable("GF_SKIN_NOALT") ?? "").Split(',').Contains(row.Id, StringComparer.OrdinalIgnoreCase))
        {
            var target = row.Female ? copy.WorldModel!.Female! : copy.WorldModel!.Male!;
            target.AlternateTextures = new ExtendedList<AlternateTexture>(alts.Select(a => new AlternateTexture { Name = a.Name, Index = a.Index, NewTexture = a.T.ToLink() }));
        }
        else report.AppendLine(L.T("SKIN    {0}  DIAGNOSTIC : {1} sans textures alternatives (GF_SKIN_NOALT)", row.Id, copy.EditorID));
    }

    // Sexe : TNG ajoute pendant le jeu son ArmorAddon (textures dans le NIF, chemins SOS, aucune TextureSet) ; ces textures
    // sont celles du skin installé (Heartbreaker chez l'utilisateur) : sexe d'une autre teinte que le corps BnP (22/10).
    // Une copie de l'ArmorAddon TNG, avec la TextureSet du skin, est rangée dans la peau du follower, emplacement 52 ajouté
    // à la peau, comme Argis (SerketHetyt) le fait dans le jeu de l'utilisateur.
    const string TngAddon = "TNG_GenitalManMerM";     // maillage m_genitals_1.nif (chemins génériques genitals_* du catalogue)
    const BipedObjectFlag GenitalSlot = (BipedObjectFlag)0x400000;   // emplacement 52

    /// <summary>ArmorAddon du sexe pour le skin (homme, skin avec textures genitals_*, TNG installé), ou null.</summary>
    ArmorAddon? Genitals(SkyrimMod mod, IRaceGetter race, PresetRow row, Skin s, string modDir, StringBuilder report)
    {
        if (row.Female || !s.Files.ContainsKey("genitals_d")) return null;
        var aa = ctx.Find<IArmorAddonGetter>(TngAddon);
        if (aa == null) { report.AppendLine(L.T("SKIN    {0}  TNG absent ({1}) : sexe non modifié", row.Id, TngAddon)); return null; }
        if (aa.Race.FormKeyNullable != race.FormKey && !aa.AdditionalRaces.Any(r => r.FormKey == race.FormKey))
        {
            report.AppendLine(L.T("SKIN    {0}  {1} ne couvre pas la race {2} : sexe non modifié", row.Id, TngAddon, race.EditorID));
            return null;
        }
        var key = $"{s.Id}|{aa.FormKey}|{row.Sexe}";
        if (addons.TryGetValue(key, out var done)) return done;
        var mesh = aa.WorldModel?.Male?.File?.DataRelativePath.Path;
        var shp = string.IsNullOrEmpty(mesh) ? null : Shapes(mesh);
        if (shp == null) { report.AppendLine(L.T("ATTENTION {0}  mesh TNG introuvable : {1} ; sexe non modifié", row.Id, mesh)); return null; }
        var alts = new List<(string Name, int Index, TextureSet T)>();
        TextureSet? main = null;
        foreach (var sh in shp)
        {
            if (!System.IO.Path.GetFileName(sh!["diffuse"]!.GetValue<string>()).Equals("malegenitals_1.dds", StringComparison.OrdinalIgnoreCase)) continue;
            var t = Txst(mod, s, "genitals", modDir, sh, report);
            alts.Add((sh["name"]!.GetValue<string>(), sh["index"]!.GetValue<int>(), t));
            main ??= t;
        }
        if (main == null) { report.AppendLine(L.T("ATTENTION {0}  aucune forme malegenitals_1 dans {1} : sexe non modifié", row.Id, mesh)); return null; }
        var copy = mod.ArmorAddons.DuplicateInAsNewRecord(aa, $"GF_Skin_{s.Id[..6]}_Genitals");
        // seulement la race du follower : les races DLC de TNG (DLC1NordRace…) ajoutaient Dawnguard et Dragonborn aux maîtres
        copy.AdditionalRaces.RemoveWhere(r => r.FormKey != race.FormKey);
        Dress(copy, race, row, main, alts, report);
        addons[key] = copy;
        report.AppendLine(L.T("SKIN    {0}  sexe : {1} (copie de {2}, {3})", row.Id, copy.EditorID, TngAddon, mesh));
        return copy;
    }
}
