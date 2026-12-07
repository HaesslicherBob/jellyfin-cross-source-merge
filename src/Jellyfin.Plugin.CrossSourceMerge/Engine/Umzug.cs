using System.Globalization;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.CrossSourceMerge.Engine;

/// <summary>
/// Relocation of the source list. A row is one folder and carries three
/// separate things: the unique <see cref="QuelleKonfig.Name"/> - the identity
/// for mapping, state and colour - the <see cref="QuelleKonfig.Kennung"/> as the
/// tag of the file name, and the <see cref="QuelleKonfig.Rang"/> as the
/// priority that orders the sources and stands in the file name in front of the
/// tag ("5 NAS").
/// </summary>
/// <remarks>
/// Works on plain lists, not on the plugin configuration: the rules are the
/// same for every caller and the tests can run them without Jellyfin.
/// </remarks>
public static class Umzug
{
    /// <summary>Separates an old tag that still carried the priority: "3 NAS".</summary>
    private static readonly Regex AlteKennung = new(@"^(\d{1,3})\s+(\S.*)$", RegexOptions.Compiled);

    /// <summary>
    /// Are legacy rows (two folders in one row) still in the list?
    /// </summary>
    public static bool Noetig(IEnumerable<QuelleKonfig> quellen)
        => quellen.Any(q => string.IsNullOrWhiteSpace(q.Pfad)
            && (!string.IsNullOrWhiteSpace(q.FilmePfad) || !string.IsNullOrWhiteSpace(q.SerienPfad)));

    /// <summary>
    /// Brings the source list up to date: splits legacy rows, separates an old
    /// tag that still carried the priority, fills missing names and makes the
    /// priority unique per media kind.
    /// </summary>
    /// <returns>true when something was changed.</returns>
    public static bool Anwenden(IList<QuelleKonfig> quellen, IReadOnlyList<KategorieKonfig> kategorien)
    {
        var geaendert = false;

        if (Noetig(quellen))
        {
            geaendert |= LegacyAufteilen(quellen, kategorien);
        }

        geaendert |= TagUndPrioTrennen(quellen);
        geaendert |= NamenSetzen(quellen, kategorien);
        RaengeEindeutig(quellen, kategorien);
        return geaendert;
    }

    /// <summary>
    /// Splits legacy rows: one folder per row. Tag and priority stay, so the
    /// file names of an existing tree do not change ("3 NAS" stays "3 NAS").
    /// </summary>
    private static bool LegacyAufteilen(IList<QuelleKonfig> quellen, IReadOnlyList<KategorieKonfig> kategorien)
    {
        var filmStandard = Kategorien.Standard(kategorien, false)?.Name ?? string.Empty;
        var serieStandard = Kategorien.Standard(kategorien, true)?.Name ?? string.Empty;
        var neu = new List<QuelleKonfig>();

        foreach (var q in quellen)
        {
            if (!string.IsNullOrWhiteSpace(q.Pfad))
            {
                neu.Add(q);
                continue;
            }

            var kennung = string.IsNullOrWhiteSpace(q.Kennung) ? "Quelle" : q.Kennung.Trim();
            var filme = q.FilmePfad?.Trim() ?? string.Empty;
            var serien = q.SerienPfad?.Trim() ?? string.Empty;

            if (filme.Length > 0)
            {
                neu.Add(new QuelleKonfig
                {
                    Kennung = kennung,
                    Art = q.Art,
                    Rang = q.Rang,
                    Pfad = filme,
                    Schatten = q.Schatten,
                    StandardKategorie = filmStandard
                });
            }

            if (serien.Length > 0)
            {
                // Same tag and same priority: the trees are separate, and that
                // is exactly what the old tree already shows.
                neu.Add(new QuelleKonfig
                {
                    Kennung = kennung,
                    Art = q.Art,
                    Rang = q.Rang,
                    Pfad = serien,
                    Schatten = q.Schatten,
                    StandardKategorie = serieStandard
                });
            }
        }

        quellen.Clear();
        foreach (var q in neu)
        {
            quellen.Add(q);
        }

        return true;
    }

    /// <summary>
    /// An old tag carried the priority in its text ("3 NAS") - the file name was
    /// already built from it. Splitting it keeps every existing file name.
    /// </summary>
    private static bool TagUndPrioTrennen(IEnumerable<QuelleKonfig> quellen)
    {
        var geaendert = false;
        foreach (var q in quellen)
        {
            var m = AlteKennung.Match((q.Kennung ?? string.Empty).Trim());
            if (!m.Success)
            {
                continue;
            }

            if (!int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var nummer))
            {
                continue;
            }

            // Only when the priority was not set separately - otherwise the
            // number is a real part of the tag.
            if (q.Rang != 50 && q.Rang != nummer)
            {
                continue;
            }

            q.Rang = nummer;
            q.Kennung = m.Groups[2].Value.Trim();
            geaendert = true;
        }

