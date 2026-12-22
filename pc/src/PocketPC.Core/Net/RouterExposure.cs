using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using PocketPC.Core.Security;

namespace PocketPC.Core.Net;

/// <summary>A port the router forwards from the internet to a device at home (UPnP "port mapping").</summary>
public sealed record PortMapping(
    string Protocol,
    int ExternalPort,
    string InternalClient,
    int InternalPort,
    string Description,
    bool Enabled);

/// <summary>What the home router says about ports open to this PC.</summary>
/// <param name="Router"><c>upnp</c>: the router answered and listed its forwarded ports. <c>none</c>: no router
/// answered UPnP (it's switched off, so no program can open ports on it by itself). <c>error</c>: a router answered
/// but its list couldn't be read.</param>
/// <param name="PublicAddress">The router's internet address, when it says (used by the phone's check from outside).</param>
/// <param name="ToThisPc">Forwarded ports that reach this PC.</param>
/// <param name="OtherMappings">How many forwarded ports reach other devices at home (not listed: not this PC's business).</param>
public sealed record RouterReport(
    string Router,
    string? PublicAddress,
    IReadOnlyList<PortMapping> ToThisPc,
    int OtherMappings,
    string? Error)
{
    public static RouterReport NoAnswer { get; } = new("none", null, [], 0, null);
}

/// <summary>Asks the home router which ports it forwards to this PC.</summary>
public interface IRouterProbe
{
    /// <param name="pcAddresses">This PC's home-network addresses.</param>
    Task<RouterReport> CheckAsync(IReadOnlyCollection<string> pcAddresses, CancellationToken cancellationToken);
}

/// <summary>Whether anything at home is open to the internet for this PC, and what the phone should test from outside.</summary>
public static class Exposure
{
    /// <summary>
    /// Sunshine's TCP ports, from its base port (47989 by default): HTTPS pairing (-5), HTTP (base), the web UI (+1)
    /// and RTSP (+21). The video, audio and control streams are UDP (+9 to +11, +13), which a check from outside can't
    /// tell apart from "closed"; the router's own list covers them.
    /// </summary>
    public static IReadOnlyList<int> SunshineTcpPorts(int basePort) => [basePort - 5, basePort, basePort + 1, basePort + 21];

    /// <summary>
    /// <c>open</c> when the router forwards any port to this PC or Sunshine's UPnP setting is on (it would ask the
    /// router to open its ports); <c>closed</c> when the router listed nothing for this PC or doesn't take UPnP at all;
    /// <c>unknown</c> when it couldn't be asked.
    /// </summary>
    public static string Verdict(RouterReport? router, bool? sunshineUpnp)
    {
        if (sunshineUpnp == true || router is { ToThisPc.Count: > 0 })
        {
            return "open";
        }

        return router is { Router: "upnp" or "none" } ? "closed" : "unknown";
    }

    /// <summary>
    /// True when the router's internet address is itself private or shared (carrier-grade NAT, 100.64.0.0/10, or a
    /// router behind another router): then nothing from the internet can reach home at all, whatever is forwarded.
    /// </summary>
    public static bool IsSharedPublicAddress(string? address)
    {
        if (address is null || !IPAddress.TryParse(address, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        var b = ip.GetAddressBytes();
        return b[0] == 10
            || (b[0] == 172 && (b[1] & 0xF0) == 16)
            || (b[0] == 192 && b[1] == 168)
            || (b[0] == 100 && (b[1] & 0xC0) == 64);
    }

    /// <summary>Sunshine's <c>upnp</c> setting (sunshine.conf): on asks the router to forward its ports. Off by default.</summary>
    public static bool? SunshineUpnp(IReadOnlyDictionary<string, string>? config)
    {
        if (config is null)
        {
            return null;
        }

        return config.TryGetValue("upnp", out var value)
            && value.Trim().ToLowerInvariant() is "enabled" or "on" or "true" or "yes" or "1";
    }
}

/// <summary>
/// Reads the router's forwarded ports over UPnP, on the home network only: an SSDP search (multicast, never leaves the
/// home network), the router's description, then its <c>WANIPConnection</c> / <c>WANPPPConnection</c> service
/// (<c>GetExternalIPAddress</c> and <c>GetGenericPortMappingEntry</c>). It only reads: it never adds or removes a
/// forwarded port, and it talks to nothing outside the home network.
/// </summary>
public sealed class UpnpRouterProbe : IRouterProbe, IDisposable
{
    public static readonly TimeSpan DiscoveryTimeout = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(3);

    /// <summary>Routers list their forwarded ports one by one; stop here even if one never says "no more".</summary>
    public const int MaxMappings = 256;

    private const int MaxBodyBytes = 256 * 1024;
    private static readonly string[] SearchTargets =
    [
        "urn:schemas-upnp-org:device:InternetGatewayDevice:1",
        "urn:schemas-upnp-org:device:InternetGatewayDevice:2",
        "urn:schemas-upnp-org:service:WANIPConnection:1",
    ];

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly Func<CancellationToken, Task<IReadOnlyList<Uri>>> _discover;

    /// <param name="http">For tests: answers in place of the router.</param>
    /// <param name="discover">For tests: the routers' description addresses in place of an SSDP search.</param>
    public UpnpRouterProbe(HttpClient? http = null, Func<CancellationToken, Task<IReadOnlyList<Uri>>>? discover = null)
    {
        _ownsHttp = http is null;
        _http = http ?? new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            Timeout = RequestTimeout,
            MaxResponseContentBufferSize = MaxBodyBytes,
        };
        _discover = discover ?? DiscoverAsync;
    }

    public void Dispose()
    {
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }

    public async Task<RouterReport> CheckAsync(IReadOnlyCollection<string> pcAddresses, CancellationToken cancellationToken)
    {
        IReadOnlyList<Uri> locations;
        try
        {
            locations = await _discover(cancellationToken);
        }
        catch (SocketException e)
        {
            return new RouterReport("error", null, [], 0, "searching for the router failed: " + e.Message);
        }

        string? lastError = null;
        foreach (var location in locations)
        {
            // Only a device on the home network: a description pointing anywhere else is ignored.
            if (!IsHomeAddress(location))
            {
                lastError = "a device answered with an address outside the home network; ignored";
                continue;
            }

            try
            {
                var description = await GetAsync(location, cancellationToken);
                foreach (var (serviceType, control) in FindWanServices(description, location))
                {
                    if (!IsHomeAddress(control))
                    {
                        continue;
                    }

                    var report = await ReadServiceAsync(serviceType, control, pcAddresses, cancellationToken);
                    if (report is not null)
                    {
                        return report;
                    }
                }

                lastError ??= "the router doesn't offer a port list over UPnP";
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Xml.XmlException or InvalidOperationException)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }

                lastError = e.Message;
            }
        }

