using System.Globalization;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.CrossSourceMerge.Engine;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.CrossSourceMerge.Api;

/// <summary>
/// List of source folders with filter, sorting and pages. One row per
/// source folder - the UI shows "Missing mappings" from it and
/// lets a provider and an id be set per row.
/// </summary>
[ApiController]
[Authorize(Policy = "RequiresElevation")]
[Route("Plugins/CrossSourceMerge/Bestand")]
public class BestandController : ControllerBase
{
    private readonly ILibraryManager _bibliothek;
    private readonly IApplicationPaths _pfade;
    private readonly ILogger<BestandController> _log;

    /// <summary>New controller.</summary>
    public BestandController(ILibraryManager bibliothek, IApplicationPaths pfade, ILogger<BestandController> log)
    {
        _bibliothek = bibliothek;
        _pfade = pfade;
        _log = log;
    }

    private PluginConfiguration Config => Plugin.Instance?.Configuration ?? new PluginConfiguration();

    private string Zustandsdatei => Path.Combine(_pfade.PluginConfigurationsPath, "crosssource-zustand.json");

    /// <summary>One page of the inventory list.</summary>
    [HttpGet]
    public ActionResult<object> Liste(
        [FromQuery] string? art,
        [FromQuery] string? status,
        [FromQuery] string? suche,
        [FromQuery] string? kategorie,
        [FromQuery] string? quelle,
        [FromQuery] string? sort,
        [FromQuery] string? richtung,
        [FromQuery] int seite = 1,
        [FromQuery] int groesse = 50,
        [FromQuery] bool erneuern = false)
    {
        if (erneuern)
        {
            Bestand.Verwerfen();
        }

        var serie = string.Equals(art, "series", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(art, "tv", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(art, "serien", StringComparison.OrdinalIgnoreCase);
        var cfg = Config;
        var zustand = Zustand.Laden(Zustandsdatei, cfg.Quellen);
        var index = Bestand.Bibliothek(AusBibliothek);

        // "alle" means: movies and series in one list. Each row carries
        // its kind itself, so the UI no longer has to
        // filter by it.
        var alles = string.Equals(art, "alle", StringComparison.OrdinalIgnoreCase);
        IReadOnlyList<Bestand.Zeile> alle;
        int ohneMedium;
        if (alles)
        {
            var filme = Bestand.Ermitteln(cfg, false, index, zustand, _log);
            var serien = Bestand.Ermitteln(cfg, true, index, zustand, _log);
            alle = filme.Zeilen.Concat(serien.Zeilen).ToList();
            ohneMedium = filme.OhneMedium + serien.OhneMedium;
        }
        else
        {
            var ergebnis = Bestand.Ermitteln(cfg, serie, index, zustand, _log);
            alle = ergebnis.Zeilen;
            ohneMedium = ergebnis.OhneMedium;
        }

        var offen = alle.Count(z => z.Status != "zugeordnet");

        // Ignored source folders stay in the list - they are only kept out of
        // the target tree. The UI needs them for the "ignored" filter.
        var ignoriertMenge = new HashSet<string>(zustand.Ignoriert, StringComparer.OrdinalIgnoreCase);

        IEnumerable<Bestand.Zeile> gefiltert = alle;
        var wunsch = (status ?? "offen").Trim().ToLowerInvariant();
        gefiltert = wunsch switch
        {
            "alle" => gefiltert,
            "zugeordnet" => gefiltert.Where(z => z.Status == "zugeordnet"),
            "ohne-kennung" => gefiltert.Where(z => z.Status == "ohne-kennung"),
            "ohne-info" => gefiltert.Where(z => z.OhneInfo),
            "ignoriert" => gefiltert.Where(z => ignoriertMenge.Contains(z.Pfad)),
            _ => gefiltert.Where(z => z.Status != "zugeordnet" && !ignoriertMenge.Contains(z.Pfad))
        };

        if (!string.IsNullOrWhiteSpace(kategorie))
        {
            var wunschKat = kategorie.Trim();
            gefiltert = string.Equals(wunschKat, "standard", StringComparison.OrdinalIgnoreCase)
                ? gefiltert.Where(z => z.Kategorien.Count == 0)
                : gefiltert.Where(z => z.Kategorien.Contains(wunschKat, StringComparer.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(quelle) && !string.Equals(quelle, "alle", StringComparison.OrdinalIgnoreCase))
        {
            var wunschQuelle = quelle.Trim();
            gefiltert = gefiltert.Where(z => z.Quelle.Contains(wunschQuelle, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(suche))
        {
            var muster = suche.Trim();
            gefiltert = gefiltert.Where(z =>
                z.Ordner.Contains(muster, StringComparison.OrdinalIgnoreCase)
                || z.IstName.Contains(muster, StringComparison.OrdinalIgnoreCase)
                || z.Quelle.Contains(muster, StringComparison.OrdinalIgnoreCase)
                || (z.IstId ?? string.Empty).Contains(muster, StringComparison.OrdinalIgnoreCase));
        }

        var liste = gefiltert.ToList();
        var schluessel = (sort ?? "name").Trim().ToLowerInvariant();
        var ab = string.Equals(richtung, "ab", StringComparison.OrdinalIgnoreCase)
                 || string.Equals(richtung, "desc", StringComparison.OrdinalIgnoreCase)
                 || string.Equals(richtung, "descending", StringComparison.OrdinalIgnoreCase);

        // Empty values always go last - also with descending sorting.
        var mitWert = liste.Where(z => Wert(z, schluessel) is not null).ToList();
        var ohneWert = liste.Where(z => Wert(z, schluessel) is null).ToList();
        var sortiert = mitWert
            .OrderBy(z => Wert(z, schluessel), StringComparer.OrdinalIgnoreCase)
            .ThenBy(z => z.Ordner, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (ab)
        {
            sortiert.Reverse();
        }

        sortiert.AddRange(ohneWert.OrderBy(z => z.Ordner, StringComparer.OrdinalIgnoreCase));

        var proSeite = Math.Clamp(groesse, 10, 500);
        var seiten = Math.Max(1, (int)Math.Ceiling(sortiert.Count / (double)proSeite));
        var aktuelle = Math.Clamp(seite, 1, seiten);
        var teil = sortiert.Skip((aktuelle - 1) * proSeite).Take(proSeite)
            .Select(z => new
            {
                art = z.Art,
                quelle = z.Quelle,
                ordner = z.Ordner,
                pfad = z.Pfad,
                datei = z.Datei,
                istId = z.IstId,
                istHerkunft = z.IstHerkunft,
                istName = z.IstName,
                istJahr = z.IstJahr,
                handAnbieter = z.HandAnbieter,
                handKennung = z.HandKennung,
                handName = z.HandName,
                handJahr = z.HandJahr,
                ziel = z.Ziel,
                status = z.Status,
                ohneInfo = z.OhneInfo,
                fehlt = z.Fehlt,
                kategorien = z.Kategorien,
                ignoriert = ignoriertMenge.Contains(z.Pfad),

                // Default of THIS row: a mixed list shows films and series,
                // and both kinds have their own default tree. The list-wide
                // value below stays for compatibility.
                standardKategorie = Kategorien.Standard(cfg.Kategorien, z.Art == "series")?.Name,
                fremdeStandard = Kategorien.Standard(cfg.Kategorien, z.Art != "series")?.Name
            })
            .ToList();

        return Ok(new
        {
            gesamt = alle.Count,
            offen,
            gefiltert = sortiert.Count,
            ignoriert = alle.Count(z => ignoriertMenge.Contains(z.Pfad)),
            seite = aktuelle,
            seiten,
            groesse = proSeite,
            sort = schluessel,
            richtung = ab ? "ab" : "auf",
            ohneMedium,
            kategorien = Kategorien.Liste(cfg.Kategorien, serie).Select(k => k.Name).ToList(),

            // Categories of the other kind: selectable in the title list, so
            // a movie can also be filed under "Dokumentationen" or into a
            // series tree. The UI shows them separately.
            fremdeKategorien = cfg.Kategorien
                .Where(k => k.IstSerie != serie && !string.IsNullOrWhiteSpace(k.Zielpfad))
                .Select(k => k.Name)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList(),

            // Default category of the other kind: a film that is really a
            // series is filed there in one step, without picking a tree first.
            fremdeStandard = Kategorien.Standard(cfg.Kategorien, !serie)?.Name,
            // The name identifies a source now - the tag may stand for two of
            // them and would collide in the filter and in the legend.
            quellen = cfg.Quellen
                .Select(q => string.IsNullOrWhiteSpace(q.Name) ? q.Kennung : q.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList(),
            standardKategorie = Kategorien.Standard(cfg.Kategorien, serie)?.Name,
            tmdbSchluessel = !string.IsNullOrWhiteSpace(cfg.TmdbSchluessel),

            // When the folders were last read from disk - the page shows it
            // next to "Refresh", since new folders appear only after a rescan.
            gescannt = Bestand.Gescannt,
            omdbSchluessel = !string.IsNullOrWhiteSpace(cfg.OmdbSchluessel),
            zeilen = teil
        });
    }

    /// <summary>Puts source folders on the ignore list or takes them off.</summary>
    [HttpPost("Ignorieren")]
    public ActionResult<object> Ignorieren([FromBody] IgnorierAnfrage anfrage)
    {
        var pfade = (anfrage.Pfade ?? new List<string>())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (pfade.Count == 0)
        {
            return BadRequest(new { hinweis = "No folder given" });
        }

        var cfg = Config;
        var zustand = Zustand.Laden(Zustandsdatei, cfg.Quellen);
        var menge = new HashSet<string>(zustand.Ignoriert, StringComparer.OrdinalIgnoreCase);
        var aufDieListe = anfrage.Ignorieren ?? true;

        var geaendert = 0;
        foreach (var pfad in pfade)
        {
            geaendert += (aufDieListe ? menge.Add(pfad) : menge.Remove(pfad)) ? 1 : 0;
        }

        // The front end knows the target folder of every row; keeping it
        // lets the clean-up remove an ignored folder without waiting.
        if (anfrage.Ziele is not null)
        {
            foreach (var (pfad, ziel) in anfrage.Ziele)
            {
                var sauber = (pfad ?? string.Empty).Trim();
                if (sauber.Length == 0)
                {
                    continue;
                }

                if (aufDieListe && !string.IsNullOrWhiteSpace(ziel))
                {
                    zustand.IgnoriertZiel[sauber] = ziel.Trim();
                }
                else
                {
                    zustand.IgnoriertZiel.Remove(sauber);
                }
            }
        }

        foreach (var p in pfade.Where(p => !aufDieListe))
        {
            zustand.IgnoriertZiel.Remove(p);
        }

        zustand.Ignoriert = menge.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        zustand.Speichern();

        return Ok(new
        {
            ignoriert = zustand.Ignoriert.Count,
            geaendert,
            aufDerListe = aufDieListe
        });
    }

    private static string? Wert(Bestand.Zeile z, string schluessel) => schluessel switch
    {
        "quelle" => z.Quelle,
        "jahr" => z.IstJahr?.ToString(CultureInfo.InvariantCulture),
        "id" => z.IstId,
        "ziel" => z.Ziel,
        "status" => z.Status,
        _ => string.IsNullOrWhiteSpace(z.IstName) ? null : z.IstName
    };

    /// <summary>Request: folders to ignore, and whether to add or remove them.</summary>
    public sealed class IgnorierAnfrage
    {
        /// <summary>Full paths of the source folders.</summary>
        public List<string>? Pfade { get; set; }

        /// <summary>Target folder per source path, so it can leave at once.</summary>
        public Dictionary<string, string>? Ziele { get; set; }

        /// <summary>True adds, false removes.</summary>
        public bool? Ignorieren { get; set; }
    }

    private TmdbIndex AusBibliothek()
    {
        var bestand = new List<(string Id, string Titel, int? Jahr)>();
        try
        {
            var abfrage = new InternalItemsQuery
            {
                IncludeItemTypes = new[] { BaseItemKind.Movie, BaseItemKind.Series },
                Recursive = true
            };

            foreach (var item in _bibliothek.GetItemList(abfrage))
            {
                if (!item.ProviderIds.TryGetValue("Tmdb", out var tid) || string.IsNullOrWhiteSpace(tid))
                {
                    continue;
                }

                bestand.Add((tid, item.Name, item.ProductionYear));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning("Library not readable, working without title index: {Fehler}", ex.Message);
        }

        return TmdbIndex.AusBestand(bestand);
    }
}
