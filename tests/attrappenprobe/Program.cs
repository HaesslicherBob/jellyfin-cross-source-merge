using Jellyfin.Plugin.CrossSourceMerge.Engine;
using Microsoft.Extensions.Logging.Abstractions;

// A placeholder has to look like the original to Jellyfin: same container,
// same codecs, same resolution, same number of audio tracks - only short and
// black. This probe creates placeholders with real ffmpeg and measures them
// with ffprobe.

var pfade = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
    .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
var ffmpeg = pfade.Select(p => Path.Combine(p, "ffmpeg"))
    .Concat(new[] { "/usr/bin/ffmpeg", "/usr/local/bin/ffmpeg", "/opt/homebrew/bin/ffmpeg" })
    .FirstOrDefault(File.Exists);
if (ffmpeg is null)
{
    Console.WriteLine("no ffmpeg - probe skipped");
    return 0;
}

var ffprobe = MediaInfo.Ffprobe(ffmpeg);
if (ffprobe is null)
{
    Console.WriteLine("no ffprobe next to ffmpeg - probe skipped");
    return 0;
}

var ordner = Path.Combine(Path.GetTempPath(), "attrappenprobe-" + Environment.ProcessId);
Directory.CreateDirectory(ordner);

var fehler = 0;

void Pruefe(string name, bool bedingung, string? ist = null)
{
    Console.WriteLine((bedingung ? "ok   " : "FAIL ") + name + (bedingung || ist is null ? "" : "  -> " + ist));
    if (!bedingung)
    {
        fehler++;
    }
}

bool Encoder(string name)
{
    using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
        ffmpeg, "-hide_banner -encoders")
    {
        RedirectStandardOutput = true,
        UseShellExecute = false
    });
    if (p is null)
    {
        return false;
    }

    var ausgabe = p.StandardOutput.ReadToEnd();
    p.WaitForExit();
    return ausgabe.Contains(" " + name + " ", StringComparison.Ordinal);
}

Attrappenwerte Fall(string codec, int breite, int hoehe, string ton, int kanaele, int spuren)
    => new Attrappenwerte(2, breite, hoehe, codec, ton, kanaele, spuren);

// What the placeholder should look like for a 4K HEVC series episode with
// E-AC3 5.1 and a second audio track.
bool hatX265 = Encoder("libx265");
bool hatEac3 = Encoder("eac3");

foreach (var (name, werte, erwartetCodec, erwarteterTon) in new[]
{
    ("hevc/eac3 4K, 5.1, two tracks",
        Fall("hevc", 1920, 800, "eac3", 6, 2),
        hatX265 ? "hevc" : "h264",
        hatEac3 ? "eac3" : "ac3"),
    ("h264/aac 720p, stereo",
        Fall("h264", 1280, 720, "aac", 2, 1),
        "h264", "aac"),
    ("mpeg4/mp3 DVD, stereo",
        Fall("mpeg4", 720, 576, "mp3", 2, 1),
        "mpeg4", "mp3"),
    ("unknown codec falls back",
        Fall("xyz", 640, 360, "xyz", 2, 1),
        "h264", "aac")
})
{
    var ziel = Path.Combine(ordner, "a-" + Math.Abs(name.GetHashCode()) + ".mkv");
    var zustand = Zustand.Laden(Path.Combine(ordner, "zustand.json"));
    zustand.Merken(
        "series",
        name,
        7_000_000_000,
        new Medienprofil(2700, werte.Breite, werte.Hoehe, werte.Videocodec, werte.Audiocodec, werte.Kanaele, werte.Audiospuren),
        "/nas/" + name);

    var gebaut = Schatten.AttrappeAnlegen(ziel, name, true, zustand, ffmpeg, NullLogger.Instance);
    Pruefe(name + ": built", gebaut && File.Exists(ziel));

    if (!gebaut)
    {
        continue;
    }

    var profil = MediaInfo.Profil(ziel, ffprobe);
    Pruefe(name + ": duration short", profil.Dauer is 2, profil.Dauer?.ToString());
    Pruefe(name + ": resolution", profil.Breite == werte.Breite && profil.Hoehe == werte.Hoehe,
        profil.Breite + "x" + profil.Hoehe);
    Pruefe(name + ": video codec", profil.Videocodec == erwartetCodec, profil.Videocodec);
    Pruefe(name + ": audio codec", profil.Audiocodec == erwarteterTon, profil.Audiocodec);
    Pruefe(name + ": audio tracks", profil.Audiospuren == werte.Audiospuren, profil.Audiospuren?.ToString());
    Pruefe(name + ": channels", profil.Kanaele == werte.Kanaele, profil.Kanaele?.ToString());
    Pruefe(name + ": not empty", new FileInfo(ziel).Length > Schatten.Mindestgroesse,
        new FileInfo(ziel).Length + " B");
}

// An empty container from an earlier run must not pass as a placeholder.
var leer = Path.Combine(ordner, "leer.mkv");
File.WriteAllBytes(leer, new byte[65]);
Pruefe("empty container is not usable", !Schatten.Brauchbar(leer));
Pruefe("real placeholder is usable", Schatten.Brauchbar(Path.Combine(ordner, "a-" + Math.Abs("h264/aac 720p, stereo".GetHashCode()) + ".mkv")));

Directory.Delete(ordner, recursive: true);

Console.WriteLine(fehler == 0 ? "\nAll placeholder rules pass." : "\n" + fehler + " rule(s) failed.");
return fehler == 0 ? 0 : 1;
