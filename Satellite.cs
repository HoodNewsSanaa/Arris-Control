using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Xml;

namespace ArrisControl;

/// <summary>A satellite selected from a fresh main-node mesh map. Serial and address come from the
/// main router's NETWORKMAP; every write re-checks the serial the satellite itself reports.</summary>
internal sealed record SatelliteTarget(string Serial,string Mac,string Address,string Name)
{
    public static SatelliteTarget? From(MeshRouter node)
    {
        if(node.Controller || !Regex.IsMatch(node.Id,"^[A-Z0-9]{12,24}$") || !SatelliteForwarding.ValidAddress(node.Address))return null;
        return new(node.Id,node.Mac,node.Address,node.Name);
    }
}

/// <summary>
/// The main node's local API forwards a fixed set of requests to a satellite: GET adds
/// <c>&amp;ip=</c>, SET adds REQUEST.HNEIPADDRESS (W30 MobAppOperation.php, OPMODE_PGET/PSET).
/// Only the features the firmware forwards are admitted. DNS, DHCP, Wi-Fi, DFS and every other
/// setting stay main-node only. Reboot is fixed to SIMPLE_RESET; FACTORY_RESET/WIFI_RESET are refused.
/// </summary>
internal static class SatelliteForwarding
{
    public static readonly string[] ReadKeys=["DEVICE_INFO_ALL","FIRMWARE_ALL","DEVICESTATUS_ALL","LEDRING_ALL","LED_DISPLAY_ALL"];
    public static readonly string[] WriteContainers=["LEDRING","LED_DISPLAY"];
    // The backhaul speed-test result is forwarded like a read but polled on demand, so it is not
    // one of the always-read page keys above.
    public const string SpeedTestKey="SPEEDTESTBH_ALL";
    static readonly string[] ForwardReadKeys=ReadKeys.Append(SpeedTestKey).ToArray();
    public const string RebootMode="SIMPLE_RESET";

    public static bool ValidAddress(string? address)=>address is not null && Regex.IsMatch(address,@"^\d{1,3}(?:\.\d{1,3}){3}$") &&
        IPAddress.TryParse(address,out var ip) && ip.ToString()==address && CredentialStore.IsPrivate(address);

