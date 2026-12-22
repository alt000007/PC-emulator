using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Extensions.Time.Testing;
using PocketPC.Core.Devices;
using PocketPC.Core.Net;
using PocketPC.Core.Remote;
using PocketPC.Core.Remote.Access;

namespace PocketPC.Core.Tests;

/// <summary>
/// "No ports open on the router": the router is asked over UPnP (home network only) which ports it forwards to this PC,
/// Sunshine's own UPnP setting is read, and the Access section tells the phone what to try from outside.
/// </summary>
public sealed class RouterExposureTests
{
    private const string Description = """
        <?xml version="1.0"?>
        <root xmlns="urn:schemas-upnp-org:device-1-0">
          <specVersion><major>1</major><minor>0</minor></specVersion>
          <device>
            <deviceType>urn:schemas-upnp-org:device:InternetGatewayDevice:1</deviceType>
            <friendlyName>Home router</friendlyName>
            <deviceList>
              <device>
                <deviceType>urn:schemas-upnp-org:device:WANDevice:1</deviceType>
                <deviceList>
                  <device>
                    <deviceType>urn:schemas-upnp-org:device:WANConnectionDevice:1</deviceType>
                    <serviceList>
                      <service>
                        <serviceType>urn:schemas-upnp-org:service:WANIPConnection:1</serviceType>
                        <serviceId>urn:upnp-org:serviceId:WANIPConn1</serviceId>
                        <controlURL>/ctl/IPConn</controlURL>
                        <eventSubURL>/evt/IPConn</eventSubURL>
                        <SCPDURL>/WANIPCn.xml</SCPDURL>
                      </service>
                    </serviceList>
                  </device>
                </deviceList>
              </device>
            </deviceList>
          </device>
        </root>
        """;

    private static readonly Uri Location = new("http://192.168.1.1:5000/rootDesc.xml");

    [Fact]
    public void An_ssdp_answer_from_the_router_gives_its_description_address()
    {
        var answer = "HTTP/1.1 200 OK\r\nCACHE-CONTROL: max-age=120\r\nST: urn:schemas-upnp-org:device:InternetGatewayDevice:1\r\n"
            + "USN: uuid:1234::urn:schemas-upnp-org:device:InternetGatewayDevice:1\r\nLOCATION: http://192.168.1.1:5000/rootDesc.xml\r\n\r\n";
        Assert.Equal(Location, UpnpRouterProbe.ParseSsdpLocation(answer));

        // A TV or a printer answering the same search isn't a router.
        var printer = "HTTP/1.1 200 OK\r\nST: urn:schemas-upnp-org:device:Printer:1\r\nLOCATION: http://192.168.1.50/desc.xml\r\n\r\n";
        Assert.Null(UpnpRouterProbe.ParseSsdpLocation(printer));
    }

    [Fact]
    public void The_description_names_the_routers_port_list_service()
    {
        var services = UpnpRouterProbe.FindWanServices(XDocument.Parse(Description), Location);
        var (type, control) = Assert.Single(services);
        Assert.Equal("urn:schemas-upnp-org:service:WANIPConnection:1", type);
        Assert.Equal(new Uri("http://192.168.1.1:5000/ctl/IPConn"), control);
    }

    [Fact]
    public async Task A_port_forwarded_to_this_pc_is_found_and_other_devices_are_only_counted()
    {
        var router = new FakeRouter(
            new PortMapping("TCP", 47984, "192.168.1.20", 47984, "Sunshine", true),
            new PortMapping("UDP", 3074, "192.168.1.31", 3074, "Xbox", true),
            new PortMapping("TCP", 8443, "192.168.1.20", 47880, "someone's rule", false));
        using var probe = router.Probe();

        var report = await probe.CheckAsync(["192.168.1.20"], CancellationToken.None);

        Assert.Equal("upnp", report.Router);
        Assert.Equal("203.0.113.7", report.PublicAddress);
        Assert.Equal(2, report.ToThisPc.Count);
        Assert.Contains(report.ToThisPc, m => m is { Protocol: "TCP", ExternalPort: 47984, Description: "Sunshine", Enabled: true });
        Assert.Contains(report.ToThisPc, m => m is { ExternalPort: 8443, InternalPort: 47880, Enabled: false });
        Assert.Equal(1, report.OtherMappings);
        Assert.Equal("open", Exposure.Verdict(report, sunshineUpnp: false));

        // It only reads: nothing but the description, the address and the list was asked for.
        Assert.All(router.Actions, a => Assert.True(a is "GetExternalIPAddress" or "GetGenericPortMappingEntry", a));
    }

