using System.Numerics;
using System.Text;

namespace GenerateFollower;

/// <summary>
/// Transfert de peau d'une tête à une autre de disposition de texture (UV) différente, par projection : pour chaque point de la
/// texture de la tête cible, point 3D sur la tête cible, point le plus proche sur la tête source, UV de la source, texel de la
/// source. Comme « bake selected to active » de Blender. Cas d'origine (06/12) : tête d'homme COTR (UV COTR) habillée de la peau
/// Heartbreaker (faite pour la tête du jeu) pour aller avec un corps Heartbreaker, à la manière des « COTR Neck Seam Fixes ».
/// Les normal maps en espace objet (_msn) se transfèrent telles quelles quand les deux têtes sont dans le même repère.
/// Commande : outils transfert_tete &lt;source.nif&gt; &lt;cible.nif&gt; &lt;sortie&gt; [--ecrire] [--taille N] source.dds=cible_rel.dds…
/// </summary>
public static class HeadTransfer
{
    sealed record Mesh(Vector3[] V, (int A, int B, int C)[] T, Vector2[] Uv, string Name);

    static Mesh LoadMesh(string path)
    {
        var s = Nif.Load(path).Shapes.OrderByDescending(x => x.VertexCount).First();
        return new Mesh(s.Verts.ToArray(), s.Tris.Select(t => ((int)t.V1, (int)t.V2, (int)t.V3)).ToArray(),
            s.UVs.Select(u => new Vector2(u.U, u.V)).ToArray(), s.Name);
    }

    static (Vector3 Lo, Vector3 Hi) Box(Mesh m) => (m.V.Aggregate(Vector3.Min), m.V.Aggregate(Vector3.Max));

    /// <summary>Grille de triangles de la source pour trouver vite le point le plus proche.</summary>
    sealed class Grid
    {
        readonly Mesh m; readonly float cell; readonly Vector3 lo; readonly Dictionary<(int, int, int), List<int>> cells = [];
        public Grid(Mesh m, float cell)
        {
            this.m = m; this.cell = cell; lo = Box(m).Lo;
            for (int t = 0; t < m.T.Length; t++)
            {
                var (a, b, c) = m.T[t];
                var mn = Vector3.Min(m.V[a], Vector3.Min(m.V[b], m.V[c])); var mx = Vector3.Max(m.V[a], Vector3.Max(m.V[b], m.V[c]));
                var (x0, y0, z0) = Key(mn); var (x1, y1, z1) = Key(mx);
                for (int x = x0; x <= x1; x++) for (int y = y0; y <= y1; y++) for (int z = z0; z <= z1; z++)
                    (cells.TryGetValue((x, y, z), out var l) ? l : cells[(x, y, z)] = []).Add(t);
            }
        }
        (int, int, int) Key(Vector3 p) => ((int)MathF.Floor((p.X - lo.X) / cell), (int)MathF.Floor((p.Y - lo.Y) / cell), (int)MathF.Floor((p.Z - lo.Z) / cell));

        /// <summary>Point 3D le plus proche sur la surface (null au-delà de maxDist).</summary>
        public Vector3? ClosestPoint(Vector3 p, float maxDist)
        {
            var (kx, ky, kz) = Key(p);
            float best = float.MaxValue; Vector3 pt = default;
            int maxR = (int)MathF.Ceiling(maxDist / cell) + 1;
            for (int r = 0; r <= maxR; r++)
            {
                for (int x = kx - r; x <= kx + r; x++) for (int y = ky - r; y <= ky + r; y++) for (int z = kz - r; z <= kz + r; z++)
                {
                    if (Math.Max(Math.Abs(x - kx), Math.Max(Math.Abs(y - ky), Math.Abs(z - kz))) != r) continue;
                    if (!cells.TryGetValue((x, y, z), out var list)) continue;
                    foreach (var t in list)
                    {
                        var (a, b, c) = m.T[t];
                        var (q, _) = ClosestOnTriangle(p, m.V[a], m.V[b], m.V[c]);
                        float d = Vector3.DistanceSquared(p, q);
                        if (d < best) { best = d; pt = q; }
                    }
                }
                if (best < float.MaxValue && MathF.Sqrt(best) <= r * cell) break;
            }
            return best <= maxDist * maxDist ? pt : null;
        }

