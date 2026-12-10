using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.CrossSourceMerge.Engine;

/// <summary>
/// Regular expressions, built once and kept.
///
/// The static <c>Regex.Match(text, pattern)</c> calls keep only the last 15
/// patterns (<see cref="Regex.CacheSize"/>). The name rules use far more than
/// that per folder (Norm alone takes a dozen), so nearly every call parsed
/// its pattern again - tens of thousands of folders and hundreds of
/// thousands of files paid that each run. The process-wide cache size is
/// Jellyfin's to set, so the plugin keeps its own.
/// </summary>
public static class Muster
{
    private static readonly ConcurrentDictionary<(string Muster, RegexOptions Optionen), Regex> Gebaut = new();

    /// <summary>The expression for pattern and options, built on first use.</summary>
    public static Regex Hole(string muster, RegexOptions optionen = RegexOptions.None)
        => Gebaut.GetOrAdd((muster, optionen), k => new Regex(k.Muster, k.Optionen));
}
