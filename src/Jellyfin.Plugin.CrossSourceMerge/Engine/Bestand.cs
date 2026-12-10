using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.CrossSourceMerge.Engine;

/// <summary>
/// Inventory per source folder: what is there, which tag it carries,
/// and what the target name would be. This is the basis of the list
/// "Missing mappings" - one row per source folder, not per title, because
/// the same movie can come from three sources with three different tags.
/// </summary>
public static class Bestand
{
    /// <summary>
    /// How long a disk scan stays valid. The scan (folders, largest file,
    /// NFO) is the expensive part on a NAS; everything that depends on the
    /// state file (mappings, categories, ignore list) is derived fresh on
    /// every request, so a mapping no longer needs a new scan. New folders in
    /// a source show up after this time, after a run or with "Refresh".
    /// </summary>
    public static readonly TimeSpan Haltbarkeit = TimeSpan.FromMinutes(10);

    private static readonly object Sperre = new();
    private static readonly Dictionary<string, (Rohscan Scan, DateTime Stand)> Zwischen = new(StringComparer.Ordinal);
    private static (TmdbIndex Index, DateTime Stand)? _bibliothek;

    /// <summary>One source folder as found on disk - without anything from the state.</summary>
    private sealed class Rohordner
    {
        public string Pfad { get; init; } = string.Empty;

        public string Name { get; init; } = string.Empty;

        public string Medium { get; init; } = string.Empty;

        public string? NameId { get; init; }

        public (string Titel, int? Jahr) Gelesen { get; init; }

        // The NFO is read only for folders that need it, and only once.
        public Lazy<string?> NfoId { get; init; } = new(() => null);
    }

    private sealed class Rohscan
    {
        public bool Erreichbar { get; init; }

        public List<Rohordner> Ordner { get; init; } = new();

        public int OhneMedium { get; init; }
    }

    /// <summary>When the oldest scan still in use was made (null: none yet).</summary>
    public static DateTime? Gescannt
    {
        get
        {
            lock (Sperre)
            {
                return Zwischen.Count == 0 ? null : Zwischen.Values.Min(v => v.Stand);
            }
        }
    }

    /// <summary>
    /// Title index from the library, kept as long as a disk scan. Reading every
    /// movie and series from Jellyfin on every page turn was the slowest part
    /// of the list.
    /// </summary>
    public static TmdbIndex Bibliothek(Func<TmdbIndex> lesen)
    {
        lock (Sperre)
        {
            if (_bibliothek is { } alt && DateTime.UtcNow - alt.Stand < Haltbarkeit)
            {
                return alt.Index;
            }
        }

        var index = lesen();
        lock (Sperre)
        {
            _bibliothek = (index, DateTime.UtcNow);
        }

        return index;
    }

    /// <summary>Rows of one kind and the number of folders without their own medium.</summary>
    public sealed class Ergebnis
    {
        /// <summary>Rows of the list.</summary>
        public IReadOnlyList<Zeile> Zeilen { get; init; } = Array.Empty<Zeile>();

        /// <summary>Folders that hold only a stream reference (no own medium).</summary>
        public int OhneMedium { get; set; }
    }

    /// <summary>One row of the inventory list.</summary>
    public sealed class Zeile
    {
        /// <summary>Movies or series.</summary>
        public string Art { get; init; } = string.Empty;

        /// <summary>Source tag ("1 Local", "2 Stream", "3 NAS").</summary>
        public string Quelle { get; init; } = string.Empty;

        /// <summary>Full path of the source folder.</summary>
        public string Pfad { get; init; } = string.Empty;

        /// <summary>Folder name in the source.</summary>
        public string Ordner { get; init; } = string.Empty;

        /// <summary>Largest file in the folder (empty for series).</summary>
        public string? Datei { get; init; }

        /// <summary>Tag that would apply now (name, NFO or manual mapping).</summary>
        public string? IstId { get; set; }