        /// <summary>Normale de chaque triangle de la source (pour écarter les faces orientées à l'envers).</summary>
        public Vector3[]? FaceNormals;

        /// <summary>Point le plus proche (UV source et distance), cherché dans des couronnes de cellules de plus en plus larges.
        /// Avec <paramref name="n"/> : seuls les triangles orientés dans le même sens (produit scalaire &gt; minDot) comptent,
        /// sinon le dedans de la bouche, des paupières ou de l'oreille de la source, tout proche, était pris (06/12).</summary>
        public (Vector2 Uv, float Dist) Closest(Vector3 p, float maxDist, Vector3? n = null, float minDot = 0.3f)
        {
            var (kx, ky, kz) = Key(p);
            float best = float.MaxValue; Vector2 uv = default;
            int maxR = (int)MathF.Ceiling(maxDist / cell) + 1;
            for (int r = 0; r <= maxR; r++)
            {
                for (int x = kx - r; x <= kx + r; x++) for (int y = ky - r; y <= ky + r; y++) for (int z = kz - r; z <= kz + r; z++)
                {
                    if (Math.Max(Math.Abs(x - kx), Math.Max(Math.Abs(y - ky), Math.Abs(z - kz))) != r) continue;
                    if (!cells.TryGetValue((x, y, z), out var list)) continue;
                    foreach (var t in list)
                    {
                        if (n is { } nn && FaceNormals != null && Vector3.Dot(FaceNormals[t], nn) < minDot) continue;
                        var (a, b, c) = m.T[t];
                        var (q, w) = ClosestOnTriangle(p, m.V[a], m.V[b], m.V[c]);
                        float d = Vector3.DistanceSquared(p, q);
                        if (d < best) { best = d; uv = m.Uv[a] * w.X + m.Uv[b] * w.Y + m.Uv[c] * w.Z; }
                    }
                }
                // tout point d'une couronne plus large est à plus de r × cell : on peut s'arrêter
                if (best < float.MaxValue && MathF.Sqrt(best) <= r * cell) break;
            }
            return (uv, MathF.Sqrt(best));
        }
    }