    [Fact]
    public async Task A_router_that_forwards_nothing_to_this_pc_is_closed()
    {
        var router = new FakeRouter(new PortMapping("UDP", 3074, "192.168.1.31", 3074, "Xbox", true));
        using var probe = router.Probe();

        var report = await probe.CheckAsync(["192.168.1.20"], CancellationToken.None);

        Assert.Equal("upnp", report.Router);
        Assert.Empty(report.ToThisPc);
        Assert.Equal("closed", Exposure.Verdict(report, sunshineUpnp: false));
    }

    [Fact]
    public async Task No_router_answering_upnp_means_nothing_can_open_ports_by_itself()
    {
        using var probe = new UpnpRouterProbe(new HttpClient(new FakeRouter()), _ => Task.FromResult<IReadOnlyList<Uri>>([]));

        var report = await probe.CheckAsync(["192.168.1.20"], CancellationToken.None);

        Assert.Equal("none", report.Router);
        Assert.Equal("closed", Exposure.Verdict(report, sunshineUpnp: false));
        Assert.Equal("unknown", Exposure.Verdict(null, null));
    }

    [Fact]
    public async Task Sunshines_upnp_setting_on_counts_as_open()
    {
        using var probe = new FakeRouter().Probe();
        var report = await probe.CheckAsync(["192.168.1.20"], CancellationToken.None);

        Assert.Equal("open", Exposure.Verdict(report, Exposure.SunshineUpnp(new Dictionary<string, string> { ["upnp"] = "enabled" })));
        Assert.Equal("closed", Exposure.Verdict(report, Exposure.SunshineUpnp(new Dictionary<string, string> { ["upnp"] = "disabled" })));
        Assert.False(Exposure.SunshineUpnp(new Dictionary<string, string>())); // Sunshine's default is off
        Assert.Null(Exposure.SunshineUpnp(null)); // Sunshine not installed
    }

    [Fact]
    public async Task A_device_pointing_outside_the_home_network_is_never_contacted()
    {
        var router = new FakeRouter(new PortMapping("TCP", 47984, "192.168.1.20", 47984, "Sunshine", true));
        using var probe = new UpnpRouterProbe(new HttpClient(router),
            _ => Task.FromResult<IReadOnlyList<Uri>>([new Uri("http://198.51.100.9/rootDesc.xml"), new Uri("http://router.example/desc.xml")]));

        var report = await probe.CheckAsync(["192.168.1.20"], CancellationToken.None);

        Assert.Equal("error", report.Router);
        Assert.Empty(router.Requests);
        Assert.Equal("unknown", Exposure.Verdict(report, sunshineUpnp: false));
    }

    [Theory]
    [InlineData("100.72.1.5", true)] // the ISP's carrier-grade NAT: nothing from the internet reaches home
    [InlineData("10.0.0.2", true)] // a router behind another router
    [InlineData("192.168.0.5", true)]
    [InlineData("203.0.113.7", false)]
    [InlineData(null, false)]
    public void A_shared_public_address_means_no_way_in_at_all(string? address, bool shared) =>
        Assert.Equal(shared, Exposure.IsSharedPublicAddress(address));

    [Fact]
    public void The_phone_tries_pocketpc_and_sunshines_tcp_ports_from_outside() =>
        Assert.Equal([47984, 47989, 47990, 48010], Exposure.SunshineTcpPorts(47989));

