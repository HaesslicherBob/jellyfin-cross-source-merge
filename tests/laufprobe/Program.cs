using Jellyfin.Plugin.CrossSourceMerge;
using Jellyfin.Plugin.CrossSourceMerge.Engine;
using Microsoft.Extensions.Logging.Abstractions;

// Checks the naming rules and a small run against real folders.
// Usage: dotnet run -- [source-folder ...] [--ziel=/path]
// Without arguments only the rule tests run.

var fehler = 0;
void Pruefe(string was, string erwartet, string ist)
{
    if (string.Equals(erwartet, ist, StringComparison.Ordinal))
    {
        Console.WriteLine($"  ok   {was}");
        return;
    }

    fehler++;
    Console.WriteLine($"  FAIL {was}\n       expected: {erwartet}\n       actual:   {ist}");
}

// --fremdsystem: what is different on another operating system.
if (args.Contains("--fremdsystem"))
{
    var basis = Path.Combine(Path.GetTempPath(), "csm-fremd-" + Guid.NewGuid().ToString("N")[..6]);
    Directory.CreateDirectory(basis);

    // 1. Links: yes on a local file system, otherwise with a clear message.
    var verweise = Betriebssystem.VerweiseMoeglich(basis, out var grundVerweis);
    Pruefe("local folder accepts links", "True", verweise.ToString());
    Pruefe("no reason on success", "", grundVerweis);
    Pruefe("probe file is not left behind", "0", Directory.GetFiles(basis).Length.ToString());

    // 2. Case sensitivity is measured, not guessed.
    Pruefe("Linux folder is case-sensitive", "False", Betriebssystem.IgnoriertGrossKleinschreibung(basis).ToString());
    Pruefe("same path is equal", "True",
        Betriebssystem.Gleich(Path.Combine(basis, "Film.mkv"), Path.Combine(basis, "Film.mkv")).ToString());
    Pruefe("different case is a different path on Linux", "False",
        Betriebssystem.Gleich(Path.Combine(basis, "Film.mkv"), Path.Combine(basis, "film.mkv")).ToString());

    // 3. Program name with the extension of the system.
    var erwartet = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
    Pruefe("program name matches the system", erwartet, Betriebssystem.Programm("ffmpeg"));

    // 4. Find ffmpeg via PATH - with the extension of the system.
    var bin = Path.Combine(basis, "bin");
    Directory.CreateDirectory(bin);
    var ffmpeg = Path.Combine(bin, Betriebssystem.Programm("ffmpeg"));
    File.WriteAllText(ffmpeg, "#!/bin/sh\nexit 0\n");
    if (!OperatingSystem.IsWindows())
    {
        File.SetUnixFileMode(ffmpeg, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    var ffprobeDatei = Path.Combine(bin, Betriebssystem.Programm("ffprobe"));
    File.WriteAllText(ffprobeDatei, "#!/bin/sh\nexit 0\n");

    var alterPfad = Environment.GetEnvironmentVariable("PATH");
    Environment.SetEnvironmentVariable("PATH", bin);
    var gefunden = Schatten.Ffmpeg(null);
    var probe = MediaInfo.Ffprobe(gefunden);
    Environment.SetEnvironmentVariable("PATH", alterPfad);

    Pruefe("ffmpeg is found in PATH", ffmpeg, gefunden);
    Pruefe("ffprobe looked up next to ffmpeg (same extension)", Path.Combine(bin, Betriebssystem.Programm("ffprobe")), probe ?? "(not found)");

    // 6. File names: Windows forbids more than Linux.
    Pruefe("Windows: colon becomes a dash", "Dune - Part Two (2024)",
        Betriebssystem.Dateiname("Dune: Part Two (2024)", true));
    Pruefe("Windows: asterisk and question mark replaced", "A-B-C", Betriebssystem.Dateiname("A*B?C", true));
    Pruefe("Windows: quotes and angle brackets removed", "a-b-c-d-e", Betriebssystem.Dateiname("a\"b<c>d|e", true));
    Pruefe("Windows: trailing dot removed", "Ende", Betriebssystem.Dateiname("Ende...", true));
    Pruefe("Windows: trailing space removed", "Ende", Betriebssystem.Dateiname("Ende   ", true));
    Pruefe("Windows: device name gets an underscore", "_CON", Betriebssystem.Dateiname("CON", true));
    Pruefe("Windows: COM1 is a device name", "_COM1", Betriebssystem.Dateiname("COM1", true));
    Pruefe("Windows: COM10 is not one", "COM10", Betriebssystem.Dateiname("COM10", true));
    Pruefe("Windows: control characters removed", "abc", Betriebssystem.Dateiname("a\u0001b\u0007c", true));
    Pruefe("Linux: colon stays", "Dune: Part Two (2024)", Betriebssystem.Dateiname("Dune: Part Two (2024)", false));
    Pruefe("Windows: empty name becomes an underscore", "_", Betriebssystem.Dateiname("", true));

    // 5. Language: empty means server language.
    Sprache.Standardwert = "de-DE";
    Pruefe("empty setting takes the server language", "de-DE", Sprache.Wert(""));
    Pruefe("own setting wins", "en-US", Sprache.Wert("en-US"));
    Pruefe("spaces do not count", "de-DE", Sprache.Wert("   "));
    Pruefe("from language and country", "de-DE", Sprache.Aus("de", "DE"));
    Pruefe("country is upper-cased", "pt-BR", Sprache.Aus("pt", "br"));
    Pruefe("language alone stays", "de", Sprache.Aus("de", ""));
    Pruefe("English without input", "en-US", Sprache.Aus(null, null));
    Pruefe("complete value stays", "de-AT", Sprache.Aus("de-AT", "DE"));

    Console.WriteLine(fehler == 0 ? "OTHER SYSTEM OK" : "OTHER SYSTEM FAIL");
    return fehler == 0 ? 0 : 1;
}

// --sicherung: a broken backup must not replace the state.
if (args.Contains("--sicherung"))
{
    var basis = Path.Combine(Path.GetTempPath(), "csm-sicher-" + Guid.NewGuid().ToString("N")[..6]);
    Directory.CreateDirectory(basis);

    var gut = Path.Combine(basis, "20260101-000000-zustand.json");
    File.WriteAllText(gut, "{\"Zuordnungen\":{\"Test (2000)\":{\"Name\":\"Test\"}}}");

    var kaputt = Path.Combine(basis, "20260101-000001-zustand.json");
    File.WriteAllText(kaputt, "{\"Zuordnungen\":{");

    var leere = Path.Combine(basis, "20260101-000002-zustand.json");
    File.WriteAllText(leere, "");

    var liste = Path.Combine(basis, "20260101-000003-zustand.json");
    File.WriteAllText(liste, "[1,2,3]");

    var fehlt = Path.Combine(basis, "gibtsnicht.json");

    Pruefe("good backup is readable", "True", Zustandsdatei.Lesbar(gut, out var m1).ToString());
    Pruefe("truncated backup rejected", "False", Zustandsdatei.Lesbar(kaputt, out var m2).ToString());
    Pruefe("reason is given", "True", m2.Contains("JSON").ToString());
    Pruefe("empty file rejected", "False", Zustandsdatei.Lesbar(leere, out _).ToString());
    Pruefe("no object rejected", "False", Zustandsdatei.Lesbar(liste, out var m3).ToString());
    Pruefe("reason for a list", "True", m3.Contains("Objekt").ToString());
    Pruefe("missing file rejected", "False", Zustandsdatei.Lesbar(fehlt, out _).ToString());

    Console.WriteLine(fehler == 0 ? "BACKUP OK" : "BACKUP FAIL");
    return fehler == 0 ? 0 : 1;
}

// --kategorien: a title can be in several categories, patterns apply.
if (args.Contains("--kategorien"))
{
    var log = NullLogger.Instance;
    var basis = Path.Combine(Path.GetTempPath(), "csm-kat-" + Guid.NewGuid().ToString("N")[..6]);
    var q = Path.Combine(basis, "quelle");
    foreach (var n in new[] { "Planet Erde (2006)", "Tiefsee Doku (2019)", "Irgendein Film (2020)" })
    {
        Directory.CreateDirectory(Path.Combine(q, n));
        File.WriteAllText(Path.Combine(q, n, n + ".mkv"), "x");
    }

    var katQuellen = new List<Quelle> { new() { Kennung = "1 Lokal", Art = Quellenart.Lokal, Rang = 1, Pfad = q } };
    var gruppen = Scannen.Filme(katQuellen, TmdbIndex.AusBestand(Array.Empty<(string, string, int?)>()),
        new Dictionary<string, (string, string?)>(), log);

    var liste = new List<KategorieKonfig>
    {
        new() { Name = "Filme", IstSerie = false, Zielpfad = Path.Combine(basis, "filme"), Standard = true },
        new() { Name = "Dokumentationen", IstSerie = false, Zielpfad = Path.Combine(basis, "doku"), Muster = "Doku;Dokumentation" }
    };

    var zustand = Zustand.Laden(Path.Combine(basis, "zustand.json"));
    var g = gruppen.Values.First();
    zustand.Kategorien[Kategorien.Medium(false, g.Schluessel)] = new List<string> { "Filme", "Dokumentationen" };
    var v = Kategorien.Aufloesen(liste, false, gruppen, zustand);

    Console.WriteLine($"Titles: {gruppen.Count}");
    foreach (var (k, namen) in v.OrderBy(x => x.Key, StringComparer.Ordinal))
    {
        Console.WriteLine($"  {k} -> {string.Join(", ", namen.OrderBy(n => n, StringComparer.Ordinal))}");
    }

    var doku = v.Count(kv => kv.Value.Contains("Dokumentationen"));
    var zahlFilme = v.Count(kv => kv.Value.Contains("Filme"));
    var zahlBeide = v.Count(kv => kv.Value.Count == 2);
    Console.WriteLine($"Movies {zahlFilme} / docs {doku} / in both {zahlBeide}");

    var katPlan = Planen.Filme(gruppen, Path.Combine(basis, "doku"), katQuellen,
        v.Where(kv => kv.Value.Contains("Dokumentationen")).Select(kv => kv.Key).ToHashSet(StringComparer.Ordinal));
    Console.WriteLine($"Doc plan: {katPlan.Count} entries, e.g. {Path.GetRelativePath(basis, katPlan[0].Ziel)}");

    // Only one category set (the way via the list): the title must disappear
    // from "Filme", otherwise it sits in two libraries.
    var nurDoku = gruppen.Values.First(x => x.Anzeigename.Contains("Tiefsee"));
    zustand.Kategorien[Kategorien.Medium(false, nurDoku.Schluessel)] = new List<string> { "Dokumentationen" };
    var v2 = Kategorien.Aufloesen(liste, false, gruppen, zustand);
    var umzug = !v2[nurDoku.Schluessel].Contains("Filme") && v2[nurDoku.Schluessel].Contains("Dokumentationen");
    Console.WriteLine(umzug ? "  Relocation: docs only, no longer movies" : "  Relocation: FAIL " + string.Join(",", v2[nurDoku.Schluessel]));

    var ok = zahlFilme == 2 && doku == 2 && zahlBeide == 1 && katPlan.Count == 2 && umzug;
    Console.WriteLine(ok ? "CATEGORIES OK" : "CATEGORIES FAIL");
    Directory.Delete(basis, true);
    return ok ? 0 : 1;
}

// --schatten: dead source, existing links stay, only new ones become a placeholder.
if (args.Contains("--schatten"))
{
    var log = NullLogger.Instance;
    var basis = Path.Combine(Path.GetTempPath(), "csm-schatten-" + Guid.NewGuid().ToString("N")[..6]);
    var q = Path.Combine(basis, "quelle");
    var z = Path.Combine(basis, "ziel");
    Directory.CreateDirectory(q);
    Directory.CreateDirectory(Path.Combine(z, "Werk A"));
    File.WriteAllText(Path.Combine(q, "a.mkv"), "a");
    File.WriteAllText(Path.Combine(q, "b.mkv"), "b");
    File.CreateSymbolicLink(Path.Combine(z, "Werk A", "A - 1 Lokal.mkv"), Path.Combine(q, "a.mkv"));
    File.CreateSymbolicLink(Path.Combine(z, "Werk A", "B - 1 Lokal.mkv"), Path.Combine(q, "b.mkv"));

    var zustand = Zustand.Laden(Path.Combine(basis, "zustand.json"));
    zustand.Merken("movie", "tmdb:4711", 999, new Medienprofil(120, 1280, 720, null, null, null, null), "/egal");

    // Source disappears.
    Directory.Delete(q, true);

    var toteListe = new List<Quelle> { new() { Kennung = "1 Lokal", Art = Quellenart.Nas, Rang = 1, Pfad = q } };
    var tot = Schatten.ToteWurzeln(toteListe, log);
    Console.WriteLine($"Dead roots: {tot.Count}");

    var gefunden = Schatten.Pfade(z, false, tot, log);
    Console.WriteLine($"Shadow entries: {gefunden.Count}");

    var plan = gefunden.Keys.Select(p => new PlanEintrag { Ziel = p, Quelle = null }).ToList();
    plan.Add(new PlanEintrag { Ziel = Path.Combine(z, "Werk Neu", "Neu - 1 Lokal.mkv"), Quelle = Path.Combine(q, "c.mkv"), WerkKennung = "tmdb:4711" });

    var bericht = new Laufbericht();
    var ffmpeg = Schatten.Ffmpeg(null);
    Anwenden.Schreiben(plan, false, bericht, log, zustand, tot, null, ffmpeg);
    Console.WriteLine($"ffmpeg: {ffmpeg ?? "(not found)"}");

    var a = Path.Combine(z, "Werk A", "A - 1 Lokal.mkv");
    var neu = Path.Combine(z, "Werk Neu", "Neu - 1 Lokal.mkv");
    Console.WriteLine($"Shadow {bericht.Schatten} / placeholders {bericht.Attrappen} / errors {bericht.FehlerZahl}");
    Console.WriteLine($"Link unchanged: {new FileInfo(a).LinkTarget is not null && new FileInfo(a).LinkTarget!.Contains("quelle")}");
    Console.WriteLine($"Placeholder present: {File.Exists(neu)}, size {(File.Exists(neu) ? new FileInfo(neu).Length : 0)}");
    Console.WriteLine($"Placeholder is a regular file: {(File.Exists(neu) && new FileInfo(neu).LinkTarget is null)}");
    var masse = MediaInfo.Erheben(neu, MediaInfo.Ffprobe(Schatten.Ffmpeg(null)));
    Console.WriteLine($"Placeholder dimensions: {masse.Breite}x{masse.Hoehe}, {masse.Dauer}s (expected 1280x720, 120s)");

    // Without ffmpeg there is no placeholder. Then the run must *say* it -
    // a silent failure would be the fault. (On a machine without ffmpeg
    // the rest cannot be checked; that is a gap of the environment,
    // not of the plugin.)
    var ok = ffmpeg is null
        ? bericht.Schatten == 2 && bericht.Attrappen == 0 && bericht.FehlerZahl == 1
          && bericht.Fehler.Count == 1 && bericht.Fehler[0].Contains("ffmpeg missing", StringComparison.OrdinalIgnoreCase)
          && new FileInfo(a).LinkTarget is not null
        : bericht.Schatten == 2 && bericht.Attrappen == 1 && bericht.FehlerZahl == 0
          && new FileInfo(a).LinkTarget is not null && File.Exists(neu) && new FileInfo(neu).Length > 0
          && masse.Breite == 1280 && masse.Hoehe == 720 && masse.Dauer is >= 118 and <= 122;
    Console.WriteLine(ffmpeg is null
        ? (ok ? "SHADOW OK (without ffmpeg: the error is reported)" : "SHADOW FAIL")
        : (ok ? "SHADOW OK" : "SHADOW FAIL"));
    Directory.Delete(basis, true);
    return ok ? 0 : 1;
}

Console.WriteLine("Naming rules");

// Target names with an id stay intact, the id matters to Jellyfin.
Pruefe(
    "Canonical keeps the tmdbid tag",
    "10 Cloverfield Lane (2016) [tmdbid-333371]",
    Textregeln.Canonical("10 Cloverfield Lane (2016) [tmdbid-333371]"));

// Comparison key: dotted names with release tags and plain names must coincide.
Pruefe(
    "Norm dotted == Norm name",
    Textregeln.Norm("Nordlicht (1994)"),
    Textregeln.Norm("Nordlicht.1994.German.DL.1080p.BluRay"));

Pruefe("Norm dotted", "nordlicht 1994", Textregeln.Norm("Nordlicht.1994.German.DL.1080p.BluRay"));

// Articles must NOT disappear - otherwise 'Der Blade Runner'
// and 'Blade Runner' collide.
Pruefe(
    "Norm keeps articles",
    "der blade runner 1982",
    Textregeln.Norm("Der Blade Runner (1982)"));

// Remakes stay separate.
Pruefe("Norm separates years", "aladdin 1992|aladdin 2019", Textregeln.Norm("Aladdin (1992)") + "|" + Textregeln.Norm("Aladdin (2019)"));

// Numbers in the title are not a year.
Pruefe("Norm keeps 2049", "blade runner 2049 2017", Textregeln.Norm("Blade Runner 2049 (2017)"));

// Umlauts: resolve the accent, do not cut it off.
Pruefe("Norm accents", "pokemon 1999", Textregeln.Norm("Pokémon (1999)"));

// DE without brackets becomes brackets.
Pruefe("Canonical DE", "Irgendein Film (2024)", Textregeln.Canonical("Irgendein Film 2024 DE"));

// A bare number as year gets brackets.
Pruefe("Canonical year at the end", "Heidi (1974)", Textregeln.Canonical("Heidi - 1974"));

// Underscore is a separator.
Pruefe("Canonical underscore", "Die Nackte Kanone (1988)", Textregeln.Canonical("Die_Nackte_Kanone_(1988)"));

// Duplicate year.
Pruefe("Canonical duplicate year", "Titel (2020)", Textregeln.Canonical("Titel 2020 (2020)"));

// Year trap: Jellyfin reads four-digit ids from 1900 to 2099 as a year.
Pruefe("Year trap 1930", "true", Textregeln.JahresFalle("1930").ToString().ToLowerInvariant());
Pruefe("Year trap 10009", "false", Textregeln.JahresFalle("10009").ToString().ToLowerInvariant());
Pruefe("Year trap 1800", "false", Textregeln.JahresFalle("1800").ToString().ToLowerInvariant());

// A film that is really a series (a miniseries sold as one film): the folder
// carries no episode numbers, yet the title has to become S01E01 - otherwise
// the switch would find the right id and the merge would still write nothing.
var esGruppe = new Gruppe
{
    Schluessel = "tmdb:1961",
    Anzeigename = "Stephen King's Es (1990) [tmdbid-1961]",
    TmdbId = "1961"
};
esGruppe.Beitraege["1 Probe"] = new Quellenbeitrag
{
    Wurzel = "/probe/1",
    Ordner = "/probe/1/Es (1990)",
    Datei = "/probe/1/Es (1990)/Es (1990).mkv"
};
var esQuellen = new List<Quelle>
{
    new Quelle { Name = "1 Probe", Kennung = "Probe", Art = Quellenart.Lokal, Rang = 1, Pfad = "/probe/1" }
};
var esGruppen = new Dictionary<string, Gruppe>(StringComparer.Ordinal) { [esGruppe.Schluessel] = esGruppe };
var esPlan = Planen.Serien(esGruppen, "/ziel-serien", esQuellen, folgenErfinden: true);
Pruefe("Film as series: one episode", "1", esPlan.Count.ToString());
Pruefe("Film as series: season folder", "true", esPlan.Any(e => e.Ziel.Contains("Season 01")).ToString().ToLowerInvariant());
Pruefe("Film as series: episode name", "true", esPlan.Any(e => e.Ziel.Contains("S01E01")).ToString().ToLowerInvariant());
Pruefe("Film as series: marked as series", "true", esPlan.All(e => e.IstSerie).ToString().ToLowerInvariant());
Pruefe("Film as series: opt-in only", "0",
    Planen.Serien(esGruppen, "/ziel-serien", esQuellen, folgenErfinden: false).Count.ToString());

// Priority in front of the tag: two sources of the same media kind may carry
// the same tag, the priority keeps the file names apart.
var dupGruppe = new Gruppe
{
    Schluessel = "tmdb:4242",
    Anzeigename = "Beispiel (1999) [tmdbid-4242]",
    TmdbId = "4242"
};
dupGruppe.Beitraege["NAS Eins"] = new Quellenbeitrag
{
    Wurzel = "/probe/a",
    Ordner = "/probe/a/Beispiel (1999)",
    Datei = "/probe/a/Beispiel (1999)/Beispiel (1999).mkv"
};
dupGruppe.Beitraege["NAS Zwei"] = new Quellenbeitrag
{
    Wurzel = "/probe/b",
    Ordner = "/probe/b/Beispiel (1999)",
    Datei = "/probe/b/Beispiel (1999)/Beispiel (1999).mkv"
};
var dupQuellen = new List<Quelle>
{
    new Quelle { Name = "NAS Eins", Kennung = "NAS", Art = Quellenart.Nas, Rang = 5, Pfad = "/probe/a" },
    new Quelle { Name = "NAS Zwei", Kennung = "NAS", Art = Quellenart.Nas, Rang = 7, Pfad = "/probe/b" }
};
var dupPlan = Planen.Filme(
    new Dictionary<string, Gruppe>(StringComparer.Ordinal) { [dupGruppe.Schluessel] = dupGruppe },
    "/ziel-filme",
    dupQuellen);
Pruefe("Prio before tag: two files", "2", dupPlan.Count.ToString());
Pruefe(
    "Prio before tag: 5 NAS",
    "true",
    dupPlan.Any(e => e.Ziel.EndsWith(" - 5 NAS.mkv", StringComparison.Ordinal)).ToString().ToLowerInvariant());
Pruefe(
    "Prio before tag: 7 NAS",
    "true",
    dupPlan.Any(e => e.Ziel.EndsWith(" - 7 NAS.mkv", StringComparison.Ordinal)).ToString().ToLowerInvariant());
Pruefe(
    "Prio before tag: names differ",
    "2",
    dupPlan.Select(e => e.Ziel).Distinct(StringComparer.Ordinal).Count().ToString());

// Series take the same suffix: title - SxxExx - prio tag. Two series sources
// with the same tag must not collide there either.
var serienGruppe = new Gruppe
{
    Schluessel = "tvdb:407966",
    Anzeigename = "Serie (2017) [tvdbid-407966]",
    TmdbId = "407966"
};
serienGruppe.Beitraege["Stream Eins"] = new Quellenbeitrag
{
    Wurzel = "/probe/s1",
    Ordner = "/probe/s1/Serie",
    Folgen = new Dictionary<(int, int), List<string>> { [(1, 7)] = new List<string> { "/probe/s1/Serie/S01E07.strm" } }
};
serienGruppe.Beitraege["Stream Zwei"] = new Quellenbeitrag
{
    Wurzel = "/probe/s2",
    Ordner = "/probe/s2/Serie",
    Folgen = new Dictionary<(int, int), List<string>> { [(1, 7)] = new List<string> { "/probe/s2/Serie/S01E07.mkv" } }
};
var serienPlan = Planen.Serien(
    new Dictionary<string, Gruppe>(StringComparer.Ordinal) { [serienGruppe.Schluessel] = serienGruppe },
    "/ziel-serien",
    new List<Quelle>
    {
        new Quelle { Name = "Stream Eins", Kennung = "Stream", Art = Quellenart.Stream, Rang = 2, Pfad = "/probe/s1" },
        new Quelle { Name = "Stream Zwei", Kennung = "Stream", Art = Quellenart.Stream, Rang = 4, Pfad = "/probe/s2" }
    });
Pruefe("Series: two entries", "2", serienPlan.Count.ToString());
Pruefe(
    "Series: name form",
    "Serie (2017) [tvdbid-407966]/Season 01/Serie (2017) [tvdbid-407966] - S01E07 - 2 Stream.strm",
    serienPlan[0].Ziel.Substring(serienPlan[0].Ziel.IndexOf("Serie (2017)", StringComparison.Ordinal)));
Pruefe(
    "Series: priority before tag",
    "S01E07 - 4 Stream.mkv",
    serienPlan[1].Ziel.Substring(serienPlan[1].Ziel.Length - "S01E07 - 4 Stream.mkv".Length));
Pruefe("Series: names differ", "2", serienPlan.Select(e => e.Ziel).Distinct(StringComparer.Ordinal).Count().ToString());

// Relocation: two folders, one tag, no names yet. The old tag '3 NAS' already
// carried the priority, so splitting it keeps every existing file name.
var umKategorien = new List<KategorieKonfig>
{
    new KategorieKonfig { Name = "Filme", Zielpfad = "/ziel-filme", Standard = true },
    new KategorieKonfig { Name = "Serien", IstSerie = true, Zielpfad = "/ziel-serien", Standard = true }
};
var umQuellen = new List<QuelleKonfig>
{
    new QuelleKonfig { FilmePfad = "/alt/filme", Kennung = "3 NAS", Art = Quellenart.Nas, StandardKategorie = "Filme" },
    new QuelleKonfig { SerienPfad = "/alt/serien", Kennung = "3 NAS", Art = Quellenart.Nas, StandardKategorie = "Serien" }
};
Umzug.Anwenden(umQuellen, umKategorien);
Pruefe("Relocation: two rows", "2", umQuellen.Count.ToString());
Pruefe("Relocation: tag split", "NAS|NAS", string.Join("|", umQuellen.Select(q => q.Kennung)));
Pruefe("Relocation: priority kept", "3|3", string.Join("|", umQuellen.Select(q => q.Rang)));
Pruefe("Relocation: names", "NAS Filme|NAS Serien", string.Join("|", umQuellen.Select(q => q.Name)));
Pruefe("Relocation: no collision", "0", Umzug.Kollisionen(umQuellen, umKategorien).Count.ToString());

// The tag may repeat across media kinds, the name may not - and the same name
// twice is what the run refuses to start with.
umQuellen[1].Name = "NAS Filme";
Pruefe("Duplicate name is reported", "true",
    (Umzug.Kollisionen(umQuellen, umKategorien).Any(k => k.Contains("used 2 times", StringComparison.Ordinal))).ToString().ToLowerInvariant());

// Names: do not duplicate suffixes, rearrange the trap.
Pruefe("Name without suffix", "Horizon", Textregeln.TitelOhneAnhang("Horizon (2024) [tmdbid-1377119]"));
Pruefe(
    "Name de-duplicated",
    "Horizon (2024) [tmdbid-1377119]",
    Textregeln.NameNormalisieren("Horizon (2024) [tmdbid-1377119] (2024) [tmdbid-1377119]"));
Pruefe(
    "Name trap rearranged",
    "The Amazing Spider-Man [tmdbid-1930] (2012)",
    Textregeln.NameNormalisieren("The Amazing Spider-Man (2012) [tmdbid-1930]"));
Pruefe(
    "Name five digits stays",
    "Ratatouille (2007) [tmdbid-10009]",
    Textregeln.NameNormalisieren("Ratatouille (2007) [tmdbid-10009]"));

// Target name: with a trap the id comes before the year.
Pruefe(
    "TargetName trap",
    "The Amazing Spider-Man [tmdbid-1930] (2012)",
    Scannen.ZielName(
        "1930",
        "The Amazing Spider-Man (2012)",
        new TmdbIndex(),
        new Dictionary<string, (string, string?)> { ["1930"] = ("The Amazing Spider-Man", "2012") }));

// A stored name that already carries the year must not get it a second time
// ('Affection (2026) NEU' -> '... NEU (2026) [tmdbid-...]' was the bug).
var jahrImTitel = new Dictionary<string, (string, string?)> { ["1339210"] = ("Affection (2026) NEU", "2026") };
Pruefe(
    "TargetName year not doubled",
    "Affection (2026) NEU [tmdbid-1339210]",
    Scannen.ZielName("1339210", "Affection (2026) NEU [tmdbid-1339210]", new TmdbIndex(), jahrImTitel));

var einmal = Scannen.ZielName("1339210", "Affection (2026) NEU [tmdbid-1339210]", new TmdbIndex(), jahrImTitel);
Pruefe(
    "TargetName stays the same on the next run",
    einmal,
    Scannen.ZielName("1339210", einmal, new TmdbIndex(), jahrImTitel));

// The target name comes from TMDB, not from the source. The index carries the
// TMDB title (filled by TmdbKatalog); whatever the provider called the folder
// must not survive.
var tmdbIndex = new TmdbIndex();
tmdbIndex.Merken("1426964", "Brotherhood: Angstzustand", 2026);
var ohneNull = TmdbIndex.AusBestand(new List<(string, string, int?)>());
ohneNull.Merken("0", "Essen mit Freunden", 2025);
Pruefe("id 0 is no id", "0", ohneNull.Anzahl.ToString(System.Globalization.CultureInfo.InvariantCulture));

Pruefe(
    "id 0 leaves no tag",
    "Dinner Club Germany (2025)",
    Textregeln.OhneNullkennung("Dinner Club Germany (2025) [tmdbid-0]"));
Pruefe(
    "a real id keeps its tag",
    "Dinner Club Germany (2025) [tmdbid-280586]",
    Textregeln.OhneNullkennung("Dinner Club Germany (2025) [tmdbid-280586]"));

Pruefe(
    "Suchtitel drops NEU and the year",
    "Wölfe hautnah mit Bertie Gregory",
    Textregeln.Suchtitel("Wölfe hautnah mit Bertie Gregory (2026) NEU"));
Pruefe("Suchtitel keeps a real title", "Drachenzähmen leicht gemacht", Textregeln.Suchtitel("Drachenzähmen leicht gemacht (2025) DE NEU"));

var sauber = Scannen.ZielName("1426964", "Brotherhood - Angstzustand (2026) NEU", tmdbIndex, new Dictionary<string, (string, string?)>());
Pruefe("TargetName without source clutter", "Brotherhood: Angstzustand (2026) [tmdbid-1426964]", sauber);
Pruefe("TargetName from TMDB is stable", sauber, Scannen.ZielName("1426964", sauber, tmdbIndex, new Dictionary<string, (string, string?)>()));

var tmdb2 = new TmdbIndex();
tmdb2.Merken("207516", "Drachenzähmen leicht gemacht", 2025);
Pruefe(
    "TargetName drops DE NEU",
    "Drachenzähmen leicht gemacht (2025) [tmdbid-207516]",
    Scannen.ZielName("207516", "Drachenzähmen leicht gemacht (2025) DE NEU", tmdb2, new Dictionary<string, (string, string?)>()));

var tmdb3 = new TmdbIndex();
tmdb3.Merken("550", "Fight Club", 1999);
Pruefe(
    "TargetName year from TMDB beats a wrong source year",
    "Fight Club (1999) [tmdbid-550]",
    Scannen.ZielName("550", "Fight Club (2001) DVDRip", tmdb3, new Dictionary<string, (string, string?)>()));

// State file: the mapping page saves while a run is going. The run must not
// write its old copy over it - only its own changes go onto the file.
var zmOrdner = Path.Combine(Path.GetTempPath(), "csm-zustand-" + Guid.NewGuid().ToString("N")[..6]);
var zmDatei = Path.Combine(zmOrdner, "crosssource-zustand.json");
var zmStart = Zustand.Laden(zmDatei);
zmStart.Zuordnungen["/q/Alt (2000)"] = new Zuordnung { TmdbId = "1", Herkunft = "manuell" };
zmStart.Ignoriert = new List<string> { "/q/Weg (1999)" };
zmStart.Speichern();

var zmLauf = Zustand.Laden(zmDatei);
var zmSeite = Zustand.Laden(zmDatei);
zmSeite.Zuordnungen["/q/Neu (2020)"] = new Zuordnung { TmdbId = "2", Herkunft = "manuell" };
zmSeite.Kategorien["movie|tmdb:2"] = new List<string> { "Doku" };
zmSeite.Namen["movie|tmdb:2"] = "Gewaehlt (2020)";
zmSeite.Ignoriert = new List<string> { "/q/Weg (1999)", "/q/Auch weg (2001)" };
zmSeite.Speichern();

zmLauf.Namen["movie|tmdb:2"] = "Abgeleitet (2020)";
zmLauf.Namen["movie|tmdb:3"] = "Drei (2003)";
zmLauf.Merken("movie", "tmdb:3", 42, Medienprofil.Leer, "/q/Drei.mkv");
zmLauf.Speichern(andereHabenVorrang: true);

var zmNach = Zustand.Laden(zmDatei);
Pruefe("state: mapping saved during the run survives", "2", zmNach.Zuordnungen.TryGetValue("/q/Neu (2020)", out var zmNeu) ? zmNeu.TmdbId : "-");
Pruefe("state: older mapping stays", "True", zmNach.Zuordnungen.ContainsKey("/q/Alt (2000)").ToString());
Pruefe("state: category saved during the run survives", "Doku", string.Join(",", zmNach.Kategorien.GetValueOrDefault("movie|tmdb:2") ?? new List<string>()));
Pruefe("state: ignore list saved during the run survives", "2", zmNach.Ignoriert.Count.ToString());
Pruefe("state: the user's name beats the run's", "Gewaehlt (2020)", zmNach.Namen.GetValueOrDefault("movie|tmdb:2") ?? "-");
Pruefe("state: the run's own name is kept", "Drei (2003)", zmNach.Namen.GetValueOrDefault("movie|tmdb:3") ?? "-");
Pruefe("state: the run's manifest is kept", "42", zmNach.Manifest.TryGetValue(Zustand.Schluessel("movie", "tmdb:3"), out var zmM) ? zmM.Groesse.ToString() : "-");
Pruefe("state: the run's object holds the merged state", "True", zmLauf.Zuordnungen.ContainsKey("/q/Neu (2020)").ToString());

// Two clicks on stale copies: a delete and an add both arrive, and the
// newer click wins where both touched the same entry.
var zmA = Zustand.Laden(zmDatei);
var zmB = Zustand.Laden(zmDatei);
zmA.Zuordnungen.Remove("/q/Alt (2000)");
zmA.Ignoriert = zmA.Ignoriert.Where(p => p != "/q/Weg (1999)").ToList();
zmA.Namen["movie|tmdb:3"] = "Erster Klick";
zmA.Speichern();
zmB.Zuordnungen["/q/Zwei (2002)"] = new Zuordnung { TmdbId = "4" };
zmB.Namen["movie|tmdb:3"] = "Zweiter Klick";
zmB.Speichern();
var zmAB = Zustand.Laden(zmDatei);
Pruefe("state: delete from a stale copy arrives", "False", zmAB.Zuordnungen.ContainsKey("/q/Alt (2000)").ToString());
Pruefe("state: add from a stale copy arrives", "True", zmAB.Zuordnungen.ContainsKey("/q/Zwei (2002)").ToString());
Pruefe("state: removal from the ignore list arrives", "/q/Auch weg (2001)", string.Join(";", zmAB.Ignoriert));
Pruefe("state: the newer click wins", "Zweiter Klick", zmAB.Namen.GetValueOrDefault("movie|tmdb:3") ?? "-");

// Many writers at once: none of them may get lost.
Parallel.For(0, 24, i =>
{
    var z = Zustand.Laden(zmDatei);
    z.Kategorien["movie|parallel:" + i] = new List<string> { "K" + i };
    z.Speichern();
});
var zmParallel = Zustand.Laden(zmDatei);
Pruefe("state: 24 parallel saves all arrive", "24", zmParallel.Kategorien.Keys.Count(k => k.StartsWith("movie|parallel:", StringComparison.Ordinal)).ToString());
Pruefe("state: no temp file left behind", "False", File.Exists(zmDatei + ".tmp").ToString());
Directory.Delete(zmOrdner, recursive: true);

// Cache: written once, read back unchanged - that is what keeps a run free of
// requests.
var katalogDatei = Path.Combine(Path.GetTempPath(), "csm-tmdb-" + Guid.NewGuid().ToString("N")[..6] + ".json");
File.WriteAllText(katalogDatei, "{\"eintraege\":{\"movie|de-DE|1426964\":{\"titel\":\"Brotherhood: Angstzustand\",\"jahr\":\"2026\"}},\"fehlt\":[\"movie|de-DE|999999999\"]}");
using (var http = new HttpClient())
{
    var gelesen = TmdbKatalog.Laden(katalogDatei, http, string.Empty, "de-DE", NullLogger.Instance);
    var info = gelesen.Info("1426964", serie: false);
    Pruefe("TmdbKatalog reads a title", "Brotherhood: Angstzustand (2026)", info is null ? "null" : $"{info.Value.Titel} ({info.Value.Jahr})");
    Pruefe("TmdbKatalog knows no other id", "null", gelesen.Info("1", serie: false) is null ? "null" : "hit");
    Pruefe("TmdbKatalog: a movie title is no series title", "null", gelesen.Info("1426964", serie: true) is null ? "null" : "hit");
    gelesen.Speichern();
    var nochmal = TmdbKatalog.Laden(katalogDatei, http, string.Empty, "de-DE", NullLogger.Instance);
    var wieder = nochmal.Info("1426964", serie: false);
    Pruefe("TmdbKatalog survives a write", "Brotherhood: Angstzustand (2026)", wieder is null ? "null" : $"{wieder.Value.Titel} ({wieder.Value.Jahr})");
    var englisch = TmdbKatalog.Laden(katalogDatei, http, string.Empty, "en-US", NullLogger.Instance);
    Pruefe("TmdbKatalog: a German title is no English title", "null", englisch.Info("1426964", serie: false) is null ? "null" : "hit");
}
File.Delete(katalogDatei);

// An old cache keyed by the bare number cannot say whether a movie or a
// series is behind it: it is dropped, not used for both.
File.WriteAllText(katalogDatei, "{\"eintraege\":{\"550\":{\"titel\":\"Fight Club\",\"jahr\":\"1999\"}},\"fehlt\":[\"551\"]}");
using (var http = new HttpClient())
{
    var alt = TmdbKatalog.Laden(katalogDatei, http, string.Empty, "de-DE", NullLogger.Instance);
    Pruefe("TmdbKatalog drops old bare-id entries", "0", alt.Anzahl.ToString());
    Pruefe("TmdbKatalog: old entry is no movie hit", "null", alt.Info("550", serie: false) is null ? "null" : "hit");
}
File.Delete(katalogDatei);

// Same number, two works: movie 550 and tv 550 are fetched and kept apart;
// a missing movie does not hide the series of that number.
{
    var attrappe = new TmdbAttrappe(url =>
    {
        if (url.Contains("/movie/550?")) return (200, "{\"title\":\"Fight Club\",\"release_date\":\"1999-10-15\"}");
        if (url.Contains("/tv/550?")) return (200, "{\"name\":\"Eine Serie\",\"first_air_date\":\"2003-01-01\"}");
        if (url.Contains("/movie/777?")) return (404, "{}");
        if (url.Contains("/tv/777?")) return (200, "{\"name\":\"Nur Serie\",\"first_air_date\":\"2010-05-05\"}");
        return (404, "{}");
    });
    using var http = new HttpClient(attrappe);
    var kat = TmdbKatalog.Laden(katalogDatei, http, "schluessel", "de-DE", NullLogger.Instance);
    kat.AuffuellenAsync(new[] { ("550", false), ("777", false) }, CancellationToken.None).GetAwaiter().GetResult();
    kat.AuffuellenAsync(new[] { ("550", true), ("777", true) }, CancellationToken.None).GetAwaiter().GetResult();
    Pruefe("TmdbKatalog: movie and tv of one id are both asked", "4", kat.Abfragen.ToString());
    var film = kat.Info("550", serie: false);
    var serie = kat.Info("550", serie: true);
    Pruefe("TmdbKatalog: movie 550", "Fight Club (1999)", film is null ? "null" : $"{film.Value.Titel} ({film.Value.Jahr})");
    Pruefe("TmdbKatalog: tv 550", "Eine Serie (2003)", serie is null ? "null" : $"{serie.Value.Titel} ({serie.Value.Jahr})");
    Pruefe("TmdbKatalog: missing movie leaves no title", "null", kat.Info("777", serie: false) is null ? "null" : "hit");
    var nurSerie = kat.Info("777", serie: true);
    Pruefe("TmdbKatalog: missing movie does not block the series", "Nur Serie (2010)", nurSerie is null ? "null" : $"{nurSerie.Value.Titel} ({nurSerie.Value.Jahr})");
    kat.Speichern();

    // Next run: everything is cached per kind, no request at all.
    var zweiter = TmdbKatalog.Laden(katalogDatei, http, "schluessel", "de-DE", NullLogger.Instance);
    zweiter.AuffuellenAsync(new[] { ("550", false), ("777", false), ("550", true), ("777", true) }, CancellationToken.None).GetAwaiter().GetResult();
    Pruefe("TmdbKatalog: second run sends no request", "0", zweiter.Abfragen.ToString());
    var serieWieder = zweiter.Info("550", serie: true);
    Pruefe("TmdbKatalog: tv 550 survives a write", "Eine Serie (2003)", serieWieder is null ? "null" : $"{serieWieder.Value.Titel} ({serieWieder.Value.Jahr})");

    // Another language is another title: asked again, not taken from de-DE.
    var anders = TmdbKatalog.Laden(katalogDatei, http, "schluessel", "en-US", NullLogger.Instance);
    anders.AuffuellenAsync(new[] { ("550", false) }, CancellationToken.None).GetAwaiter().GetResult();
    Pruefe("TmdbKatalog: another language is asked again", "1", anders.Abfragen.ToString());
    Pruefe("TmdbKatalog: request carries the language", "True", attrappe.Urls.Any(u => u.Contains("/movie/550?") && u.Contains("language=en-US")).ToString());
}
File.Delete(katalogDatei);

// Year trap plus year inside the title: the year moves to the end, once.
Pruefe(
    "TargetName trap with year inside",
    "Training Day Fassung [tmdbid-2034] (2001)",
    Scannen.ZielName(
        "2034",
        "Training Day (2001) Fassung [tmdbid-2034]",
        new TmdbIndex(),
        new Dictionary<string, (string, string?)> { ["2034"] = ("Training Day (2001) Fassung", "2001") }));

// TVDB: entries without a TMDB counterpart keep their own id.
Pruefe(
    "TargetName TVDB",
    "Die wilde Welt des Winters (2020) [tvdbid-407966]",
    Scannen.ZielName(
        "tvdb:407966",
        "Die wilde Welt des Winters (2020) [tmdbid-0]",
        new TmdbIndex(),
        new Dictionary<string, (string, string?)> { ["tvdb:407966"] = ("Die wilde Welt des Winters", "2020") }));

Pruefe("Norm keeps tvdbid", "Titel (2020) [tvdbid-407966]", Textregeln.NameNormalisieren("Titel [tvdbid-407966] (2020)"));
Pruefe("Title without tvdbid", "Titel", Textregeln.TitelOhneAnhang("Titel [tvdbid-407966]"));

// Series: season/episode.
var se = Textregeln.SeKey("Dark - S01E02 - 1 Lokal.mkv");
Pruefe("SeKey", "1/2", se is null ? "null" : $"{se.Value.Staffel}/{se.Value.Folgen[0]}");

var doppel = Textregeln.SeKey("Serie S02E05E06.mkv");
Pruefe("SeKey double episode", "2/5/6", doppel is null ? "null" : $"{doppel.Value.Staffel}/{string.Join("/", doppel.Value.Folgen)}");

Pruefe("SeriesKey with an id", "tmdb:70523", Textregeln.SerienKey("Dark (2017) [tmdbid-70523]"));

Pruefe("SeriesKey without an id", "dark#2017", Textregeln.SerienKey("Dark (2017)"));

Pruefe("TmdbAusNamen", "333371", Textregeln.TmdbAusNamen("10 Cloverfield Lane (2016) [tmdbid-333371]") ?? "null");

Pruefe("IstSample", "true", Textregeln.IstSample("/x/Film/sample/Film.mkv").ToString().ToLowerInvariant());

// A dead mount must not stall the inventory: the probe gives up after 8 s.
{
    var toterPfad = "/media/gibt-es-nicht-" + Guid.NewGuid().ToString("N")[..6];
    var uhr = System.Diagnostics.Stopwatch.StartNew();
    var weg = new Quelle { Pfad = toterPfad }.Erreichbar();
    uhr.Stop();
    Pruefe("missing source is not reachable", "False", weg.ToString());
    Pruefe("probe is bounded (<8 s)", "True", (uhr.Elapsed < TimeSpan.FromSeconds(8)).ToString());
    var da = new Quelle { Pfad = Path.GetTempPath() }.Erreichbar();
    Pruefe("existing folder is reachable", "True", da.ToString());
}

// Mapping status: an id makes a title mapped, even when the library knows no
// title for it. Source-only titles carry their id in the folder name and must
// leave "without mapping" - otherwise every such title stays there for good.
// A substitute from another source must be of the same kind: an
// "... - 3 NAS.mkv" that points at a .strm plays the text as a video, the
// episode is broken although the file behind it exists. An existing link of
// that kind is taken out again.
{
    var basis = Path.Combine(Path.GetTempPath(), "csm-endung-" + Guid.NewGuid().ToString("N")[..6]);
    var stream = Path.Combine(basis, "stream", "Serie");
    var nas = Path.Combine(basis, "nas", "Serie");
    var endungZiel = Path.Combine(basis, "endungZiel", "Serie", "Season 01");
    Directory.CreateDirectory(stream);
    Directory.CreateDirectory(nas);
    Directory.CreateDirectory(endungZiel);
    var strm4 = Path.Combine(stream, "S01E04.strm");
    var strm5 = Path.Combine(stream, "S01E05.strm");
    File.WriteAllText(strm4, "http://example.invalid/4");
    File.WriteAllText(strm5, "http://example.invalid/5");

    var endungGruppe = new Gruppe { Schluessel = "tmdb:1", Anzeigename = "Serie" };
    var beitrag = new Quellenbeitrag { Wurzel = stream, Ordner = stream };
    beitrag.Folgen[(1, 4)] = new List<string> { strm4 };
    beitrag.Folgen[(1, 5)] = new List<string> { strm5 };
    endungGruppe.Beitraege["Stream"] = beitrag;
    var endungQuellen = new List<Quelle>
    {
        new() { Name = "Stream", Kennung = "Stream", Art = Quellenart.Stream, Rang = 2, Pfad = Path.Combine(basis, "stream") }
    };
    var ersatz = new Ersatzindex(new Dictionary<string, Gruppe> { ["tmdb:1"] = endungGruppe }, endungQuellen);

    // E04: new entry, NAS file missing. E05: an old link that already points at the .strm.
    var e4 = Path.Combine(endungZiel, "Serie - S01E04 - 3 NAS.mkv");
    var e5 = Path.Combine(endungZiel, "Serie - S01E05 - 3 NAS.mkv");
    File.CreateSymbolicLink(e5, strm5);
    var plan = new List<PlanEintrag>
    {
        new() { Ziel = e4, Quelle = Path.Combine(nas, "S01E04.mkv"), WerkKennung = "tmdb:1", IstSerie = true, Staffel = 1, Folge = 4 },
        new() { Ziel = e5, Quelle = Path.Combine(nas, "S01E05.mkv"), WerkKennung = "tmdb:1", IstSerie = true, Staffel = 1, Folge = 5 }
    };
    var bericht = new Laufbericht();
    var zustandEndung = Zustand.Laden(Path.Combine(basis, "zustand.json"));
    Anwenden.Schreiben(plan, false, bericht, NullLogger.Instance, zustandEndung, new HashSet<string>(), ersatz, null);

    string Art(string pfad) => new FileInfo(pfad).LinkTarget ?? (File.Exists(pfad) ? "file" : "none");
    Pruefe(".mkv name gets no .strm substitute", "False", Art(e4).EndsWith(".strm", StringComparison.Ordinal).ToString());
    Pruefe("old .mkv link onto a .strm is taken out", "False", Art(e5).EndsWith(".strm", StringComparison.Ordinal).ToString());
    Pruefe("wrong kind counted", "1",
        (bericht.Gruende.TryGetValue("verweis-falsche-endung", out var nEndung) ? nEndung : 0).ToString());
    Pruefe("same kind check", "True", Schatten.FalscheEndung("/a/x.mkv", "/b/y.strm").ToString());
    Pruefe("two video containers are fine", "False", Schatten.FalscheEndung("/a/x.mkv", "/b/y.mp4").ToString());
    Directory.Delete(basis, true);
}

Pruefe("status with an id", "zugeordnet", Zuordnungsstatus.StatusFuer("tmdb:68315"));
Pruefe("status without an id", "ohne-kennung", Zuordnungsstatus.StatusFuer(""));
Pruefe("source-only title warns about the missing title", "True",
    Zuordnungsstatus.OhneInfoFuer("tmdb:68315", false, false).ToString());
Pruefe("library title needs no warning", "False",
    Zuordnungsstatus.OhneInfoFuer("tmdb:68315", false, true).ToString());
Pruefe("foreign tag needs no title", "False",
    Zuordnungsstatus.OhneInfoFuer("tvdb:4711", true, false).ToString());
Pruefe("no id means no title warning", "False",
    Zuordnungsstatus.OhneInfoFuer("", false, false).ToString());

// ---- Run against real folders ----
var quellen = new List<string>();
string? ziel = null;
string? dump = null;
string? indexPfad = null;
foreach (var a in args)
{
    if (a.StartsWith("--ziel=", StringComparison.Ordinal))
    {
        ziel = a["--ziel=".Length..];
    }
    else if (a.StartsWith("--dump=", StringComparison.Ordinal))
    {
        dump = a["--dump=".Length..];
    }
    else if (a.StartsWith("--index=", StringComparison.Ordinal))
    {
        indexPfad = a["--index=".Length..];
    }
    else
    {
        quellen.Add(a);
    }
}

// --- Ignore list ----------------------------------------------------
{
    var probe = Path.Combine(Path.GetTempPath(), "csm-ignore-" + Guid.NewGuid().ToString("N"));
    var bleibt = Path.Combine(probe, "Filme", "Bleibt (2001)");
    var weg = Path.Combine(probe, "Filme", "Weg (2002)");
    Directory.CreateDirectory(bleibt);
    Directory.CreateDirectory(weg);
    File.WriteAllText(Path.Combine(bleibt, "Bleibt.mkv"), "x");
    File.WriteAllText(Path.Combine(weg, "Weg.mkv"), "x");

    var quelle = new List<Quelle>
    {
        new() { Kennung = "I", Art = Quellenart.Lokal, Rang = 1, Pfad = Path.Combine(probe, "Filme") }
    };
    var leereZuordnung = new Dictionary<string, Zuordnung>();
    var ohne = Scannen.Filme(quelle, TmdbIndex.AusBestand(Array.Empty<(string, string, int?)>()),
        new Dictionary<string, (string, string?)>(), NullLogger.Instance, leereZuordnung);
    var set = new HashSet<string>(new[] { weg }, StringComparer.OrdinalIgnoreCase);
    var mit = Scannen.Filme(quelle, TmdbIndex.AusBestand(Array.Empty<(string, string, int?)>()),
        new Dictionary<string, (string, string?)>(), NullLogger.Instance, leereZuordnung, set);

    var datei = Path.Combine(probe, "zustand.json");
    var zustand = Zustand.Laden(datei);
    zustand.Ignoriert = new List<string> { weg };
    zustand.Speichern();
    var wieder = Zustand.Laden(datei);

    // An ignored target folder leaves at once, even inside the age window -
    // and only that one, the rest of the tree stays untouched.
    var zielBaum = Path.Combine(probe, "merged");
    var zielWeg = Path.Combine(zielBaum, "Weg (2002)");
    var zielRest = Path.Combine(zielBaum, "Anders (2003)");
    Directory.CreateDirectory(zielWeg);
    Directory.CreateDirectory(zielRest);
    File.WriteAllText(Path.Combine(zielRest, "Anders.mkv"), "x");
    var bewegt = Aufraeumen.Altes(
        zielBaum,
        new HashSet<string>(StringComparer.OrdinalIgnoreCase),
        new HashSet<string>(StringComparer.OrdinalIgnoreCase),
        false,
        NullLogger.Instance,
        30,
        new HashSet<string>(new[] { "Weg (2002)" }, StringComparer.OrdinalIgnoreCase),
        nurSofort: true);

    var ok = ohne.Count == mit.Count + 1 && wieder.Ignoriert.Count == 1
        && string.Equals(wieder.Ignoriert[0], weg, StringComparison.Ordinal)
        && bewegt == 1 && !Directory.Exists(zielWeg)
        && Directory.Exists(Path.Combine(probe, "merged-alt", "Weg (2002)"))
        && Directory.Exists(zielRest);
    Console.WriteLine(ok
        ? "Ignore list: folder skipped, list survives save/load"
        : $"Ignore list: FAIL ({ohne.Count}/{mit.Count}/{wieder.Ignoriert.Count})");
    if (!ok)
    {
        fehler++;
    }

    try
    {
        Directory.Delete(probe, true);
    }
    catch
    {
        // Leftover in the temp folder is harmless.
    }
}

// --- Clean-up across both passes -----------------------------------
{
    var probe = Path.Combine(Path.GetTempPath(), "csm-nachlauf-" + Guid.NewGuid().ToString("N"));
    var serienZiel = Path.Combine(probe, "Serien");

    // The film pass plans a film that is really a series into the series
    // category, the series pass plans the real series. Both must stay.
    var ausFilmlauf = Path.Combine(serienZiel, "Filmserie (2020)", "Season 01", "Filmserie (2020) S01E01.strm");
    var ausSerienlauf = Path.Combine(serienZiel, "Echte Serie (2018)", "Season 01", "Echte Serie (2018) S01E01.strm");
    var verwaist = Path.Combine(serienZiel, "Weg (2001)", "Season 01", "Weg (2001) S01E01.strm");
    var loseDatei = Path.Combine(serienZiel, "Echte Serie (2018)", "Season 01", "Echte Serie (2018) S01E09.strm");
    foreach (var f in new[] { ausFilmlauf, ausSerienlauf, verwaist, loseDatei })
    {
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        File.WriteAllText(f, "x");
    }

    var soll = new Sollstand();
    soll.Hinzufuegen(serienZiel, new[] { "Filmserie (2020)" }, new[] { Path.GetFullPath(ausFilmlauf) });
    soll.Hinzufuegen(serienZiel, new[] { "Echte Serie (2018)" }, new[] { Path.GetFullPath(ausSerienlauf) });
    soll.Hinzufuegen(serienZiel, new[] { "Echte Serie (2018)" }, new[] { Path.GetFullPath(ausSerienlauf) });

    var leerSofort = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    var bewegt = Aufraeumen.NachLauf(soll, true, 0, 0, leerSofort, NullLogger.Instance);
    var alt = serienZiel + "-alt";
    var ok = bewegt == 2
        && File.Exists(ausFilmlauf) && File.Exists(ausSerienlauf)
        && !File.Exists(verwaist) && Directory.Exists(Path.Combine(alt, "Weg (2001)"))
        && !File.Exists(loseDatei)
        && soll.Kategorien[serienZiel].Ordner.Count == 2 && soll.Kategorien[serienZiel].Dateien.Count == 2;
    Console.WriteLine(ok
        ? "Clean-up after both passes: both passes' titles stay, orphans move"
        : $"Clean-up after both passes: FAIL (moved {bewegt})");
    if (!ok)
    {
        fehler++;
    }

    // A missing source suspends the automatic clean-up entirely.
    var nichts = Aufraeumen.NachLauf(new Sollstand { Kategorien = { [serienZiel] = new Sollkategorie() } },
        true, 1, 0, leerSofort, NullLogger.Instance);
    if (nichts != 0 || !File.Exists(ausFilmlauf))
    {
        fehler++;
        Console.WriteLine("Clean-up with missing source: FAIL");
    }

    // Guard for files: a planned folder whose files almost all fell out of
    // the plan is left alone instead of being emptied file by file.
    var filmZiel = Path.Combine(probe, "Filme");
    var ordner = Path.Combine(filmZiel, "Sammlung (2000)");
    Directory.CreateDirectory(ordner);
    var geplant = Path.Combine(ordner, "Sammlung (2000).strm");
    File.WriteAllText(geplant, "x");
    for (var i = 0; i < 25; i++)
    {
        File.WriteAllText(Path.Combine(ordner, $"Teil {i:00}.strm"), "x");
    }

    var gesperrt = Aufraeumen.Altes(
        filmZiel,
        new HashSet<string>(new[] { "Sammlung (2000)" }, StringComparer.Ordinal),
        new HashSet<string>(new[] { Path.GetFullPath(geplant) }, StringComparer.Ordinal),
        false,
        NullLogger.Instance);
    var okGrenze = gesperrt == 0 && Directory.GetFiles(ordner).Length == 26;
    Console.WriteLine(okGrenze
        ? "Clean-up guard: 25 orphaned files over the limit, nothing moved"
        : $"Clean-up guard: FAIL (moved {gesperrt})");
    if (!okGrenze)
    {
        fehler++;
    }

    try
    {
        Directory.Delete(probe, true);
    }
    catch
    {
        // Leftover in the temp folder is harmless.
    }
}

if (quellen.Count == 0)
{
    Console.WriteLine(fehler == 0 ? "\nAll rules pass." : $"\n{fehler} deviations.");
    return fehler == 0 ? 0 : 1;
}

Console.WriteLine("\nRun against folders");
var bestand = new List<(string, string, int?)>();
if (indexPfad is not null && File.Exists(indexPfad))
{
    using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(indexPfad));
    foreach (var e in doc.RootElement.EnumerateObject())
    {
        var titel = e.Value.TryGetProperty("titel", out var t) ? t.GetString() : null;
        if (string.IsNullOrWhiteSpace(titel))
        {
            continue;
        }

        int? jahr = e.Value.TryGetProperty("jahr", out var j) && j.ValueKind == System.Text.Json.JsonValueKind.Number
            ? j.GetInt32()
            : null;
        bestand.Add((e.Name, titel, jahr));
    }
}

Console.WriteLine($"Title index: {bestand.Count} entries");
var index = TmdbIndex.AusBestand(bestand);
var leer = new Dictionary<string, (string, string?)>();

var qliste = quellen
    .Select((p, i) => new Quelle
    {
        Name = $"{i + 1} Probe",
        Kennung = "Probe",
        Art = p.Contains("nas", StringComparison.OrdinalIgnoreCase) ? Quellenart.Nas : Quellenart.Lokal,
        Rang = i + 1,
        Pfad = p
    })
    .ToList();

var filme = Scannen.Filme(qliste, index, leer, NullLogger.Instance);
var planFilme = Planen.Filme(filme, ziel ?? "/tmp/ziel-filme", qliste);
Console.WriteLine($"Movies:  {filme.Count} titles, {planFilme.Count} entries");

var serien = Scannen.Serien(qliste, index, leer, NullLogger.Instance);
var planSerien = Planen.Serien(serien, ziel ?? "/tmp/ziel-serien", qliste);
Console.WriteLine($"Series: {serien.Count} titles, {planSerien.Count} entries");

foreach (var p in planFilme.Take(5))
{
    Console.WriteLine($"  {p.Ziel}  <-  {p.Quelle}");
}

void Uebersicht(string was, List<PlanEintrag> plan)
{
    foreach (var gruppe in plan.GroupBy(p => p.Kennung).OrderBy(g => g.Key, StringComparer.Ordinal))
    {
        Console.WriteLine($"  {was} {gruppe.Key}: {gruppe.Count()}");
    }
}

Uebersicht("Film", planFilme);
Uebersicht("Serie", planSerien);

if (dump is not null)
{
    using var w = new StreamWriter(dump);
    foreach (var p in planFilme.Concat(planSerien))
    {
        w.WriteLine($"{p.Kennung};{p.Ziel};{p.Quelle}");
    }
}

var doppelt = planFilme.GroupBy(p => p.Ziel, StringComparer.Ordinal).Where(g => g.Count() > 1).ToList();
Console.WriteLine($"Duplicate target paths: {doppelt.Count}");
foreach (var d in doppelt.Take(5))
{
    fehler++;
    Console.WriteLine($"  FAIL duplicate: {d.Key}");
}

Console.WriteLine(fehler == 0 ? "\nAll green." : $"\n{fehler} deviations.");
return fehler == 0 ? 0 : 1;

/// <summary>Answers TMDB requests from a table instead of the network.</summary>
sealed class TmdbAttrappe(Func<string, (int Status, string Json)> antwort) : HttpMessageHandler
{
    public List<string> Urls { get; } = new();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var url = request.RequestUri!.ToString();
        lock (Urls)
        {
            Urls.Add(url);
        }

        var (status, json) = antwort(url);
        return Task.FromResult(new HttpResponseMessage((System.Net.HttpStatusCode)status)
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
        });
    }
}
