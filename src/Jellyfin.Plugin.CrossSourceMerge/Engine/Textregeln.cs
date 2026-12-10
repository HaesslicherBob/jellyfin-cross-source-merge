using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.CrossSourceMerge.Engine;

/// <summary>
/// The naming rules of the merge: comparison key, display name, episode tag.
/// One-to-one reimplementation of the proven Python template. Any deviation
/// here produces duplicate or wrongly named folders, which is why every rule
/// states the reason why it reads this way and not otherwise.
/// </summary>
public static partial class Textregeln
{
    /// <summary>
    /// Source tag of a manual mapping: TMDB stays the bare number, everything
    /// else carries its provider in the value ("tvdb:407966"). That way every
    /// caller can tell whether the tag can be looked up at TMDB.
    /// </summary>
    public static string? Kennung(Zuordnung? zuordnung)
    {
        if (zuordnung is null)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(zuordnung.TmdbId))
        {
            return zuordnung.TmdbId!.Trim();
        }

        if (string.IsNullOrWhiteSpace(zuordnung.Kennung)
            || string.Equals(zuordnung.Anbieter, "tmdb", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var anbieter = string.IsNullOrWhiteSpace(zuordnung.Anbieter) ? "tvdb" : zuordnung.Anbieter!.Trim().ToLowerInvariant();
        return anbieter + ":" + zuordnung.Kennung!.Trim();
    }

    /// <summary>Tag without a TMDB counterpart, e.g. "tvdb:407966".</summary>
    public static bool IstFremd(string? kennung)
    {
        return !string.IsNullOrWhiteSpace(kennung)
               && !kennung!.All(char.IsDigit)
               && kennung.Contains(':', StringComparison.Ordinal);
    }
    /// <summary>Release tags that never belong to the movie title.</summary>
    private static readonly HashSet<string> ReleaseTags = new(StringComparer.Ordinal)
    {
        "german", "deutsch", "ger", "dl", "dubl", "multi", "md",
        "uhd", "uhdbd", "uhdbluray", "bluray", "blu", "ray", "bdrip", "brrip",
        "web", "webrip", "webdl", "hdtv", "dvd", "dvdrip", "hdrip",
        "remux", "hybrid", "complete", "proper", "repack", "internal", "retail",
        "x264", "x265", "h264", "h265", "hevc", "avc", "xvid", "divx",
        "ac3", "ac3d", "dts", "dtshd", "dtsma", "dtsx", "eac3", "aac",
        "truehd", "atmos", "ddp", "flac", "opus",
        "hdr", "hdr10", "hdr10plus", "dv", "dovi", "sdr", "hlg",
        "1080p", "2160p", "720p", "480p", "4k", "hkg", "us", "lineup",
        "nf", "amzn", "dsnp", "hmax", "atvp", "itunes", "imax",
        "uncut", "extended", "unrated", "remastered", "kdc", "limited",
        "sub", "subs", "md5", "sample", "cinematic", "bonanza"
    };

    /// <summary>
    /// Comparison key. Same key = the same movie/the same series.
    /// </summary>
    public static string Norm(string name)
    {
        // Strip quality and language tags first, so that
        // 'Nordlicht.1994.1080p.German' gets the same key as
        // 'Nordlicht (1994)'.
        var n = OhneReleaseTags(name);

        // 1. Resolve accents: 'Pokemon' -> 'pokemon', not 'pok mon'
        var zerlegt = n.Normalize(NormalizationForm.FormKD);
        var sb = new StringBuilder(zerlegt.Length);
        foreach (var c in zerlegt)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(c);
            }
        }

        n = sb.ToString().ToLowerInvariant();

        // 2. Separators FIRST: '.' and '_' separate words.
        n = Muster.Hole("[._]+").Replace(n, " ");

        // 3. Strip id tags, REMEMBER the year instead of dropping it - otherwise
        //    remakes collapse ('Aladdin (1992)' == 'Aladdin (2019)').
        n = Muster.Hole(@"\s*\[[a-z]+id[=\-]\d+\]").Replace(n, string.Empty);

        // Strip the language code 'DE' BEFORE the year detection
        n = Muster.Hole(@"\s+de\s*$").Replace(n, string.Empty);
        n = Muster.Hole(@"\s+de\s*(?=\(\d{4}\))").Replace(n, " ");

