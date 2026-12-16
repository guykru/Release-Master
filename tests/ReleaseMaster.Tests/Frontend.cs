using System.Text.RegularExpressions;

namespace ReleaseMaster.Tests;

/// <summary>Die Oberfläche besteht aus mehreren Skripten unter wwwroot/js, die index.html der Reihe nach lädt.</summary>
public static class Frontend
{
    /// <summary>Pfade der Skripte der Oberfläche, wie index.html sie lädt.</summary>
    public static async Task<List<string>> Scripts(HttpClient c)
    {
        var html = await c.GetStringAsync("/");
        // Der Server hängt beim Ausliefern einen Versionsstempel an (?v=…, siehe AssetStamp); der gehört nicht zum Pfad.
        return Regex.Matches(html, "<script src=\"(js/[^\"?]+\\.js)(?:\\?v=[0-9a-f]+)?\"></script>").Select(m => "/" + m.Groups[1].Value).ToList();
    }

    /// <summary>Alle Skripte der Oberfläche zusammen, in der Ladereihenfolge.</summary>
    public static async Task<string> AppJs(HttpClient c)
    {
        var parts = new List<string>();
        foreach (var s in await Scripts(c)) parts.Add(await c.GetStringAsync(s));
        return string.Join("\n", parts);
    }
}
