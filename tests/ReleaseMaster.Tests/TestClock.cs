using System.Runtime.CompilerServices;

namespace ReleaseMaster.Tests;

/// <summary>
/// Alle Tests laufen, als wäre heute Dienstag, 15.12.2026, 8 Uhr in Zürich. Die Uhr läuft ab da normal weiter.
/// Viele Tests nutzen feste Daten (z. B. Einführung 19.12.2026, Freeze ab 20.12.2026); mit der echten Uhr
/// würden sie mit der Zeit ungültig. Wer «heute» braucht, nimmt AppClock.Now/Today/UtcNow, nie DateTime.Now.
/// Ausnahmen: Teile, die mit Dateien oder Zertifikaten der echten Uhr arbeiten (Updates, Dienstkonto, Zertifikat).
/// </summary>
public static class TestClock
{
    public static readonly DateTimeOffset Start = new(2026, 12, 15, 7, 0, 0, TimeSpan.Zero);

    [ModuleInitializer]
    internal static void Init()
    {
        AppClock.Use(AppClock.DefaultZone);
        AppClock.Provider = new Shifted(Start - TimeProvider.System.GetUtcNow());
    }

    private sealed class Shifted(TimeSpan offset) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => TimeProvider.System.GetUtcNow() + offset;
    }
}