        /// <summary>Where the tag comes from: hand, name, nfo or empty.</summary>
        public string IstHerkunft { get; set; } = string.Empty;

        /// <summary>Display name from the folder name.</summary>
        public string IstName { get; set; } = string.Empty;

        /// <summary>Year from the folder name.</summary>
        public int? IstJahr { get; set; }

        /// <summary>Provider of the stored manual mapping, if there is one.</summary>
        public string? HandAnbieter { get; set; }

        /// <summary>Tag in the provider's notation.</summary>
        public string? HandKennung { get; set; }

        /// <summary>Name from the manual mapping.</summary>
        public string? HandName { get; set; }

        /// <summary>Year from the manual mapping.</summary>
        public int? HandJahr { get; set; }

        /// <summary>Target folder name that the merge would build.</summary>
        public string Ziel { get; set; } = string.Empty;

        /// <summary>One of: zugeordnet, ohne-kennung.</summary>
        public string Status { get; set; } = string.Empty;

        /// <summary>Id is set, but the library knows no title for it yet.</summary>
        public bool OhneInfo { get; set; }

        /// <summary>Source currently not reachable.</summary>
        public bool Fehlt { get; set; }

        /// <summary>
        /// Categories set for this title. Empty means: the default category
        /// applies (or a pattern from the configuration).
        /// </summary>
        public List<string> Kategorien { get; set; } = new();
    }

    /// <summary>
    /// Discards the disk scan and the library index ("Refresh", after a run).
    /// A manual mapping does not need this: the state is read on every request.
    /// </summary>
    public static void Verwerfen()
    {
        lock (Sperre)
        {
            Zwischen.Clear();
            _bibliothek = null;
        }
    }

    private static Rohscan DiskLesen(Quelle q, ILogger log)
    {
        var erreichbar = q.Erreichbar();
        if (!erreichbar)
        {
            log.LogWarning("Inventory: source {Kennung} ({Pfad}) not reachable", q.Kennung, q.Pfad);
        }

        string[] ordner;
        try
        {
            ordner = erreichbar ? Directory.GetDirectories(q.Pfad) : Array.Empty<string>();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.LogWarning("Inventory: source {Kennung} not readable ({Fehler})", q.Kennung, ex.Message);
            ordner = Array.Empty<string>();
        }

        var liste = new List<Rohordner>();
        var ohneMedium = 0;
        foreach (var pfad in ordner.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(pfad);
            if (name.StartsWith('.'))
            {
                continue;
            }

            // Without its own medium there is nothing to map: a .strm in
            // the NAS source is a stream reference, not a NAS file.
            var medium = BesteDatei(pfad, q.Art);
            if (medium is null)
            {
                ohneMedium++;
                continue;
            }

            var nfoPfad = pfad;
            liste.Add(new Rohordner
            {
                Pfad = pfad,
                Name = name,
                Medium = medium,
                NameId = Textregeln.TmdbAusNamen(name),
                Gelesen = Lesen(name),
                NfoId = new Lazy<string?>(() => Nfo.TmdbId(nfoPfad))
            });
        }

        return new Rohscan { Erreichbar = erreichbar, Ordner = liste, OhneMedium = ohneMedium };
    }

    private static Rohscan Scan(Quelle q, bool serie, ILogger log)
    {
        var schluessel = (serie ? "series|" : "movie|") + q.Art + "|" + q.Pfad;
        lock (Sperre)
        {
            // A source that was not reachable is asked again after a minute:
            // a NAS that wakes up must not stay missing for the full time.
            if (Zwischen.TryGetValue(schluessel, out var alt)
                && DateTime.UtcNow - alt.Stand < (alt.Scan.Erreichbar ? Haltbarkeit : TimeSpan.FromMinutes(1)))
            {
                return alt.Scan;
            }
        }

        var scan = DiskLesen(q, log);
        lock (Sperre)
        {
            Zwischen[schluessel] = (scan, DateTime.UtcNow);
        }

        return scan;
    }