        var jahr = DisplayYear(n);

        // Remove only the DETECTED year - 'Blade Runner 2049 (2017)'
        // keeps its '2049'.
        if (jahr is not null)
        {
            n = Muster.Hole(@"\(" + Regex.Escape(jahr) + @"\)").Replace(n, " ");
            n = Muster.Hole(@"(?<=\s)" + Regex.Escape(jahr) + @"(?=\s|$)").Replace(n, " ");
        }

        // 4. Join apostrophes: "Wayne's" -> 'waynes'
        n = Muster.Hole("['\u2019`]").Replace(n, string.Empty);

        // 5. Remaining special characters
        n = Muster.Hole("[^a-z0-9]+").Replace(n, " ");
        n = Muster.Hole(@"\s+").Replace(n, " ").Trim();

        // 6. Strip the status word 'NEU' when it stands on its own
        n = Muster.Hole(@"(^|\s)neu(?=\s|$)").Replace(n, " ");
        n = Muster.Hole(@"\s+").Replace(n, " ").Trim();

        // Re-attach the year - different years stay separate.
        // Deliberately NO article removal: 'Der Blade Runner (1982)' became
        // 'blade runner' that way and collided with 'Blade Runner (2017)'.
        return jahr is null ? n : $"{n} {jahr}".Trim();
    }

    /// <summary>
    /// Jellyfin's name parser reads four-digit ids from 1900 to 2099 as a
    /// year - namely the LAST such word in the name. 'Training Day (2001)
    /// [tmdbid-2034]' therefore got the year 2034.
    /// </summary>
    public static bool JahresFalle(string? tmdbId)
        => tmdbId is { Length: 4 }
           && (tmdbId.StartsWith("19", StringComparison.Ordinal) || tmdbId.StartsWith("20", StringComparison.Ordinal));

    /// <summary>
    /// Title as a search needs it: no year in parentheses and no status words
    /// at the end ("NEU", "NEW", "DE", "GER", "HD"). A search with them finds
    /// nothing, and then the work keeps the source's name forever.
    /// </summary>
    public static string Suchtitel(string name)
    {
        // Both ends work inward: 'Titel (2026) NEU' first loses NEU, then the
        // year - one pass in the other order would keep the year.
        var titel = (name ?? string.Empty).Trim();
        while (true)
        {
            var ohneStatus = Muster.Hole(@"\s+(NEU|NEW|DE|GER|HD|UHD|4K)$").Replace(titel, string.Empty).Trim();
            if (!string.Equals(ohneStatus, titel, StringComparison.Ordinal))
            {
                titel = ohneStatus;
                continue;
            }

            var ohneAnhang = TitelOhneAnhang(titel);
            if (!string.Equals(ohneAnhang, titel, StringComparison.Ordinal))
            {
                titel = ohneAnhang;
                continue;
            }

            return titel;
        }
    }

    /// <summary>
    /// Cuts off the year and tag that a self-built name carries at the end -
    /// repeated as well.
    /// </summary>
    public static string TitelOhneAnhang(string? name)
    {
        var rest = (name ?? string.Empty).Trim();
        while (true)
        {
            var j = Muster.Hole(@"\s*\((\d{4})\)\s*$").Match(rest);
            if (j.Success)
            {
                rest = rest[..j.Index].TrimEnd();
                continue;
            }

            var k = Muster.Hole(@"\s*\[(?:tmdb|tvdb|imdb)id-[0-9a-z]+\]\s*$", RegexOptions.IgnoreCase).Match(rest);
            if (k.Success)
            {
                rest = rest[..k.Index].TrimEnd();
                continue;
            }

            return rest;
        }
    }

    /// <summary>
    /// Does the title already carry the year in brackets? 'Affection (2026)
    /// NEU' does: the year then must not be appended a second time.
    /// </summary>
    public static bool HatJahr(string? titel, string? jahr)
        => !string.IsNullOrWhiteSpace(jahr)
           && Muster.Hole(@"\(" + Regex.Escape(jahr!) + @"\)").IsMatch(titel ?? string.Empty);

    /// <summary>
    /// Removes the year that sits inside the title - for names where the year
    /// has to stand at the end (four-digit id, see <see cref="JahresFalle"/>).
    /// </summary>
    public static string JahrHeraus(string? titel, string? jahr)
    {
        var t = titel ?? string.Empty;
        if (string.IsNullOrWhiteSpace(jahr))
        {
            return t;
        }

        var ohne = Muster.Hole(@"\s*\(" + Regex.Escape(jahr!) + @"\)").Replace(t, string.Empty);
        return Muster.Hole(@"\s+").Replace(ohne, " ").Trim();
    }

    /// <summary>
    /// Brings a self-built name into the one form: 'Title (Year)
    /// [tmdbid-1]'. Duplicate suffixes are collapsed, and with a four-digit
    /// tag, year and tag swap places (JahresFalle). Use only for names from
    /// our own build - not for source folders.
    /// </summary>
    public static string NameNormalisieren(string? name)
    {
        var bereinigt = OhneNullkennung(name);
        var rest = TitelOhneAnhang(bereinigt);
        var ganz = bereinigt.Trim();

        if (rest.Length == 0)
        {
            return ganz;
        }

        var k = Muster.Hole(@"\[((tmdb|tvdb|imdb)id-([0-9a-z]+))\]", RegexOptions.IgnoreCase).Match(ganz);
        var j = Muster.Hole(@"\((\d{4})\)").Match(ganz);

        if (!k.Success)
        {
            return j.Success ? $"{rest} ({j.Groups[1].Value})" : rest;
        }

        // The kind of tag is preserved: [tmdbid-..] stays tmdbid,
        // [tvdbid-..] stays tvdbid. Otherwise a TVDB mapping would turn into
        // a TMDB mapping on the next run.
        var tag = k.Groups[1].Value;
        var nummer = k.Groups[3].Value;
        var istTmdb = string.Equals(k.Groups[2].Value, "tmdb", StringComparison.OrdinalIgnoreCase);
        if (!j.Success)
        {
            return $"{rest} [{tag}]";
        }

        var jahr = j.Groups[1].Value;
        return istTmdb && JahresFalle(nummer)
            ? $"{rest} [{tag}] ({jahr})"
            : $"{rest} ({jahr}) [{tag}]";
    }

    /// <summary>German transliteration - must run BEFORE Norm.</summary>
    public static string UmlautDe(string text) => text
        .Replace("ä", "ae", StringComparison.Ordinal)
        .Replace("ö", "oe", StringComparison.Ordinal)
        .Replace("ü", "ue", StringComparison.Ordinal)
        .Replace("Ä", "Ae", StringComparison.Ordinal)
        .Replace("Ö", "Oe", StringComparison.Ordinal)
        .Replace("Ü", "Ue", StringComparison.Ordinal)
        .Replace("ß", "ss", StringComparison.Ordinal);

    /// <summary>Does the name carry at least two release tags?</summary>
    public static bool IstReleaseName(string name)
    {
        var teile = Muster.Hole(@"[.\s_\-\[\]()]+").Split(name.ToLowerInvariant());
        var treffer = teile.Count(t => ReleaseTags.Contains(t));
        return treffer >= 2;
    }

    /// <summary>Strips release tags, returns 'Title (Year)'.</summary>
    public static string OhneReleaseTags(string name)
    {
        if (!IstReleaseName(name))
        {
            return name;
        }

        string? jahr = null;
        var rest = name;
        var m = Muster.Hole(@"\((\d{4})\)\s*$").Match(name);
        if (m.Success)
        {
            jahr = m.Groups[1].Value;
            rest = name[..m.Index].Trim();
        }

        rest = Muster.Hole("[._]+").Replace(rest, " ");
        var kandidaten = Muster.Hole(@"\s+").Split(rest);

        // Cut off from the first release tag onward
        var ende = kandidaten.Length;
        for (var i = 0; i < kandidaten.Length; i++)
        {
            if (ReleaseTags.Contains(kandidaten[i].ToLowerInvariant().Trim('-')))
            {
                ende = i;
                break;
            }
        }

        var titel = string.Join(' ', kandidaten.Take(ende)).Trim(' ', '-', '_');
        titel = Muster.Hole(@"\s+").Replace(titel, " ").Trim();

        // Remove the year from the title - it only belongs in the parentheses.
        // For 'Hundreds of Beavers 2022 ... (2024)' the years differ;
        // then the year from the file name applies (2022, the real year).
        string? jahrImTitel = null;
        var m2 = Muster.Hole(@"\s+((?:19|20)\d{2})\s*$").Match(titel);
        if (m2.Success)
        {
            jahrImTitel = m2.Groups[1].Value;
            titel = titel[..m2.Index].Trim();
        }

        if (titel.Length == 0)
        {
            return name;
        }

        var jahrFinal = jahrImTitel ?? jahr;
        return jahrFinal is null ? titel : $"{titel} ({jahrFinal})";
    }

    /// <summary>Year from '(1974)' or a free-standing year at the end of the title.</summary>
    public static string? DisplayYear(string name)
    {
        var bereinigt = Muster.Hole(@"\s+de\s*$", RegexOptions.IgnoreCase).Replace(name, string.Empty);
        var m = Muster.Hole(@"\((\d{4})\)").Match(bereinigt);
        if (m.Success)
        {
            return m.Groups[1].Value;
        }

        m = Muster.Hole(@"[\s\-_]+((?:19|20)\d{2})$").Match(bereinigt.Trim());
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>
    /// Clean display name: without [tvdbid=...], without a double year.
    /// The [tmdbid-...] tag is NOT decoration - Jellyfin maps through it -
    /// so it is pulled out and re-attached at the end.
    /// </summary>
    public static string Canonical(string name)
    {
        var mTag = Muster.Hole(@"\s*\[((?:tmdb|tvdb|imdb)id-[0-9a-z]+)\]\s*$", RegexOptions.IgnoreCase).Match(name);
        var tag = mTag.Success ? $" [{mTag.Groups[1].Value}]" : string.Empty;

        name = OhneReleaseTags(name);
        var clean = Muster.Hole(@"\s*\[[a-z]+id[=\-]\d+\]").Replace(name, string.Empty).Trim();

        // Underscores are separators, not hyphens
        clean = clean.Replace('_', ' ').Trim();
        clean = Muster.Hole(@"\s+").Replace(clean, " ");

        // DE CASE WITHOUT PARENTHESES: 'Movie 2024 DE' -> 'Movie (2024)'
        clean = Muster.Hole(@"\(((?:19|20)\d{2})\)\s+DE\s*$").Replace(clean, "($1)");

        var mOhne = Muster.Hole(@"[\s\-.]+((?:19|20)\d{2})\s+DE\s*$").Match(clean);
        if (mOhne.Success)
        {
            var j = mOhne.Groups[1].Value;
            clean = clean[..mOhne.Index].Trim();
            return $"{clean} ({j}){tag}";
        }

        var y = DisplayYear(name);
        if (y is null)
        {
            return clean.Length > 0 ? clean + tag : clean;
        }

        // Strip the language code 'DE' directly before the year parentheses -
        // only when it stands alone ('Deutschland (2019)' stays intact).
        clean = Muster.Hole(@"\s+DE\s*(?=\(" + Regex.Escape(y) + @"\))").Replace(clean, " ");

        // DOUBLE YEAR: remove the number before the parentheses only when it
        // EXACTLY matches the year inside the parentheses.
        clean = Muster.Hole(@"[\s\-_.]+" + Regex.Escape(y) + @"\s*(?=\(" + Regex.Escape(y) + @"\))").Replace(clean, " ");
        clean = Muster.Hole(@"\s+").Replace(clean, " ").Trim();

        if (clean.Contains($"({y})", StringComparison.Ordinal))
        {
            return clean + tag;
        }

        // The year stood only as a number at the end ('Heidi - 1974'): add parentheses
        clean = Muster.Hole(@"[\s\-_]+" + Regex.Escape(y) + @"\s*$").Replace(clean, string.Empty).Trim();
        return $"{clean} ({y}){tag}";
    }

    /// <summary>
    /// Display name of a source folder. The NFO title is used ONLY for names
    /// carrying release tags - with plain folder names the NFO often swallows the
    /// part number ('Austin Powers 2' -> 'Austin Powers').
    /// </summary>
    public static string DisplayName(string entry, string pfad)
    {
        var jahr = DisplayYear(entry);
        if (IstReleaseName(entry))
        {
            var titel = Nfo.Titel(pfad);
            if (!string.IsNullOrWhiteSpace(titel))
            {
                titel = Muster.Hole(@"\s*\(\d{4}\)\s*$").Replace(titel.Trim(), string.Empty).Trim();
                if (titel.Length > 0)
                {
                    return jahr is null ? titel : $"{titel} ({jahr})";
                }
            }
        }

        return Canonical(entry);
    }

    /// <summary>Only what actually breaks in the file system is replaced.</summary>
    public static string NameSaeubern(string titel)
    {
        var t = (titel ?? string.Empty).Replace('/', '-').Replace("\0", string.Empty, StringComparison.Ordinal);
        t = Muster.Hole(@"\s+").Replace(t, " ").Trim();
        t = t.Trim('.');

        // Whatever this system does not allow in a file name is removed here:
        // on Windows, 'Dune: Part Two' turns into 'Dune - Part Two'.
        return Betriebssystem.Dateiname(t);
    }

    /// <summary>TMDB id from a name ('... [tmdbid-123]') or null.</summary>
    /// <summary>
    /// Drops a tag that carries no id ('[tmdbid-0]'): '0' is the source's
    /// placeholder for 'unknown', and a name must not pretend to know more
    /// than it does.
    /// </summary>
    public static string OhneNullkennung(string? name)
    {
        var roh = (name ?? string.Empty).Trim();
        var k = Muster.Hole(@"\s*\[(?:tmdb|tvdb|imdb)id-0*\]\s*$", RegexOptions.IgnoreCase).Match(roh);
        // Only the tag goes: TitelOhneAnhang would strip the year as well.
        return k.Success ? roh[..k.Index].TrimEnd() : roh;
    }

    public static string? TmdbAusNamen(string name)
    {
        var m = Muster.Hole(@"\[(?:tmdb|themoviedb)id[=\-](\d+)\]", RegexOptions.IgnoreCase).Match(name);
        if (!m.Success)
        {
            return null;
        }

        var tid = m.Groups[1].Value;
        // '0' is the source's placeholder for 'unknown'
        return tid.Trim('0').Length == 0 ? null : tid;
    }

    /// <summary>Season and episodes from a file name ('S01E02', 'S01E02E03').</summary>
    public static (int Staffel, int[] Folgen)? SeKey(string dateiname)
    {
        var m = Muster.Hole(@"[Ss](\d{1,2})[Ee](\d{1,3})(?:[Ee](\d{1,3}))?").Match(dateiname);
        if (!m.Success)
        {
            return null;
        }

        var staffel = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        var folgen = new List<int> { int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) };
        if (m.Groups[3].Success)
        {
            folgen.Add(int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture));
        }

        return (staffel, folgen.ToArray());
    }

    /// <summary>Sample file?</summary>
    public static bool IstSample(string pfad)
    {
        var teile = pfad.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (teile.Take(Math.Max(teile.Length - 1, 0)).Any(t => string.Equals(t, "sample", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        var stamm = Path.GetFileNameWithoutExtension(pfad).ToLowerInvariant();
        return Muster.Hole(@"(^|[\.\-_])sample([\.\-_]|$)").IsMatch(stamm);
    }

    /// <summary>Year from a series folder name, also with suffixes behind it.</summary>
    public static string? SerienJahr(string name)
    {
        var treffer = Muster.Hole(@"\((\d{4})\)").Matches(name);
        if (treffer.Count > 0)
        {
            return treffer[^1].Groups[1].Value;
        }

        var m = Muster.Hole(@"(?:^|[\s.])(\d{4})(?:$|[\s.])").Match(name);
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>
    /// Group key of a series: primarily the TMDB id (unique), otherwise the
    /// base name plus year so that remakes stay apart.
    /// </summary>
    public static string SerienKey(string name)
    {
        var tid = TmdbAusNamen(name);
        if (tid is not null)
        {
            return "tmdb:" + tid;
        }

        var n = Norm(UmlautDe(name));
        var jahr = SerienJahr(name);
        n = Muster.Hole(@"\s*\(\d{4}\)\s*$").Replace(n, string.Empty);
        n = Muster.Hole(@"\s+\d{4}$").Replace(n, string.Empty).Trim();
        return jahr is null ? n : $"{n}#{jahr}";
    }
}