    public static string ReadPath(string key,string address)
    {
        if(!ReadKeys.Contains(key))throw new RouterException("This information is not available for satellites.");
        if(!ValidAddress(address))throw new RouterException("A private satellite IPv4 address is required.");
        return "/getData?key="+key+"&ip="+address;
    }
    public static string SpeedTestReadPath(string address)
    {
        if(!ValidAddress(address))throw new RouterException("A private satellite IPv4 address is required.");
        return "/getData?key="+SpeedTestKey+"&ip="+address;
    }
    public static bool IsReadPath(string path)
    {
        var match=Regex.Match(path,@"^/getData\?key=([A-Z_]+)&ip=([0-9.]{7,15})$");
        return match.Success && ForwardReadKeys.Contains(match.Groups[1].Value) && ValidAddress(match.Groups[2].Value);
    }
    // ---- Backhaul (node) speed test: iperf3 server on the main node, client on the satellite ----
    static JsonObject SpeedTestBody(string address,JsonObject test)=>
        new(){["REQUEST"]=new JsonObject{["OPERTYPE"]="MODIFY",["HNEIPADDRESS"]=address,["SPEEDTESTBH"]=test}};
    /// <summary>reverse=true measures download to the node (server sends); false measures upload from it.</summary>
    public static string BackhaulSpeedTestStart(string address,string serverIp,bool reverse)
    {
        if(!ValidAddress(address))throw new RouterException("A private satellite IPv4 address is required.");
        if(!ValidAddress(serverIp))throw new RouterException("The main router needs a private LAN address to host the test.");
        var body=SpeedTestBody(address,new JsonObject{["ENABLE"]="1",["IPADDRESS"]=serverIp,["REVERSE"]=reverse?"1":"0",["DIAGSTATE"]="Requested"}).ToJsonString();
        Settings.ValidateEnvelope(body);return body;
    }
    public static string BackhaulSpeedTestStop(string address)
    {
        if(!ValidAddress(address))throw new RouterException("A private satellite IPv4 address is required.");
        var body=SpeedTestBody(address,new JsonObject{["ENABLE"]="0"}).ToJsonString();
        Settings.ValidateEnvelope(body);return body;
    }
    /// <summary>Adds the satellite address to an already-validated main-node settings request.</summary>
    public static string Forward(string body,string address)
    {
        if(!ValidAddress(address))throw new RouterException("A private satellite IPv4 address is required.");
        var request=(JsonNode.Parse(body) as JsonObject)?["REQUEST"] as JsonObject??throw new RouterException("Unsupported settings payload.");
        var entry=request.FirstOrDefault(kv=>kv.Key!="OPERTYPE");
        if(!WriteContainers.Contains(entry.Key))throw new RouterException("This setting cannot be changed on a satellite.");
        var forwarded=new JsonObject{["OPERTYPE"]=request["OPERTYPE"]?.DeepClone(),["HNEIPADDRESS"]=address,[entry.Key]=entry.Value?.DeepClone()};
        var result=new JsonObject{["REQUEST"]=forwarded}.ToJsonString();
        Settings.ValidateEnvelope(result);
        return result;
    }
    public static string Reboot(string address)
    {
        if(!ValidAddress(address))throw new RouterException("A private satellite IPv4 address is required.");
        var body=new JsonObject{["REQUEST"]=new JsonObject{["OPERTYPE"]="MODIFY",["HNEIPADDRESS"]=address,
            ["DEVICERESET"]=new JsonObject{["RESETMODE"]=RebootMode,["DORESET"]="true"}}}.ToJsonString();
        Settings.ValidateEnvelope(body);
        return body;
    }
    /// <summary>Called by <see cref="Settings.ValidateEnvelope"/> for any request carrying HNEIPADDRESS.</summary>
    internal static void ValidateEnvelope(JsonObject request)
    {
        if(request.Count!=3 || Catalog.Text(request["OPERTYPE"])!="MODIFY" || request["HNEIPADDRESS"] is not JsonValue ip ||
            !ip.TryGetValue<string>(out var address) || !ValidAddress(address))
            throw new RouterException("Unsupported satellite request.");
        var entry=request.First(kv=>kv.Key is not ("OPERTYPE" or "HNEIPADDRESS"));
        if(entry.Key=="DEVICERESET")
        {
            if(entry.Value is not JsonObject reset || reset.Count!=2 || Catalog.Text(reset["RESETMODE"])!=RebootMode || Catalog.Text(reset["DORESET"])!="true" ||
                reset["RESETMODE"] is not JsonValue || reset["DORESET"] is not JsonValue)
                throw new RouterException("Only a plain satellite restart is allowed. Factory and Wi-Fi resets are refused.");
            return;
        }
        if(entry.Key=="SPEEDTESTBH")
        {
            if(entry.Value is not JsonObject test)throw new RouterException("Unsupported satellite speed-test request.");
            var enable=Catalog.Text(test["ENABLE"]);
            if(enable=="0")
            {
                if(test.Count!=1 || test["ENABLE"] is not JsonValue)throw new RouterException("Unsupported satellite speed-test stop request.");
                return;
            }
            if(enable!="1" || test.Count!=4 || test["ENABLE"] is not JsonValue || test["IPADDRESS"] is not JsonValue ||
                test["REVERSE"] is not JsonValue || test["DIAGSTATE"] is not JsonValue ||
                !ValidAddress(Catalog.Text(test["IPADDRESS"])) || Catalog.Text(test["REVERSE"]) is not ("0" or "1") || Catalog.Text(test["DIAGSTATE"])!="Requested")
                throw new RouterException("Unsupported satellite speed-test request.");
            return;
        }
        if(!WriteContainers.Contains(entry.Key))throw new RouterException("This setting cannot be changed on a satellite.");
        // The remaining body must also pass the normal per-container field allowlist.
        Settings.ValidateEnvelope(new JsonObject{["REQUEST"]=new JsonObject{["OPERTYPE"]="MODIFY",[entry.Key]=entry.Value?.DeepClone()}}.ToJsonString());
    }
}