        return geaendert;
    }

    /// <summary>
    /// Gives every source a unique name. The tag is not unique (it may stand for
    /// a movie and a series source), so the name says which folder is meant:
    /// "NAS Filme", "NAS Serien".
    /// </summary>
    private static bool NamenSetzen(IList<QuelleKonfig> quellen, IReadOnlyList<KategorieKonfig> kategorien)
    {
        var vergeben = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var q in quellen.Where(q => !string.IsNullOrWhiteSpace(q.Name)))
        {
            q.Name = q.Name.Trim();
            vergeben.Add(q.Name);
        }

        var geaendert = false;
        foreach (var q in quellen)
        {
            if (!string.IsNullOrWhiteSpace(q.Name))
            {
                continue;
            }

            var basis = string.IsNullOrWhiteSpace(q.Kennung) ? "Quelle" : q.Kennung.Trim();
            var art = Arten(kategorien, q);
            var zusatz = art.Serien && art.Filme ? string.Empty : art.Serien ? " Serien" : " Filme";
            var name = basis + zusatz;

            var nummer = 2;
            while (!vergeben.Add(name))
            {
                name = basis + zusatz + " " + nummer.ToString(CultureInfo.InvariantCulture);
                nummer++;
            }

            q.Name = name;
            geaendert = true;
        }

        return geaendert;
    }

    /// <summary>
    /// Ensures that no priority is assigned twice within one media kind - that is
    /// what keeps the file names apart when two sources carry the same tag.
    /// Across media kinds the same priority is fine: the trees are separate.
    /// </summary>
    public static void RaengeEindeutig(IList<QuelleKonfig> quellen, IReadOnlyList<KategorieKonfig> kategorien)
    {
        foreach (var istSerie in new[] { false, true })
        {
            var vergeben = new HashSet<int>();
            var hoechster = quellen.Count == 0 ? 0 : quellen.Max(q => q.Rang);

            foreach (var q in quellen
                         .OrderBy(q => q.Rang)
                         .ThenBy(q => string.IsNullOrWhiteSpace(q.Name) ? q.Kennung : q.Name, StringComparer.OrdinalIgnoreCase)
                         .ToList())
            {
                var art = Arten(kategorien, q);
                if (!(istSerie ? art.Serien : art.Filme))
                {
                    continue;
                }

                if (vergeben.Add(q.Rang))
                {
                    continue;
                }

                hoechster++;
                q.Rang = hoechster;
                vergeben.Add(q.Rang);
            }
        }
    }

    /// <summary>
    /// Media kinds that a row serves: movies, series or both (without a
    /// default category the source applies to both kinds).
    /// </summary>
    private static (bool Filme, bool Serien) Arten(IReadOnlyList<KategorieKonfig> kategorien, QuelleKonfig q)
    {
        return Kategorien.Art(kategorien, q.StandardKategorie) switch
        {
            true => (false, true),
            false => (true, false),
            _ => (true, true)
        };
    }

    /// <summary>
    /// Everything that would make two sources fight over the same file name or
    /// the same state key: a name used twice, or a priority used twice within
    /// one media kind. A tag used twice is allowed - the priority separates it.
    /// </summary>
    public static List<string> Kollisionen(IReadOnlyList<QuelleKonfig> quellen, IReadOnlyList<KategorieKonfig> kategorien)
    {
        var liste = new List<string>();

        foreach (var gruppe in quellen
                     .Where(q => !string.IsNullOrWhiteSpace(q.Name))
                     .GroupBy(q => q.Name.Trim(), StringComparer.OrdinalIgnoreCase)
                     .Where(g => g.Count() > 1))
        {
            liste.Add(string.Format(
                CultureInfo.InvariantCulture,
                "Source name '{0}' is used {1} times - the name is the key of the mapping, it has to be unique.",
                gruppe.Key,
                gruppe.Count()));
        }

        foreach (var istSerie in new[] { false, true })
        {
            foreach (var gruppe in quellen
                         .Where(q =>
                         {
                             var art = Arten(kategorien, q);
                             return istSerie ? art.Serien : art.Filme;
                         })
                         .GroupBy(q => q.Rang)
                         .Where(g => g.Count() > 1))
            {
                liste.Add(string.Format(
                    CultureInfo.InvariantCulture,
                    "Priority {0} is assigned {1} times for {2} - the tag may repeat, the priority may not.",
                    gruppe.Key,
                    gruppe.Count(),
                    istSerie ? "series" : "movies"));
            }
        }

        return liste;
    }

    /// <summary>Warning hints for the front end (duplicate name/priority).</summary>
    public static List<string> Hinweise(IReadOnlyList<QuelleKonfig> quellen, IReadOnlyList<KategorieKonfig> kategorien)
        => Kollisionen(quellen, kategorien);
}
