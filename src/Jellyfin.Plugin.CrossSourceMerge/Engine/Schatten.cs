using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.CrossSourceMerge.Engine;

/// <summary>
/// Shadow library: if a source is missing, the entry stays in the target tree.
/// What was never there gets a small placeholder so that Jellyfin
/// keeps the entry.
/// </summary>
public static class Schatten
{
    private const int ProbeSekunden = 8;

    /// <summary>
    /// Roots that are currently unreachable. A dead network mount is checked
    /// with a time limit, otherwise the whole run hangs on it.
    /// </summary>
    public static HashSet<string> ToteWurzeln(IEnumerable<Quelle> quellen, ILogger log)
    {
        var tot = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pfad in quellen.Select(q => q.Pfad).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.Ordinal))
        {
            if (!Erreichbar(pfad))
            {
                tot.Add(pfad.TrimEnd(Path.DirectorySeparatorChar));
            }
        }

        if (tot.Count > 0)
        {
            log.LogWarning("Not reachable: {Wurzeln}", string.Join(", ", tot));
        }

        return tot;
    }

    /// <summary>Reachability check with a time limit. An empty folder counts as unreachable.</summary>
    public static bool Erreichbar(string pfad)
    {
        try
        {
            // An empty folder is a mount point without its mount (NAS off,
            // share not mounted): treating it as reachable would read every
            // title in it as removed.
            var aufgabe = Task.Run(() => Directory.Exists(pfad) && Directory.EnumerateFileSystemEntries(pfad).Any());
            return aufgabe.Wait(TimeSpan.FromSeconds(ProbeSekunden)) && aufgabe.Result;
        }
        catch (AggregateException)
        {
            return false;
        }
    }

    /// <summary>Does the path lie in a dead source (or below it)?</summary>
    public static bool Geschuetzt(string pfad, IReadOnlySet<string> tot)
    {
        foreach (var w in tot)
        {
            if (pfad.Equals(w, StringComparison.Ordinal) ||
                pfad.StartsWith(w + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Entries in the target tree whose link points into a dead shadow source.
    /// Only the link itself is read - the dead mount is not touched.
    /// </summary>
    public static Dictionary<string, string> Pfade(
        string wurzel,
        bool istSerie,
        IReadOnlySet<string> tot,
        ILogger log)
    {
        var treffer = new Dictionary<string, string>(StringComparer.Ordinal);
        if (tot.Count == 0 || !Directory.Exists(wurzel))
        {
            return treffer;
        }

        var werkordner = new List<string>();
        try
        {
            werkordner.AddRange(Directory.GetDirectories(wurzel));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return treffer;
        }

        foreach (var ordner in werkordner)
        {
            var unter = new List<string> { ordner };
            if (istSerie)
            {
                try
                {
                    // Only one level: season folders. No recursion that would
                    // follow dead links.
                    unter.AddRange(Directory.GetDirectories(ordner));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }
            }

            foreach (var u in unter)
            {
                IEnumerable<string> dateien;
                try
                {
                    dateien = Directory.GetFiles(u);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                foreach (var f in dateien)
                {
                    var ziel = LinkZiel(f);
                    if (ziel is null)
                    {
                        continue;
                    }

                    if (Geschuetzt(ziel, tot))
                    {
                        treffer[f] = ziel;
                    }
                }
            }
        }

        if (treffer.Count > 0)
        {
            log.LogInformation("Shadow: {Anzahl} entries stay in place", treffer.Count);
        }

        return treffer;
    }

    /// <summary>
    /// Is the entry a link whose target no longer exists? Jellyfin counts
    /// such an entry as a file it cannot open and drops the episode, so the
    /// title looks missing although its name is in the tree.
    /// </summary>
    public static bool ToterVerweis(string pfad)
    {
        try
        {
            // FileInfo.Exists is unreliable here: on some file systems it
            // reports true for a link whose target is gone. Resolving the
            // link is explicit and says exactly what we need.
            var info = new FileInfo(pfad);
            if (info.LinkTarget is null)
            {
                return false;
            }

            var aufgeloest = File.ResolveLinkTarget(pfad, true);
            return aufgeloest is null || !aufgeloest.Exists;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }


    /// <summary>Containers a placeholder can be written as.</summary>
    private static readonly HashSet<string> PlatzhalterEndungen = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".m4v", ".avi", ".ts", ".m2ts", ".ogm"
    };

    /// <summary>
    /// Every entry in the target tree whose link target is gone. A source that
    /// is there is trusted: if the file is missing, it was really removed (a
    /// rebuilt filter folder, a title that left a share) and not a mount that
    /// is down - dead roots are skipped.
    /// </summary>
    public static List<string> ToteVerweise(string wurzel, bool istSerie)
    {
        var treffer = new List<string>();
        if (!Directory.Exists(wurzel))
        {
            return treffer;
        }

        string[] werk;
        try
        {
            werk = Directory.GetDirectories(wurzel);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return treffer;
        }

        foreach (var ordner in werk)
        {
            var unter = new List<string> { ordner };
            if (istSerie)
            {
                try
                {
                    unter.AddRange(Directory.GetDirectories(ordner));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }
            }

            foreach (var u in unter)
            {
                IEnumerable<string> dateien;
                try
                {
                    dateien = Directory.GetFiles(u);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                foreach (var f in dateien)
                {
                    if (ToterVerweis(f))
                    {
                        treffer.Add(f);
                    }
                }
            }
        }

        return treffer;
    }

    /// <summary>
    /// Replaces entries whose file is gone: video entries get a placeholder,
    /// a stale .strm simply goes. Jellyfin drops an episode whose file cannot
    /// be opened, so without this a title looks missing while its name is in
    /// the tree. Sources that are unreachable are left alone.
    /// </summary>
    public static int ToteVerweiseErsetzen(
        string wurzel,
        bool istSerie,
        IReadOnlyList<Quelle> quellen,
        IReadOnlySet<string> tot,
        Zustand zustand,
        string? ffmpeg,
        Laufbericht bericht,
        ILogger log)
    {
        var lebend = quellen
            .Select(q => q.Pfad)
            .Where(p => !Geschuetzt(p, tot))
            .ToList();
        if (lebend.Count == 0)
        {
            return 0;
        }

        var gefunden = ToteVerweise(wurzel, istSerie);
        log.LogInformation("Dead link check {Wurzel}: {Gefunden} links, sources {Quellen}", wurzel, gefunden.Count, string.Join(", ", lebend));

        var n = 0;
        foreach (var f in gefunden)
        {
            var ziel = LinkZiel(f);
            if (ziel is null || Geschuetzt(ziel, tot))
            {
                continue;
            }

            if (!lebend.Any(q => ziel.StartsWith(q, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var endung = Path.GetExtension(f);
            var ordnerPfad = istSerie
                ? Path.GetDirectoryName(Path.GetDirectoryName(f))
                : Path.GetDirectoryName(f);

            try
            {
                File.Delete(f);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            n++;
            if (PlatzhalterEndungen.Contains(endung) &&
                AttrappeAnlegen(f, Path.GetFileName(ordnerPfad ?? string.Empty), istSerie, zustand, ffmpeg, log))
            {
                bericht.Attrappen++;
            }
        }

        if (n > 0)
        {
            log.LogInformation("Broken links replaced: {Anzahl} in {Wurzel}", n, wurzel);
        }

        return n;
    }

    /// <summary>Target of a link, otherwise null.</summary>
    public static string? LinkZiel(string pfad)
    {
        try
        {
            var info = new FileInfo(pfad);
            return info.LinkTarget is null ? null : Path.GetFullPath(info.LinkTarget, Path.GetDirectoryName(pfad)!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Smallest size of a readable placeholder. An empty container (no
    /// single frame written) stays far below it.
    /// </summary>
    public const long Mindestgroesse = 512;

    /// <summary>Is the file a usable placeholder (not an empty container)?</summary>
    public static bool Brauchbar(string pfad)
    {
        try
        {
            var info = new FileInfo(pfad);
            return info.Exists && info.Length >= Mindestgroesse;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// Swaps a link into an unreachable source for a placeholder at the same
    /// path (via <see cref="AttrappeAnlegen"/>). Only the link itself is
    /// removed - the dead mount is not touched. If no placeholder can be
    /// written, the link is put back as it was.
    /// </summary>
    public static bool AttrappeErsetzen(
        string ziel,
        string werkSchluessel,
        bool istSerie,
        Zustand zustand,
        string? ffmpeg,
        ILogger log)
    {
        string? alt;
        try
        {
            alt = new FileInfo(ziel).LinkTarget;
            if (alt is null)
            {
                return false;
            }

            File.Delete(ziel);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }

        if (AttrappeAnlegen(ziel, werkSchluessel, istSerie, zustand, ffmpeg, log))
        {
            return true;
        }

        try
        {
            if (File.Exists(ziel))
            {
                File.Delete(ziel);
            }

            File.CreateSymbolicLink(ziel, alt);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            log.LogWarning("Link {Ziel} could not be restored: {Fehler}", ziel, ex.Message);
        }

        return false;
    }

    /// <summary>
    /// Placeholder for a title that was never there. It carries the same
    /// container, the same codecs, the same resolution and the same number
    /// of audio tracks as the original - only short, with a black image.
    /// Jellyfin therefore sees the same entry whether the NAS is on or off.
    /// </summary>
    public static bool AttrappeAnlegen(
        string ziel,
        string werkSchluessel,
        bool istSerie,
        Zustand zustand,
        string? ffmpeg,
        ILogger log)
    {
        if (string.IsNullOrWhiteSpace(ffmpeg) || !File.Exists(ffmpeg))
        {
            log.LogWarning("Placeholder for {Ziel}: no ffmpeg found", ziel);
            return false;
        }

        var werte = zustand.ManifestWerte(istSerie ? "series" : "movie", werkSchluessel);

        if (Bauen(ziel, werte, ffmpeg, log))
        {
            return true;
        }

        // The recorded codec is not available in this ffmpeg build (e.g. no
        // AV1 encoder). h264/aac always works.
        if (!string.Equals(werte.Videocodec, "h264", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(werte.Audiocodec, "aac", StringComparison.OrdinalIgnoreCase))
        {
            log.LogWarning(
                "Placeholder for {Ziel}: {Videocodec}/{Audiocodec} not encodable, falling back to h264/aac",
                ziel,
                werte.Videocodec,
                werte.Audiocodec);

            return Bauen(ziel, werte with { Videocodec = "h264", Audiocodec = "aac" }, ffmpeg, log);
        }

        return false;
    }

    private static bool Bauen(string ziel, Attrappenwerte werte, string ffmpeg, ILogger log)
    {
        try
        {
            var ordner = Path.GetDirectoryName(ziel);
            if (!string.IsNullOrEmpty(ordner))
            {
                Directory.CreateDirectory(ordner);
            }

            var spuren = Math.Clamp(werte.Audiospuren, 1, 8);
            var kanaele = Math.Clamp(werte.Kanaele, 1, 8);

            var argumente = new List<string>
            {
                "-y", "-nostdin", "-loglevel", "error",
                "-f", "lavfi", "-i", $"color=c=black:s={werte.Breite}x{werte.Hoehe}:r=24"
            };

            for (var i = 0; i < spuren; i++)
            {
                argumente.AddRange(new[] { "-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo" });
            }

            argumente.AddRange(new[] { "-map", "0:v:0" });
            for (var i = 0; i < spuren; i++)
            {
                argumente.AddRange(new[] { "-map", (i + 1) + ":a:0" });
            }

            argumente.AddRange(VideoSchalter(werte.Videocodec));
            argumente.AddRange(new[]
            {
                "-c:a", Audioencoder(werte.Audiocodec),
                "-b:a", "64k", "-ac", kanaele.ToString(CultureInfo.InvariantCulture), "-ar", "48000",
                "-t", werte.Dauer.ToString(CultureInfo.InvariantCulture),
                Quote(ziel)
            });

            using var prozess = Process.Start(new ProcessStartInfo(ffmpeg, string.Join(' ', argumente))
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false
            });

            if (prozess is null)
            {
                return false;
            }

            var fehler = prozess.StandardError.ReadToEnd();
            prozess.WaitForExit();

            if (prozess.ExitCode != 0 || !Brauchbar(ziel))
            {
                log.LogWarning("Placeholder for {Ziel} failed: {Fehler}", ziel, fehler.Trim());
                return false;
            }

            log.LogInformation(
                "Placeholder {Ziel}: {Breite}x{Hoehe} {Videocodec}/{Audiocodec} {Spuren} audio, {Dauer}s",
                ziel,
                werte.Breite,
                werte.Hoehe,
                werte.Videocodec,
                werte.Audiocodec,
                spuren,
                werte.Dauer);

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            log.LogWarning("Placeholder for {Ziel} not created: {Fehler}", ziel, ex.Message);
            return false;
        }
    }

    /// <summary>ffmpeg switches for a video codec - the same codec as the source.</summary>
    private static IEnumerable<string> VideoSchalter(string? codec)
    {
        switch ((codec ?? string.Empty).ToLowerInvariant())
        {
            case "hevc":
            case "h265":
                return new[] { "-c:v", "libx265", "-preset", "ultrafast", "-crf", "51", "-pix_fmt", "yuv420p" };
            case "av1":
                return new[] { "-c:v", "libsvtav1", "-preset", "13", "-crf", "63", "-pix_fmt", "yuv420p" };
            case "vp9":
                return new[] { "-c:v", "libvpx-vp9", "-b:v", "0", "-crf", "63", "-deadline", "realtime", "-cpu-used", "8" };
            case "vp8":
                return new[] { "-c:v", "libvpx", "-b:v", "0", "-crf", "63", "-deadline", "realtime", "-cpu-used", "8" };
            case "mpeg4":
                return new[] { "-c:v", "mpeg4", "-q:v", "31", "-pix_fmt", "yuv420p" };
            case "mpeg2video":
                return new[] { "-c:v", "mpeg2video", "-q:v", "31", "-pix_fmt", "yuv420p" };
            case "mpeg1video":
                return new[] { "-c:v", "mpeg1video", "-q:v", "31", "-pix_fmt", "yuv420p" };
            case "flv1":
                return new[] { "-c:v", "flv", "-q:v", "31", "-pix_fmt", "yuv420p" };
            default:
                return new[] { "-c:v", "libx264", "-preset", "ultrafast", "-crf", "51", "-pix_fmt", "yuv420p" };
        }
    }

    /// <summary>Audio encoder with the same codec as the source where possible.</summary>
    private static string Audioencoder(string? codec)
    {
        switch ((codec ?? string.Empty).ToLowerInvariant())
        {
            case "ac3":
                return "ac3";
            case "eac3":
                return "eac3";
            case "mp3":
                return "libmp3lame";
            case "mp2":
                return "mp2";
            case "flac":
                return "flac";
            case "opus":
                return "libopus";
            case "vorbis":
                return "libvorbis";
            case "alac":
                return "alac";
            case "pcm_s16le":
            case "pcm_s24le":
                return "pcm_s16le";
            // dts, truehd and mlp cannot be encoded by every ffmpeg build;
            // ac3 is the closest that always works.
            case "dts":
            case "truehd":
            case "mlp":
                return "ac3";
            default:
                return "aac";
        }
    }

    /// <summary>
    /// Find ffmpeg - on any system. Order: configured path,
    /// the version Jellyfin ships (next to the server), PATH, then the
    /// usual install locations of the respective system.
    /// </summary>
    public static string? Ffmpeg(string? vorgabe)
    {
        if (!string.IsNullOrWhiteSpace(vorgabe) && File.Exists(vorgabe))
        {
            return vorgabe;
        }

        var name = Betriebssystem.Programm("ffmpeg");

        foreach (var ordner in new[] { AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory, "ffmpeg") })
        {
            var kandidat = Path.Combine(ordner, name);
            if (File.Exists(kandidat))
            {
                return kandidat;
            }
        }

        foreach (var pfad in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
                 .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var kandidat = Path.Combine(pfad, name);
            if (File.Exists(kandidat))
            {
                return kandidat;
            }
        }

        foreach (var kandidat in UeblicheOrte(name))
        {
            if (File.Exists(kandidat))
            {
                return kandidat;
            }
        }

        return null;
    }

    private static IEnumerable<string> UeblicheOrte(string name)
    {
        if (Betriebssystem.Windows)
        {
            return new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Jellyfin", "Server", name),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Jellyfin", "Server", "ffmpeg", name),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "ffmpeg", "bin", name)
            };
        }

        if (Betriebssystem.Mac)
        {
            return new[]
            {
                "/opt/homebrew/bin/" + name,
                "/usr/local/bin/" + name,
                "/Applications/Jellyfin.app/Contents/MacOS/" + name
            };
        }

        return new[] { "/usr/bin/" + name, "/usr/local/bin/" + name, "/usr/lib/jellyfin-ffmpeg/" + name };
    }

    private static string Quote(string wert) => "\"" + wert.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
}

/// <summary>
/// Substitute for missing episodes: the same episode from a reachable source
/// is always better than a placeholder.
/// </summary>
public sealed class Ersatzindex
{
    private readonly Dictionary<(string Werk, int Staffel, int Folge), string> _index = new();

    /// <summary>Build the index from the groups already read.</summary>
    public Ersatzindex(IReadOnlyDictionary<string, Gruppe> gruppen, IReadOnlyList<Quelle> quellen)
    {
        var erlaubt = quellen
            .Where(q => q.Art != Quellenart.Nas && Schatten.Erreichbar(q.Pfad))
            .Select(q => q.Kennung)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var g in gruppen.Values)
        {
            foreach (var (kennung, beitrag) in g.Beitraege)
            {
                if (!erlaubt.Contains(kennung))
                {
                    continue;
                }

                foreach (var (fach, dateien) in beitrag.Folgen)
                {
                    if (dateien.Count == 0)
                    {
                        continue;
                    }

                    _index.TryAdd((g.Schluessel, fach.Staffel, fach.Folge), dateien[0]);
                }
            }
        }
    }

    /// <summary>Substitute file for an episode, or null.</summary>
    public string? Fuer(string werk, int staffel, int folge)
        => _index.TryGetValue((werk, staffel, folge), out var p) ? p : null;
}