/// <summary>Measured iperf3 backhaul throughput for one node. Null rates mean the test did not complete.</summary>
internal sealed record BackhaulSpeedTest(string Serial,double? DownMbps,double? UpMbps,string State)
{
    static string One(double? m)=>m is null?"not measured":m.Value>=1000?(m.Value/1000).ToString("0.##")+" Gbps":m.Value.ToString("0")+" Mbps";
    public string Summary=>"Measured backhaul throughput\nDownload to node: "+One(DownMbps)+"\nUpload from node: "+One(UpMbps)
        +(DownMbps is null && UpMbps is null?"\n"+State:"");
    /// <summary>Pulls bits/second out of the iperf3 RESULT object. reverse=true → the node is the receiver.</summary>
    public static double? ParseMbps(JsonNode? result,bool reverse)
    {
        if(result is JsonValue raw && raw.TryGetValue<string>(out var text))
        {try{result=JsonNode.Parse(text);}catch(JsonException){return null;}}
        if(result is not JsonObject obj)return null;
        var end=obj["end"] as JsonObject;
        var primary=(end?[reverse?"sum_received":"sum_sent"] as JsonObject)?["bits_per_second"];
        var bps=ToNumber(primary) ?? ToNumber((end?["sum"] as JsonObject)?["bits_per_second"]) ?? FindBps(obj,0);
        return bps is > 0 and < 1e12 ? Math.Round(bps.Value/1_000_000,2) : null;
    }
    static double? ToNumber(JsonNode? node)=>node is JsonValue v && v.TryGetValue<double>(out var d)?d:null;
    static double? FindBps(JsonObject obj,int depth)
    {
        if(depth>6)return null;
        foreach(var kv in obj)
        {
            if(kv.Key=="bits_per_second"){var n=ToNumber(kv.Value);if(n is >0)return n;}
            if(kv.Value is JsonObject child){var n=FindBps(child,depth+1);if(n is not null)return n;}
        }
        return null;
    }
}
internal sealed record RadioInfo(string Role,string Band,string Channel,string Bandwidth,bool? Dfs,string DfsRaw,string AutoChannel)
{
    static string Or(string v)=>v.Length>0?v:"not reported";
    public string Line=>Role+(Band.Length>0?" ("+Band+")":"")+": channel "+Or(Channel)+" · width "+Or(Bandwidth)
        +(Role.Contains("5 GHz",StringComparison.Ordinal)?" · DFS "+(Dfs is null?"unknown"+(DfsRaw.Length>0?" ("+DfsRaw+")":""):Dfs.Value?"on":"off"):"");
}
/// <summary>The three W30/W31 radios. Fronthaul5 is the client 5 GHz radio the DFS toggle acts on;
/// Backhaul is the dedicated 5 GHz mesh radio that carries the satellite's link rate.</summary>
internal sealed record SatelliteRadio(string Serial,RadioInfo Backhaul,RadioInfo Band24,RadioInfo FrontHaul5)
{
    public bool? Dfs=>FrontHaul5.Dfs;
    public string Summary=>string.Join("\n",new[]{FrontHaul5,Backhaul,Band24}.Select(r=>r.Line));
}

/// <summary>
/// EXPERIMENTAL. The satellite's mesh agent (hne_cgi behind lighttpd on port 8445) is the channel the
/// main node's controller and forwarding library (libarris_hnereq) use: HTTPS POST /hne_config.htm reads
/// and PUT writes TR-181 values in an &lt;X_ARRIS_COM&gt;&lt;tr181i2&gt; document. The main node never pushes the
/// fronthaul DFS flag to satellites, so this sets the same parameter the main node's own DFS setter uses.
/// Allowlisted to identity/radio reads and one fronthaul DFS write. Not an official app path.
/// </summary>
internal static class MeshAgentProtocol
{
    public const int Port=8445;
    public const string Path="/hne_config.htm";
    // W30/W31 ("max2018") TR-181 radio indices: radio 1 is the 5 GHz backhaul, radio 2 is 2.4 GHz,
    // radio 3 is the 5 GHz fronthaul (client). DFS/channel/width differ per radio, so the index matters:
    // reading radio 2 here previously reported the 2.4 GHz radio's 40 MHz as if it were 5 GHz.
    public const int BackhaulRadio=1,Band24Radio=2,FrontHaul5Radio=3;
    public const string Serial="Device.DeviceInfo.SerialNumber";
    static string P(int radio,string leaf)=>"Device.WiFi.Radio."+radio+"."+leaf;
    public static string Dfs(int radio)=>P(radio,"X_ARRIS_COM.DFS");
    public static string Band(int radio)=>P(radio,"OperatingFrequencyBand");
    public static string Channel(int radio)=>P(radio,"Channel");
    public static string Bandwidth(int radio)=>P(radio,"OperatingChannelBandwidth");
    public static string AutoChannel(int radio)=>P(radio,"AutoChannelEnable");
    public static readonly int[] Radios=[BackhaulRadio,Band24Radio,FrontHaul5Radio];
    public static readonly string[] ReadParams=
        new[]{Serial}.Concat(Radios.SelectMany(r=>new[]{Band(r),Channel(r),Bandwidth(r),Dfs(r),AutoChannel(r)})).ToArray();
    const int MaxResponse=64*1024;

