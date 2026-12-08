using System.Text;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Skyrim;

namespace GenerateFollower;

/// <summary>
/// Raccord du cou d'une race : textures de la tête (diffuse de chaque teint, brillance _s, sous-peau _sk) recolorées près du cou
/// pour rejoindre celles du corps de la race, avec le fondu de <see cref="SkinGloss"/> (correction entière au raccord, nulle
/// sur le visage). Cas d'origine (06/12) : hommes COTR, tête « Neck Seam Fixes - BnP » (faite pour une peau BnP) sur un corps
/// HIMBO à peau Heartbreaker : ligne au cou. Mesure : moyenne des couleurs le long de l'anneau du cou de la tête et du corps.
/// Écrit seulement dans le dossier de sortie (textures\… au même chemin, à installer comme un mod après les autres).
/// Commande : outils raccord &lt;race&gt; &lt;M|F&gt; &lt;dossier de sortie&gt; [--ecrire]
/// </summary>
public static class NeckMatch
{
    record Tex(string Role, string Rel, string Path);

    public static string Run(Context ctx, string raceId, string sex, string outDir, bool write)
    {
        var log = new StringBuilder();
        bool female = sex.StartsWith("F", StringComparison.OrdinalIgnoreCase);
        var race = ctx.Find<IRaceGetter>(raceId) ?? throw new GfException("race introuvable : " + raceId);

        // ---- tête : headpart Face de la race pour ce sexe, maillage et textures de son shader
        var faceKey = (female ? race.HeadData?.Female : race.HeadData?.Male)?.HeadParts
            .Select(h => ctx.Cache.TryResolve<IHeadPartGetter>(h.Head.FormKey, out var hp) ? hp : null)
            .FirstOrDefault(h => h?.Type == HeadPart.TypeEnum.Face);
        var headRel = faceKey?.Model?.File?.DataRelativePath.Path ?? throw new GfException("tête de la race introuvable");
        var headNif = ctx.FindMesh(headRel) ?? throw new GfException("maillage introuvable : " + headRel);
        var headShape = Nif.Load(headNif).Shapes.OrderByDescending(s => s.VertexCount).First();
        var headDiffuse = Norm(headShape.Texture("Diffuse"));
        log.AppendLine($"tête : {headRel} (forme {headShape.Name}, diffuse {headDiffuse})");

        // ---- corps : pièce de corps de la peau de la race (race ou race d'armure), maillage et TextureSet
        if (!ctx.Cache.TryResolve<IArmorGetter>(race.Skin.FormKey, out var skin)) throw new GfException("peau de la race introuvable");
        IArmorAddonGetter? bodyAa = null;
        foreach (var l in skin.Armature)
            if (ctx.Cache.TryResolve<IArmorAddonGetter>(l.FormKey, out var aa) && Skins.AppliesTo(ctx, skin, aa, race)
                && ((aa.BodyTemplate?.FirstPersonFlags ?? 0) & BipedObjectFlag.Body) != 0) { bodyAa = aa; break; }
        if (bodyAa == null) throw new GfException("pièce de corps introuvable");
        var bodyRel = (female ? bodyAa.WorldModel?.Female : bodyAa.WorldModel?.Male)?.File?.DataRelativePath.Path ?? throw new GfException("maillage du corps absent");
        var bodyNif = ctx.FindMesh(bodyRel) ?? throw new GfException("maillage introuvable : " + bodyRel);
        var txKey = (female ? bodyAa.SkinTexture?.Female : bodyAa.SkinTexture?.Male)?.FormKeyNullable;
        var bodyTs = txKey is { } tk && ctx.Cache.TryResolve<ITextureSetGetter>(tk, out var ts) ? ts : null;
        var bodyShape = Nif.Load(bodyNif).Shapes.OrderByDescending(s => s.VertexCount).First();
        string BodyTex(string? fromSet, string slot) => Norm(string.IsNullOrEmpty(fromSet) ? bodyShape.Texture(slot) : fromSet);
        var bodyD = BodyTex(bodyTs?.Diffuse?.DataRelativePath.Path, "Diffuse");
        var bodyS = BodyTex(bodyTs?.BacklightMaskOrSpecular?.DataRelativePath.Path, "Specular");
        var bodySk = BodyTex(bodyTs?.GlowOrDetailMap?.DataRelativePath.Path, "SoftLighting");
        log.AppendLine($"corps : {bodyRel} (forme {bodyShape.Name}) ; TextureSet {bodyTs?.EditorID ?? "(celle du maillage)"} : {bodyD} | {bodyS} | {bodySk}");

        var head = SkinGloss.Load(headNif, Path.GetFileName(headShape.Texture("Diffuse").Replace('/', '\\')), lowest: true)
            ?? throw new GfException("anneau du cou de la tête introuvable");
        var body = SkinGloss.Load(bodyNif, Path.GetFileName(bodyShape.Texture("Diffuse").Replace('/', '\\')), lowest: false)
            ?? throw new GfException("anneau du cou du corps introuvable");
        log.AppendLine($"anneaux : tête {head.Ring.Count} sommets, corps {body.Ring.Count} sommets");

        // ---- textures de la tête : diffuse de chaque teint (même dossier, même nom + _0002…), _s, _sk
        // GF_RACCORD_TETE=<dossier> : textures prises d'abord dans ce dossier (même chemin relatif), pour mesurer un essai avant
        // de l'installer (têtes COTR projetées depuis Heartbreaker, 06/12)
        var trial = Environment.GetEnvironmentVariable("GF_RACCORD_TETE");
        string? Find(string rel) => trial is { Length: > 0 } && File.Exists(Path.Combine(trial, rel)) ? Path.Combine(trial, rel)
            : ctx.Files.PathOf(rel) is { } p && File.Exists(p) ? p : null;
        var dir = Path.GetDirectoryName(headDiffuse)!;
        var stem = Path.GetFileNameWithoutExtension(headDiffuse);
        var diffuses = new List<string> { headDiffuse };
        for (int i = 1; i <= 40; i++) { var r = Path.Combine(dir, $"{stem}_{i:D4}.dds"); if (Find(r) != null) diffuses.Add(r); }
        var headS = Norm(headShape.Texture("Specular"));
        var headSk = Norm(FirstNonEmpty(headShape.Texture("SoftLighting"), headShape.Texture("RimLighting"), headShape.Texture("Glow")));

        var bodyDImg = Load(Find(bodyD), "corps diffuse", log);
        var bodySImg = Load(Find(bodyS), "corps _s", log);
        var bodySkImg = Load(Find(bodySk), "corps _sk", log);
        if (bodyDImg == null) throw new GfException("diffuse du corps illisible : " + bodyD);
        var target = Mean(bodyDImg, body);
        log.AppendLine($"corps au cou : couleur {Fmt(target)}" + (bodySImg != null ? $", brillance {Fmt(Mean(bodySImg, body))}" : "") + (bodySkImg != null ? $", sous-peau {Fmt(Mean(bodySkImg, body))}" : ""));

        // ---- forme et éclairage au raccord : pour chaque sommet de l'anneau du corps, le sommet le plus proche de l'anneau de
        // la tête (même repère : pièces de tête et corps sont dans l'espace du personnage). Écart = marche visible ; angle entre
        // normales des normal maps (espace objet, même convention des deux côtés) = ligne d'éclairage même à couleur égale.
        var pairs = body.Ring.Select(b => (B: b, H: head.Ring.MinBy(h => System.Numerics.Vector3.DistanceSquared(head.Verts[h], body.Verts[b])))).ToList();
        var gaps = pairs.Select(p => System.Numerics.Vector3.Distance(head.Verts[p.H], body.Verts[p.B])).ToList();
        int normalsWritten = 0;
        log.AppendLine(FormattableString.Invariant($"forme au cou : écart tête / corps moyen {gaps.Average():0.00}, max {gaps.Max():0.00} (unités du jeu)"));
        var headN = FirstNonEmpty(headShape.Texture("Normal"));
        var bodyN = Norm(string.IsNullOrEmpty(bodyTs?.NormalOrGloss?.DataRelativePath.Path) ? bodyShape.Texture("Normal") : bodyTs!.NormalOrGloss!.DataRelativePath.Path);
        if (Find(Norm(headN)) is { } hnPath && Find(bodyN) is { } bnPath)
        {
            var hn = Dds.DecodeNear(hnPath, 2048); var bn = Dds.DecodeNear(bnPath, 2048);
            System.Numerics.Vector3 At(Dds.Image img, SkinGloss.Mesh m, int i)
            {
                int x = Math.Clamp((int)((m.Uv[i].U - Math.Floor(m.Uv[i].U)) * img.Width), 0, img.Width - 1);
                int y = Math.Clamp((int)((m.Uv[i].V - Math.Floor(m.Uv[i].V)) * img.Height), 0, img.Height - 1);
                int at = (y * img.Width + x) * 4;
                return System.Numerics.Vector3.Normalize(new(img.Rgba[at] / 127.5f - 1, img.Rgba[at + 1] / 127.5f - 1, img.Rgba[at + 2] / 127.5f - 1));
            }
            var angles = pairs.Select(p => Math.Acos(Math.Clamp(System.Numerics.Vector3.Dot(At(hn, head, p.H), At(bn, body, p.B)), -1, 1)) * 180 / Math.PI).ToList();
            log.AppendLine(FormattableString.Invariant($"éclairage au cou : angle entre normales tête ({Norm(headN)}) et corps ({bodyN}) moyen {angles.Average():0.0}°, max {angles.Max():0.0}°"));
            // Correction (hommes COTR sur HIMBO, 06/12 : 11° en moyenne, 27° au plus) : à chaque sommet de l'anneau de la tête,
            // écart entre la normale du corps (sommet du corps le plus proche) et celle de la tête ; cet écart est étalé sur la
            // tête avec le fondu de SkinGloss puis ajouté à chaque texel (les détails de la peau restent). Même chose pour les
            // autres normal maps de la tête dans le même dossier (teints d'âge, rugosité).
            if (angles.Average() >= 3)
            {
                var deltas = new Dictionary<int, System.Numerics.Vector3>();
                foreach (var h in head.Ring)
                {
                    var b = body.Ring.MinBy(x => System.Numerics.Vector3.DistanceSquared(body.Verts[x], head.Verts[h]));
                    deltas[h] = At(bn, body, b) - At(hn, head, h);
                }
                var field = DeltaField(head, deltas, 1024);
                var msnDir = Path.GetDirectoryName(Norm(headN))!;
                var normals = new List<string> { Norm(headN) };
                foreach (var extra in new[] { "MaleHeadComplexion_Age40_msn.dds", "MaleHeadComplexion_Age50_msn.dds", "MaleHeaddetail_rough01_msn.dds", "MaleHeaddetail_msn.dds",
                                              "FemaleHeadComplexion_Age40_msn.dds", "FemaleHeadComplexion_Age50_msn.dds", "FemaleHeaddetail_rough01_msn.dds" })
                    if (Find(Path.Combine(msnDir, extra)) != null) normals.Add(Path.Combine(msnDir, extra));
                foreach (var rel in normals.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    log.AppendLine($"   normale {rel} : ramenée vers celle du corps près du cou");
                    if (!write) continue;
                    var img = Dds.Decode(Find(rel)!);
                    for (int y = 0; y < img.Height; y++)
                        for (int x = 0; x < img.Width; x++)
                        {
                            var d = Sample(field, 1024, (x + 0.5) / img.Width, (y + 0.5) / img.Height);
                            if (d.LengthSquared() < 1e-8f) continue;
                            int at = (y * img.Width + x) * 4;
                            var n = new System.Numerics.Vector3(img.Rgba[at] / 127.5f - 1, img.Rgba[at + 1] / 127.5f - 1, img.Rgba[at + 2] / 127.5f - 1);
                            n = System.Numerics.Vector3.Normalize(n + d);
                            img.Rgba[at] = (byte)Math.Clamp((n.X + 1) * 127.5f + 0.5f, 0, 255);
                            img.Rgba[at + 1] = (byte)Math.Clamp((n.Y + 1) * 127.5f + 0.5f, 0, 255);
                            img.Rgba[at + 2] = (byte)Math.Clamp((n.Z + 1) * 127.5f + 0.5f, 0, 255);
                        }
                    var dst = Path.Combine(outDir, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                    Dds.WriteRgbaMips(dst, img);   // non compressé : une recompression a déjà faussé des normal maps
                    normalsWritten++;
                }
            }
        }

        // ---- couleur point par point : la moyenne sur tout l'anneau peut être juste alors que la tête est plus claire devant et
        // plus sombre sur les côtés (hommes COTR, 06/12). Couleur moyennée sur un petit voisinage (grain de la peau ignoré).
        var headDImg = Load(Find(headDiffuse), "tête diffuse", log);
        Dictionary<int, System.Numerics.Vector3>? colorDeltas = null;
        if (headDImg != null)
        {
            colorDeltas = [];
            var diffs = new List<double>();
            foreach (var h in head.Ring)
            {
                var b = body.Ring.MinBy(x => System.Numerics.Vector3.DistanceSquared(body.Verts[x], head.Verts[h]));
                var d = Blur(bodyDImg, body, b) - Blur(headDImg, head, h);
                colorDeltas[h] = d;
                diffs.Add(Math.Max(Math.Abs(d.X), Math.Max(Math.Abs(d.Y), Math.Abs(d.Z))));
            }
            diffs.Sort();
            log.AppendLine(FormattableString.Invariant($"couleur point par point au cou : écart moyen {diffs.Average():0.0}, médian {diffs[diffs.Count / 2]:0.0}, 90 % sous {diffs[(int)(diffs.Count * 0.9)]:0.0}, max {diffs.Max():0.0} (sur 255, plus grand canal)"));
        }

        var mask = SkinGloss.Mask(head, 1024);
        int written = 0;
        void Fix(string rel, double[] goal, string what)
        {
            var src = Find(rel);
            if (src == null) { log.AppendLine($"   {what} : {rel} absente"); return; }
            var img = Dds.Decode(src);
            var now = Mean(img, head);
            var k = new double[3];
            for (int c = 0; c < 3; c++) k[c] = now[c] < 1 ? 1 : goal[c] / now[c];
            // écart invisible (moins de 4 % et moins de 4 sur 255 sur chaque canal) : texture laissée telle quelle
            bool needed = Enumerable.Range(0, 3).Any(c => Math.Abs(k[c] - 1) >= 0.04 && Math.Abs(goal[c] - now[c]) >= 4);
            log.AppendLine($"   {what} {rel} : tête au cou {Fmt(now)} -> facteurs {string.Join(" / ", k.Select(x => x.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)))}{(needed ? "" : " (écart invisible, gardée)")}");
            if (!write || !needed) return;
            for (int y = 0; y < img.Height; y++)
                for (int x = 0; x < img.Width; x++)
                {
                    double t = SkinGloss.Bilinear(mask, 1024, (x + 0.5) / img.Width, (y + 0.5) / img.Height);
                    if (t <= 0) continue;
                    int at = (y * img.Width + x) * 4;
                    for (int c = 0; c < 3; c++) img.Rgba[at + c] = (byte)Math.Clamp(img.Rgba[at + c] * (1 + (k[c] - 1) * t) + 0.5, 0, 255);
                }
            var dst = Path.Combine(outDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            Dds.WriteBc7(dst, img, mipmaps: true);
            written++;
        }
        // Diffuse de chaque teint : correction point par point (écart local de chaque sommet de l'anneau, étalé avec le fondu)
        // si l'écart local est visible ; sinon la correction globale ci-dessus (facteurs par canal) suffit.
        void FixLocal(string rel)
        {
            var src = Find(rel);
            if (src == null) { log.AppendLine($"   diffuse {rel} : absente"); return; }
            var near = Dds.DecodeNear(src, 2048);
            var deltas = new Dictionary<int, System.Numerics.Vector3>();
            var diffs = new List<double>();
            foreach (var h in head.Ring)
            {
                var b = body.Ring.MinBy(x => System.Numerics.Vector3.DistanceSquared(body.Verts[x], head.Verts[h]));
                var d = Blur(bodyDImg, body, b) - Blur(near, head, h);
                deltas[h] = d;
                diffs.Add(Math.Max(Math.Abs(d.X), Math.Max(Math.Abs(d.Y), Math.Abs(d.Z))));
            }
            log.AppendLine(FormattableString.Invariant($"   diffuse {rel} : écart local moyen {diffs.Average():0.0}, max {diffs.Max():0.0} -> corrigée point par point"));
            if (!write) return;
            var field = DeltaField(head, deltas, 1024);
            var img = Dds.Decode(src);
            for (int y = 0; y < img.Height; y++)
                for (int x = 0; x < img.Width; x++)
                {
                    var d = Sample(field, 1024, (x + 0.5) / img.Width, (y + 0.5) / img.Height);
                    if (d.LengthSquared() < 0.01f) continue;
                    int at = (y * img.Width + x) * 4;
                    img.Rgba[at] = (byte)Math.Clamp(img.Rgba[at] + d.X + 0.5f, 0, 255);
                    img.Rgba[at + 1] = (byte)Math.Clamp(img.Rgba[at + 1] + d.Y + 0.5f, 0, 255);
                    img.Rgba[at + 2] = (byte)Math.Clamp(img.Rgba[at + 2] + d.Z + 0.5f, 0, 255);
                }
            var dst = Path.Combine(outDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            Dds.WriteBc7(dst, img, mipmaps: true);
            written++;
        }
        log.AppendLine("tête :");
        bool local = colorDeltas != null && colorDeltas.Values.Select(d => Math.Max(Math.Abs(d.X), Math.Max(Math.Abs(d.Y), Math.Abs(d.Z)))).Average() >= 6;
        foreach (var d in diffuses) { if (local) FixLocal(d); else Fix(d, target, "diffuse"); }
        if (bodySImg != null && headS.Length > 0) Fix(headS, Mean(bodySImg, body), "brillance");
        // sous-peau (_sk) : souvent un seul canal côté corps (BC4) et trois côté tête : pas comparable canal par canal ; montrée
        // seulement (hommes COTR, 06/12 : 90 contre 83 sur le canal rouge, proche)
        if (bodySkImg != null && headSk.Length > 0 && Find(headSk) is { } hsk)
            log.AppendLine($"   sous-peau {headSk} : tête au cou {Fmt(Mean(Dds.DecodeNear(hsk, 2048), head))}, corps {Fmt(Mean(bodySkImg, body))} (non modifiée)");
        log.AppendLine(write ? $"{written + normalsWritten} texture(s) écrite(s) dans {outDir}" : "(rien écrit : ajouter --ecrire)");
        return log.ToString();
    }

    /// <summary>Écart de normale étalé sur l'espace UV de la tête : chaque sommet prend l'écart du sommet de l'anneau le plus
    /// proche, multiplié par le fondu de SkinGloss (1 au raccord, 0 sur le visage) ; îlots d'UV étendus de quelques texels.</summary>
    static System.Numerics.Vector3[] DeltaField(SkinGloss.Mesh m, Dictionary<int, System.Numerics.Vector3> ring, int size)
    {
        var weight = SkinGloss.Weights(m);
        var ringIdx = ring.Keys.ToArray();
        var perVertex = new System.Numerics.Vector3[m.Verts.Count];
        for (int i = 0; i < perVertex.Length; i++)
        {
            if (weight[i] <= 0) continue;
            var r = ringIdx.MinBy(k => System.Numerics.Vector3.DistanceSquared(m.Verts[k], m.Verts[i]));
            perVertex[i] = ring[r] * (float)weight[i];
        }
        var map = new System.Numerics.Vector3[size * size];
        var covered = new bool[size * size];
        foreach (var (a, b, c) in m.Tris)
        {
            (double U, double V) pa = m.Uv[a], pb = m.Uv[b], pc = m.Uv[c];
            double ou = Math.Floor(Math.Min(pa.U, Math.Min(pb.U, pc.U))), ov = Math.Floor(Math.Min(pa.V, Math.Min(pb.V, pc.V)));
            double ax = (pa.U - ou) * size, ay = (pa.V - ov) * size, bx = (pb.U - ou) * size, by = (pb.V - ov) * size, cx = (pc.U - ou) * size, cy = (pc.V - ov) * size;
            double area = (bx - ax) * (cy - ay) - (cx - ax) * (by - ay);
            if (Math.Abs(area) < 1e-9) continue;
            int x0 = Math.Max(0, (int)Math.Floor(Math.Min(ax, Math.Min(bx, cx)))), x1 = Math.Min(size - 1, (int)Math.Ceiling(Math.Max(ax, Math.Max(bx, cx))));
            int y0 = Math.Max(0, (int)Math.Floor(Math.Min(ay, Math.Min(by, cy)))), y1 = Math.Min(size - 1, (int)Math.Ceiling(Math.Max(ay, Math.Max(by, cy))));
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    double px = x + 0.5, py = y + 0.5;
                    double wb = ((px - ax) * (cy - ay) - (cx - ax) * (py - ay)) / area, wc = ((bx - ax) * (py - ay) - (px - ax) * (by - ay)) / area, wa = 1 - wb - wc;
                    if (wa < -0.001 || wb < -0.001 || wc < -0.001) continue;
                    map[y * size + x] = perVertex[a] * (float)wa + perVertex[b] * (float)wb + perVertex[c] * (float)wc;
                    covered[y * size + x] = true;
                }
        }
        for (int pass = 0; pass < 16; pass++)
        {
            var add = new List<(int At, System.Numerics.Vector3 V)>();
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    int at = y * size + x;
                    if (covered[at]) continue;
                    var sum = System.Numerics.Vector3.Zero; int n = 0;
                    if (x > 0 && covered[at - 1]) { sum += map[at - 1]; n++; }
                    if (x < size - 1 && covered[at + 1]) { sum += map[at + 1]; n++; }
                    if (y > 0 && covered[at - size]) { sum += map[at - size]; n++; }
                    if (y < size - 1 && covered[at + size]) { sum += map[at + size]; n++; }
                    if (n > 0) add.Add((at, sum / n));
                }
            if (add.Count == 0) break;
            foreach (var (at, v) in add) { map[at] = v; covered[at] = true; }
        }
        return map;
    }

    static System.Numerics.Vector3 Sample(System.Numerics.Vector3[] map, int size, double u, double v)
    {
        double x = u * size - 0.5, y = v * size - 0.5;
        int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
        float fx = (float)(x - x0), fy = (float)(y - y0);
        System.Numerics.Vector3 At(int px, int py) => map[Math.Clamp(py, 0, size - 1) * size + Math.Clamp(px, 0, size - 1)];
        return (At(x0, y0) * (1 - fx) + At(x0 + 1, y0) * fx) * (1 - fy) + (At(x0, y0 + 1) * (1 - fx) + At(x0 + 1, y0 + 1) * fx) * fy;
    }

    /// <summary>
    /// Teinte du visage d'un export RaceMenu au cou (outils teinte_cou &lt;export.nif&gt;) : l'image de teinte (.dds à côté)
    /// lue le long de l'anneau du cou de la tête, comparée à la couleur de peau du preset (calque SkinTone du .jslot du même
    /// nom), puis la couleur finale du jeu (b² + 2·t·b·(1−b), b = diffuse) côté tête et côté corps. Le corps reçoit la couleur
    /// de peau ; la tête, l'image de teinte : si elles diffèrent au cou, la ligne vient de la teinte et pas des textures.
    /// </summary>
    public static string TintAtNeck(Context ctx, string exportNif, string raceId)
    {
        var log = new StringBuilder();
        var tintPath = Path.ChangeExtension(exportNif, ".dds");
        var name = Path.GetFileNameWithoutExtension(exportNif);
        var jslotPath = ctx.PresetPath(name);
        int? tone = File.Exists(jslotPath) ? Jslot.Load(jslotPath).SkinTone : null;
        var nif = Nif.Load(exportNif);
        SkinGloss.Mesh? head = null; string? headDiffuse = null;
        foreach (var s in nif.Shapes.OrderByDescending(s => s.VertexCount))
        {
            var d = Path.GetFileName(s.Texture("Diffuse").Replace('/', '\\'));
            if (!d.Contains("head", StringComparison.OrdinalIgnoreCase)) continue;
            head = SkinGloss.Load(exportNif, d, lowest: true);
            headDiffuse = Norm(s.Texture("Diffuse"));
            if (head != null) break;
        }
        if (head == null) return "tête ou anneau du cou introuvable dans " + exportNif;
        var tint = Dds.Decode(tintPath);
        var t = Mean(tint, head);
        log.AppendLine($"{name} : teinte au cou {Fmt(t)} (image {tint.Width}x{tint.Height})" + (tone is { } c ? $" ; couleur de peau du preset {(c >> 16) & 255} {(c >> 8) & 255} {c & 255}" : " ; couleur de peau inconnue"));
        // dispersion de la teinte le long du cou
        var pts = head.Ring.Select(i => Blur(tint, head, i)).ToList();
        log.AppendLine(FormattableString.Invariant($"   teinte le long du cou : R {pts.Min(p => p.X):0}-{pts.Max(p => p.X):0}, G {pts.Min(p => p.Y):0}-{pts.Max(p => p.Y):0}, B {pts.Min(p => p.Z):0}-{pts.Max(p => p.Z):0}"));
        // reste du visage (tous les sommets) : la teinte est-elle plus sombre partout ?
        var all = new System.Numerics.Vector3();
        for (int i = 0; i < head.Verts.Count; i += 7) all += Blur(tint, head, i);
        all /= (head.Verts.Count + 6) / 7;
        log.AppendLine(FormattableString.Invariant($"   teinte moyenne sur tout le visage : {all.X:0} {all.Y:0} {all.Z:0}"));
        // couleur finale au cou, tête et corps
        if (tone is { } tc && headDiffuse != null && ctx.Files.PathOf(headDiffuse) is { } hd && File.Exists(hd)
            && ctx.Find<IRaceGetter>(raceId) is { } race && ctx.Cache.TryResolve<IArmorGetter>(race.Skin.FormKey, out var skin))
        {
            var b = Mean(Dds.DecodeNear(hd, 2048), head);
            double F(double bb, double tt) { bb /= 255; tt /= 255; return 255 * (bb * bb + 2 * tt * bb * (1 - bb)); }
            double[] toneRgb = [(tc >> 16) & 255, (tc >> 8) & 255, tc & 255];
            var headFinal = Enumerable.Range(0, 3).Select(k => F(b[k], k == 0 ? t[0] : k == 1 ? t[1] : t[2])).ToArray();
            var bodyFinal = Enumerable.Range(0, 3).Select(k => F(b[k], toneRgb[k])).ToArray();
            log.AppendLine($"   couleur finale au cou (même diffuse {Fmt(b)}) : tête {Fmt(headFinal)}, corps {Fmt(bodyFinal)}");
        }
        return log.ToString();
    }

    /// <summary>Réglages du shader de la plus grande forme de chaque .nif (outils shader_nif &lt;nif&gt;…) : type, brillance, force et
    /// couleur du reflet, éclairage doux / de bord, drapeaux. À textures égales, ils changent le rendu de la peau.</summary>
    /// <summary>Toutes les formes de chaque .nif (outils formes_nif &lt;nif&gt;…) : sommets, type de shader, drapeaux, textures.</summary>
    public static string ShapesInfo(IEnumerable<string> nifs)
    {
        var log = new StringBuilder();
        foreach (var path in nifs)
        {
            log.AppendLine($"== {Path.GetFileName(path)}");
            foreach (var s in Nif.Load(path).Shapes)
            {
                var l = s.Shader as NiflySharp.Blocks.BSLightingShaderProperty;
                log.AppendLine($"   {s.Name}  [{s.Block}] {s.VertexCount} sommets  shader {(l != null ? l.ShaderType.ToString() : s.Shader?.GetType().Name ?? "-")}"
                    + (l != null ? $"  fl1 {l.ShaderFlags_SSPF1}  fl2 {l.ShaderFlags_SSPF2}" : ""));
                foreach (var t in s.Textures.Where(t => t.Value.Length > 0)) log.AppendLine($"      {t.Key} = {t.Value}");
            }
        }
        return log.ToString();
    }

    public static string ShaderInfo(IEnumerable<string> nifs)
    {
        var log = new StringBuilder();
        foreach (var path in nifs)
        {
            var s = Nif.Load(path).Shapes.OrderByDescending(x => x.VertexCount).First();
            log.AppendLine($"== {Path.GetFileName(path)} (forme {s.Name})");
            if (s.Shader is not NiflySharp.Blocks.BSLightingShaderProperty l) { log.AppendLine("   pas de BSLightingShaderProperty"); continue; }
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            // tous les nombres et couleurs du shader (noms de NiflySharp), sans deviner les noms
            foreach (var p in l.GetType().GetProperties().Where(p => p.GetIndexParameters().Length == 0)
                         .Where(p => p.PropertyType == typeof(float) || p.PropertyType.Name.StartsWith("Color") || p.PropertyType.IsEnum && p.Name.Contains("ShaderType")))
            {
                object? v; try { v = p.GetValue(l); } catch { continue; }
                var text = v switch
                {
                    float f => f.ToString("0.###", inv),
                    null => "-",
                    _ when v.GetType().Name.StartsWith("Color") => string.Join(" ", v.GetType().GetFields().Select(fi => fi.GetValue(v) is float c ? c.ToString("0.##", inv) : "")),
                    _ => v.ToString()!,
                };
                log.AppendLine($"   {p.Name} = {text}");
            }
            log.AppendLine($"   drapeaux 1 : {l.ShaderFlags_SSPF1}");
            log.AppendLine($"   drapeaux 2 : {l.ShaderFlags_SSPF2}");
        }
        return log.ToString();
    }

    /// <summary>Différence de luminosité entre deux textures de même taille (outils diff_dds &lt;a&gt; &lt;b&gt; &lt;png&gt; [nif]) : écart par
    /// bande horizontale, image (gris = pareil, clair = b plus clair, x4), et, avec le .nif de la tête, écart le long de
    /// l'anneau du cou et à 1, 2, 4, 8 unités au-dessus (où une retouche « neck seam » a peint son dégradé).</summary>
    public static string DiffDds(string pa, string pb, string png, string? headNif)
    {
        var a = Dds.Decode(pa); var b = Dds.Decode(pb);
        if (a.Width != b.Width || a.Height != b.Height) b = Dds.Resize(b, a.Width, a.Height, premultiply: false);
        var log = new StringBuilder();
        var outImg = new Dds.Image(a.Width, a.Height, new byte[a.Width * a.Height * 4]);
        var rows = new double[a.Height];
        for (int y = 0; y < a.Height; y++)
            for (int x = 0; x < a.Width; x++)
            {
                int i = (y * a.Width + x) * 4;
                double d = (b.Rgba[i] + b.Rgba[i + 1] + b.Rgba[i + 2] - a.Rgba[i] - a.Rgba[i + 1] - a.Rgba[i + 2]) / 3.0;
                rows[y] += Math.Abs(d) / a.Width;
                byte v = (byte)Math.Clamp(128 + d * 4, 0, 255);
                outImg.Rgba[i] = outImg.Rgba[i + 1] = outImg.Rgba[i + 2] = v; outImg.Rgba[i + 3] = 255;
            }
        for (int k = 0; k < 16; k++)
            log.AppendLine(FormattableString.Invariant($"bande {k,2} : écart moyen {rows.Skip(k * a.Height / 16).Take(a.Height / 16).Average(),5:0.0}"));
        Dds.WritePng(png, outImg);
        log.AppendLine("image : " + png);
        if (headNif != null)
        {
            var shape = Nif.Load(headNif).Shapes.OrderByDescending(s => s.VertexCount).First();
            var m = SkinGloss.Load(headNif, Path.GetFileName(shape.Texture("Diffuse").Replace('/', '\\')), lowest: true);
            if (m != null)
            {
                var ringPos = m.Ring.Select(i => m.Verts[i]).ToArray();
                foreach (var band in new[] { 0.0, 1, 2, 4, 8, 12 })
                {
                    var idx = Enumerable.Range(0, m.Verts.Count).Where(i =>
                    {
                        double best = ringPos.Min(r => System.Numerics.Vector3.Distance(r, m.Verts[i]));
                        return Math.Abs(best - band) <= 0.5;
                    }).ToList();
                    if (idx.Count == 0) continue;
                    double sa = 0, sb = 0;
                    foreach (var i in idx) { var va = Blur(a, m, i); var vb = Blur(b, m, i); sa += (va.X + va.Y + va.Z) / 3; sb += (vb.X + vb.Y + vb.Z) / 3; }
                    log.AppendLine(FormattableString.Invariant($"à {band,4:0} unité(s) du raccord ({idx.Count} sommets) : a {sa / idx.Count:0.0}, b {sb / idx.Count:0.0}, écart {(sb - sa) / idx.Count:+0.0;-0.0}"));
                }
            }
        }
        return log.ToString();
    }

    static string FirstNonEmpty(params string[] s) => s.FirstOrDefault(x => !string.IsNullOrEmpty(x)) ?? "";

    /// <summary>« textures\… » relatif à Data.</summary>
    static string Norm(string p)
    {
        if (string.IsNullOrEmpty(p)) return "";
        p = p.Replace('/', '\\').TrimStart('\\');
        if (p.StartsWith(@"data\", StringComparison.OrdinalIgnoreCase)) p = p[5..];
        return p.StartsWith(@"textures\", StringComparison.OrdinalIgnoreCase) ? p : @"textures\" + p;
    }

    static Dds.Image? Load(string? path, string what, StringBuilder log)
    {
        if (path == null) { log.AppendLine($"   {what} : absente"); return null; }
        try { return Dds.DecodeNear(path, 2048); } catch (Exception e) when (e is not OutOfMemoryException) { log.AppendLine($"   {what} : illisible ({e.Message})"); return null; }
    }

    /// <summary>Couleur moyenne (R, G, B) le long de l'anneau du cou.</summary>
    static double[] Mean(Dds.Image img, SkinGloss.Mesh m)
    {
        var sum = new double[3];
        foreach (var i in m.Ring)
        {
            int x = Math.Clamp((int)((m.Uv[i].U - Math.Floor(m.Uv[i].U)) * img.Width), 0, img.Width - 1);
            int y = Math.Clamp((int)((m.Uv[i].V - Math.Floor(m.Uv[i].V)) * img.Height), 0, img.Height - 1);
            for (int c = 0; c < 3; c++) sum[c] += img.Rgba[(y * img.Width + x) * 4 + c];
        }
        return sum.Select(s => s / m.Ring.Count).ToArray();
    }

    /// <summary>Couleur (0-255) autour du texel d'un sommet : moyenne d'un carré de 1/64 de la texture.</summary>
    static System.Numerics.Vector3 Blur(Dds.Image img, SkinGloss.Mesh m, int i)
    {
        int cx = Math.Clamp((int)((m.Uv[i].U - Math.Floor(m.Uv[i].U)) * img.Width), 0, img.Width - 1);
        int cy = Math.Clamp((int)((m.Uv[i].V - Math.Floor(m.Uv[i].V)) * img.Height), 0, img.Height - 1);
        // GF_RACCORD_FLOU=<pixels> : rayon du voisinage (essai), sinon 2 pixels. Ne jamais l'élargir : à 16 pixels (1/128 de
        // 2048), le carré débordait de l'îlot d'UV du cou et l'écart mesuré montait à 30 sur 255 au lieu de 4 (06/12) ; la
        // correction tirée de cette mesure aurait éclairci le bord de la tête et créé la ligne qu'elle devait effacer.
        int r = int.TryParse(Environment.GetEnvironmentVariable("GF_RACCORD_FLOU"), out var fr) ? Math.Max(0, fr) : 2;
        var sum = System.Numerics.Vector3.Zero; int n = 0;
        for (int y = Math.Max(0, cy - r); y <= Math.Min(img.Height - 1, cy + r); y++)
            for (int x = Math.Max(0, cx - r); x <= Math.Min(img.Width - 1, cx + r); x++)
            {
                int at = (y * img.Width + x) * 4;
                sum += new System.Numerics.Vector3(img.Rgba[at], img.Rgba[at + 1], img.Rgba[at + 2]); n++;
            }
        return sum / n;
    }

    static string Fmt(double[] v) => string.Join(" ", v.Select(x => Math.Round(x).ToString(System.Globalization.CultureInfo.InvariantCulture)));
}
