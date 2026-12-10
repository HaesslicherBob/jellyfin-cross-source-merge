using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.CrossSourceMerge.Engine;

/// <summary>What a run remembers over time.</summary>
public sealed class Zustand
{
    private static readonly JsonSerializerOptions Optionen = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>Length of a placeholder in seconds - black image, stream image only.</summary>
    public const int AttrappenSekunden = 2;

    /// <summary>Size/duration/resolution per title ('art|key').</summary>
    public Dictionary<string, Manifestwert> Manifest { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Display name chosen once per title ('art|key').</summary>
    public Dictionary<string, string> Namen { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Target folder that belongs to an ignored source path (path to folder
    /// name). Ignored entries leave the scan, so their target folder is an
    /// orphan - this map lets the clean-up move it right away instead of
    /// waiting for the age limit.
    /// </summary>
    public Dictionary<string, string> IgnoriertZiel { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Manual mapping per source folder.</summary>
    public Dictionary<string, Zuordnung> Zuordnungen { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Categories per title ('art|key' or 'tag|folder').</summary>
    public Dictionary<string, List<string>> Kategorien { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Title keys that mean the same title despite a differing name.</summary>
    public Dictionary<string, string> Aliasse { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Manual mapping for a source folder. Stored keys are full paths; older
    /// states and hand-written entries may carry the bare folder name, so both
    /// are tried before the whole map is searched by trailing name.
    /// </summary>
    public static Zuordnung? Hand(IReadOnlyDictionary<string, Zuordnung>? zuordnungen, string? pfad)
    {
        if (zuordnungen is null || zuordnungen.Count == 0 || string.IsNullOrWhiteSpace(pfad))
        {
            return null;
        }

        var sauber = pfad.TrimEnd('/', '\\');
        if (zuordnungen.TryGetValue(sauber, out var direkt))
        {
            return direkt;
        }

        var name = Path.GetFileName(sauber);
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        if (zuordnungen.TryGetValue(name, out var kurz))
        {
            return kurz;
        }

        foreach (var (schluessel, eintrag) in zuordnungen)
        {
            if (string.Equals(Path.GetFileName(schluessel.TrimEnd('/', '\\')), name, StringComparison.OrdinalIgnoreCase))
            {
                return eintrag;
            }
        }

        return null;
    }

    /// <summary>
    /// The same lookup as <see cref="Hand"/>, built once for a whole scan.
    /// <see cref="Hand"/> searches every mapping by trailing name when the
    /// path itself is not a key - for every folder that has no mapping, i.e.
    /// almost all of them. With thousands of folders and thousands of
    /// mappings that was folders x mappings string comparisons.
    /// </summary>
    public static Func<string?, Zuordnung?> HandSuche(IReadOnlyDictionary<string, Zuordnung>? zuordnungen)
    {
        if (zuordnungen is null || zuordnungen.Count == 0)
        {
            return _ => null;
        }

        // First entry per trailing name wins, as in the loop of Hand.
        var nachName = new Dictionary<string, Zuordnung>(StringComparer.OrdinalIgnoreCase);
        foreach (var (schluessel, eintrag) in zuordnungen)
        {
            var n = Path.GetFileName(schluessel.TrimEnd('/', '\\'));
            if (!string.IsNullOrEmpty(n))
            {
                nachName.TryAdd(n, eintrag);
            }
        }

        return pfad =>
        {
            if (string.IsNullOrWhiteSpace(pfad))
            {
                return null;
            }

            var sauber = pfad.TrimEnd('/', '\\');
            if (zuordnungen.TryGetValue(sauber, out var direkt))
            {
                return direkt;
            }

            var name = Path.GetFileName(sauber);
            if (string.IsNullOrEmpty(name))
            {
                return null;
            }

            if (zuordnungen.TryGetValue(name, out var kurz))
            {
                return kurz;
            }

            return nachName.TryGetValue(name, out var ueberName) ? ueberName : null;
        };
    }

    /// <summary>
    /// Source folders the user put on the ignore list (full paths). They are
    /// not written into the target tree; existing entries become orphans and
    /// move to '&lt;target&gt;-alt' like any other orphan.
    /// </summary>
    public List<string> Ignoriert { get; set; } = new();

    /// <summary>Path of the state file (not persisted).</summary>
    [JsonIgnore]
    public string Pfad { get; set; } = string.Empty;

    /// <summary>
    /// One lock for every writer of a state file in this process: the API
    /// endpoints, the merge run and the restore of a backup.
    /// </summary>
    private static readonly object DateiSperre = new();

    /// <summary>
    /// Copy of the state as it was loaded. Saving only writes what changed
    /// since then onto the file as it is now, so a change someone else saved
    /// in between (the mapping page during a long run) is not lost.
    /// </summary>
    private Zustand? _basis;

    /// <summary>Sources used at load, to read the file again the same way.</summary>
    private IReadOnlyList<QuelleKonfig>? _quellen;

    /// <summary>
    /// Renames the keys 'tag|folder' to 'name|folder'. The tag is no longer an
    /// identity: two sources may carry the same tag. A key whose tag belongs to
    /// several sources is copied to every one of them - the category the user
    /// chose then applies exactly as before the rename.
    /// </summary>
    public void QuellenNamenNachziehen(IReadOnlyList<QuelleKonfig>? quellen)
    {
        if (quellen is null || quellen.Count == 0)
        {
            return;
        }

        var zuordnung = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var q in quellen)
        {
            var tag = (q.Kennung ?? string.Empty).Trim();
            var name = (q.Name ?? string.Empty).Trim();
            if (tag.Length == 0 || name.Length == 0 || string.Equals(tag, name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!zuordnung.TryGetValue(tag, out var namen))
            {
                namen = new List<string>();
                zuordnung[tag] = namen;
            }

            if (!namen.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                namen.Add(name);
            }
        }

        if (zuordnung.Count == 0)
        {
            return;
        }

        foreach (var (schluessel, werte) in Kategorien.ToList())
        {
            var trenner = schluessel.IndexOf('|', StringComparison.Ordinal);
            if (trenner <= 0)
            {
                continue;
            }

            var vorn = schluessel[..trenner];
            if (!zuordnung.TryGetValue(vorn, out var namen))
            {
                continue;
            }

            Kategorien.Remove(schluessel);
            var rest = schluessel[trenner..];
            foreach (var name in namen)
            {
                var neu = (name + rest).ToLowerInvariant();
                if (!Kategorien.TryGetValue(neu, out var ziel))
                {
                    ziel = new List<string>();
                    Kategorien[neu] = ziel;
                }

                foreach (var wert in werte)
                {
                    if (!ziel.Contains(wert, StringComparer.OrdinalIgnoreCase))
                    {
                        ziel.Add(wert);
                    }
                }
            }
        }
    }

    /// <summary>Reads the state; if the file is missing, it starts empty.</summary>
    /// <param name="pfad">Path of the state file.</param>
    /// <param name="quellen">Sources, to rename state keys from tag to name.</param>
    public static Zustand Laden(string pfad, IReadOnlyList<QuelleKonfig>? quellen = null)
    {
        Zustand z;
        lock (DateiSperre)
        {
            z = Lesen(pfad, quellen);
        }

        z._quellen = quellen;
        z._basis = z.Kopie();
        return z;
    }

    /// <summary>
    /// Runs <paramref name="aktion"/> while no state is written - for code
    /// that replaces the file as a whole (restoring a backup).
    /// </summary>
    public static void UnterSperre(Action aktion)
    {
        lock (DateiSperre)
        {
            aktion();
        }
    }

    private static Zustand Lesen(string pfad, IReadOnlyList<QuelleKonfig>? quellen)
    {
        var z = new Zustand { Pfad = pfad };
        try
        {
            if (File.Exists(pfad))
            {
                var gelesen = JsonSerializer.Deserialize<Zustand>(File.ReadAllText(pfad), Optionen);
                if (gelesen is not null)
                {
                    z.Manifest = new Dictionary<string, Manifestwert>(gelesen.Manifest ?? new(), StringComparer.Ordinal);
                    z.Zuordnungen = new Dictionary<string, Zuordnung>(gelesen.Zuordnungen ?? new(), StringComparer.Ordinal);
                    z.Kategorien = new Dictionary<string, List<string>>(gelesen.Kategorien ?? new(), StringComparer.Ordinal);
                    z.Aliasse = new Dictionary<string, string>(gelesen.Aliasse ?? new(), StringComparer.Ordinal);
                    z.Namen = new Dictionary<string, string>(gelesen.Namen ?? new(), StringComparer.Ordinal);
                    // The ignore list lives in the state as well - without this
                    // copy every load would quietly drop it.
                    z.Ignoriert = new List<string>(gelesen.Ignoriert ?? new());
                    z.IgnoriertZiel = new Dictionary<string, string>(gelesen.IgnoriertZiel ?? new(), StringComparer.Ordinal);
                    foreach (var k in z.Namen.Keys.ToList())
                    {
                        z.Namen[k] = Textregeln.NameNormalisieren(z.Namen[k]);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // A broken state must not prevent the run.
            z = new Zustand { Pfad = pfad };
        }

        z.QuellenNamenNachziehen(quellen);
        return z;
    }

    /// <summary>
    /// Writes the state atomically. A state that came from <see cref="Laden"/>
    /// reads the file again first and carries over only its own changes since
    /// loading; entries it did not touch keep what is on disk now. Afterwards
    /// this object holds the merged state.
    /// </summary>
    /// <param name="andereHabenVorrang">
    /// When the same entry was changed here and in the file since loading:
    /// false - this change wins (a click on the mapping page, the newest wish);
    /// true - the file wins (the merge run, whose own values are only
    /// derived and must not undo what the user chose meanwhile).
    /// </param>
    public void Speichern(bool andereHabenVorrang = false)
    {
        lock (DateiSperre)
        {
            var ziel = this;
            if (_basis is not null)
            {
                ziel = Lesen(Pfad, _quellen);
                Uebertragen(_basis.Manifest, Manifest, ziel.Manifest, andereHabenVorrang);
                Uebertragen(_basis.Namen, Namen, ziel.Namen, andereHabenVorrang);
                Uebertragen(_basis.IgnoriertZiel, IgnoriertZiel, ziel.IgnoriertZiel, andereHabenVorrang);
                Uebertragen(_basis.Zuordnungen, Zuordnungen, ziel.Zuordnungen, andereHabenVorrang);
                Uebertragen(_basis.Kategorien, Kategorien, ziel.Kategorien, andereHabenVorrang);
                Uebertragen(_basis.Aliasse, Aliasse, ziel.Aliasse, andereHabenVorrang);
                ziel.Ignoriert = MengeUebertragen(_basis.Ignoriert, Ignoriert, ziel.Ignoriert);
            }

            var ordner = Path.GetDirectoryName(Pfad);
            if (!string.IsNullOrEmpty(ordner))
            {
                Directory.CreateDirectory(ordner);
            }

            var temp = Pfad + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(ziel, Optionen));
            File.Move(temp, Pfad, overwrite: true);

            if (!ReferenceEquals(ziel, this))
            {
                Manifest = ziel.Manifest;
                Namen = ziel.Namen;
                IgnoriertZiel = ziel.IgnoriertZiel;
                Zuordnungen = ziel.Zuordnungen;
                Kategorien = ziel.Kategorien;
                Aliasse = ziel.Aliasse;
                Ignoriert = ziel.Ignoriert;
                _basis = Kopie();
            }
        }
    }

    /// <summary>Deep copy through JSON, without path and load data.</summary>
    private Zustand Kopie()
    {
        var kopie = JsonSerializer.Deserialize<Zustand>(JsonSerializer.Serialize(this, Optionen), Optionen) ?? new Zustand();
        kopie.Manifest = new Dictionary<string, Manifestwert>(kopie.Manifest ?? new(), StringComparer.Ordinal);
        kopie.Namen = new Dictionary<string, string>(kopie.Namen ?? new(), StringComparer.Ordinal);
        kopie.IgnoriertZiel = new Dictionary<string, string>(kopie.IgnoriertZiel ?? new(), StringComparer.Ordinal);
        kopie.Zuordnungen = new Dictionary<string, Zuordnung>(kopie.Zuordnungen ?? new(), StringComparer.Ordinal);
        kopie.Kategorien = new Dictionary<string, List<string>>(kopie.Kategorien ?? new(), StringComparer.Ordinal);
        kopie.Aliasse = new Dictionary<string, string>(kopie.Aliasse ?? new(), StringComparer.Ordinal);
        kopie.Ignoriert ??= new List<string>();
        return kopie;
    }

    /// <summary>
    /// Three-way merge of one map: what changed from <paramref name="basis"/>
    /// to <paramref name="mein"/> is applied to <paramref name="platte"/>.
    /// </summary>
    private static void Uebertragen<T>(
        Dictionary<string, T> basis,
        Dictionary<string, T> mein,
        Dictionary<string, T> platte,
        bool andereHabenVorrang)
    {
        bool AndersAufPlatte(string k)
        {
            var inBasis = basis.TryGetValue(k, out var b);
            var aufPlatte = platte.TryGetValue(k, out var p);
            return inBasis != aufPlatte || (inBasis && !Gleich(b, p));
        }

        foreach (var (k, wert) in mein)
        {
            if (basis.TryGetValue(k, out var alt) && Gleich(alt, wert))
            {
                continue;
            }

            if (andereHabenVorrang && AndersAufPlatte(k))
            {
                continue;
            }

            platte[k] = wert;
        }

        foreach (var k in basis.Keys)
        {
            if (mein.ContainsKey(k) || (andereHabenVorrang && AndersAufPlatte(k)))
            {
                continue;
            }

            platte.Remove(k);
        }
    }

    /// <summary>Three-way merge of the ignore list, kept as a set.</summary>
    private static List<string> MengeUebertragen(List<string> basis, List<string> mein, List<string> platte)
    {
        var vorher = new HashSet<string>(basis, StringComparer.OrdinalIgnoreCase);
        var jetzt = new HashSet<string>(mein, StringComparer.OrdinalIgnoreCase);
        var ergebnis = platte
            .Where(p => jetzt.Contains(p) || !vorher.Contains(p))
            .ToList();
        var schon = new HashSet<string>(ergebnis, StringComparer.OrdinalIgnoreCase);
        foreach (var p in mein)
        {
            if (!vorher.Contains(p) && schon.Add(p))
            {
                ergebnis.Add(p);
            }
        }

        return ergebnis.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static bool Gleich<T>(T a, T b)
        => string.Equals(
            JsonSerializer.Serialize(a, Optionen),
            JsonSerializer.Serialize(b, Optionen),
            StringComparison.Ordinal);

    /// <summary>Remembers size and stream data of a source file.</summary>
    public void Merken(string art, string schluessel, long groesse, Medienprofil profil, string quelle)
    {
        Manifest[Schluessel(art, schluessel)] = new Manifestwert
        {
            Groesse = groesse,
            Breite = profil.Breite,
            Hoehe = profil.Hoehe,
            Dauer = profil.Dauer,
            Videocodec = profil.Videocodec,
            Audiocodec = profil.Audiocodec,
            Kanaele = profil.Kanaele,
            Audiospuren = profil.Audiospuren,
            Quelle = quelle,
            Stand = DateTime.UtcNow
        };
    }

    /// <summary>
    /// Values for a placeholder. It stays short - only the stream image has
    /// to match the original, not the running time.
    /// </summary>
    public Attrappenwerte ManifestWerte(string art, string schluessel)
    {
        var standard = new Attrappenwerte(
            Zustand.AttrappenSekunden, 1920, 1080, "h264", "aac", 2, 1);

        if (!Manifest.TryGetValue(Schluessel(art, schluessel), out var m))
        {
            return standard;
        }

        // A recorded profile of a broken file (e.g. 65 bytes) says nothing -
        // then the standard applies.
        var breite = m.Breite is >= 160 ? m.Breite!.Value : standard.Breite;
        var hoehe = m.Hoehe is >= 120 ? m.Hoehe!.Value : standard.Hoehe;
        var kanaele = m.Kanaele is >= 1 and <= 8 ? m.Kanaele!.Value : standard.Kanaele;
        var spuren = m.Audiospuren is >= 1 and <= 8 ? m.Audiospuren!.Value : standard.Audiospuren;

        return new Attrappenwerte(
            Zustand.AttrappenSekunden,
            breite,
            hoehe,
            string.IsNullOrWhiteSpace(m.Videocodec) ? standard.Videocodec : m.Videocodec,
            string.IsNullOrWhiteSpace(m.Audiocodec) ? standard.Audiocodec : m.Audiocodec,
            kanaele,
            spuren);
    }

    /// <summary>
    /// Title key per source folder, from the recorded NAS profiles: the folder
    /// of the file and, for series, the folder above it (the season folder's
    /// parent). A folder claimed by two titles maps to null.
    /// </summary>
    public Dictionary<string, string?> WerkeNachOrdner(string art, bool istSerie)
    {
        var werke = new Dictionary<string, string?>(StringComparer.Ordinal);
        var praefix = art + "|";
        foreach (var (schluessel, wert) in Manifest)
        {
            if (!schluessel.StartsWith(praefix, StringComparison.Ordinal) || string.IsNullOrWhiteSpace(wert.Quelle))
            {
                continue;
            }

            var werk = schluessel[praefix.Length..];
            var ordner = Path.GetDirectoryName(wert.Quelle);
            Eintragen(werke, ordner, werk);
            if (istSerie)
            {
                Eintragen(werke, Path.GetDirectoryName(ordner), werk);
            }
        }

        return werke;

        static void Eintragen(Dictionary<string, string?> werke, string? ordner, string werk)
        {
            if (string.IsNullOrEmpty(ordner))
            {
                return;
            }

            if (werke.TryGetValue(ordner, out var da) && da != werk)
            {
                werke[ordner] = null;
            }
            else
            {
                werke[ordner] = werk;
            }
        }
    }

    /// <summary>Title key for a file in a source folder, or null.</summary>
    public static string? WerkZuPfad(IReadOnlyDictionary<string, string?> werke, string datei, bool istSerie)
    {
        var ordner = Path.GetDirectoryName(datei);
        if (ordner is not null && werke.TryGetValue(ordner, out var werk) && werk is not null)
        {
            return werk;
        }

        var oben = istSerie ? Path.GetDirectoryName(ordner) : null;
        return oben is not null && werke.TryGetValue(oben, out werk) ? werk : null;
    }

    /// <summary>Normalized key for the manifest.</summary>
    public static string Schluessel(string art, string schluessel)
        => art + "|" + schluessel.ToLowerInvariant();
}

/// <summary>Size and image data of a title while the source was present.</summary>
public sealed class Manifestwert
{
    /// <summary>File size in bytes.</summary>
    public long Groesse { get; set; }

    /// <summary>Image width.</summary>
    public int? Breite { get; set; }

    /// <summary>Image height.</summary>
    public int? Hoehe { get; set; }

    /// <summary>Duration in seconds.</summary>
    public int? Dauer { get; set; }

    /// <summary>Video codec of the source (h264, hevc, av1 ...).</summary>
    public string? Videocodec { get; set; }

    /// <summary>Audio codec of the source (aac, ac3, eac3, dts ...).</summary>
    public string? Audiocodec { get; set; }

    /// <summary>Channels of the first audio track.</summary>
    public int? Kanaele { get; set; }

    /// <summary>Number of audio tracks.</summary>
    public int? Audiospuren { get; set; }

    /// <summary>File the values came from.</summary>
    public string? Quelle { get; set; }

    /// <summary>Time of recording.</summary>
    public DateTime Stand { get; set; }
}

/// <summary>What a placeholder has to look like to be indistinguishable.</summary>
public readonly record struct Attrappenwerte(
    int Dauer,
    int Breite,
    int Hoehe,
    string? Videocodec,
    string? Audiocodec,
    int Kanaele,
    int Audiospuren);

/// <summary>Manual mapping source folder -> TMDB id.</summary>
public sealed class Zuordnung
{
    /// <summary>TMDB id (always set, IMDB/TVDB are resolved).</summary>
    public string TmdbId { get; set; } = string.Empty;

    /// <summary>Provider the id was entered for (tmdb, imdb, tvdb).</summary>
    public string? Anbieter { get; set; }

    /// <summary>Id in the provider's notation.</summary>
    public string? Kennung { get; set; }

    /// <summary>Title according to TMDB.</summary>
    public string? Name { get; set; }

    /// <summary>Year according to TMDB.</summary>
    public int? Jahr { get; set; }

    /// <summary>Where the mapping came from (nfo, manual).</summary>
    public string? Herkunft { get; set; }
}