    /// <summary>Stock DFS setter values: on=2 (DFS re-entry), off=0.</summary>
    public static string DfsValue(bool enable)=>enable?"2":"0";
    public static bool? DfsEnabled(string value)=>value.Trim().ToLowerInvariant() switch{"0" or "false"=>false,"1" or "2" or "true"=>true,_=>null};

    public static string Body(IEnumerable<KeyValuePair<string,string>> values)
    {
        var sb=new StringBuilder("<?xml version=\"1.0\" encoding=\"US-ASCII\"?><X_ARRIS_COM><tr181i2>");
        foreach(var (name,value) in values)
        {
            if(!Regex.IsMatch(name,@"^Device(?:\.[A-Za-z0-9_]+)+$"))throw new RouterException("Invalid mesh parameter name.");
            if(value.Any(c=>c>127 || char.IsControl(c)))throw new RouterException("Invalid mesh parameter value.");
            sb.Append('<').Append(name).Append('>').Append(SecurityElementEscape(value)).Append("</").Append(name).Append('>');
        }
        return sb.Append("</tr181i2></X_ARRIS_COM>").ToString();
    }
    static string SecurityElementEscape(string v)=>v.Replace("&","&amp;").Replace("<","&lt;").Replace(">","&gt;").Replace("\"","&quot;").Replace("'","&apos;");
    public static string ReadBody(IEnumerable<string> names)
    {
        var list=names.ToArray();
        if(list.Length==0 || list.Any(n=>!ReadParams.Contains(n)))throw new RouterException("Mesh read is outside the satellite allowlist.");
        return Body(list.Select(n=>new KeyValuePair<string,string>(n,"")));
    }
    // DFS is written only to the 5 GHz fronthaul radio, matching the main node's WIFI_FH_DFS setter.
    public static string DfsBody(bool enable)=>Body([new(Dfs(FrontHaul5Radio),DfsValue(enable))]);

    public static Dictionary<string,string> Parse(byte[] body,IReadOnlyCollection<string> expected)
    {
        if(body.Length>MaxResponse)throw new RouterException("Satellite response exceeded the limit.");
        var settings=new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,IgnoreComments=true,IgnoreWhitespace=true,MaxCharactersInDocument=MaxResponse};
        var result=new Dictionary<string,string>(StringComparer.Ordinal);
        try
        {
            using var reader=XmlReader.Create(new MemoryStream(body),settings);
            reader.MoveToContent();
            if(reader.Name!="X_ARRIS_COM")throw new RouterException("Satellite returned an unexpected response.");
            if(!reader.ReadToDescendant("tr181i2"))throw new RouterException("Satellite returned no parameter list.");
            if(reader.IsEmptyElement)return result;
            reader.Read();
            while(reader.NodeType==XmlNodeType.Element)
            {
                var name=reader.Name;
                if(!expected.Contains(name) || result.ContainsKey(name))throw new RouterException("Satellite returned an unexpected parameter.");
                result[name]=reader.ReadElementContentAsString().Trim();
            }
        }
        catch(XmlException){throw new RouterException("Satellite returned malformed XML.");}
        return result;
    }
}

internal interface IMeshAgentWire : IDisposable
{
    /// <summary>POST reads, PUT writes. Returns the raw XML response body.</summary>
    Task<byte[]> SendAsync(HttpMethod method,string body,CancellationToken token);
}

