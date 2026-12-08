using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Mutagen.Bethesda.Skyrim;
using Noggog;

namespace GenerateFollower;

/// <summary>
/// Overlays RaceMenu (tatouages, maquillage, peintures) : les valeurs NiOverride du jslot (overrides[]) sont rangées
/// dans les propriétés du script GF_FollowerOverlays, attaché au PNJ, qui les applique au chargement (AddOverlays puis
/// AddNodeOverride*). Les textures sont copiées dans le mod (followers autonomes).
/// </summary>
public class Overlays(Context ctx)
{
    public const string Script = "GF_FollowerOverlays";
    static readonly Regex NodeRx = new(@"^(Body|Hands|Feet|Face) \[Ovl(\d+)\]$", RegexOptions.IgnoreCase);
    // Clés NiOverride (NiOverride.psc) : 0 et 7 entiers (couleurs), 9 texture, 6 TextureSet (non géré), le reste flottant
    static readonly int[] IntKeys = [0, 7];
    const int AlphaKey = 8, TextureKey = 9, TextureSetKey = 6;

    record Entry(string Node, int Key, int Index, int I, float F, string S);

    readonly Dictionary<string, int> counts = ReadCounts(ctx);
    readonly Dictionary<string, bool> exists = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Nombre d'overlays d'un nœud (Body, Hands, Feet, Face) selon skee64.ini.</summary>
    public int Count(string node) => counts.GetValueOrDefault(node);