        return lastError is null ? RouterReport.NoAnswer : new RouterReport("error", null, [], 0, lastError);
    }

    private async Task<RouterReport?> ReadServiceAsync(
        string serviceType, Uri control, IReadOnlyCollection<string> pcAddresses, CancellationToken cancellationToken)
    {
        string? publicAddress = null;
        var external = await SoapAsync(control, serviceType, "GetExternalIPAddress", [], cancellationToken);
        if (external is not null)
        {
            publicAddress = Value(external, "NewExternalIPAddress") is { Length: > 0 } ip && IPAddress.TryParse(ip, out _) ? ip : null;
        }

        var toThisPc = new List<PortMapping>();
        var others = 0;
        var any = external is not null;
        for (var index = 0; index < MaxMappings; index++)
        {
            var entry = await SoapAsync(control, serviceType, "GetGenericPortMappingEntry",
                [("NewPortMappingIndex", index.ToString(CultureInfo.InvariantCulture))], cancellationToken);
            if (entry is null)
            {
                break; // "no such entry": the end of the list (routers answer with an error)
            }

            any = true;
            if (ParseMapping(entry) is not { } mapping)
            {
                continue;
            }

            if (pcAddresses.Contains(mapping.InternalClient))
            {
                toThisPc.Add(mapping);
            }
            else
            {
                others++;
            }
        }

        return any ? new RouterReport("upnp", publicAddress, toThisPc, others, null) : null;
    }

    private async Task<XDocument?> SoapAsync(
        Uri control, string serviceType, string action, IReadOnlyList<(string Name, string Value)> arguments, CancellationToken cancellationToken)
    {
        var body = new StringBuilder()
            .Append("<?xml version=\"1.0\"?>")
            .Append("<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\">")
            .Append("<s:Body><u:").Append(action).Append(" xmlns:u=\"").Append(SecurityElement(serviceType)).Append("\">");
        foreach (var (name, value) in arguments)
        {
            body.Append('<').Append(name).Append('>').Append(SecurityElement(value)).Append("</").Append(name).Append('>');
        }

        body.Append("</u:").Append(action).Append("></s:Body></s:Envelope>");

        using var request = new HttpRequestMessage(HttpMethod.Post, control)
        {
            Content = new StringContent(body.ToString(), Encoding.UTF8, "text/xml"),
        };
        request.Headers.TryAddWithoutValidation("SOAPAction", "\"" + serviceType + "#" + action + "\"");
        using var response = await _http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return null; // UPnP errors (e.g. 713 "SpecifiedArrayIndexInvalid") come as HTTP 500
        }

        return Parse(await ReadLimitedAsync(response, cancellationToken));
    }

    private async Task<XDocument> GetAsync(Uri location, CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(location, cancellationToken);
        response.EnsureSuccessStatusCode();
        return Parse(await ReadLimitedAsync(response, cancellationToken));
    }

    private static async Task<string> ReadLimitedAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        if (bytes.Length > MaxBodyBytes)
        {
            throw new InvalidOperationException("the router's answer is too large");
        }

        return Encoding.UTF8.GetString(bytes);
    }

    /// <summary>
    /// Reads a router's XML with DTDs prohibited: XDocument.Parse would process them (entity expansion), so a device
    /// on the network could make PocketPC expand entities. Any DOCTYPE makes it throw; no external resolver; the size
    /// is capped. Public so the tests can check it.
    /// </summary>
    public static XDocument Parse(string xml)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxBodyBytes,
            MaxCharactersFromEntities = 0,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
        };
        using var text = new StringReader(xml.TrimStart('﻿'));
        using var reader = XmlReader.Create(text, settings);
        return XDocument.Load(reader, LoadOptions.None);
    }

    /// <summary>The router's WAN connection services and their control addresses, from its description.</summary>
    public static IReadOnlyList<(string ServiceType, Uri Control)> FindWanServices(XDocument description, Uri location)
    {
        var baseText = description.Descendants().FirstOrDefault(e => e.Name.LocalName == "URLBase")?.Value.Trim();
        var baseUri = baseText is { Length: > 0 } && Uri.TryCreate(baseText, UriKind.Absolute, out var b) ? b : location;
        var result = new List<(string, Uri)>();
        foreach (var service in description.Descendants().Where(e => e.Name.LocalName == "service"))
        {
            var type = Child(service, "serviceType");
            var control = Child(service, "controlURL");
            if (type is null || control is null
                || !(type.Contains(":WANIPConnection:", StringComparison.Ordinal) || type.Contains(":WANPPPConnection:", StringComparison.Ordinal)))
            {
                continue;
            }

            if (Uri.TryCreate(baseUri, control, out var controlUri) && controlUri.Scheme == Uri.UriSchemeHttp)
            {
                result.Add((type, controlUri));
            }
        }

        return result;
    }

    /// <summary>One <c>GetGenericPortMappingEntry</c> answer, or null if it doesn't make sense.</summary>
    public static PortMapping? ParseMapping(XDocument answer)
    {
        var protocol = Value(answer, "NewProtocol");
        var client = Value(answer, "NewInternalClient");
        if (protocol is null || client is null
            || !int.TryParse(Value(answer, "NewExternalPort"), NumberStyles.None, CultureInfo.InvariantCulture, out var externalPort)
            || !int.TryParse(Value(answer, "NewInternalPort"), NumberStyles.None, CultureInfo.InvariantCulture, out var internalPort))
        {
            return null;
        }

        var enabled = Value(answer, "NewEnabled") is not ("0" or "false");
        var description = Value(answer, "NewPortMappingDescription") ?? "";
        return new PortMapping(protocol.ToUpperInvariant(), externalPort, client, internalPort,
            description.Length > 80 ? description[..80] : description, enabled);
    }

    private static string? Value(XDocument document, string name) =>
        document.Descendants().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim();

    private static string? Child(XElement element, string name) =>
        element.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim();

    private static string SecurityElement(string text) => System.Security.SecurityElement.Escape(text) ?? "";

    /// <summary>A router at home: a private (or loopback, for tests) IPv4 address, never a name or a public address.</summary>
    private static bool IsHomeAddress(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttp
        && IPAddress.TryParse(uri.Host, out var ip)
        && ip.AddressFamily == AddressFamily.InterNetwork
        && !HostAddresses.IsTailnet(ip)
        && NetworkPolicy.IsAllowed(ip);

    /// <summary>The SSDP search: who on the home network is an internet gateway, and where its description is.</summary>
    private static async Task<IReadOnlyList<Uri>> DiscoverAsync(CancellationToken cancellationToken)
    {
        using var udp = new UdpClient(AddressFamily.InterNetwork);
        udp.Client.Bind(new IPEndPoint(IPAddress.Any, 0));
        udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 2);
        var target = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900);
        foreach (var st in SearchTargets)
        {
            var search = "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: " + st + "\r\n\r\n";
            await udp.SendAsync(Encoding.ASCII.GetBytes(search), target, cancellationToken);
        }

        var found = new List<Uri>();
        using var window = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        window.CancelAfter(DiscoveryTimeout);
        try
        {
            while (true)
            {
                var answer = await udp.ReceiveAsync(window.Token);
                if (ParseSsdpLocation(Encoding.ASCII.GetString(answer.Buffer)) is { } location && !found.Contains(location))
                {
                    found.Add(location);
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The answer window closed.
        }

        return found;
    }

    /// <summary>The LOCATION header of an SSDP answer from an internet gateway, or null.</summary>
    public static Uri? ParseSsdpLocation(string answer)
    {
        Uri? location = null;
        var gateway = false;
        foreach (var line in answer.Split("\r\n"))
        {
            var colon = line.IndexOf(':');
            if (colon <= 0)
            {
                continue;
            }

            var name = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            if (name.Equals("LOCATION", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(value, UriKind.Absolute, out var uri))
            {
                location = uri;
            }
            else if ((name.Equals("ST", StringComparison.OrdinalIgnoreCase) || name.Equals("NT", StringComparison.OrdinalIgnoreCase))
                     && (value.Contains("InternetGatewayDevice", StringComparison.Ordinal) || value.Contains("WANIPConnection", StringComparison.Ordinal)))
            {
                gateway = true;
            }
        }

        return gateway ? location : null;
    }
}
