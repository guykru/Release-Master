using System.Text.RegularExpressions;

namespace ReleaseMaster.Tests;

/// <summary>Dunkles Design (Optimierung 6): Farben stehen nur in den Variablen-Blöcken, sonst wirkte ein Design nicht überall.</summary>
public sealed class DarkModeTests(AppFactory app) : IClassFixture<AppFactory>
{
    private static readonly string[] ThemeLines = [":root{", "@media screen{:root[data-theme=dark]{", "@media screen and (prefers-color-scheme:dark){", ".sidenav{--"];

    [Fact]
    public async Task Farben_nur_ueber_Variablen()
    {
        var css = await app.CreateClient().GetStringAsync("/app.css");
        var offenders = css.Split('\n')
            .Where(l => !ThemeLines.Any(l.StartsWith) && !l.StartsWith("/*", StringComparison.Ordinal))
            .Where(l => Regex.IsMatch(l, @"#[0-9a-fA-F]{3}(?:[0-9a-fA-F]{3})?\b"))
            .ToList();
        Assert.True(offenders.Count == 0, "Feste Farbe statt Variable in app.css:\n" + string.Join("\n", offenders));
    }

    [Fact]
    public async Task Dunkles_Design_definiert_jede_Variable_und_gilt_nicht_beim_Drucken()
    {
        var css = await app.CreateClient().GetStringAsync("/app.css");
        var light = Vars(css.Split('\n').First(l => l.StartsWith(":root{", StringComparison.Ordinal)));
        var dark = Vars(css.Split('\n').First(l => l.StartsWith("@media screen{:root[data-theme=dark]{", StringComparison.Ordinal)));
        Assert.Equal(light.Order(), dark.Order());
        Assert.Contains("@media screen and (prefers-color-scheme:dark){:root:not([data-theme=light])", css);
        foreach (Match m in Regex.Matches(css, @"var\((--[\w-]+)\)")) Assert.Contains(m.Groups[1].Value, light);
    }

    [Fact]
    public async Task Mein_Konto_bietet_die_Darstellung_an()
    {
        var js = await Frontend.AppJs(app.CreateClient());
        Assert.Contains("function themeCard()", js);
        Assert.Contains("localStorage.getItem('rm-theme')", js);
    }

    private static HashSet<string> Vars(string block) => Regex.Matches(block, @"(--[\w-]+):").Select(m => m.Groups[1].Value).ToHashSet();
}