    /// <summary>Point du triangle le plus proche de p et ses poids barycentriques (Ericson, Real-Time Collision Detection).</summary>
    static (Vector3 Q, Vector3 W) ClosestOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 ab = b - a, ac = c - a, ap = p - a;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0) return (a, new(1, 0, 0));
        Vector3 bp = p - b; float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3) return (b, new(0, 1, 0));
        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0) { float v = d1 / (d1 - d3); return (a + v * ab, new(1 - v, v, 0)); }
        Vector3 cp = p - c; float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6) return (c, new(0, 0, 1));
        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0) { float w = d2 / (d2 - d6); return (a + w * ac, new(1 - w, 0, w)); }
        float va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) { float w = (d4 - d3) / ((d4 - d3) + (d5 - d6)); return (b + w * (c - b), new(0, 1 - w, w)); }
        float den = 1 / (va + vb + vc); float vv = vb * den, ww = vc * den;
        return (a + ab * vv + ac * ww, new(1 - vv - ww, vv, ww));
    }

    public static string Run(Context ctx, string srcNif, string tgtNif, string outDir, int size, bool write, IEnumerable<string> pairs,
        string? origineDir = null, string? garder = null, float proche = 0.6f)
    {
        // --garder "u,v,ru,rv;…" : ellipses (centre et rayons en UV 0-1) où la texture d'origine de la cible est gardée (r ≤ 1),
        // fondue jusqu'à 1,5 × le rayon
        var zones = (garder ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).Select(z =>
        {
            var f = z.Split(',').Select(x => float.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            return (f[0], f[1], f[2], f[3]);
        }).ToList();
        var log = new StringBuilder();
        var src = LoadMesh(File.Exists(srcNif) ? srcNif : ctx.FindMesh(srcNif) ?? srcNif);
        var tgt = LoadMesh(File.Exists(tgtNif) ? tgtNif : ctx.FindMesh(tgtNif) ?? tgtNif);
        var (sl, sh) = Box(src); var (tl, th) = Box(tgt);
        log.AppendLine(FormattableString.Invariant($"source {Path.GetFileName(srcNif)} ({src.Name}) : {src.V.Length} sommets, boîte {sl:0.0} → {sh:0.0}"));
        log.AppendLine(FormattableString.Invariant($"cible  {Path.GetFileName(tgtNif)} ({tgt.Name}) : {tgt.V.Length} sommets, boîte {tl:0.0} → {th:0.0}"));

        // Alignement : têtes du jeu rangées autour de l'origine (repère de l'os de la tête), têtes COTR à hauteur du cou
        // (z ≈ 120). Décalage des centres des boîtes, puis passes « ICP » en translation seule : décalage moyen entre les sommets
        // de la cible et leur point le plus proche sur la source (un sommet sur 7, les plus lointains écartés).
        var shift = (tl + th) / 2 - (sl + sh) / 2;
        Mesh Moved(Vector3 d) => src with { V = src.V.Select(v => v + d).ToArray() };
        var moved = Moved(shift);
        for (int it = 0; it < 6; it++)
        {
            var g0 = new Grid(moved, 1.0f);
            var pairs0 = new List<(Vector3 D, float L)>();
            for (int i = 0; i < tgt.V.Length; i += 7)
            {
                var q = g0.ClosestPoint(tgt.V[i], 4);
                if (q is { } qq) pairs0.Add((tgt.V[i] - qq, Vector3.Distance(tgt.V[i], qq)));
            }
            if (pairs0.Count == 0) break;
            var keep = pairs0.OrderBy(p => p.L).Take(pairs0.Count * 8 / 10).ToList();
            var step = keep.Aggregate(Vector3.Zero, (s, p) => s + p.D) / keep.Count;
            shift += step; moved = Moved(shift);
            if (step.Length() < 0.005f) break;
        }
        log.AppendLine(FormattableString.Invariant($"source décalée de {shift:0.000} pour se poser sur la cible"));
        src = moved;

        // correspondance par sommet de la cible (rapide), interpolée dans chaque triangle ; recherche par texel seulement pour les
        // triangles dont les trois UV source sont loin les unes des autres (le triangle chevauche un bord d'îlot de la source)
        var grid = new Grid(src, 1.0f) { FaceNormals = FaceNormalsOf(src) };
        var tN = VertexNormalsOf(tgt);
        var vUv = new Vector2[tgt.V.Length]; var vDist = new float[tgt.V.Length];
        int fallback = 0;
        System.Threading.Tasks.Parallel.For(0, tgt.V.Length, i =>
        {
            var (u, d) = grid.Closest(tgt.V[i], 6, tN[i]);
            if (d > 6) { (u, d) = grid.Closest(tgt.V[i], 6); Interlocked.Increment(ref fallback); }   // aucune face dans le même sens : la plus proche quand même
            vUv[i] = u; vDist[i] = d;
        });
        log.AppendLine($"sommets sans face de la source orientée dans le même sens : {fallback} sur {tgt.V.Length}");
        var vd = vDist.OrderBy(x => x).ToArray();
        log.AppendLine(FormattableString.Invariant($"sommets de la cible → surface source : distance médiane {vd[vd.Length / 2]:0.000}, 90 % sous {vd[(int)(vd.Length * 0.9)]:0.000}, max {vd[^1]:0.00}"));
        var map = new Vector2[size * size];
        var dist = new float[size * size];
        var covered = new bool[size * size];
        var dists = new List<float>();
        int slowTris = 0;
        foreach (var (a, b, c) in tgt.T)
        {
            float span = Math.Max(Vector2.Distance(vUv[a], vUv[b]), Math.Max(Vector2.Distance(vUv[b], vUv[c]), Vector2.Distance(vUv[a], vUv[c])));
            float tspan = Math.Max(Vector2.Distance(tgt.Uv[a], tgt.Uv[b]), Math.Max(Vector2.Distance(tgt.Uv[b], tgt.Uv[c]), Vector2.Distance(tgt.Uv[a], tgt.Uv[c])));
            bool slow = span > 4 * tspan + 0.02f;   // UV source qui sautent : bord d'îlot
            if (slow) slowTris++;
            Vector2 ua = Wrap(tgt.Uv[a]) * size, ub = Wrap(tgt.Uv[b]) * size, uc = Wrap(tgt.Uv[c]) * size;
            float area = (ub.X - ua.X) * (uc.Y - ua.Y) - (uc.X - ua.X) * (ub.Y - ua.Y);
            if (MathF.Abs(area) < 1e-9f) continue;
            int x0 = Math.Max(0, (int)MathF.Floor(MathF.Min(ua.X, MathF.Min(ub.X, uc.X)))), x1 = Math.Min(size - 1, (int)MathF.Ceiling(MathF.Max(ua.X, MathF.Max(ub.X, uc.X))));
            int y0 = Math.Max(0, (int)MathF.Floor(MathF.Min(ua.Y, MathF.Min(ub.Y, uc.Y)))), y1 = Math.Min(size - 1, (int)MathF.Ceiling(MathF.Max(ua.Y, MathF.Max(ub.Y, uc.Y))));
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    float px = x + 0.5f, py = y + 0.5f;
                    float wb = ((px - ua.X) * (uc.Y - ua.Y) - (uc.X - ua.X) * (py - ua.Y)) / area;
                    float wc = ((ub.X - ua.X) * (py - ua.Y) - (px - ua.X) * (ub.Y - ua.Y)) / area;
                    float wa = 1 - wb - wc;
                    if (wa < -0.001f || wb < -0.001f || wc < -0.001f) continue;
                    int at = y * size + x;
                    if (slow)
                    {
                        var p = tgt.V[a] * wa + tgt.V[b] * wb + tgt.V[c] * wc;
                        var pn = Vector3.Normalize(tN[a] * wa + tN[b] * wb + tN[c] * wc);
                        var (suv, d) = grid.Closest(p, 6, pn);
                        if (d > 6) (suv, d) = grid.Closest(p, 6);
                        map[at] = suv; dist[at] = d;
                    }
                    else { map[at] = vUv[a] * wa + vUv[b] * wb + vUv[c] * wc; dist[at] = vDist[a] * wa + vDist[b] * wb + vDist[c] * wc; }
                    covered[at] = true;
                }
        }
        log.AppendLine($"triangles au bord d'un îlot de la source (calcul par texel) : {slowTris} sur {tgt.T.Length}");
        for (int i = 0; i < covered.Length; i++) if (covered[i]) dists.Add(dist[i]);
        dists.Sort();
        log.AppendLine(FormattableString.Invariant($"projection : {dists.Count} texels ({100.0 * dists.Count / covered.Length:0}% de la texture) ; distance tête cible → source médiane {dists[dists.Count / 2]:0.000}, 90 % sous {dists[(int)(dists.Count * 0.9)]:0.000}, 99 % sous {dists[(int)(dists.Count * 0.99)]:0.000}, max {dists[^1]:0.00}"));
        // marge autour des îlots (le filtrage des textures lit au-delà du bord)
        for (int pass = 0; pass < 24; pass++)
        {
            var add = new List<(int, Vector2)>();
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    int at = y * size + x; if (covered[at]) continue;
                    foreach (var n in new[] { at - 1, at + 1, at - size, at + size })
                        if (n >= 0 && n < covered.Length && covered[n] && Math.Abs(n % size - x) <= 1) { add.Add((at, map[n])); break; }
                }
            if (add.Count == 0) break;
            foreach (var (at, v) in add) { map[at] = v; covered[at] = true; }
        }

        int written = 0;
        var done = new Dictionary<(string, bool), string>(); // même source, même format : copie du fichier déjà écrit (7 teints)
        foreach (var pair in pairs)
        {
            var parts = pair.Split('=', 2);
            if (parts.Length != 2) { log.AppendLine("paire illisible : " + pair); continue; }
            var srcTex = parts[0]; var rel = parts[1];
            var srcPath = File.Exists(srcTex) ? srcTex : ctx.Files.PathOf(srcTex);
            if (srcPath == null || !File.Exists(srcPath)) { log.AppendLine("texture source absente : " + srcTex); continue; }
            bool normal = rel.Contains("_msn", StringComparison.OrdinalIgnoreCase) || rel.EndsWith("_n.dds", StringComparison.OrdinalIgnoreCase);
            log.AppendLine($"   {srcTex} → {rel}{(normal ? " (normale, non compressée)" : "")}");
            if (!write) continue;
            if (done.TryGetValue((srcPath.ToLowerInvariant(), normal), out var already))
            {
                var dstCopy = Path.Combine(outDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dstCopy)!);
                File.Copy(already, dstCopy, true); written++; continue;
            }
            var img = Dds.Decode(srcPath);
            // marges de la source (hors des îlots d'UV) remplies par la couleur de peau la plus proche : la texture Heartbreaker a
            // des marges roses et blanches (et la signature de l'auteur), lues au bord des îlots (point blanc près de l'oreille)
            DilateIslands(img, src);
            var outImg = new Dds.Image(size, size, new byte[size * size * 4]);
            for (int i = 0; i < map.Length; i++)
            {
                if (!covered[i]) continue;
                var px = Bilinear(img, map[i]);
                outImg.Rgba[i * 4] = px.R; outImg.Rgba[i * 4 + 1] = px.G; outImg.Rgba[i * 4 + 2] = px.B; outImg.Rgba[i * 4 + 3] = px.A;
            }
            // Là où la tête source est loin de la cible (oreilles, dedans de la bouche : formes différentes, la projection y
            // mélange les surfaces), retour progressif à la texture d'origine de la cible (même chemin dans Data), recolorée au
            // ton moyen de la projection (facteurs par canal mesurés là où la projection est sûre). Normales : mélange simple.
            // texture d'origine : --origine <dossier> d'abord (Data contient peut-être déjà un essai précédent), sinon Data
            var origPathFound = (origineDir ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).Select(d => Path.Combine(d, rel)).FirstOrDefault(File.Exists)
                ?? ctx.Files.PathOf(rel);
            if (origPathFound is { } origPath && File.Exists(origPath))
            {
                var orig = Dds.Decode(origPath);
                if (orig.Width != size) orig = Dds.Resize(orig, size, size, premultiply: false);
                log.AppendLine($"      texture d'origine : {origPath}");
                // seuils : au-delà de « proche » (défaut 0,6 unité), retour progressif jusqu'à proche + 0,6. Avec 0,3 / 0,7 (0.2),
                // la mâchoire et le côté du nez (formes HPH / COTR à 0,3-0,6 l'une de l'autre) mélangeaient deux peaux et deux
                // normales : traits sombres en jeu (06/12). Normales : jamais de mélange par la distance, seulement dans --garder.
                float near = proche, far = proche + 0.6f;
                var k = new double[] { 1, 1, 1 };
                if (!normal)
                {
                    double[] sp = new double[3], so = new double[3];
                    for (int i = 0; i < map.Length; i++)
                        if (covered[i] && dist[i] < near) for (int ch = 0; ch < 3; ch++) { sp[ch] += outImg.Rgba[i * 4 + ch]; so[ch] += orig.Rgba[i * 4 + ch]; }
                    for (int ch = 0; ch < 3; ch++) k[ch] = so[ch] > 0 ? sp[ch] / so[ch] : 1;
                }
                int blended = 0;
                for (int i = 0; i < map.Length; i++)
                {
                    if (!covered[i]) continue;
                    float t = normal ? 0 : Math.Clamp((dist[i] - near) / (far - near), 0, 1); t = t * t * (3 - 2 * t);
                    // zones gardées (--garder) : traits du visage dont la forme diffère (bouche COTR plus bas que celle de HPH :
                    // lèvres peintes au-dessus de la bouche en jeu, 06/12) ; ellipse en UV, fondu sur la moitié extérieure
                    float u = (i % size + 0.5f) / size, v = (i / size + 0.5f) / size;
                    foreach (var (cu, cv, ru, rv) in zones)
                    {
                        float r = MathF.Sqrt(MathF.Pow((u - cu) / ru, 2) + MathF.Pow((v - cv) / rv, 2));
                        float kz = Math.Clamp((1.5f - r) / 0.5f, 0, 1); kz = kz * kz * (3 - 2 * kz);
                        t = MathF.Max(t, kz);
                    }
                    if (t <= 0) continue;
                    blended++;
                    if (normal)
                    {
                        Vector3 N(byte[] px, int at) => new(px[at] / 127.5f - 1, px[at + 1] / 127.5f - 1, px[at + 2] / 127.5f - 1);
                        var n = Vector3.Normalize(Vector3.Lerp(N(outImg.Rgba, i * 4), N(orig.Rgba, i * 4), t));
                        outImg.Rgba[i * 4] = (byte)Math.Clamp((n.X + 1) * 127.5f + 0.5f, 0, 255);
                        outImg.Rgba[i * 4 + 1] = (byte)Math.Clamp((n.Y + 1) * 127.5f + 0.5f, 0, 255);
                        outImg.Rgba[i * 4 + 2] = (byte)Math.Clamp((n.Z + 1) * 127.5f + 0.5f, 0, 255);
                    }
                    else
                        for (int ch = 0; ch < 3; ch++)
                            outImg.Rgba[i * 4 + ch] = (byte)Math.Clamp(outImg.Rgba[i * 4 + ch] * (1 - t) + orig.Rgba[i * 4 + ch] * k[ch] * t + 0.5f, 0, 255);
                    outImg.Rgba[i * 4 + 3] = (byte)Math.Clamp(outImg.Rgba[i * 4 + 3] * (1 - t) + orig.Rgba[i * 4 + 3] * t + 0.5f, 0, 255);
                }
                log.AppendLine(FormattableString.Invariant($"      zones éloignées (> {near} unité) : {blended} texels repris de la texture d'origine, recolorée ×{k[0]:0.00} {k[1]:0.00} {k[2]:0.00}"));
            }
            var dst = Path.Combine(outDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            if (normal) Dds.WriteRgbaMips(dst, outImg); else Dds.WriteBc7(dst, outImg, mipmaps: true);
            done[(srcPath.ToLowerInvariant(), normal)] = dst;
            written++;
        }
        log.AppendLine(write ? $"{written} texture(s) écrite(s) dans {outDir}" : "(rien écrit : ajouter --ecrire)");
        return log.ToString();
    }

    /// <summary>Pixels hors des îlots d'UV du maillage remplacés par le pixel d'îlot le plus proche (passes de voisinage).</summary>
    static void DilateIslands(Dds.Image img, Mesh m)
    {
        int w = img.Width, h = img.Height;
        var inside = new bool[w * h];
        foreach (var (a, b, c) in m.T)
        {
            Vector2 ua = Wrap(m.Uv[a]) * new Vector2(w, h), ub = Wrap(m.Uv[b]) * new Vector2(w, h), uc = Wrap(m.Uv[c]) * new Vector2(w, h);
            float area = (ub.X - ua.X) * (uc.Y - ua.Y) - (uc.X - ua.X) * (ub.Y - ua.Y);
            if (MathF.Abs(area) < 1e-9f) continue;
            int x0 = Math.Max(0, (int)MathF.Floor(MathF.Min(ua.X, MathF.Min(ub.X, uc.X))) - 1), x1 = Math.Min(w - 1, (int)MathF.Ceiling(MathF.Max(ua.X, MathF.Max(ub.X, uc.X))) + 1);
            int y0 = Math.Max(0, (int)MathF.Floor(MathF.Min(ua.Y, MathF.Min(ub.Y, uc.Y))) - 1), y1 = Math.Min(h - 1, (int)MathF.Ceiling(MathF.Max(ua.Y, MathF.Max(ub.Y, uc.Y))) + 1);
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    float px = x + 0.5f, py = y + 0.5f;
                    float wb = ((px - ua.X) * (uc.Y - ua.Y) - (uc.X - ua.X) * (py - ua.Y)) / area;
                    float wc = ((ub.X - ua.X) * (py - ua.Y) - (px - ua.X) * (ub.Y - ua.Y)) / area;
                    // un pixel de bord compte comme dedans : tolérance d'un demi-pixel environ
                    float tol = 1.0f / MathF.Max(MathF.Abs(area), 1);
                    if (1 - wb - wc >= -tol && wb >= -tol && wc >= -tol) inside[y * w + x] = true;
                }
        }
        var fill = (bool[])inside.Clone();
        for (int pass = 0; pass < 64; pass++)
        {
            var add = new List<(int At, int From)>();
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int at = y * w + x; if (fill[at]) continue;
                    if (x > 0 && fill[at - 1]) add.Add((at, at - 1));
                    else if (x < w - 1 && fill[at + 1]) add.Add((at, at + 1));
                    else if (y > 0 && fill[at - w]) add.Add((at, at - w));
                    else if (y < h - 1 && fill[at + w]) add.Add((at, at + w));
                }
            if (add.Count == 0) break;
            foreach (var (at, from) in add) { Array.Copy(img.Rgba, from * 4, img.Rgba, at * 4, 4); fill[at] = true; }
        }
    }

    static Vector3[] FaceNormalsOf(Mesh m) => m.T.Select(t =>
    {
        var n = Vector3.Cross(m.V[t.B] - m.V[t.A], m.V[t.C] - m.V[t.A]);
        return n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : Vector3.Zero;
    }).ToArray();

    /// <summary>Normales par sommet (somme des faces, sommets soudés par position : les coutures d'UV ne cassent pas la moyenne).</summary>
    static Vector3[] VertexNormalsOf(Mesh m)
    {
        var fn = FaceNormalsOf(m);
        var byPos = new Dictionary<(long, long, long), Vector3>();
        (long, long, long) K(Vector3 v) => ((long)MathF.Round(v.X * 1000), (long)MathF.Round(v.Y * 1000), (long)MathF.Round(v.Z * 1000));
        for (int t = 0; t < m.T.Length; t++)
            foreach (var i in new[] { m.T[t].A, m.T[t].B, m.T[t].C })
                byPos[K(m.V[i])] = byPos.GetValueOrDefault(K(m.V[i])) + fn[t];
        return m.V.Select(v => byPos.TryGetValue(K(v), out var s) && s.LengthSquared() > 1e-12f ? Vector3.Normalize(s) : Vector3.UnitY).ToArray();
    }

    static Vector2 Wrap(Vector2 uv) => new(uv.X - MathF.Floor(uv.X), uv.Y - MathF.Floor(uv.Y));

    static (byte R, byte G, byte B, byte A) Bilinear(Dds.Image img, Vector2 uv)
    {
        uv = Wrap(uv);
        float x = uv.X * img.Width - 0.5f, y = uv.Y * img.Height - 0.5f;
        int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
        float fx = x - x0, fy = y - y0;
        float At(int px, int py, int ch) => img.Rgba[(Math.Clamp(py, 0, img.Height - 1) * img.Width + Math.Clamp(px, 0, img.Width - 1)) * 4 + ch];
        byte Ch(int ch) => (byte)Math.Clamp((At(x0, y0, ch) * (1 - fx) + At(x0 + 1, y0, ch) * fx) * (1 - fy) + (At(x0, y0 + 1, ch) * (1 - fx) + At(x0 + 1, y0 + 1, ch) * fx) * fy + 0.5f, 0, 255);
        return (Ch(0), Ch(1), Ch(2), Ch(3));
    }
}
