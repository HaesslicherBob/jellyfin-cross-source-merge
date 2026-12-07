using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.CrossSourceMerge.Engine;

/// <summary>
/// Title and year straight from TMDB (detail lookup by id), kept on disk.
///
/// The target folder name must come from TMDB, not from what a source
/// provider called the file: the source carries "DE NEU", wrong years and
/// release tags, and every new provider renames the same work differently.
/// One lookup per id is enough - the answer is cached, so the next run makes
/// no request at all.
///
/// Movie and series ids are separate number spaces at TMDB (movie 550 and
/// tv 550 are different works), and a title depends on the language asked
/// for. Every cache key and every "missing" mark therefore carries the kind
/// and the language: "movie|de-DE|550".
/// </summary>
public sealed class TmdbKatalog
{
    private const int Parallel = 8;

    private readonly Dictionary<string, Eintrag> _eintraege;
    private readonly HashSet<string> _fehlt;
    private readonly string _datei;
    private readonly HttpClient _http;
    private readonly string _schluessel;
    private readonly string _sprache;
    private readonly ILogger _log;
    private bool _schluesselAbgelehnt;
    private int _abfragen;
    private int _fehler;

    private TmdbKatalog(
        string datei,
        Dictionary<string, Eintrag> eintraege,
        HashSet<string> fehlt,
        HttpClient http,
        string schluessel,
        string sprache,
        ILogger log)
    {
        _datei = datei;
        _eintraege = eintraege;
        _fehlt = fehlt;
        _http = http;
        _schluessel = schluessel;
        _sprache = sprache;
        _log = log;
    }

    /// <summary>Requests actually sent.</summary>
    public int Abfragen => Volatile.Read(ref _abfragen);

    /// <summary>Ids the catalog knows a title for in its language.</summary>
    public int Anzahl
    {
        get
        {
            var praefix = "|" + _sprache + "|";
            return _eintraege.Keys.Count(k => k.Contains(praefix, StringComparison.Ordinal));
        }
    }

    /// <summary>Cache key for one id of one kind in one language.</summary>
    public static string Schluessel(string id, bool serie, string sprache)
        => (serie ? "tv" : "movie") + "|" + sprache + "|" + id;

    // Keys from before kind and language were part of the key were a bare
    // number - nobody can tell whether a movie or a series title is behind
    // one, so they are dropped and fetched again once.
    private static bool GueltigerSchluessel(string schluessel)
    {
        var teile = schluessel.Split('|');
        return teile.Length == 3
               && (teile[0] == "movie" || teile[0] == "tv")
               && teile[1].Length > 0
               && teile[2].Length > 0
               && teile[2].All(char.IsDigit);
    }

