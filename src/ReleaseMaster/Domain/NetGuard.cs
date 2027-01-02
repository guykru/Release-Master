using System.Net;
using System.Net.Sockets;

namespace ReleaseMaster.Domain;

/// <summary>
/// Wohin der Server von sich aus Verbindungen aufbauen darf. Geprüft wird die aufgelöste Adresse beim Verbinden,
/// nicht der Name: ein Name, der erst auf eine erlaubte und dann auf eine andere Adresse zeigt, hilft so nicht.
/// </summary>
public static class NetGuard
{
    private static IPAddress Plain(IPAddress a) => a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a;

    /// <summary>Dieser Rechner selbst, automatisch vergebene Adressen (169.254.x, fe80::, dort liegen auch Metadaten-Dienste) oder keine Adresse.</summary>
    public static bool IsLocalMachine(IPAddress address)
    {
        var a = Plain(address);
        if (IPAddress.IsLoopback(a) || a.Equals(IPAddress.Any) || a.Equals(IPAddress.IPv6Any) || a.IsIPv6LinkLocal) return true;
        var b = a.GetAddressBytes();
        return a.AddressFamily == AddressFamily.InterNetwork && (b[0] == 0 || (b[0] == 169 && b[1] == 254));
    }

    /// <summary>Automatisch vergebene Adresse: 169.254.x oder fe80::.</summary>
    public static bool IsLinkLocal(IPAddress address)
    {
        var a = Plain(address);
        var b = a.GetAddressBytes();
        return a.IsIPv6LinkLocal || (a.AddressFamily == AddressFamily.InterNetwork && b[0] == 169 && b[1] == 254);
    }

    /// <summary>Adresse im eigenen Netz: dieser Rechner, 10.x, 172.16–31.x, 192.168.x, 100.64–127.x, fc00::/7.</summary>
    public static bool IsInternal(IPAddress address)
    {
        var a = Plain(address);
        if (IsLocalMachine(a)) return true;
        var b = a.GetAddressBytes();
        if (a.AddressFamily == AddressFamily.InterNetwork)
            return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 100 && b[1] is >= 64 and <= 127);
        return a.IsIPv6SiteLocal || (b[0] & 0xFE) == 0xFC;
    }

    /// <summary>Löst den Namen auf. Leer, wenn er sich hier nicht auflösen lässt (z. B. nur über den Proxy erreichbar).</summary>
    public static async Task<IPAddress[]> Resolve(string host, CancellationToken ct)
    {
        if (IPAddress.TryParse(host.Trim('[', ']'), out var literal)) return [literal];
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(5));
            return await Dns.GetHostAddressesAsync(host, limit.Token);
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException or ArgumentException) { return []; }
    }

    public const string HeatRefused = "Diese Adresse zeigt auf den Release-Master-Server selbst oder auf eine automatisch vergebene Adresse. Bitte den Namen des Servers des Ticket-Systems eingeben.";

    /// <summary>Heat steht nie auf diesem Rechner. So lässt sich der Server nicht dazu bringen, seine eigenen Dienste abzufragen.</summary>
    public static async Task<string?> HeatProblem(string host, CancellationToken ct) =>
        (await Resolve(host.Split(':')[0], ct)).Any(IsLocalMachine) ? HeatRefused : null;

    /// <summary>Der Anbieter «Lokal» ist für ein Modell im eigenen Netz. Eine Adresse im Internet wäre ein Anbieter ohne Firmenvertrag.</summary>
    public static async Task<string?> LocalAssistantProblem(string url, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return "Die Adresse des lokalen Servers ist ungültig.";
        var addresses = await Resolve(u.Host, ct);
        if (addresses.Length == 0) return $"Der Name {u.Host} lässt sich von diesem Server aus nicht auflösen.";
        // Automatisch vergebene Adressen (169.254.x, fe80::) sind nie ein Modell-Server; dort liegen Metadaten-Dienste der Cloud.
        if (addresses.Any(IsLinkLocal)) return $"{u.Host} ist eine automatisch vergebene Adresse (169.254.x oder fe80::). Bitte den Namen oder die feste Adresse des Modell-Servers eingeben.";
        return addresses.All(IsInternal) ? null
            : $"Der Anbieter «Lokal» ist für Server im eigenen Netz. {u.Host} liegt im Internet. Für Anbieter im Internet bitte Claude, Azure OpenAI oder OpenAI wählen.";
    }
}
