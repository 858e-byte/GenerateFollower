using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;

namespace GenerateFollower;

/// <summary>
/// Rapport de diagnostic à joindre à un retour de bêta : installation (jeu, SKSE, mods requis en jeu, gestionnaire de
/// mods, corps et tête), outils, presets et verdicts, dernières erreurs. ZIP dans le dossier de sortie :
/// GF_Diagnostic_&lt;date&gt;.zip = diagnostic.txt + rapport du dernier build + erreurs des têtes et du Builder.
/// Écrit en anglais (lu par le support, quel que soit le joueur) ; nom d'utilisateur Windows remplacé par &lt;user&gt;.
/// Rien n'est envoyé : le joueur joint le ZIP lui-même.
/// </summary>
public static class SupportReport
{
    /// <summary>Version de l'application (InformationalVersion du projet, ex. 0.9.0-beta).</summary>
    public static string Version => typeof(SupportReport).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "?";

    /// <summary>Fichier des erreurs du Builder (requêtes en échec), joint au rapport.</summary>
    public static string ErrorLog(Context ctx) => Path.Combine(ctx.WorkDir, "builder_errors.log");

    public static void LogError(Context ctx, string what)
    {
        try { File.AppendAllText(ErrorLog(ctx), $"{DateTime.Now:s}  {what}{Environment.NewLine}"); } catch { }
    }

    /// <summary>Nom proposé pour le ZIP du rapport (GF_Diagnostic_&lt;date&gt;.zip).</summary>
    public static string DefaultName() => $"GF_Diagnostic_{DateTime.Now:yyyyMMdd_HHmm}.zip";

    /// <summary>
    /// Journal de l'application (app.log), à côté des réglages : work\ en mode portable, sinon %LOCALAPPDATA%\GenerateFollower
    /// (exe dans un dossier non modifiable). Le rapport le cherchait seulement dans work\ et le sautait sans rien dire.
    /// </summary>
    public static string AppLogPath(string root)
    {
        var settingsDir = Path.GetDirectoryName(Settings.FilePath(root))!;
        var dir = settingsDir.Equals(root, StringComparison.OrdinalIgnoreCase) ? Path.Combine(root, "work") : settingsDir;
        return Path.Combine(Context.Dir(dir), "app.log");
    }