    /// <summary>List of all source folders of one kind.</summary>
    public static Ergebnis Ermitteln(
        PluginConfiguration cfg,
        bool serie,
        TmdbIndex index,
        Zustand zustand,
        ILogger log)
    {
        var art = serie ? "series" : "movie";

        var zusatz = new Dictionary<string, (string Titel, string? Jahr)>(StringComparer.Ordinal);
        foreach (var (schluessel, name) in zustand.Namen)
        {
            var trenner = schluessel.IndexOf('|');
            if (trenner < 0 || string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            var id = schluessel[(trenner + 1)..];
            if (id.StartsWith("tmdb:", StringComparison.Ordinal))
            {
                id = id[5..];
            }

            zusatz[id] = (name, Textregeln.DisplayYear(name));
        }

        foreach (var z in zustand.Zuordnungen.Values)
        {
            if (Textregeln.Kennung(z) is { } tag && !string.IsNullOrWhiteSpace(z.Name))
            {
                zusatz[tag] = (z.Name!, z.Jahr?.ToString(CultureInfo.InvariantCulture));
            }
        }

        var zeilen = new List<Zeile>();
        var ohneMedium = 0;
        var handSuche = Zustand.HandSuche(zustand.Zuordnungen);
        foreach (var q in MergeLauf.Quellen(cfg, serie))
        {
            var scan = Scan(q, serie, log);
            var erreichbar = scan.Erreichbar;
            ohneMedium += scan.OhneMedium;

            foreach (var roh in scan.Ordner)
            {
                var pfad = roh.Pfad;
                var name = roh.Name;
                var medium = roh.Medium;
                var hand = handSuche(pfad);
                var lesen = roh.Gelesen;

                var zeile = new Zeile
                {
                    Art = art,
                    Quelle = string.IsNullOrWhiteSpace(q.Name) ? q.Kennung : q.Name,
                    Pfad = pfad,
                    Ordner = name,
                    Datei = serie ? null : medium,
                    IstName = lesen.Titel,
                    IstJahr = lesen.Jahr,
                    HandAnbieter = hand?.Anbieter,
                    HandKennung = hand?.Kennung,
                    HandName = hand?.Name,
                    HandJahr = hand?.Jahr,
                    Fehlt = !erreichbar
                };

                if (Textregeln.Kennung(hand) is { } handTag)
                {
                    zeile.IstId = handTag;
                    zeile.IstHerkunft = "hand";
                }
                else
                {
                    var tid = roh.NameId;
                    if (tid is not null)
                    {
                        zeile.IstId = tid;
                        zeile.IstHerkunft = "name";
                    }
                    else
                    {
                        tid = roh.NfoId.Value;
                        if (tid is not null)
                        {
                            zeile.IstId = tid;
                            zeile.IstHerkunft = "nfo";
                        }
                    }
                }

                // What the library knows unambiguously by name is not a
                // missing mapping - the merge resolves it on its own.
                if (string.IsNullOrWhiteSpace(zeile.IstId))
                {
                    var ausBibliothek = index.IdFuer(
                        Textregeln.TitelOhneAnhang(zeile.IstName),
                        zeile.IstJahr?.ToString(CultureInfo.InvariantCulture));
                    if (!string.IsNullOrWhiteSpace(ausBibliothek))
                    {
                        zeile.IstId = ausBibliothek;
                        zeile.IstHerkunft = "bibliothek";
                    }
                }

                var ersatz = zeile.IstJahr is null
                    ? zeile.IstName
                    : string.Format(CultureInfo.InvariantCulture, "{0} ({1})", zeile.IstName, zeile.IstJahr);
                // Categories: first at the title (tag), then at the source folder.
                var artKurz = serie ? "series" : "movie";
                var werkSchluessel = string.IsNullOrWhiteSpace(zeile.IstId)
                    ? null
                    : Textregeln.IstFremd(zeile.IstId) ? zeile.IstId : "tmdb:" + zeile.IstId;
                if (werkSchluessel is not null
                    && zustand.Kategorien.TryGetValue((artKurz + "|" + werkSchluessel).ToLowerInvariant(), out var amWerk))
                {
                    zeile.Kategorien.AddRange(amWerk);
                }

                var quellenName = string.IsNullOrWhiteSpace(q.Name) ? q.Kennung : q.Name;
                if (zeile.Kategorien.Count == 0
                    && zustand.Kategorien.TryGetValue((quellenName + "|" + name).ToLowerInvariant(), out var amOrdner))
                {
                    zeile.Kategorien.AddRange(amOrdner);
                }

                zeile.Ziel = Scannen.ZielName(zeile.IstId, ersatz, index, zusatz);
                var info = string.IsNullOrWhiteSpace(zeile.IstId) ? null : index.Info(zeile.IstId);
                // An id is what makes a title mapped. Whether the library
                // already knows a title for it is a separate question: the
                // target name falls back to the folder name, so a title that
                // exists only in a source must not keep sitting in "without
                // mapping". A foreign tag (tvdb:...) counts as mapped too.
                zeile.Status = Zuordnungsstatus.StatusFuer(zeile.IstId);
                zeile.OhneInfo = Zuordnungsstatus.OhneInfoFuer(zeile.IstId, Textregeln.IstFremd(zeile.IstId), info is not null);

                zeilen.Add(zeile);
            }
        }

        return new Ergebnis { Zeilen = zeilen, OhneMedium = ohneMedium };
    }

    /// <summary>
    /// Title and year from a folder name. Dots and underscores count as
    /// separators when the name has no spaces otherwise - that is how
    /// dotted folder names arrive ("Ein.Film.Titel.2003").
    /// </summary>
    private static (string Titel, int? Jahr) Lesen(string name)
    {
        var text = name;
        if (!text.Contains(' ') && (text.Count(c => c == '.') >= 2 || text.Contains('_')))
        {
            text = text.Replace('.', ' ').Replace('_', ' ');
        }
        else if (text.Contains(' ') && text.Contains('_'))
        {
            text = text.Replace('_', ' ');
        }

        text = Muster.Hole(@"\s+").Replace(text, " ").Trim();

        // Markers that say nothing about the movie.
        text = Muster.Hole(@"\s+(?:NEU|DE|GER|German)$", RegexOptions.IgnoreCase).Replace(text, string.Empty).Trim();
        var jahrText = Textregeln.DisplayYear(text);
        var titel = Textregeln.TitelOhneAnhang(text);
        if (jahrText is not null)
        {
            titel = Muster.Hole(@"[\s\-_.]+" + jahrText + @"$").Replace(titel, string.Empty).Trim();
        }

        titel = Textregeln.NameSaeubern(titel);
        var jahr = int.TryParse(jahrText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var zahl) ? zahl : (int?)null;
        return (titel, jahr);
    }

    /// <summary>
    /// Largest usable file of a folder - by the same rules as the merge:
    /// stream sources count only .strm, NAS sources do not (.strm is a last
    /// resort there), sample files never.
    /// </summary>
    private static string? BesteDatei(string ordner, Quellenart art)
    {
        try
        {
            string? beste = null;
            long groesse = -1;
            foreach (var datei in Directory.EnumerateFiles(ordner, "*", SearchOption.AllDirectories))
            {
                var endung = Path.GetExtension(datei).ToLowerInvariant();
                if (!Scannen.VideoEndungen.Contains(endung) || Textregeln.IstSample(datei))
                {
                    continue;
                }

                if (art == Quellenart.Stream && endung != ".strm")
                {
                    continue;
                }

                if (art == Quellenart.Nas && endung == ".strm")
                {
                    continue;
                }

                long laenge;
                try
                {
                    laenge = new FileInfo(datei).Length;
                }
                catch (IOException)
                {
                    continue;
                }

                if (laenge > groesse)
                {
                    groesse = laenge;
                    beste = datei;
                }
            }

            return beste;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
