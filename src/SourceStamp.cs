namespace GenerateFollower;

/// <summary>
/// Empreinte des sources d'un fichier produit (teinte, tête de l'aperçu…) : chemin, taille et date de chaque source,
/// gardée à côté de la sortie (« &lt;sortie&gt;.src »). La sortie est refaite dès que l'empreinte diffère, dans un sens
/// comme dans l'autre. Avant (1.4.0), on comparait seulement « source plus récente que la sortie » : un preset ou un
/// export remplacé par un fichier à date plus ancienne (téléchargé, sorti d'une archive) gardait l'ancienne teinte et
/// l'ancien visage, même après avoir supprimé le follower (signalement d'un joueur, 05/12).
/// </summary>
public static class SourceStamp
{
    /// <summary>Empreinte des fichiers (null ou absent compte aussi) et de valeurs libres (donneur choisi…).</summary>
    public static string Of(IEnumerable<string?> paths, params string?[] extra)
        => string.Join("\n", paths.Select(p => p == null ? "-"
                : File.Exists(p) ? $"{Path.GetFullPath(p).ToLowerInvariant()}|{new FileInfo(p).Length}|{File.GetLastWriteTimeUtc(p).Ticks}"
                : $"{Path.GetFullPath(p).ToLowerInvariant()}|absent")
            .Concat(extra.Select(e => "=" + e)));

    /// <summary>La sortie existe et a été faite à partir de ces sources.</summary>
    public static bool Fresh(string output, string stamp)
    {
        var src = output + ".src";
        try { return File.Exists(output) && File.Exists(src) && File.ReadAllText(src) == stamp; }
        catch (IOException) { return false; }
    }

    public static void Save(string output, string stamp)
    {
        try { File.WriteAllText(output + ".src", stamp); } catch (IOException) { }
    }
}