    /// <summary>
    /// Écrit le ZIP dans le dossier de sortie et renvoie (chemin du ZIP, texte de diagnostic.txt, journaux absents ou
    /// illisibles : chemins à joindre à la main, vide si tout y est). « Exporter… » de la fenêtre en copie le ZIP ailleurs.
    /// </summary>
    public static (string Zip, string Text, List<string> Missing) Create(Context ctx)
    {
        var logs = new[] { (Path.Combine(ctx.WorkDir, "rapport_build.txt"), "last_build_report.txt", false),
                           (Path.Combine(ctx.WorkDir, "heads_offline_erreurs.txt"), "head_errors.txt", false),
                           (Path.Combine(ctx.WorkDir, "builder_errors.log"), "builder_errors.log", false),
                           (AppLogPath(ctx.Root), "app.log", true) };
        var contents = new List<(string Name, string Content)>();
        var missing = new List<string>();
        var status = new StringBuilder();
        foreach (var (path, name, needed) in logs)
        {
            // journaux du build et des têtes : absents tant que rien n'a été construit, c'est normal ; app.log doit exister
            if (!File.Exists(path))
            {
                status.AppendLine($"{name,-28} not found ({path})");
                if (needed) missing.Add(path);
                continue;
            }
            var (ok, content) = ReadShared(path);
            contents.Add((name, Anonymize(Tail(content, 200_000))));
            status.AppendLine($"{name,-28} {(ok ? "included" : "UNREADABLE")} ({path})");
            if (!ok) missing.Add(path);
        }
        var text = Anonymize(Build(ctx) + Environment.NewLine + "== Logs" + Environment.NewLine + status);
        var zip = Path.Combine(ctx.DistDir, DefaultName());
        if (File.Exists(zip)) File.Delete(zip);
        using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            void Add(string name, string content)
            {
                using var w = new StreamWriter(z.CreateEntry(name).Open(), new UTF8Encoding(false));
                w.Write(content);
            }
            Add("diagnostic.txt", text);
            foreach (var (name, content) in contents) Add(name, content);
        }
        return (zip, text, missing);
    }

    /// <summary>
    /// Lecture d'un journal que l'application tient ouvert en écriture (app.log : LogWriter, FileShare.ReadWrite).
    /// File.ReadAllText n'accepte pas d'écrivain en même temps : « The process cannot access the file … app.log because
    /// it is being used by another process » au rapport de diagnostic (signalement d'un joueur, 09/12, 1.4.1).
    /// Renvoie (lu, contenu) : un journal illisible est signalé au joueur au lieu d'arrêter le rapport.
    /// </summary>
    static (bool Ok, string Content) ReadShared(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new StreamReader(fs, Encoding.UTF8);
            return (true, r.ReadToEnd());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { return (false, $"({Path.GetFileName(path)} unreadable: {e.Message})"); }
    }

    static string Build(Context ctx)
    {
        var sb = new StringBuilder();
        void Line(string label, object? value) => sb.AppendLine($"{label,-28} {value}");
        void Head(string title) { sb.AppendLine(); sb.AppendLine($"== {title}"); }
        string Yes(bool b) => b ? "yes" : "NO";
        var s = ctx.Settings;
        var game = Path.GetDirectoryName(ctx.DataDir) ?? "";

        sb.AppendLine($"GenerateFollower {Version} - diagnostic report - {DateTime.Now:yyyy-MM-dd HH:mm}");
        Head("System");
        Line("Windows", RuntimeInformation.OSDescription);
        Line(".NET", RuntimeInformation.FrameworkDescription);
        Line("UI language", $"{L.Lang} (setting: {(s.Language == "" ? "auto" : s.Language)}, Windows: {System.Globalization.CultureInfo.CurrentUICulture.Name})");
        Line("Application folder", ctx.Root);
        Line("Settings file", Settings.FilePath(ctx.Root));

        Head("Game");
        Line("Data folder", ctx.DataDir);
        Line("SkyrimSE.exe", FileVersion(Path.Combine(game, "SkyrimSE.exe")));
        Line("SKSE (skse64_loader.exe)", FileVersion(Path.Combine(game, "skse64_loader.exe")));
        Line("Active plugins", ctx.ActivePlugins.Count);

        Head("Needed in game by the generated followers");
        // SKSE\Plugins : Data, ou un mod sous MO2 lu directement
        bool Plugin(string dll) => ctx.Files.Find(Path.Combine("SKSE", "Plugins", dll)) != null;
        Line("SKSE", Yes(File.Exists(Path.Combine(game, "skse64_loader.exe"))));
        Line("RaceMenu (skee64.dll)", Yes(Plugin("skee64.dll")) + $", RaceMenu.esp active: {Yes(ctx.ActivePlugins.Contains("RaceMenu.esp"))}");
        Line("PapyrusUtil", Yes(Plugin("PapyrusUtil.dll")));
        Line("UIExtensions.esp", Yes(ctx.ActivePlugins.Contains("UIExtensions.esp")));
        Line("UBE_AllRace.esp", Yes(ctx.ActivePlugins.Contains("UBE_AllRace.esp")));
        Line("High Poly Head.esm", Yes(ctx.ActivePlugins.Contains("High Poly Head.esm")));
        Line("RaceCompatibility.esm", Yes(ctx.ActivePlugins.Contains("RaceCompatibility.esm")));

        Head("Body and head");
        Line("Detected", ctx.Bodies.Summary);
        Line("Warning", ctx.Bodies.Warning ?? "-");

        Head("Mod manager");
        Line("Manager", s.ModManager);
        Line("Mods folder", $"{s.ResolvedModsDir()} (exists: {Yes(Directory.Exists(s.ResolvedModsDir()))})");
        var indexPath = ModIndex.IndexPath(ctx);
        if (File.Exists(indexPath))
            Line("Indexed mods", JsonNode.Parse(File.ReadAllText(indexPath))?["mods"]?.AsObject().Count);
        if (s.Mo2Instance() is { } inst)
        {
            var list = Mo2.ReadModList(s.ResolvedMo2ProfileDir());
            var (pl, seen) = list != null ? Mo2.PluginsInData(inst, list, ctx.Files) : (0, 0);
            Line("MO2 instance", inst.Dir);
            Line("MO2 profile", s.ResolvedMo2ProfileDir());
            Line("Started from MO2 (usvfs)", Yes(Mo2.UnderVfs()));
            Line("Mode", ctx.Files.Direct ? $"direct (mods read in the MO2 folder, {ctx.Files.Roots.Count} roots)" : "Data only");
            Line("Enabled mods", list?.Enabled.Count);
            Line("Their plugins seen in Data", $"{seen}/{pl}");
            Line("Warning", (list != null ? Mo2.DataWarning(inst, list, ctx.Files) : "modlist.txt not found") ?? "-");
        }
        Line("Archives folder", s.ResolvedArchivesDir() == "" ? "-" : s.ResolvedArchivesDir());

        Head("Tools");
        Line("Engine", Context.PythonEngine ? "python (GF_MOTEUR=python)" : "built-in (.NET)");
        Line("7-Zip (optional fallback)", $"{s.ResolvedSevenZip()} (exists: {Yes(File.Exists(s.ResolvedSevenZip()))})");
        Line("ffmpeg (optional fallback for voices)", Environment.GetEnvironmentVariable("PATH")?.Split(';').Any(d => File.Exists(Path.Combine(d.Trim().Trim('"'), "ffmpeg.exe"))) == true ? "found in PATH" : "-");
        string? webview;
        try { AppResources.PrepareWebView2(ctx.Root); webview = Microsoft.Web.WebView2.Core.CoreWebView2Environment.GetAvailableBrowserVersionString(null); }
        catch (Exception e) when (e is not OutOfMemoryException) { webview = null; }
        Line("WebView2 (Windows)", webview ?? "not found (browser used)");
        Line("3D view (OpenGL)", Native.HeadView.Report ?? "-");
        Line("Update check", $"{UpdateCheck.State} (setting: {(s.UseUpdateCheck ? "on" : "off")})");
        if (Context.PythonEngine)
        {
            Line("Python", s.ResolvedPython());
            Line("texconv", $"{s.ResolvedTexconv(ctx.DataDir)} (exists: {Yes(File.Exists(s.ResolvedTexconv(ctx.DataDir)))})");
            Line("PyNifly", s.ResolvedPyNifly(ctx.Root));
            try { foreach (var l in Py.Run(ctx, "env_check.py").Split('\n', StringSplitOptions.RemoveEmptyEntries)) Line("  " + l.Split(':')[0], l[(l.IndexOf(':') + 1)..].Trim()); }
            catch (Exception e) { Line("  Python check", "FAILED: " + e.Message.Split('\n')[0]); }
        }
        var papyrus = Path.Combine(game, "Papyrus Compiler", "PapyrusCompiler.exe");
        Line("Papyrus compiler", File.Exists(papyrus) ? "yes (Creation Kit)" : "no (shipped .pex used)");

        Head("Presets");
        Line("CharGen presets (.jslot)", ctx.Files.Enumerate(Context.PresetsRel, "*.jslot", recursive: true).Count);
        Line("CharGen heads (.nif)", ctx.Files.Enumerate(Context.CharGenRel, "*.nif", recursive: true).Count);
        if (File.Exists(ctx.CsvPath))
        {
            var rows = PresetTable.Read(ctx.CsvPath);
            Line("Scanned", $"{rows.Count}, included {rows.Count(r => r.Inclure)}, UBE {rows.Count(r => r.Race.StartsWith("00UBE_", StringComparison.OrdinalIgnoreCase))}");
            Line("Scan status", string.Join(", ", rows.GroupBy(r => r.Statut.Split(' ')[0]).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} {g.Count()}")));
        }
        foreach (var (file, label, key) in new[] { ("verdicts.json", "Verdicts", "niveau"), ("validation.json", "Reviews", "status") })
        {
            var p = Path.Combine(ctx.WorkDir, file);
            if (!File.Exists(p)) continue;
            var o = JsonNode.Parse(File.ReadAllText(p))!.AsObject();
            Line(label, string.Join(", ", o.Select(kv => kv.Value?[key]?.GetValue<string>() ?? "?").GroupBy(x => x).Select(g => $"{g.Key} {g.Count()}")));
        }

        Head("Settings (settings.json)");
        var settingsFile = Settings.FilePath(ctx.Root);
        var settingsText = File.Exists(settingsFile) ? File.ReadAllText(settingsFile).Trim() : null;
        sb.AppendLine(settingsText == null ? "(none: all values detected)" : settingsText == "" ? "(empty file: portable mode, all values detected)" : settingsText);
        return sb.ToString();
    }

    static string FileVersion(string path)
    {
        if (!File.Exists(path)) return "NOT FOUND";
        var v = System.Diagnostics.FileVersionInfo.GetVersionInfo(path);
        return string.IsNullOrEmpty(v.FileVersion) ? "found" : v.FileVersion;
    }

    static string Tail(string s, int max) => s.Length <= max ? s : "…" + s[^max..];

    /// <summary>Nom d'utilisateur Windows retiré des chemins (dossier utilisateur et nom seul).</summary>
    static string Anonymize(string s)
    {
        var user = Environment.UserName;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        s = s.Replace(home, @"C:\Users\<user>", StringComparison.OrdinalIgnoreCase)
             .Replace(home.Replace(@"\", @"\\"), @"C:\\Users\\<user>", StringComparison.OrdinalIgnoreCase);
        return user.Length >= 3 ? s.Replace(user, "<user>", StringComparison.OrdinalIgnoreCase) : s;
    }
}