    /// <summary>Textures d'overlays utilisées (relatives à Data), à copier dans le mod.</summary>
    public HashSet<string> Files { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Nombre d'overlays par nœud dans skee64.ini (iNumOverlays) : un overlay d'index plus grand n'existe pas
    /// sur l'acteur (Violet : Body [Ovl41]…, créés par d'autres mods pour le joueur).</summary>
    static Dictionary<string, int> ReadCounts(Context ctx)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["Body"] = 6, ["Hands"] = 3, ["Feet"] = 3, ["Face"] = 3 };
        var ini = ctx.Files.PathOf(Path.Combine("SKSE", "Plugins", "skee64.ini"));
        if (!File.Exists(ini)) return counts;
        string? section = null;
        foreach (var raw in File.ReadLines(ini))
        {
            var line = raw.Split(';')[0].Trim();
            var m = Regex.Match(line, @"^\[Overlays/(\w+)\]");
            if (m.Success) { section = m.Groups[1].Value; continue; }
            if (line.StartsWith('[')) { section = null; continue; }
            m = Regex.Match(line, @"^iNumOverlays\s*=\s*(\d+)", RegexOptions.IgnoreCase);
            if (section != null && m.Success) counts[section] = int.Parse(m.Groups[1].Value);
        }
        return counts;
    }

    /// <summary>Lueur d'un overlay pour l'aperçu (clés NiOverride 0 = couleur émissive, 1 = intensité) : « glow » (0xRRGGBB)
    /// et « glowMult », seulement si elle se voit. Peintures lumineuses à couleur noire (tatouages SlaveTats du genre
    /// Succubus) : l'aperçu ne lisait que la couleur et les montrait noires (signalement d'un joueur, 05/12).</summary>
    public static void AddGlow(JsonObject layer, IEnumerable<OverrideValue> vals)
    {
        var list = vals as IList<OverrideValue> ?? vals.ToList();
        var mult = list.LastOrDefault(v => v.Key == 1)?.Data is { } m && m.GetValueKind() == System.Text.Json.JsonValueKind.Number ? (float)m.GetValue<double>() : 0f;
        var glow = list.LastOrDefault(v => v.Key == 0)?.Data is { } g && g.GetValueKind() == System.Text.Json.JsonValueKind.Number ? unchecked((int)(long)g.GetValue<double>()) & 0xFFFFFF : 0;
        if (mult <= 0.001f || glow == 0) return;
        layer["glow"] = glow;
        layer["glowMult"] = mult;
    }

    /// <summary>« Actors\…\x.dds », « textures\… », « data/textures/… » -> « textures\Actors\…\x.dds ».</summary>
    public static string NormTexture(string path)
    {
        var p = path.Replace('/', '\\').TrimStart('\\');
        if (p.StartsWith(@"data\", StringComparison.OrdinalIgnoreCase)) p = p[5..];
        return p.StartsWith(@"textures\", StringComparison.OrdinalIgnoreCase) ? p : @"textures\" + p;
    }

    /// <summary>Vérifie en une fois (loose ou BSA) l'existence des textures de tous les presets.</summary>
    public void Prefetch(IEnumerable<Jslot> slots)
    {
        var todo = slots.SelectMany(j => j.Overrides).Where(v => v.Key == TextureKey && v.Data?.GetValueKind() == System.Text.Json.JsonValueKind.String)
            .Select(v => NormTexture(v.Data!.GetValue<string>())).Where(t => !exists.ContainsKey(t)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (todo.Count == 0) return;
        var list = Path.Combine(ctx.WorkDir, "overlay_textures.json");
        File.WriteAllText(list, System.Text.Json.JsonSerializer.Serialize(todo));
        var found = Context.PythonEngine ? JsonNode.Parse(Py.Run(ctx, "find_files.py", list))!.AsObject() : NativeTools.FindFiles(ctx, todo);
        foreach (var t in todo) exists[t] = found[t]?.GetValue<bool>() ?? false;
    }

    /// <summary>
    /// Cuit les overlays du visage dans une copie de la diffuse de la tête (NativeTools.BakeFace ; offline\bake_face.py
    /// avec GF_MOTEUR=python) :
    /// textures\GenerateFollower\&lt;plugin&gt;\&lt;FormID&gt;_visage.dds, puis fait pointer la tête du FaceGen dessus (réécriture
    /// binaire des chemins de textures, comme pour la teinte). Renvoie le chemin de la diffuse, ou null en cas d'échec.
    /// </summary>
    string? BakeFace(string faceGen, string diffuse, List<(int Index, string Tex, int? Color, float Alpha)> layers,
        string modDir, string plugin, StringBuilder report, PresetRow row)
    {
        var fid = Path.GetFileNameWithoutExtension(faceGen);
        var rel = $@"textures\GenerateFollower\{plugin}\{fid}_visage.dds";
        var job = new JsonObject
        {
            // diffuse d'un skin choisi : déjà copiée dans le mod, absente de Data
            ["base"] = File.Exists(Path.Combine(modDir, NormTexture(diffuse))) ? Path.Combine(modDir, NormTexture(diffuse)) : NormTexture(diffuse),
            ["out"] = Path.Combine(modDir, rel),
            ["layers"] = new JsonArray(layers.Select(l => (JsonNode)new JsonObject { ["tex"] = l.Tex, ["color"] = l.Color, ["alpha"] = l.Alpha }).ToArray()),
        };
        // diagnostic : GF_BAKE_RED=<ids> -> diffuse rouge vif (la diffuse cuite est-elle celle que le jeu affiche ?)
        if ((Environment.GetEnvironmentVariable("GF_BAKE_RED") ?? "").Split(',').Contains(row.Id, StringComparer.OrdinalIgnoreCase))
        {
            job["red"] = true;
            report.AppendLine(L.T("OVERLAY {0}  DIAGNOSTIC : diffuse du visage rouge vif (GF_BAKE_RED)", row.Id));
        }
        var jobPath = Path.Combine(ctx.WorkDir, "bake_face.json");
        File.WriteAllText(jobPath, job.ToJsonString());
        try
        {
            var res = Context.PythonEngine ? JsonNode.Parse(Py.Run(ctx, "bake_face.py", jobPath).Trim().Split('\n')[^1]) : NativeTools.BakeFace(ctx, job);
            foreach (var m in res?["introuvables"]?.AsArray() ?? []) report.AppendLine(L.T("OVERLAY {0}  overlay du visage introuvable : {1}", row.Id, m));
        }
        catch (GfException e)
        {
            // ex. diffuse de la tête introuvable (Liana : RSV\NordFemale\FemaleHead.dds, mod absent) : rien à peindre
            report.AppendLine(L.T("ATTENTION {0}  cuisson des overlays du visage impossible : {1}", row.Id, string.Join(" ", e.Message.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Skip(1))));
            return null;
        }
        // la diffuse d'origine (même chemin, à « textures\ » près) est remplacée partout où la tête l'utilise
        var target = NormTexture(diffuse);
        var bytes = NifPatcher.ReplaceTextures(File.ReadAllBytes(faceGen),
            t => NormTexture(t).Equals(target, StringComparison.OrdinalIgnoreCase) ? rel : null, out var n);
        if (n == 0) { report.AppendLine(L.T("ATTENTION {0}  diffuse du visage non trouvée dans le FaceGen ({1})", row.Id, diffuse)); return null; }
        File.WriteAllBytes(faceGen, bytes);
        return rel;
    }

    /// <summary>
    /// Script GF_FollowerOverlays du PNJ, ou null s'il n'a aucun overlay visible. Gardés : nœuds Body/Hands/Feet/Face
    /// [Ovl#] existants, avec une texture (slot 0) installée autre que default.dds et un alpha non nul.
    /// </summary>
    /// <param name="faceGen">FaceGen livré du PNJ (null s'il n'en a pas) : dit si la tête est UBE (overlays du visage gardés)</param>
    /// <param name="bake">dossier du mod et plugin : pour une tête non UBE, les overlays du visage sont cuits dans une
    /// diffuse du visage écrite dans le mod (null : ils sont retirés)</param>
    public ScriptEntry? For(Jslot j, PresetRow row, string? faceGen, StringBuilder report, (string ModDir, string Plugin)? bake = null)
    {
        // Diagnostic (visage pâle des têtes HPH au test overlays) : GF_OVL_NONE=<ids> -> pas de script ;
        // GF_OVL_NOFACE=<ids> -> overlays du visage retirés (AddOverlays et corps conservés)
        static bool In(string env, string id) => (Environment.GetEnvironmentVariable(env) ?? "").Split(',').Contains(id, StringComparer.OrdinalIgnoreCase);
        if (In("GF_OVL_NONE", row.Id)) { report.AppendLine(L.T("OVERLAY {0}  DIAGNOSTIC : aucun overlay (GF_OVL_NONE)", row.Id)); return null; }
        bool noFace = In("GF_OVL_NOFACE", row.Id);
        if (noFace) report.AppendLine(L.T("OVERLAY {0}  DIAGNOSTIC : overlays du visage retirés (GF_OVL_NOFACE)", row.Id));
        // Tête du FaceGen : normal map en espace objet (HPH, vanilla) ou non (UBE), voir plus bas
        JsonNode? head = null;
        if (faceGen != null && File.Exists(faceGen) && j.Overrides.Any(v => v.Node.StartsWith("Face", StringComparison.OrdinalIgnoreCase)))
            head = Context.PythonEngine ? JsonNode.Parse(Py.Run(ctx, "head_shader.py", faceGen)) : NativeTools.HeadShader(faceGen);
        bool msn = head?["msn"]?.GetValue<bool>() == true;
        var entries = new List<Entry>();
        var kept = new List<string>();
        var dropped = new List<string>();
        var skippedFace = new List<string>();
        var faceLayers = new List<(int Index, string Tex, int? Color, float Alpha)>();
        var beyond = new List<string>();
        foreach (var g in j.Overrides.GroupBy(v => v.Node))
        {
            var m = NodeRx.Match(g.Key);
            if (!m.Success || !counts.TryGetValue(m.Groups[1].Value, out var n)) continue;
            if (int.Parse(m.Groups[2].Value) >= n)
            {
                // emplacement au-delà de iNumOverlays (skee64.ini) : n'existe pas sur le PNJ. Souvent posé par un autre mod
                // sur le joueur (SlaveTats…) ; dit au rapport s'il porte une vraie texture visible (avant : écarté sans un mot)
                var bt = g.LastOrDefault(v => v.Key == TextureKey && v.Index == 0)?.Data;
                var ba = g.LastOrDefault(v => v.Key == AlphaKey)?.Data is { } bad && bad.GetValueKind() == System.Text.Json.JsonValueKind.Number ? (float)bad.GetValue<double>() : 1f;
                if (bt?.GetValueKind() == System.Text.Json.JsonValueKind.String && bt.GetValue<string>() is { Length: > 0 } bts && ba > 0.001f
                    && !NormTexture(bts).EndsWith(@"overlays\default.dds", StringComparison.OrdinalIgnoreCase))
                    beyond.Add($"{g.Key} ({Path.GetFileName(bts)})");
                continue;
            }
            bool isFace = m.Groups[1].Value.Equals("Face", StringComparison.OrdinalIgnoreCase);
            if (noFace && isFace) continue;
            var vals = g.ToList();
            var alpha = vals.LastOrDefault(v => v.Key == AlphaKey)?.Data is { } a ? (float)a.GetValue<double>() : 1f;
            var tex = vals.LastOrDefault(v => v.Key == TextureKey && v.Index == 0)?.Data?.GetValue<string>();
            if (alpha <= 0.001f || string.IsNullOrWhiteSpace(tex) || NormTexture(tex).EndsWith(@"overlays\default.dds", StringComparison.OrdinalIgnoreCase)) continue;
            if (!exists.GetValueOrDefault(NormTexture(tex))) { dropped.Add($"{g.Key} ({tex})"); continue; }
            // Têtes non UBE (normal map en espace objet : HPH, vanilla) : un overlay du visage par script fausse la
            // couleur du visage en jeu (thorquel, test A/B : correct sans ses overlays du visage, corps conservés ; Nora,
            // UBE, correcte avec les siens). Ils sont cuits dans une diffuse du visage propre au follower (BakeFace).
            if (msn && isFace)
            {
                var color = vals.LastOrDefault(v => v.Key == 7)?.Data is { } c ? unchecked((int)(long)c.GetValue<double>()) & 0xFFFFFF : (int?)null;
                faceLayers.Add((int.Parse(m.Groups[2].Value), NormTexture(tex), color, alpha));
                skippedFace.Add($"{g.Key} {Path.GetFileName(tex)}");
                continue;
            }

            foreach (var v in vals.GroupBy(v => (v.Key, v.Index)).Select(x => x.Last()))
            {
                if (v.Data == null || v.Key == TextureSetKey) continue;
                if (v.Key == TextureKey)
                {
                    var t = NormTexture(v.Data.GetValue<string>());
                    if (!exists.GetValueOrDefault(t)) { dropped.Add($"{g.Key} slot {v.Index} ({t})"); continue; }
                    Files.Add(t);
                    entries.Add(new Entry(g.Key, v.Key, v.Index, 0, 0f, t));
                }
                else if (IntKeys.Contains(v.Key))
                    entries.Add(new Entry(g.Key, v.Key, v.Index, unchecked((int)(long)v.Data.GetValue<double>()), 0f, ""));
                else
                    entries.Add(new Entry(g.Key, v.Key, v.Index, 0, (float)v.Data.GetValue<double>(), ""));
            }
            kept.Add($"{g.Key} {Path.GetFileName(tex)} α{alpha.ToString("0.##", CultureInfo.InvariantCulture)}");
        }
        foreach (var d in dropped) report.AppendLine(L.T("OVERLAY {0}  texture introuvable, ignoré : {1}", row.Id, d));
        if (beyond.Count > 0)
            report.AppendLine(L.T("ATTENTION {0}  overlays au-delà du nombre réglé dans skee64.ini (iNumOverlays), absents du follower : {1}", row.Id, string.Join(", ", beyond)));
        if (faceLayers.Count > 0)
        {
            var baked = bake != null && head?["diffuse"]?.GetValue<string>() is { Length: > 0 } diffuse
                ? BakeFace(faceGen!, diffuse, faceLayers.OrderBy(l => l.Index).ToList(), bake.Value.ModDir, bake.Value.Plugin, report, row)
                : null;
            report.AppendLine(L.T("OVERLAY {0}  tête non UBE : overlays du visage {1}", row.Id, baked != null
                ? L.T("cuits dans la diffuse du visage ({0}) : {1}", baked, string.Join(", ", skippedFace))
                : L.T("retirés (faussent la couleur en jeu) : {0}", string.Join(", ", skippedFace))));
        }
        if (entries.Count == 0) return null;
        report.AppendLine(L.T("OVERLAY {0}  {1} overlays : {2}", row.Id, kept.Count, string.Join(", ", kept)));
        return new ScriptEntry
        {
            Name = Script,
            Properties =
            {
                new ScriptStringListProperty { Name = "OvlNodes", Data = new ExtendedList<string>(entries.Select(e => e.Node)) },
                new ScriptIntListProperty { Name = "OvlKeys", Data = new ExtendedList<int>(entries.Select(e => e.Key)) },
                new ScriptIntListProperty { Name = "OvlIndexes", Data = new ExtendedList<int>(entries.Select(e => e.Index)) },
                new ScriptIntListProperty { Name = "OvlInts", Data = new ExtendedList<int>(entries.Select(e => e.I)) },
                new ScriptFloatListProperty { Name = "OvlFloats", Data = new ExtendedList<float>(entries.Select(e => e.F)) },
                new ScriptStringListProperty { Name = "OvlStrings", Data = new ExtendedList<string>(entries.Select(e => e.S)) },
            },
        };
    }
}