    /// <summary>Reads the cache; a broken file is ignored, not fatal.</summary>
    public static TmdbKatalog Laden(
        string datei,
        HttpClient http,
        string schluessel,
        string sprache,
        ILogger log)
    {
        var eintraege = new Dictionary<string, Eintrag>(StringComparer.Ordinal);
        var fehlt = new HashSet<string>(StringComparer.Ordinal);

        try
        {
            if (File.Exists(datei))
            {
                var inhalt = JsonSerializer.Deserialize<Datei>(File.ReadAllText(datei));
                var verworfen = 0;
                foreach (var (id, eintrag) in inhalt?.Eintraege ?? new Dictionary<string, Eintrag>())
                {
                    if (!GueltigerSchluessel(id))
                    {
                        verworfen++;
                    }
                    else if (!string.IsNullOrWhiteSpace(eintrag?.Titel))
                    {
                        eintraege[id] = eintrag!;
                    }
                }

                foreach (var id in inhalt?.Fehlt ?? new List<string>())
                {
                    if (GueltigerSchluessel(id))
                    {
                        fehlt.Add(id);
                    }
                    else
                    {
                        verworfen++;
                    }
                }

                if (verworfen > 0)
                {
                    log.LogInformation(
                        "TMDB cache {Datei}: {Verworfen} entries without kind and language dropped, they are fetched again",
                        datei,
                        verworfen);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            log.LogWarning("TMDB cache {Datei} unreadable, starting empty: {Fehler}", datei, ex.Message);
        }

        return new TmdbKatalog(datei, eintraege, fehlt, http, schluessel, sprache, log);
    }

    /// <summary>Title and year from TMDB, or null when unknown.</summary>
    public (string Titel, string? Jahr)? Info(string? id, bool serie)
    {
        if (!string.IsNullOrWhiteSpace(id)
            && _eintraege.TryGetValue(Schluessel(id.Trim(), serie, _sprache), out var eintrag)
            && !string.IsNullOrWhiteSpace(eintrag.Titel))
        {
            return (eintrag.Titel!, eintrag.Jahr);
        }

        return null;
    }

    /// <summary>
    /// Fetches title and year for every id the catalog does not know yet.
    /// Ids without a TMDB record are remembered as missing so they are not
    /// asked again on every run.
    /// </summary>
    public async Task AuffuellenAsync(IEnumerable<(string Id, bool Serie)> ids, CancellationToken ct)
    {
        var offen = ids
            .Where(i => !string.IsNullOrWhiteSpace(i.Id))
            .Select(i => (i.Id.Trim(), i.Serie))
            .Where(i => i.Item1.All(char.IsDigit))
            .Select(i => (Id: i.Item1, i.Serie, Schluessel: Schluessel(i.Item1, i.Serie, _sprache)))
            .DistinctBy(i => i.Schluessel, StringComparer.Ordinal)
            .Where(i => !_eintraege.ContainsKey(i.Schluessel) && !_fehlt.Contains(i.Schluessel))
            .ToList();

        if (offen.Count == 0 || string.IsNullOrWhiteSpace(_schluessel) || _schluesselAbgelehnt)
        {
            return;
        }

        var sperre = new SemaphoreSlim(Parallel);

        try
        {
            var aufgaben = offen.Select(async eintrag =>
            {
                await sperre.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    await HolenAsync(eintrag.Id, eintrag.Serie, eintrag.Schluessel, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
                {
                    Interlocked.Increment(ref _fehler);
                }
                finally
                {
                    sperre.Release();
                }
            });

            await Task.WhenAll(aufgaben).ConfigureAwait(false);
        }
        finally
        {
            sperre.Dispose();
        }

        _log.LogInformation(
            "TMDB titles: {Abfragen} requests, {Bekannt} ids known, {Fehlt} without record, {Fehler} failed",
            Abfragen,
            _eintraege.Count,
            _fehlt.Count,
            Volatile.Read(ref _fehler));
    }

    /// <summary>Writes the cache; failure only costs requests next time.</summary>
    public void Speichern()
    {
        try
        {
            var inhalt = new Datei
            {
                Stand = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                Eintraege = _eintraege,
                Fehlt = _fehlt.OrderBy(f => f, StringComparer.Ordinal).ToList()
            };

            var zwischen = _datei + ".neu";
            File.WriteAllText(zwischen, JsonSerializer.Serialize(inhalt, new JsonSerializerOptions { WriteIndented = false }));
            File.Move(zwischen, _datei, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.LogWarning("TMDB cache {Datei} not writable: {Fehler}", _datei, ex.Message);
        }
    }

    private async Task HolenAsync(string id, bool serie, string schluessel, CancellationToken ct)
    {
        if (_schluesselAbgelehnt)
        {
            return;
        }

        var art = serie ? "tv" : "movie";
        var url = $"https://api.themoviedb.org/3/{art}/{Uri.EscapeDataString(id)}"
                  + $"?api_key={Uri.EscapeDataString(_schluessel)}"
                  + $"&language={Uri.EscapeDataString(_sprache)}";

        for (var versuch = 0; versuch < 2; versuch++)
        {
            Interlocked.Increment(ref _abfragen);
            using var antwort = await _http.GetAsync(url, ct).ConfigureAwait(false);

            if (antwort.StatusCode == HttpStatusCode.NotFound)
            {
                lock (_fehlt)
                {
                    _fehlt.Add(schluessel);
                }

                return;
            }

            if (antwort.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                // A wrong key would otherwise cost thousands of requests.
                _schluesselAbgelehnt = true;
                _log.LogError("TMDB rejected the key ({Status}) - titles stay from the library", (int)antwort.StatusCode);
                return;
            }

            if ((int)antwort.StatusCode == 429)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(1000 * (versuch + 1)), ct).ConfigureAwait(false);
                continue;
            }

            if (!antwort.IsSuccessStatusCode)
            {
                return;
            }

            var daten = await antwort.Content.ReadFromJsonAsync<Antwort>(cancellationToken: ct).ConfigureAwait(false);
            var titel = daten?.Titel ?? daten?.SerienTitel;
            if (string.IsNullOrWhiteSpace(titel))
            {
                return;
            }

            lock (_eintraege)
            {
                _eintraege[schluessel] = new Eintrag
                {
                    Titel = titel!.Trim(),
                    Jahr = JahrAus(daten?.Erscheinungsdatum ?? daten?.ErstesDatum)
                };
            }

            return;
        }
    }

    private static string? JahrAus(string? datum)
        => string.IsNullOrWhiteSpace(datum) || datum.Length < 4 ? null : datum[..4];

    /// <summary>One cached record.</summary>
    public sealed class Eintrag
    {
        /// <summary>Title as TMDB writes it.</summary>
        [JsonPropertyName("titel")]
        public string? Titel { get; set; }

        /// <summary>Release year (four digits).</summary>
        [JsonPropertyName("jahr")]
        public string? Jahr { get; set; }
    }

    private sealed class Datei
    {
        [JsonPropertyName("stand")]
        public string? Stand { get; set; }

        [JsonPropertyName("eintraege")]
        public Dictionary<string, Eintrag>? Eintraege { get; set; }

        [JsonPropertyName("fehlt")]
        public List<string>? Fehlt { get; set; }
    }

    private sealed class Antwort
    {
        [JsonPropertyName("title")]
        public string? Titel { get; set; }

        [JsonPropertyName("name")]
        public string? SerienTitel { get; set; }

        [JsonPropertyName("release_date")]
        public string? Erscheinungsdatum { get; set; }

        [JsonPropertyName("first_air_date")]
        public string? ErstesDatum { get; set; }
    }
}
