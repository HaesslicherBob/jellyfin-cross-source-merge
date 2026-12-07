using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace Jellyfin.Plugin.CrossSourceMerge.Engine;

/// <summary>
/// Codec image of a video file. A placeholder built from it shows Jellyfin
/// the same streams as the original, so switching the NAS off changes nothing.
/// </summary>
public sealed record Medienprofil(
    int? Dauer,
    int? Breite,
    int? Hoehe,
    string? Videocodec,
    string? Audiocodec,
    int? Kanaele,
    int? Audiospuren)
{
    /// <summary>Nothing known - ffprobe missing or file unreadable.</summary>
    public static readonly Medienprofil Leer = new(null, null, null, null, null, null, null);
}

/// <summary>Stream data of a video file - the basis for a good placeholder.</summary>
public static class MediaInfo
{
    /// <summary>Duration, width and height; all null without ffprobe.</summary>
    public static (int? Dauer, int? Breite, int? Hoehe) Erheben(string datei, string? ffprobe)
    {
        var profil = Profil(datei, ffprobe);
        return (profil.Dauer, profil.Breite, profil.Hoehe);
    }

    /// <summary>
    /// Everything a placeholder has to mimic: duration, image size, both
    /// codecs, channel count and the number of audio tracks.
    /// </summary>
    public static Medienprofil Profil(string datei, string? ffprobe)
    {
        if (string.IsNullOrWhiteSpace(ffprobe))
        {
            return Medienprofil.Leer;
        }

        try
        {
            const string felder = "-v error -show_entries "
                                  + "stream=codec_type,codec_name,width,height,channels"
                                  + ":stream_disposition=attached_pic"
                                  + ":format=duration"
                                  + " -of json ";

            using var p = Process.Start(new ProcessStartInfo(ffprobe, felder + "\"" + datei + "\"")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });

            if (p is null)
            {
                return Medienprofil.Leer;
            }

            var ausgabe = p.StandardOutput.ReadToEnd();
            _ = p.StandardError.ReadToEnd();
            p.WaitForExit(20_000);

            if (p.ExitCode != 0 || string.IsNullOrWhiteSpace(ausgabe))
            {
                return Medienprofil.Leer;
            }

            using var doc = JsonDocument.Parse(ausgabe);

            string? videocodec = null;
            string? audiocodec = null;
            int? breite = null;
            int? hoehe = null;
            int? kanaele = null;
            var spuren = 0;

            if (doc.RootElement.TryGetProperty("streams", out var streams))
            {
                foreach (var s in streams.EnumerateArray())
                {
                    var typ = s.TryGetProperty("codec_type", out var t) ? t.GetString() : null;

                    if (string.Equals(typ, "video", StringComparison.Ordinal))
                    {
                        // Cover art is a video stream too, but says nothing
                        // about the film.
                        if (s.TryGetProperty("disposition", out var d)
                            && d.TryGetProperty("attached_pic", out var cover)
                            && cover.TryGetInt32(out var istCover)
                            && istCover == 1)
                        {
                            continue;
                        }

                        if (videocodec is not null)
                        {
                            continue;
                        }

                        videocodec = s.TryGetProperty("codec_name", out var vc) ? vc.GetString() : null;
                        breite = Zahl(s, "width") ?? breite;
                        hoehe = Zahl(s, "height") ?? hoehe;
                    }
                    else if (string.Equals(typ, "audio", StringComparison.Ordinal))
                    {
                        spuren++;
                        if (audiocodec is null)
                        {
                            audiocodec = s.TryGetProperty("codec_name", out var ac) ? ac.GetString() : null;
                            kanaele = Zahl(s, "channels");
                        }
                    }
                }
            }

            int? dauer = null;
            if (doc.RootElement.TryGetProperty("format", out var format)
                && format.TryGetProperty("duration", out var du)
                && du.ValueKind == JsonValueKind.String
                && double.TryParse(du.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var sekunden)
                && sekunden > 0)
            {
                dauer = (int)sekunden;
            }

            return new Medienprofil(
                dauer,
                breite,
                hoehe,
                videocodec,
                audiocodec,
                kanaele,
                spuren > 0 ? spuren : null);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException
                                       or System.ComponentModel.Win32Exception)
        {
            return Medienprofil.Leer;
        }
    }

    private static int? Zahl(JsonElement element, string name)
        => element.TryGetProperty(name, out var wert) && wert.TryGetInt32(out var n) ? n : null;

    /// <summary>Look for ffprobe next to ffmpeg.</summary>
    public static string? Ffprobe(string? ffmpeg)
    {
        if (string.IsNullOrWhiteSpace(ffmpeg))
        {
            return null;
        }

        var ordner = Path.GetDirectoryName(ffmpeg);
        if (string.IsNullOrEmpty(ordner))
        {
            return null;
        }

        // On Windows the program is called ffprobe.exe.
        var kandidat = Path.Combine(ordner, Betriebssystem.Programm("ffprobe"));
        return File.Exists(kandidat) ? kandidat : null;
    }
}
