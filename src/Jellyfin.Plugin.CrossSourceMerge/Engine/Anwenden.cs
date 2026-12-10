using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.CrossSourceMerge.Engine;

/// <summary>Applies the plan in the target tree - as a symlink, never as a copy.</summary>
public static class Anwenden
{
    /// <summary>Containers a placeholder can be written as.</summary>
    private static readonly HashSet<string> PlatzhalterEndungen = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".m4v", ".avi", ".ts", ".m2ts", ".ogm"
    };

    /// <summary>
    /// Creates the entries. If a source is missing, the existing entry stays
    /// untouched and a hanging network mount is not touched either - except
    /// for a link whose target no longer exists: Jellyfin cannot open it and
    /// drops the episode, so the title looks missing although its name is in
    /// the tree. Such a link is rebuilt from another source or replaced by a
    /// placeholder. If nothing was ever there, a placeholder is created.
    /// </summary>
    public static void Schreiben(
        IEnumerable<PlanEintrag> plan,
        bool nurPlanen,
        Laufbericht bericht,
        ILogger log,
        Zustand zustand,
        IReadOnlySet<string> toteWurzeln,
        Ersatzindex? ersatz,
        string? ffmpeg)
    {
        // Counted while writing: a separate pass beforehand cost two more
        // file system calls per entry (one of them through the link onto the
        // source share) - only for this log line.
        var mitQuelle = 0;
        var vorhanden = 0;

        // Title per source folder, built once and only when a source is down.
        Dictionary<string, string?>? werke = null;

        foreach (var eintrag in plan)
        {
            // Shadow entry: a link into a source that cannot be reached
            // right now (NAS off, mount gone). Jellyfin cannot open a link
            // whose target is gone and drops the episode on its next scan, so
            // the link is swapped for a placeholder at the same path - the
            // entry stays the same item in Jellyfin. When the source is back,
            // the run puts the link in again (target is no link -> replaced).
            // The dead mount itself is not touched: Schatten.Pfade only read
            // the link, and nothing here resolves it.
            if (eintrag.Quelle is null)
            {
                if (!nurPlanen && PlatzhalterEndungen.Contains(Path.GetExtension(eintrag.Ziel)))
                {
                    var linkZiel = Schatten.LinkZiel(eintrag.Ziel);
                    if (linkZiel is not null)
                    {
                        Zaehle(bericht, "quelle-weg");
                        werke ??= zustand.WerkeNachOrdner(eintrag.IstSerie ? "series" : "movie", eintrag.IstSerie);
                        var werk = Zustand.WerkZuPfad(werke, linkZiel, eintrag.IstSerie) ?? eintrag.WerkKennung;
                        if (Schatten.AttrappeErsetzen(eintrag.Ziel, werk, eintrag.IstSerie, zustand, ffmpeg, log))
                        {
                            bericht.Attrappen++;
                        }
                        else
                        {
                            bericht.FehlerMelden(ffmpeg is null
                                ? $"Placeholder failed, ffmpeg missing ({Betriebssystem.Programm("ffmpeg")} not found): {eintrag.Ziel}"
                                : $"Source unreachable, placeholder failed, link kept: {eintrag.Ziel}");
                        }
                    }
                }

                bericht.Schatten++;
                continue;
            }

            if (nurPlanen)
            {
                if (DateiVorhanden(eintrag.Quelle))
                {
                    bericht.Geplant++;
                }
                else
                {
                    bericht.StehenGelassen++;
                }

                continue;
            }

            mitQuelle++;
            try
            {
                if (Schatten.Geschuetzt(eintrag.Quelle, toteWurzeln) ||
                    Schatten.Geschuetzt(eintrag.Ziel, toteWurzeln))
                {
                    // Dead source: neither check nor replace.
                    if (File.Exists(eintrag.Ziel) || Schatten.LinkZiel(eintrag.Ziel) is not null)
                    {
                        vorhanden++;
                        bericht.Schatten++;
                        continue;
                    }
                }

                var zielInfo = new FileInfo(eintrag.Ziel);
                var linkZiel = zielInfo.LinkTarget;
                var istVerweis = linkZiel is not null;
                if (istVerweis || zielInfo.Exists)
                {
                    vorhanden++;
                }

                // The usual case on a run: the link is already right. Then the
                // source is not looked at - it was listed by the scan of this
                // very run, and a check would be one more call per entry onto
                // the (often network) source. Were it gone meanwhile, the link
                // would be left alone anyway.
                // ... but only as long as the link still resolves. A link to a
                // file that is gone (a filtered source that was cleaned up, a
                // title that left a share) has to be rebuilt below.
                if (istVerweis && SameTarget(linkZiel!, eintrag.Quelle) && !Schatten.ToterVerweis(eintrag.Ziel))
                {
                    bericht.Unveraendert++;
                    continue;
                }

                var quelleVorhanden = DateiVorhanden(eintrag.Quelle);
                if (quelleVorhanden)
                {
                    Zaehle(bericht, istVerweis ? "verweis-anders" : "ziel-fehlt");
                    if (bericht.Gruende.Values.Sum() <= 3)
                    {
                        log.LogInformation("Sample: target={Ziel} source={Quelle} link={Verweis} exists={Da}",
                            eintrag.Ziel, eintrag.Quelle, istVerweis, zielInfo.Exists);
                    }
                    Ersetzen(eintrag.Ziel, zielInfo, istVerweis);
                    File.CreateSymbolicLink(eintrag.Ziel, eintrag.Quelle);
                    bericht.Gesetzt++;
                    continue;
                }

                // Source missing. A link whose target is gone is not left
                // alone: Jellyfin sees a file, cannot open it and drops the
                // episode. Rebuild it from another source, else as placeholder.
                if (istVerweis && Schatten.ToterVerweis(eintrag.Ziel))
                {
                    Zaehle(bericht, "verweis-tot");
                    var neu = eintrag.IstSerie && ersatz is not null
                        ? ersatz.Fuer(eintrag.WerkKennung, eintrag.Staffel, eintrag.Folge)
                        : null;
                    if (neu is not null && DateiVorhanden(neu))
                    {
                        Ersetzen(eintrag.Ziel, zielInfo, true);
                        File.CreateSymbolicLink(eintrag.Ziel, neu);
                        bericht.Ersatz++;
                        continue;
                    }

                    if (Scannen.VideoEndungen.Contains(Path.GetExtension(eintrag.Ziel)))
                    {
                        Ersetzen(eintrag.Ziel, zielInfo, true);
                        if (Schatten.AttrappeAnlegen(eintrag.Ziel, eintrag.WerkKennung, eintrag.IstSerie, zustand, ffmpeg, log))
                        {
                            bericht.Attrappen++;
                        }
                        else
                        {
                            bericht.FehlerMelden($"Dead link could not be replaced: {eintrag.Ziel}");
                        }

                        continue;
                    }
                }

                // An empty container from an earlier run is no placeholder -
                // it would stay unplayable forever. Rewrite it.
                if (zielInfo.Exists && !istVerweis && !Schatten.Brauchbar(eintrag.Ziel))
                {
                    File.Delete(eintrag.Ziel);
                }
                else if (zielInfo.Exists || istVerweis)
                {
                    bericht.StehenGelassen++;
                    continue;
                }

                // Another source for the same episode is better than a placeholder.
                var alt = eintrag.IstSerie && ersatz is not null
                    ? ersatz.Fuer(eintrag.WerkKennung, eintrag.Staffel, eintrag.Folge)
                    : null;
                if (alt is not null && DateiVorhanden(alt))
                {
                    var ordner = Path.GetDirectoryName(eintrag.Ziel);
                    if (!string.IsNullOrEmpty(ordner))
                    {
                        Directory.CreateDirectory(ordner);
                    }

                    File.CreateSymbolicLink(eintrag.Ziel, alt);
                    bericht.Ersatz++;
                    continue;
                }

                if (Schatten.AttrappeAnlegen(eintrag.Ziel, eintrag.WerkKennung, eintrag.IstSerie, zustand, ffmpeg, log))
                {
                    bericht.Attrappen++;
                }
                else
                {
                    bericht.FehlerMelden(ffmpeg is null
                        ? $"Placeholder failed, ffmpeg missing ({Betriebssystem.Programm("ffmpeg")} not found): {eintrag.Ziel}"
                        : $"Placeholder failed: {eintrag.Ziel}");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                bericht.FehlerMelden($"{eintrag.Ziel}: {ex.Message}");
                log.LogWarning("Entry {Ziel} could not be created: {Fehler}", eintrag.Ziel, ex.Message);
            }
        }

        if (!nurPlanen)
        {
            log.LogInformation("Inventory before writing: {MitQuelle} entries with source, {Vorhanden} of them present in the target",
                mitQuelle, vorhanden);
        }
    }

    private static void Zaehle(Laufbericht bericht, string grund)
    {
        bericht.Gruende[grund] = bericht.Gruende.TryGetValue(grund, out var n) ? n + 1 : 1;
    }

    private static void Ersetzen(string ziel, FileInfo info, bool istVerweis)
    {
        var ordner = Path.GetDirectoryName(ziel);
        if (!string.IsNullOrEmpty(ordner))
        {
            Directory.CreateDirectory(ordner);
        }

        if (info.Exists || istVerweis)
        {
            File.Delete(ziel);
        }
    }

    private static bool DateiVorhanden(string pfad)
    {
        try
        {
            return File.Exists(pfad);
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static bool SameTarget(string linkZiel, string quelle)
    {
        try
        {
            // On Windows, macOS and SMB shares "Film.mkv" is the same file as
            // "film.mkv". With a strict comparison every link would count as
            // wrong there and would be recreated on every run.
            return Betriebssystem.Gleich(Path.GetFullPath(linkZiel), Path.GetFullPath(quelle));
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