internal sealed class MeshAgentWire : IMeshAgentWire
{
    readonly HttpClient client;readonly Uri uri;readonly object gate=new();string? observedPin;
    public MeshAgentWire(SatelliteTarget target)
    {
        if(!SatelliteForwarding.ValidAddress(target.Address))throw new RouterException("A private satellite IPv4 address is required.");
#if ANDROID
        AndroidNetwork.UseLocal();
#endif
        uri=new Uri($"https://{target.Address}:{MeshAgentProtocol.Port}{MeshAgentProtocol.Path}");
        var handler=new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false,UseProxy=false};
        // The agent's certificate is issued for the controller's private CA, which the phone does not have.
        // Lock the first key seen for this wire's lifetime; identity is proven by the serial read over it.
        handler.ServerCertificateCustomValidationCallback=(_,cert,_,_)=>
        {
            if(cert is null)return false;
            var pin=CertificatePin.Compute(cert);
            lock(gate){observedPin??=pin;return observedPin==pin;}
        };
        client=new HttpClient(handler){Timeout=TimeSpan.FromSeconds(15)};
    }
    public async Task<byte[]> SendAsync(HttpMethod method,string body,CancellationToken token)
    {
        if(method!=HttpMethod.Post && method!=HttpMethod.Put)throw new RouterException("Unsupported mesh request.");
        using var request=new HttpRequestMessage(method,uri){Content=new StringContent(body,Encoding.ASCII,"text/xml")};
        using var reply=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token);
        if(reply.StatusCode!=HttpStatusCode.OK)throw new RouterException($"Satellite mesh agent returned HTTP {(int)reply.StatusCode}.","HTTP"+(int)reply.StatusCode);
        await using var input=await reply.Content.ReadAsStreamAsync(token);
        using var memory=new MemoryStream();var buffer=new byte[8192];int count;
        while((count=await input.ReadAsync(buffer,token))>0){if(memory.Length+count>64*1024)throw new RouterException("Satellite response exceeded the limit.");await memory.WriteAsync(buffer.AsMemory(0,count),token);}
        return memory.ToArray();
    }
    public void Dispose()=>client.Dispose();
}

internal static class MeshAgent
{
    public static async Task<SatelliteRadio> ReadRadioAsync(IMeshAgentWire wire,SatelliteTarget target,CancellationToken token)
    {
        var values=MeshAgentProtocol.Parse(await wire.SendAsync(HttpMethod.Post,MeshAgentProtocol.ReadBody(MeshAgentProtocol.ReadParams),token),MeshAgentProtocol.ReadParams);
        var serial=values.GetValueOrDefault(MeshAgentProtocol.Serial,"");
        if(serial!=target.Serial)throw new RouterException(serial.Length==0
            ? "The satellite mesh agent did not report its serial. Nothing was changed."
            : "The device at "+target.Address+" reports a different serial than the mesh map. Nothing was changed.");
        RadioInfo Read(int radio,string role)
        {
            var dfs=values.GetValueOrDefault(MeshAgentProtocol.Dfs(radio),"");
            return new(role,values.GetValueOrDefault(MeshAgentProtocol.Band(radio),""),
                values.GetValueOrDefault(MeshAgentProtocol.Channel(radio),""),values.GetValueOrDefault(MeshAgentProtocol.Bandwidth(radio),""),
                MeshAgentProtocol.DfsEnabled(dfs),dfs,values.GetValueOrDefault(MeshAgentProtocol.AutoChannel(radio),""));
        }
        return new(serial,Read(MeshAgentProtocol.BackhaulRadio,"5 GHz backhaul"),Read(MeshAgentProtocol.Band24Radio,"2.4 GHz"),Read(MeshAgentProtocol.FrontHaul5Radio,"5 GHz fronthaul"));
    }
    /// <summary>Identity check, one PUT (never retried), then read-back over the same pinned connection.</summary>
    public static async Task<string> SetDfsAsync(IMeshAgentWire wire,SatelliteTarget target,bool enable,CancellationToken token)
    {
        var before=await ReadRadioAsync(wire,target,token);
        if(before.Dfs==enable)return "The satellite already reports DFS "+(enable?"on":"off")+". Nothing was sent. "+before.Summary;
        try{await wire.SendAsync(HttpMethod.Put,MeshAgentProtocol.DfsBody(enable),token);}
        catch(RouterException ex) when(ex.Code.StartsWith("HTTP",StringComparison.Ordinal))
        {throw new RouterException("The satellite refused the DFS change ("+ex.Message+"). Its mesh agent may only accept the main router. Nothing else was tried.",ex.Code);}
        catch(Exception ex) when(ex is HttpRequestException or TaskCanceledException)
        {throw new RouterException("The DFS request was sent, but its result is unknown. Read the satellite again before another attempt; it was not retried.");}
        try
        {
            var after=await ReadRadioAsync(wire,target,token);
            return after.Dfs==enable
                ? "Satellite DFS "+(enable?"on":"off")+" verified by reading it back. The radio may take a moment to pick a new channel. "+after.Summary
                : "The satellite accepted the request, but still reports "+after.Summary+". It was not retried.";
        }
        catch(Exception ex) when(ex is RouterException or HttpRequestException or TaskCanceledException)
        {return "The satellite accepted the DFS request, but read-back failed. Read it again before another attempt.";}
    }
}
