using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace CornerHud
{
    internal sealed class NetworkSampler : IDisposable
    {
        private const string Service = "urn:schemas-upnp-org:service:WANCommonInterfaceConfig:1";
        private const string Envelope =
            "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\">" +
            "<s:Body><u:GetAddonInfos xmlns:u=\"" + Service + "\"/></s:Body></s:Envelope>";
        private readonly IPAddress routerOverride;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly HttpClient http = new HttpClient(new HttpClientHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false
        }) { Timeout = TimeSpan.FromMilliseconds(800), MaxResponseContentBufferSize = 262144 };
        private readonly DailyUsage pcUsage = new DailyUsage();
        private readonly DailyUsage routerUsage = new DailyUsage();
        private string adapterId;
        private Bytes previousPc;
        private double previousPcTime;
        private IPAddress gateway;
        private Uri controlUrl;
        private string routerStatus = "Looking for FRITZ!Box";
        private double nextDiscovery;

        public NetworkSampler(IPAddress routerOverride)
        {
            this.routerOverride = routerOverride;
        }

        public async Task<NetworkSample> ReadAsync()
        {
            NetworkInterface adapter;
            IPAddress detectedGateway;
            try { GetRoute(out adapter, out detectedGateway); }
            catch (NetworkInformationException)
            {
                adapter = null;
                detectedGateway = null;
            }
            IPAddress target = routerOverride ?? detectedGateway;
            if (!Equals(gateway, target))
            {
                gateway = target;
                controlUrl = null;
                nextDiscovery = 0;
                routerUsage.Reset();
                routerStatus = "Looking for FRITZ!Box";
            }

            var sample = new NetworkSample
            {
                ConnectionKey = (adapter == null ? "" : adapter.Id) + "|" + target
            };
            DateTime today = DateTime.Today;
            ReadPc(adapter, sample, today);
            Task<long?> ping = PingAsync(target);
            sample.Router = await ReadRouterAsync(target, today).ConfigureAwait(false);
            sample.RouterPingMs = await ping.ConfigureAwait(false);
            sample.RouterToday = routerUsage.Read(today);
            sample.RouterStatus = target == null ? "Local gateway unavailable" : routerStatus;
            return sample;
        }

        private void ReadPc(NetworkInterface adapter, NetworkSample sample, DateTime today)
        {
            string currentId = adapter == null ? null : adapter.Id;
            if (adapterId != currentId)
            {
                adapterId = currentId;
                previousPc = null;
                pcUsage.Reset();
            }

            try
            {
                if (adapter != null)
                {
                    IPInterfaceStatistics counters = adapter.GetIPStatistics();
                    if (counters.BytesReceived >= 0 && counters.BytesSent >= 0)
                    {
                        var bytes = new Bytes((ulong)counters.BytesReceived, (ulong)counters.BytesSent);
                        double now = clock.Elapsed.TotalSeconds;
                        double elapsed = now - previousPcTime;
                        if (previousPc != null && elapsed > 0 && elapsed <= 3 &&
                            bytes.Down >= previousPc.Down && bytes.Up >= previousPc.Up)
                            sample.Pc = bytes.Since(previousPc).MegabitsPerSecond(elapsed);

                        previousPc = bytes;
                        previousPcTime = now;
                        sample.PcToday = pcUsage.Add(today, bytes);
                    }
                    sample.AdapterName = adapter.Name;
                    sample.LinkMbps = Math.Max(0, adapter.Speed / 1000000);
                }
            }
            catch (NetworkInformationException)
            {
                previousPc = null;
            }
        }

        private async Task<Traffic> ReadRouterAsync(IPAddress target, DateTime today)
        {
            if (target == null || !IsPrivateIpv4(target))
                return null;

            try
            {
                if (controlUrl == null)
                {
                    if (clock.Elapsed.TotalSeconds < nextDiscovery)
                        return null;
                    nextDiscovery = clock.Elapsed.TotalSeconds + 12;
                    controlUrl = await DiscoverRouterAsync(target).ConfigureAwait(false);
                    if (controlUrl == null)
                    {
                        routerStatus = "FRITZ!Box WAN service unavailable";
                        return null;
                    }
                }

                using (var request = new HttpRequestMessage(HttpMethod.Post, controlUrl))
                {
                    request.Headers.Add("SOAPAction", "\"" + Service + "#GetAddonInfos\"");
                    request.Content = new StringContent(Envelope, Encoding.UTF8, "text/xml");
                    using (HttpResponseMessage response = await http.SendAsync(request).ConfigureAwait(false))
                    {
                        response.EnsureSuccessStatusCode();
                        XDocument xml = await ReadXmlAsync(response).ConfigureAwait(false);
                        ulong down, up;
                        if (ReadUnsigned(xml, "NewX_AVM_DE_TotalBytesReceived64", out down) &&
                            ReadUnsigned(xml, "NewX_AVM_DE_TotalBytesSent64", out up))
                            routerUsage.Add(today, new Bytes(down, up));

                        if (ReadUnsigned(xml, "NewByteReceiveRate", out down) &&
                            ReadUnsigned(xml, "NewByteSendRate", out up))
                        {
                            routerStatus = "FRITZ!Box WAN";
                            return new Traffic(down * 8e-6, up * 8e-6);
                        }
                    }
                }
            }
            catch (HttpRequestException) { }
            catch (OperationCanceledException) { }
            catch (XmlException) { }
            catch (IOException) { }

            routerStatus = "FRITZ!Box WAN service unavailable";
            controlUrl = null;
            nextDiscovery = clock.Elapsed.TotalSeconds + 12;
            return null;
        }

        private async Task<Uri> DiscoverRouterAsync(IPAddress target)
        {
            var origin = new Uri("http://" + target + ":49000/");
            using (HttpResponseMessage response = await http.GetAsync(new Uri(origin, "igddesc.xml")).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                XDocument xml = await ReadXmlAsync(response).ConfigureAwait(false);
                bool isFritz = xml.Descendants().Any(field =>
                    (field.Name.LocalName == "friendlyName" || field.Name.LocalName == "modelName") &&
                    field.Value.IndexOf("FRITZ", StringComparison.OrdinalIgnoreCase) >= 0);
                if (!isFritz)
                    return null;

                XElement service = xml.Descendants().FirstOrDefault(field =>
                    field.Name.LocalName == "service" &&
                    field.Elements().Any(value => value.Name.LocalName == "serviceType" && value.Value == Service));
                if (service == null)
                    return null;
                XElement path = service.Elements().FirstOrDefault(field => field.Name.LocalName == "controlURL");
                Uri control;
                if (path == null || !Uri.TryCreate(origin, path.Value, out control) ||
                    control.Scheme != origin.Scheme || control.Host != origin.Host ||
                    control.Port != origin.Port || control.UserInfo.Length != 0)
                    return null;
                return control;
            }
        }

        private static async Task<XDocument> ReadXmlAsync(HttpResponseMessage response)
        {
            using (Stream content = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
            using (XmlReader reader = XmlReader.Create(content, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                MaxCharactersInDocument = 262144,
                XmlResolver = null
            }))
                return XDocument.Load(reader);
        }

        private static bool ReadUnsigned(XDocument xml, string name, out ulong number)
        {
            XElement field = xml.Descendants().FirstOrDefault(element => element.Name.LocalName == name);
            return ulong.TryParse((string)field, NumberStyles.None, CultureInfo.InvariantCulture, out number);
        }

        private static async Task<long?> PingAsync(IPAddress target)
        {
            if (!IsPrivateIpv4(target))
                return null;
            try
            {
                using (var ping = new Ping())
                {
                    PingReply reply = await ping.SendPingAsync(target, 450).ConfigureAwait(false);
                    return reply.Status == IPStatus.Success ? (long?)reply.RoundtripTime : null;
                }
            }
            catch (PingException) { return null; }
        }

        internal static bool IsPrivateIpv4(IPAddress address)
        {
            if (address == null || address.AddressFamily != AddressFamily.InterNetwork)
                return false;
            byte[] b = address.GetAddressBytes();
            return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
                (b[0] == 192 && b[1] == 168);
        }

        private static void GetRoute(out NetworkInterface adapter, out IPAddress gateway)
        {
            adapter = null;
            gateway = null;
            uint best;
            // A routing-table lookup only. This does not send traffic to the address.
            bool found = GetBestInterface(0x01010101, out best) == 0;
            foreach (NetworkInterface item in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (item.OperationalStatus != OperationalStatus.Up ||
                    item.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;

                try
                {
                    IPInterfaceProperties properties = item.GetIPProperties();
                    IPv4InterfaceProperties ipv4 = properties.GetIPv4Properties();
                    if (ipv4 == null)
                        continue;

                    IPAddress candidate = properties.GatewayAddresses.Select(value => value.Address)
                        .FirstOrDefault(IsPrivateIpv4);
                    if (gateway == null && candidate != null)
                        gateway = candidate;

                    if (found && ipv4.Index == best)
                    {
                        adapter = item;
                        if (candidate != null)
                            gateway = candidate;
                    }
                    else if (adapter == null && candidate != null)
                    {
                        adapter = item;
                    }
                }
                catch (NetworkInformationException)
                {
                    continue;
                }
            }
        }

        public void Dispose()
        {
            http.Dispose();
        }

        [DllImport("iphlpapi.dll")]
        private static extern uint GetBestInterface(uint destination, out uint index);
    }

    internal sealed class DailyUsage
    {
        private DateTime day;
        private Bytes previous;
        private Bytes total;

        public Bytes Add(DateTime today, Bytes current)
        {
            if (day != today)
            {
                Reset();
                day = today;
            }
            total = (total ?? new Bytes(0, 0)).Add(current.Since(previous));
            previous = current;
            return total;
        }

        public Bytes Read(DateTime today)
        {
            return day == today ? total : null;
        }

        public void Reset()
        {
            previous = null;
            total = null;
        }
    }
}