    [Fact]
    public async Task The_access_section_tells_the_phone_what_the_router_said()
    {
        using var dir = new TempDir();
        var devices = new DeviceStore(dir.Paths.Devices);
        using var remote = new RemoteControl(devices, new CommandLog(dir.Paths.CommandLog), time: new FakeTimeProvider());
        var router = new FakeRouter(new PortMapping("TCP", 47984, "192.168.1.20", 47984, "Sunshine", true));
        using var upnp = router.Probe();
        var probe = new Recording(upnp);
        using var access = new AccessController(new NoTailscale(), remote, () => ["192.168.1.20", "100.101.102.103"], () => 47880,
            router: probe, sunshineUpnp: () => false, sunshineBasePort: () => 47989);

        await access.RefreshAsync();

        var exposure = remote.State.Snapshot()[AccessController.Section].GetProperty("exposure");
        Assert.Equal("open", exposure.GetProperty("verdict").GetString());
        Assert.Equal("upnp", exposure.GetProperty("router").GetString());
        Assert.Equal("203.0.113.7", exposure.GetProperty("publicAddress").GetString());
        var mapping = Assert.Single(exposure.GetProperty("mappings").EnumerateArray());
        Assert.Equal(47984, mapping.GetProperty("externalPort").GetInt32());
        Assert.Equal([47880, 47984, 47989, 47990, 48010],
            exposure.GetProperty("checkPorts").EnumerateArray().Select(p => p.GetInt32()).ToArray());
        Assert.False(exposure.GetProperty("sunshineUpnp").GetBoolean());
        // Only the PC's home address is asked about, never its Tailscale one.
        Assert.Equal(["192.168.1.20"], probe.AskedFor);
    }

    private sealed class Recording(IRouterProbe inner) : IRouterProbe
    {
        public IReadOnlyCollection<string> AskedFor { get; private set; } = [];

        public Task<RouterReport> CheckAsync(IReadOnlyCollection<string> pcAddresses, CancellationToken cancellationToken)
        {
            AskedFor = pcAddresses;
            return inner.CheckAsync(pcAddresses, cancellationToken);
        }
    }

    private sealed class NoTailscale : ITailscaleProbe
    {
        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public TailscaleStatus Read() => TailscaleStatus.Unknown;
    }

    /// <summary>Answers like a home router: its description, its internet address and its forwarded ports, one by one.</summary>
    private sealed class FakeRouter(params PortMapping[] mappings) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        public List<string> Actions { get; } = [];

        public UpnpRouterProbe Probe() => new(new HttpClient(this), _ => Task.FromResult<IReadOnlyList<Uri>>([Location]));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.Method + " " + request.RequestUri);
            if (request.Method == HttpMethod.Get && request.RequestUri == Location)
            {
                return Xml(Description);
            }

            var action = request.Headers.TryGetValues("SOAPAction", out var values) ? values.First().Trim('"').Split('#')[1] : "";
            Actions.Add(action);
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            switch (action)
            {
                case "GetExternalIPAddress":
                    return Xml(Soap(action, "<NewExternalIPAddress>203.0.113.7</NewExternalIPAddress>"));
                case "GetGenericPortMappingEntry":
                    var index = int.Parse(Regex.Match(body, "<NewPortMappingIndex>(\\d+)</NewPortMappingIndex>").Groups[1].Value);
                    if (index >= mappings.Length)
                    {
                        return new HttpResponseMessage(HttpStatusCode.InternalServerError)
                        {
                            Content = new StringContent(Soap("Fault", "<errorCode>713</errorCode>")),
                        };
                    }

                    var m = mappings[index];

                    return Xml(Soap(action,
                        $"<NewRemoteHost></NewRemoteHost><NewExternalPort>{m.ExternalPort}</NewExternalPort><NewProtocol>{m.Protocol}</NewProtocol>"
                        + $"<NewInternalPort>{m.InternalPort}</NewInternalPort><NewInternalClient>{m.InternalClient}</NewInternalClient>"
                        + $"<NewEnabled>{(m.Enabled ? 1 : 0)}</NewEnabled><NewPortMappingDescription>{m.Description}</NewPortMappingDescription>"
                        + "<NewLeaseDuration>0</NewLeaseDuration>"));
                default:
                    return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            }
        }

        private static string Soap(string action, string inner) =>
            "<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\"><s:Body>"
            + $"<u:{action}Response xmlns:u=\"urn:schemas-upnp-org:service:WANIPConnection:1\">{inner}</u:{action}Response>"
            + "</s:Body></s:Envelope>";

        private static HttpResponseMessage Xml(string text) =>
            new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "text/xml") };
    }
}
