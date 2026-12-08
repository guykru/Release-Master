namespace ReleaseMaster.Domain;

/// <summary>Risiko-Ampel eines Eintrags, berechnet aus drei Angaben (siehe Spezifikation).</summary>
public static class Risk
{
    public static readonly string[] ImpactLevels = ["Gering", "Mittel", "Hoch"];
    public static readonly string[] Downtimes = ["Keine", "Unter 30 Minuten", "Über 30 Minuten"];
    public static readonly string[] Rollbacks = ["Getestet", "Beschrieben, nicht getestet", "Nicht möglich"];
    public static readonly string[] Levels = ["Offen", "Niedrig", "Mittel", "Hoch"];

    public static string Level(string? impact, string? downtime, string? rollback)
    {
        var i = Array.IndexOf(ImpactLevels, impact ?? "");
        var d = Array.IndexOf(Downtimes, downtime ?? "");
        var r = Array.IndexOf(Rollbacks, rollback ?? "");
        if (i < 0 || d < 0 || r < 0) return "Offen";
        var points = i + d + (r == 2 ? 3 : r);
        return points >= 4 ? "Hoch" : points >= 2 ? "Mittel" : "Niedrig";
    }

    /// <summary>Höchste Stufe einer Liste. «Offen» zählt nur, wenn nichts anderes bekannt ist.</summary>
    public static string Max(IEnumerable<string> levels) =>
        levels.OrderByDescending(l => Array.IndexOf(Levels, l)).FirstOrDefault() ?? "Offen";
}
