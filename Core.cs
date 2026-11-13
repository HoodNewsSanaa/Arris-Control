using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ArrisControl;

internal record Page(string Id, string Name, string Description, string[] Keys);
internal record FieldRow(string Field, string Value, string Source);
internal record ReadResult(string Key, int? Http, string Status, DateTimeOffset Time, bool Readable);
internal sealed record Snapshot(Page Page, Dictionary<string, JsonObject> Data, List<ReadResult> Reads,
    List<FieldRow> Rows, DateTimeOffset Time);
internal record CredentialRecord(string Path, string Serial, string Mac, string Address, DateTimeOffset Created=default)
{
    public override string ToString() => $"{Address} · {Serial}";
}
// CertificatePin lives only inside the encrypted payload, so editing the plaintext
// record metadata (for example RouterAddress) cannot redirect a login elsewhere.
internal record RouterCredential(string UserName, string Password, string? CertificatePin=null)
{
    public override string ToString()=>"Router credential (values withheld)";
}
internal class RouterException(string message, string code = "") : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// SHA-256 pin of the router's TLS public key (SubjectPublicKeyInfo, base64).
/// The certificate CN is the router MAC. Any LAN client can read it from the real router
/// and copy it into a self-signed certificate, so the CN alone does not identify the unit.
/// </summary>
internal static class CertificatePin
{
    public static string Compute(X509Certificate2 certificate)=>
        Convert.ToBase64String(SHA256.HashData(certificate.PublicKey.ExportSubjectPublicKeyInfo()));
    public static bool IsValid(string? pin)=>pin is not null && Regex.IsMatch(pin,"^[A-Za-z0-9+/]{43}=$");
    internal static string? ForReconnect(string? saved, string? observed)
    {
        if(saved is not null && !IsValid(saved) || observed is not null && !IsValid(observed))
            throw new RouterException("Invalid router certificate pin. No login was sent.");
        if(saved is not null && observed is not null && saved!=observed)
            throw new RouterException("The saved certificate key changed during this session. Select and verify the router again. No login was sent.");
        // A legacy record may remain unpinned if its upgrade could not be saved.
        // Never forget the key already verified by this live client on reconnect.
        return saved??observed;
    }
    /// <summary>MAC CN and validity dates; when a pin is known, also an exact public-key match.</summary>
    public static bool Accepts(X509Certificate2 certificate,string mac,string? pin,DateTime now)
    {
        if(!RouterDiscovery.CertificateMatches(certificate,mac,now))return false;
        if(pin is null)return true;
        if(!IsValid(pin))return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Compute(certificate)),Encoding.ASCII.GetBytes(pin));
    }
    /// <summary>Short, human-comparable form for display.</summary>
    public static string Fingerprint(string pin)
    {
        var hex=Convert.ToHexString(Convert.FromBase64String(pin));
        return string.Join(":",Enumerable.Range(0,8).Select(i=>hex.Substring(i*2,2)));
    }
}

internal static class Catalog
{
    public static readonly Page[] Pages = [
        new("overview","Overview","Router status, firmware, Internet connection, and DNS.",["DEVICEOPERMODE_ALL","DEVICESTATUS_ALL","FIRMWARE_ALL","NETWORKDNS_ALL"]),
        new("mesh","Mesh and devices","Topology, connected devices, radio channels, and backhaul information.",["NETWORKMAP_ALL","HOSTS_ALL","LINKSPEEDBH_ALL","WIFI_BH_ALL","SPEEDTESTBH_ALL","WIFI_TRIBAND_ALL","HNC_CLIENT_STEERING_ALL","AUTO_WOBA_SAT_STATUS_ALL"]),
        new("wifi","Wi-Fi","Main and guest Wi-Fi settings. Saving Wi-Fi changes may disconnect this PC.",["WIFI_24G_ALL","WIFI_5G_ALL","WIFI_GUEST_24G_ALL","WIFI_GUEST_5G_ALL","WIFI_FH_BANDSTEERING_ALL","WIFI_FH_DFS_ALL","WIFI_FAST_LANE_ALL","WIFISETTINGSFEATURE_ALL"]),
        new("internet","Internet and DNS","DNS servers, WAN information, and IPv6 routing.",["NETWORKDNS_ALL","NETWORKIP_ALL","DEVICEOPERMODE_ALL","WANSTATICIPV4_ALL","WANDYNAMICIPV6_ALL","WANLAG_ALL","WANSETTINGSFEATURE_ALL"]),
        new("lan","LAN and DHCP","DHCP addressing, leases, subnets, and UPnP.",["IPV4DHCPRANGE_ALL","IPV6DHCPRANGE_ALL","IPV4SUBNET_ALL","NETWORKMISC_ALL","LANSETTINGSFEATURE_ALL"]),
        new("ports","Reservations and ports","Address reservations and port forwarding rules.",["STATICIP_ALL","PORTFORWARDING_ALL","NETWORKMISC_ALL"]),
        new("priority","Device priority","Priority settings and advertised QoS capabilities.",["DEVICEPRIORITY_ALL","DEVICEPRIORITYFEATURE_ALL","QoS_ALL","QoSFEATURE_ALL"]),
        new("parental","Parental controls","Parental control state, profiles, and device groups.",["PARENTAL_CONTROL_ALL","PC_PROFILE_ALL","PARENT_GROUP_DEVICES_ALL","PARENT_BLOCK_DEVICES_ALL","PC_URLS_BLOCKED_ALL","PARENT_URL_FILTER_ALL","PARENT_KEYWORD_FILTER_ALL","PARENTALCONTROLFEATURE_ALL"]),
        new("device","Device and firmware","Router details, installed firmware, and status light. Firmware downloads are paused.",["DEVICE_INFO_ALL","FIRMWARE_ALL","DEVICESTATUS_ALL","LED_DISPLAY_ALL","LEDRING_ALL","TIME_ALL","DEVICESETTINGSFEATURE_ALL"]),
        new("tools","Tools and tests","Run a speed test from the router and renew its Internet connection.",["SPEEDTESTWAN_ALL","WANSPEEDTESTFEATURE_ALL","WANSETTINGSFEATURE_ALL"]),
        new("capabilities","Capabilities","Feature information returned by this firmware.",["CAPABILITIES_ALL","FEATURECAPABILITIES_ALL","DEVICESETTINGSFEATURE_ALL","WIFISETTINGSFEATURE_ALL","LANSETTINGSFEATURE_ALL","WANSETTINGSFEATURE_ALL","PARENTALCONTROLFEATURE_ALL","CLOUDSETTINGSFEATURE_ALL"]),
        Diagnostics.Page
    ];
    public static readonly HashSet<string> ReadKeys = Pages.SelectMany(p => p.Keys).Concat(Diagnostics.AccessKeys).ToHashSet(StringComparer.Ordinal);
    public static readonly Regex Secret = new("password|passwd|passphrase|psk|secret|token|credential|authorization|private.?key|sso.?key|wpa.*key|wep.*key|(^|_)pin($|_)|(^|_)key($|_)",RegexOptions.IgnoreCase);
    public static string Text(JsonNode? value) => value is JsonValue v && v.TryGetValue<string>(out var s) ? s : value?.ToJsonString() ?? "";
    public static List<FieldRow> Flatten(JsonNode node, string source)
    {
        var rows = new List<FieldRow>();
        void Visit(JsonNode? n, string path, string leaf, int depth)
        {
            if (depth > 24 || rows.Count >= 5000) return;
            if (Secret.IsMatch(leaf)) {rows.Add(new(path,"[hidden]",source));return;}
            if (n is JsonObject o)
            {
                foreach (var kv in o) if (!(path == "" && kv.Key == "STATUS"))
                    Visit(kv.Value,path.Length == 0 ? kv.Key : path+"."+kv.Key,kv.Key,depth+1);
                if (o.Count == 0) rows.Add(new(path,"(empty object)",source));
            }
            else if (n is JsonArray a)
            {
                for (var i=0;i<a.Count && rows.Count<5000;i++) Visit(a[i],$"{path}[{i}]",leaf,depth+1);
                if (a.Count==0) rows.Add(new(path,"(empty list)",source));
            }
            else
            {
                var text = n is null ? "(null)" : Text(n);
                if (Regex.IsMatch(text,"\"(?:password|token|secret|passphrase|psk)\"\\s*:",RegexOptions.IgnoreCase)) text="[hidden]";
                rows.Add(new(path,text.Length>2000 ? text[..2000]+" [shortened]" : text,source));
            }
        }
        Visit(node,"","",0);if(rows.Count>=5000)rows.Add(new("[Display limit]","Additional fields were not rendered after 5,000 entries.",source));return rows;
    }
}

internal static class CredentialStore
{
    public static readonly string UserDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ArrisControl","Credentials");
    public static bool IsPrivate(string address)
    {
        if (!IPAddress.TryParse(address,out var ip) || ip.AddressFamily!=AddressFamily.InterNetwork) return false;
        var b=ip.GetAddressBytes();return b[0]==10 || (b[0]==192 && b[1]==168) || (b[0]==172 && b[1]>=16 && b[1]<=31);
    }
    public static CredentialRecord Inspect(string path)
    {
        if (new FileInfo(path).Length>131072) throw new RouterException("The credential record is too large.");
        var r=JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new RouterException("Invalid credential record.");
        var serial=Catalog.Text(r["TargetSerial"]);var mac=Catalog.Text(r["ExpectedMac"]);var address=Catalog.Text(r["RouterAddress"]);
        if (Catalog.Text(r["Format"])!="ARRIS-LocalCredential" || Catalog.Text(r["Version"])!="1" ||
            !Regex.IsMatch(serial,"^[A-Z0-9]{12,24}$") || !Regex.IsMatch(mac,"^[A-F0-9]{12}$") || !IsPrivate(address))
            throw new RouterException("Unsupported credential format or router address.");
        var created=DateTimeOffset.TryParse(Catalog.Text(r["CreatedAtUTC"]),out var timestamp)?timestamp:new DateTimeOffset(File.GetLastWriteTimeUtc(path));
        return new(path,serial,mac,address,created);
    }
    public static List<CredentialRecord> Find(bool history=false)
    {
        var dirs=new HashSet<string>(StringComparer.OrdinalIgnoreCase){UserDirectory};
        var dir=new DirectoryInfo(AppContext.BaseDirectory);
        for(var i=0;i<8 && dir is not null;i++,dir=dir.Parent) dirs.Add(Path.Combine(dir.FullName,".local-credentials"));
        var list=new List<CredentialRecord>();
        foreach(var d in dirs.Where(Directory.Exists)) foreach(var p in Directory.EnumerateFiles(d,"*.json"))
            try{list.Add(Inspect(p));}catch(Exception ex) when(ex is IOException or JsonException or RouterException){}
        var sorted=list.OrderByDescending(r=>r.Created).ThenBy(r=>r.Path.StartsWith(UserDirectory,StringComparison.OrdinalIgnoreCase)?0:1).ToList();
        return history?sorted:sorted.DistinctBy(r=>(r.Serial,r.Mac)).ToList();
    }
    public static RouterCredential Load(CredentialRecord r,bool preserve=true)
    {
        var verified=Inspect(r.Path);
        if(verified.Serial!=r.Serial || verified.Mac!=r.Mac || verified.Address!=r.Address) throw new RouterException("Credential metadata changed. Select the router again.");
        var root=JsonNode.Parse(File.ReadAllText(r.Path))!;
        var cipher=Convert.FromBase64String(Catalog.Text(root["Ciphertext"]));
        var entropy=Encoding.UTF8.GetBytes($"ArrisLocalCredential.v1|{r.Serial}|{r.Mac}");byte[]? plain=null;
        try
        {
            plain=CredentialProtection.Unprotect(cipher,entropy);
            using var doc=JsonDocument.Parse(plain);
            var user=doc.RootElement.GetProperty("UserName").GetString();var pass=doc.RootElement.GetProperty("Password").GetString();
            if(string.IsNullOrEmpty(user)||string.IsNullOrEmpty(pass)) throw new RouterException("Empty local credential.");
            string? pin=null;
            if(doc.RootElement.TryGetProperty("CertificatePin",out var pinned) && pinned.ValueKind!=JsonValueKind.Null)
            {
                pin=pinned.ValueKind==JsonValueKind.String?pinned.GetString():null;
                if(!CertificatePin.IsValid(pin))throw new RouterException("This credential contains an invalid router certificate pin. Acquire the credential again.");
            }
            if(preserve)PreserveLoaded(r);
            return new(user,pass,pin);
        }
        catch(CryptographicException){throw new RouterException("This device could not open this credential. Use the device and account that created this credential. Windows DPAPI files cannot be opened on Android.");}
        finally{CryptographicOperations.ZeroMemory(cipher);CryptographicOperations.ZeroMemory(entropy);if(plain is not null) CryptographicOperations.ZeroMemory(plain);}
    }
    public static CredentialRecord Import(string path)
    {
        var r=Inspect(path);_ = Load(r);Directory.CreateDirectory(UserDirectory);
        var target=Path.Combine(UserDirectory,$"{r.Serial}-{DateTime.UtcNow:yyyyMMddTHHmmssfffffffZ}-{Guid.NewGuid():N}.json");
        File.Copy(path,target,false);return Inspect(target);
    }
    static void PreserveLoaded(CredentialRecord record)
    {
        if(Path.GetFullPath(record.Path).StartsWith(Path.GetFullPath(UserDirectory)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))return;
        Directory.CreateDirectory(UserDirectory);
        using var input=File.OpenRead(record.Path);
        var hash=Convert.ToHexString(SHA256.HashData(input));
        var destination=Path.Combine(UserDirectory,$"loaded-{record.Serial}-{record.Mac}-{hash}.json");
        if(!File.Exists(destination))File.Copy(record.Path,destination,false);
    }
    internal static CredentialRecord SaveVerifiedAddress(CredentialRecord original,string address,string? directory=null)
    {
        if(!IsPrivate(address))throw new RouterException("A private router address is required.");
        var verified=Inspect(original.Path);
        if(verified.Serial!=original.Serial || verified.Mac!=original.Mac || verified.Address!=original.Address)throw new RouterException("Credential metadata changed during discovery.");
        var root=JsonNode.Parse(File.ReadAllText(original.Path))!.AsObject();
        root["RouterAddress"]=address;root["CreatedAtUTC"]=DateTimeOffset.UtcNow.ToString("o");root["LocalAuthenticationVerified"]=true;
        root["AddressVerification"]="Local certificate, authenticated exact serial and protected mode read";
        var folder=directory??UserDirectory;Directory.CreateDirectory(folder);
        var target=Path.Combine(folder,$"{original.Serial}-{DateTime.UtcNow:yyyyMMddTHHmmssfffffffZ}-{Guid.NewGuid():N}.json");
        var temporary=target+".tmp";
        try{File.WriteAllText(temporary,root.ToJsonString(new JsonSerializerOptions{WriteIndented=true}));File.Move(temporary,target);return Inspect(target);}
        finally{if(File.Exists(temporary))File.Delete(temporary);}
    }
    /// <summary>Saves a credential verified by local login. The certificate pin observed during
    /// that login is encrypted with the credential and required on every later connection.</summary>
    public static CredentialRecord SaveVerified(RouterCredential credential,CloudDevice device,string address,string certificatePin,string? directory=null,
        string verifiedVia="Cloud account SSO then direct local login and protected serial/mode reads")
    {
        if(!IsPrivate(address) || !Regex.IsMatch(device.Serial,"^[A-Z0-9]{12,24}$") || !Regex.IsMatch(device.Mac,"^[A-F0-9]{12}$"))throw new RouterException("Invalid target identity for credential storage.");
        if(!CertificatePin.IsValid(certificatePin))throw new RouterException("The router certificate could not be pinned. No credential was saved.");
        var plain=JsonSerializer.SerializeToUtf8Bytes(credential with{CertificatePin=certificatePin});var entropy=Encoding.UTF8.GetBytes($"ArrisLocalCredential.v1|{device.Serial}|{device.Mac}");byte[]? check=null;string? temporary=null;
        try
        {
            var cipher=CredentialProtection.Protect(plain,entropy);
            check=CredentialProtection.Unprotect(cipher,entropy);
            if(!CryptographicOperations.FixedTimeEquals(plain,check))throw new RouterException("Credential-protection verification failed. No record was saved.");
            var record=new{Format="ARRIS-LocalCredential",Version=1,TargetSerial=device.Serial,ExpectedMac=device.Mac,RouterAddress=address,
                CreatedAtUTC=DateTimeOffset.UtcNow,Protection=CredentialProtection.Description,LocalAuthenticationVerified=true,
                CredentialVerifiedVia=verifiedVia,CertificatePinned=true,CloudTokensSaved=false,Ciphertext=Convert.ToBase64String(cipher)};
            var folder=directory??UserDirectory;Directory.CreateDirectory(folder);var target=Path.Combine(folder,$"{device.Serial}-{DateTime.UtcNow:yyyyMMddTHHmmssfffffffZ}-{Guid.NewGuid():N}.json");
            temporary=target+".tmp";File.WriteAllText(temporary,JsonSerializer.Serialize(record,new JsonSerializerOptions{WriteIndented=true}));File.Move(temporary,target);temporary=null;
            return Inspect(target);
        }
        catch(CryptographicException){throw new RouterException("This device could not protect this credential for the current user. Nothing was saved; plaintext storage is not used.");}
        finally{CryptographicOperations.ZeroMemory(plain);CryptographicOperations.ZeroMemory(entropy);if(check is not null)CryptographicOperations.ZeroMemory(check);if(temporary is not null && File.Exists(temporary))File.Delete(temporary);}
    }
    /// <summary>Upgrades a credential saved before pinning existed: re-encrypts it with the pin
    /// observed during a successful login at its saved address. The original record is kept.</summary>
    internal static CredentialRecord SavePinned(CredentialRecord original,RouterCredential credential,string address,string certificatePin,string? directory=null)
    {
        var verified=Inspect(original.Path);
        if(verified.Serial!=original.Serial || verified.Mac!=original.Mac)throw new RouterException("Credential metadata changed during verification.");
        return SaveVerified(credential,new CloudDevice("",original.Serial,original.Mac),address,certificatePin,directory,
            "Earlier verified credential; certificate pinned at a local login with authenticated serial/mode reads");
    }
}

internal interface IRouterWire : IDisposable
{
    Task<JsonObject> SendAsync(string path, string? body=null, CancellationToken token=default);
}
internal sealed class LocalWire : IRouterWire
{
    readonly HttpClient client;readonly Uri origin;readonly bool woba;string? cookie;readonly object gate=new();string? observedPin;
    /// <summary>Public-key pin of the certificate this connection accepted. With no expected pin
    /// (first verification), the first certificate seen is locked in for the wire's lifetime.</summary>
    public string? ObservedPin{get{lock(gate)return observedPin;}}
    public LocalWire(CredentialRecord r,string? expectedPin=null,bool woba=false)
    {
        this.woba=woba;
        if(!CredentialStore.IsPrivate(r.Address))throw new RouterException("A private router IPv4 address is required.");
        if(expectedPin is not null && !CertificatePin.IsValid(expectedPin))throw new RouterException("Invalid router certificate pin.");
#if ANDROID
        AndroidNetwork.UseLocal();
#endif
        origin=new Uri($"https://{r.Address}:50011/");
        var handler=new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false,UseProxy=false};
        handler.ServerCertificateCustomValidationCallback=(_,cert,_,_)=>
        {
            if(cert is null || !CertificatePin.Accepts(cert,r.Mac,expectedPin,DateTime.Now))return false;
            var pin=CertificatePin.Compute(cert);
            lock(gate)
            {
                if(observedPin is null){observedPin=pin;return true;}
                return observedPin==pin;
            }
        };
        client=new HttpClient(handler){Timeout=TimeSpan.FromSeconds(15)};
    }
    public async Task<JsonObject> SendAsync(string path,string? body=null,CancellationToken token=default)
    {
        if(!Allows(path,body,woba)) throw new RouterException("Request is outside the fixed local management API.");
        if(path=="/setData") Settings.ValidateEnvelope(body!);
        if(path==WobaProtocol.Set)WobaProtocol.ValidateBody(body!);
        using var request=new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post,new Uri(origin,path));
        if(cookie is not null)request.Headers.TryAddWithoutValidation("Cookie",cookie);
        if(body is not null)request.Content=new StringContent(body,Encoding.UTF8,path is "/loginAction" or WobaProtocol.Login ? "application/x-www-form-urlencoded" : "application/json");
        using var reply=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token);
        if((path is "/loginAction" or WobaProtocol.Login) && reply.Headers.TryGetValues("Set-Cookie",out var cookies))
            foreach(var value in cookies)
            {
                var match=Regex.Match(value,@"(?:^|,\s*)MOBAPPSESSID=([^;\r\n]*)");
                if(match.Success && Regex.IsMatch(match.Groups[1].Value,@"^[A-Za-z0-9._~,+/=:\-]{1,512}$"))cookie="MOBAPPSESSID="+match.Groups[1].Value;
            }
        if(reply.StatusCode!=HttpStatusCode.OK)throw new RouterException($"Router returned HTTP {(int)reply.StatusCode}.","HTTP"+(int)reply.StatusCode);
        await using var input=await reply.Content.ReadAsStreamAsync(token);
        using var memory=new MemoryStream();var buffer=new byte[65536];int count;
        while((count=await input.ReadAsync(buffer,token))>0){if(memory.Length+count>8*1024*1024)throw new RouterException("Router response exceeded the display limit.");await memory.WriteAsync(buffer.AsMemory(0,count),token);}
        return ParseResponse(memory.ToArray(),path is "/loginAction" or WobaProtocol.Login,path is "/setData" or WobaProtocol.Set);
    }
    internal static bool Allows(string path,string? body,bool woba=false)
    {
        if(woba)return WobaProtocol.Allows(path,body);
        if(body is not null)return path is "/loginAction" or "/setData";
        return path.StartsWith("/getData?key=",StringComparison.Ordinal) && Catalog.ReadKeys.Contains(path[13..]) || SatelliteForwarding.IsReadPath(path);
    }
    internal static JsonObject ParseResponse(byte[] body,bool login=false,bool write=false)
    {
        JsonObject? response;
        try{response=JsonNode.Parse(body)?["RESPONSE"] as JsonObject;}catch(JsonException){throw new RouterException("Router returned an unexpected response.");}
        var status=Catalog.Text(response?["STATUS"]);
        if(response is null || !(status=="OK" || login && status=="Login-OK" || write && status=="SUCCESS"))throw new RouterException("Router status: "+(Regex.IsMatch(status,"^[A-Za-z][A-Za-z0-9_. -]{0,79}$")?status:"unrecognized"),status);
        return response;
    }
    public void Dispose()=>client.Dispose();
}

internal sealed partial class RouterClient : IDisposable
{
    CredentialRecord record;IRouterWire wire;bool authenticated;readonly bool testTransport;string? pin;
    public CredentialRecord Record=>record;
    public bool IsConnected=>authenticated;
    internal string? SessionPin=>pin;
    public string OnboardingStatus{get;private set;}="";
    public string BluetoothServiceStatus{get;private set;}="";
    public string RoutingMode{get;private set;}="";
    public string Model{get;private set;}="";
    public string HardwareVersion{get;private set;}="";
    public string FirmwareVersion{get;private set;}="";
    public DateTimeOffset? LoginObservedAt{get;private set;}
    public Action<string>? Progress {get;set;}
    public RouterClient(CredentialRecord r,IRouterWire? testWire=null){record=r;wire=testWire??new LocalWire(r);authenticated=testWire is not null;testTransport=testWire is not null;}
    static string EncodeAndroid(string s)
    {
        const string safe="abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_-!.~'()*";
        var sb=new StringBuilder();foreach(var b in Encoding.UTF8.GetBytes(s))if(safe.Contains((char)b))sb.Append((char)b);else sb.Append('%').Append(b.ToString("X2"));return sb.ToString();
    }
    internal static string LoginBody(string user,string password,string id,long time)
    {
        var bytes=Encoding.UTF8.GetBytes(EncodeAndroid(user)+":"+EncodeAndroid(password));
        try
        {
            var b64=Convert.ToBase64String(bytes);var wrapped=string.Join("\n",Enumerable.Range(0,(b64.Length+75)/76).Select(i=>b64.Substring(i*76,Math.Min(76,b64.Length-i*76))));
            return $"arg={wrapped}&_n=08292&_={time}&_uuid={id}&_content=json";
        }
        finally{CryptographicOperations.ZeroMemory(bytes);}
    }
    public async Task ConnectAsync(CancellationToken token=default,bool savedAddressOnly=false)
    {
        if(testTransport){authenticated=true;return;}
#if ANDROID
        try{AndroidNetwork.UseLocal();}catch{authenticated=false;throw;}
#endif
        // Reuse the pinned HTTP transport and current cookie. A section change
        // must not open a discovery TLS connection or scan the subnet first.
        // Failed reads invalidate this session; explicit refresh then locates it.
        token.ThrowIfCancellationRequested();
        if(authenticated)return;
        var previous=CredentialStore.Inspect(record.Path);
        if(previous.Serial!=record.Serial || previous.Mac!=record.Mac)throw new RouterException("Credential identity changed during discovery.");
        // The pin comes from the encrypted payload, never from editable record metadata.
        var credential=CredentialStore.Load(previous);pin=CertificatePin.ForReconnect(credential.CertificatePin,pin);
        Progress?.Invoke(pin is null?"Checking the saved router address (certificate not yet pinned)…":"Locating the selected router on local networks…");
        var address=savedAddressOnly
            ? await RouterDiscovery.MatchesAsync(record.Address,record.Mac,pin,token)?record.Address:throw new RouterException("The saved router is no longer at this address. Use Find ARRIS routers to locate it.")
            : await RouterDiscovery.ResolveAsync(record,pin,token);
        wire.Dispose();var local=new LocalWire(record with{Address=address},pin);wire=local;
        Progress?.Invoke("Verifying local router identity at "+address+"…");
        OnboardingStatus="";BluetoothServiceStatus="";LoginObservedAt=null;
        var login=await wire.SendAsync("/loginAction",LoginBody(credential.UserName,credential.Password,"abcxyz123_windows_"+Guid.NewGuid().ToString("N"),DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()),token);
        OnboardingStatus=Catalog.Text(login["OBASTATUS"]);BluetoothServiceStatus=Catalog.Text(login["BLESTATUS"]);LoginObservedAt=DateTimeOffset.Now;
        await VerifyIdentityAsync(token);_ = await ReadAsync("DEVICEOPERMODE_ALL",token);authenticated=true;
        record=record with{Address=address};
        try
        {
            if(pin is null)
            {
                var observed=local.ObservedPin;
                if(CertificatePin.IsValid(observed))
                {
                    pin=observed; // keep this session pinned even if saving the upgraded record fails
                    record=CredentialStore.SavePinned(previous,credential,address,observed!);
                    Progress?.Invoke("Router certificate pinned ("+CertificatePin.Fingerprint(observed!)+"). Future connections require this exact certificate.");
                }
            }
            else if(address!=previous.Address)record=CredentialStore.SaveVerifiedAddress(previous,address);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or RouterException)
        {Progress?.Invoke("Connected at "+address+"; the updated profile could not be saved.");}
    }
    internal async Task VerifyIdentityAsync(CancellationToken token=default)
    {
        var info=await ReadAsync("DEVICE_INFO_ALL",token);
        if(Catalog.Text(info["DEVICE_INFO"]?["SERIAL_KEY"])!=record.Serial)throw new RouterException("The returned router serial does not match the selected credential. No setting was changed.");
        Model=Catalog.Text(info["DEVICE_INFO"]?["MODEL_NAME"]);
        HardwareVersion=Catalog.Text(info["DEVICE_INFO"]?["HARDWARE_VERSION"]);
        FirmwareVersion=Catalog.Text(info["DEVICE_INFO"]?["SOFTWARE_VERSION"]);
    }
    public async Task ReconnectAsync(CancellationToken token=default)
    {authenticated=false;await ConnectAsync(token);}
    internal async Task<JsonObject> ReadAsync(string key,CancellationToken token=default)
    {
        if(!Catalog.ReadKeys.Contains(key))throw new RouterException("Unknown read query.");
        var value=await wire.SendAsync("/getData?key="+key,null,token);
        if(key=="DEVICEOPERMODE_ALL")RoutingMode=Catalog.Text(value["DEVICEOPERMODE"]?["MODE"]);
        return value;
    }
    public async Task<Snapshot> ReadPageAsync(Page page,CancellationToken token=default)
    {
        await ConnectAsync(token);
        var data=new Dictionary<string,JsonObject>();var reads=new List<ReadResult>();var rows=new List<FieldRow>();
        var relogged=false;var stop=false;
        foreach(var key in page.Keys)
        {
            Progress?.Invoke($"Reading {page.Name}: {reads.Count+1}/{page.Keys.Length} · {key}…");
            // Reads are safe to repeat: on the first expired session, log in again once and retry this key.
            for(var attempt=0;attempt<2 && !stop;attempt++)
            {
                try{var value=await ReadAsync(key,token);data[key]=value;reads.Add(new(key,200,"OK",DateTimeOffset.Now,true));rows.AddRange(Catalog.Flatten(value,key));break;}
                catch(RouterException ex) when(ex.Code=="SessionTimeout" && !relogged)
                {
                    relogged=true;authenticated=false;Progress?.Invoke("The router session expired; logging in again…");
                    try{await ConnectAsync(token);}
                    catch(Exception login) when(login is RouterException or HttpRequestException or TaskCanceledException && !token.IsCancellationRequested)
                    {reads.Add(new(key,null,"SessionTimeout",DateTimeOffset.Now,false));stop=true;}
                }
                catch(RouterException ex){reads.Add(new(key,null,ex.Code.Length>0?ex.Code:ex.Message,DateTimeOffset.Now,false));if(ex.Code=="SessionTimeout"){authenticated=false;stop=true;}break;}
                catch(HttpRequestException ex){authenticated=false;stop=true;reads.Add(new(key,null,RouterDiscovery.ConnectionFailure(ex,record.Address),DateTimeOffset.Now,false));break;}
                catch(TaskCanceledException) when(!token.IsCancellationRequested){authenticated=false;stop=true;reads.Add(new(key,null,"Timed out; remaining queries stopped",DateTimeOffset.Now,false));break;}
            }
            if(stop)break;
        }
        return new(page,data,reads,rows,DateTimeOffset.Now);
    }
    public async Task<PendingChange> PrepareAsync(SettingSection section,Dictionary<string,string> edits,string operation="MODIFY",CancellationToken token=default)
    {
        await ConnectAsync(token);await VerifyIdentityAsync(token);
        var fresh=await ReadAsync(section.Definition.Key,token);
        var current=Settings.Locate(fresh,section.Container,section.Index,section.Identity);
        if(operation!="ADD" && !Settings.SameValues(current,section.Baseline))throw new RouterException("These settings changed since the page was loaded. Refresh before saving.");
        return Settings.Prepare(section.Definition,section.Container,current,edits,operation,section.Index,section.Identity);
    }
    public async Task<string> ApplyAsync(PendingChange plan,CancellationToken token=default)
    {
        Settings.ValidateEnvelope(plan.Body);await ConnectAsync(token);await VerifyIdentityAsync(token);
        var fresh=await ReadAsync(plan.Definition.Key,token);
        if(plan.Operation!="ADD" && !Settings.SameValues(Settings.Locate(fresh,plan.Container,plan.Index,plan.Identity),plan.Before))
            throw new RouterException("Settings changed after the preview. Refresh and review them again; no update was sent.");
        // Exactly one modifying request. A lost reply must never cause an automatic retry.
        try{await wire.SendAsync("/setData",plan.Body,token);}
        catch(Exception ex) when(ex is HttpRequestException or TaskCanceledException)
        {throw new RouterException("The save request was sent, but its result is unknown. Reconnect if necessary and refresh; do not assume it failed.");}
        try
        {
            var after=await ReadAsync(plan.Definition.Key,token);
            var actual=Settings.Locate(after,plan.Container,plan.Index,plan.Identity);
            if(plan.Operation=="DELETE")
            {
                if(actual is null)return "Rule removed and verified by reading the router.";
                return "Router accepted the request, but removal was not verified. Refresh before another change.";
            }
            if(plan.Operation=="ADD")actual=Settings.FindMatch(after,plan.Container,plan.Expected);
            var verification=Settings.VerifyValues(actual,plan.Expected);
            return verification ? "Saved and verified by reading the router." : "Router accepted the request, but not all changed fields were verified. Refresh before another change.";
        }
        catch(Exception ex) when(ex is RouterException or HttpRequestException or TaskCanceledException)
        {return "Router accepted the save, but read-back failed. Reconnect if necessary and refresh. No save was retried.";}
    }
    /// <summary>Sends one allowlisted action (renew WAN, start speed test) after re-verifying the router. Never retried.</summary>
    public async Task RunActionAsync(string container,Dictionary<string,string> values,CancellationToken token=default)
    {
        var body=Settings.Action(container,values);
        await ConnectAsync(token);await VerifyIdentityAsync(token);
        try{await wire.SendAsync("/setData",body,token);}
        catch(Exception ex) when(ex is HttpRequestException or TaskCanceledException)
        {throw new RouterException("The request was sent, but its result is unknown. Refresh before trying again; it was not retried.");}
    }

    // ---- Satellites, through the main node's forwarding (see SatelliteForwarding) ----
    internal async Task<JsonObject> ReadSatelliteAsync(SatelliteTarget target,string key,CancellationToken token=default)
    {
        var value=await wire.SendAsync(SatelliteForwarding.ReadPath(key,target.Address),null,token);
        var echo=Catalog.Text(value["HNEIPADDRESS"]);
        if(echo.Length>0 && echo!=target.Address)throw new RouterException("The main router answered for a different satellite address.");
        return value;
    }
    /// <summary>Main router identity, then the serial the satellite itself reports through the main router.</summary>
    public async Task VerifySatelliteAsync(SatelliteTarget target,CancellationToken token=default)
    {
        await ConnectAsync(token);await VerifyIdentityAsync(token);
        var serial=Catalog.Text((await ReadSatelliteAsync(target,"DEVICE_INFO_ALL",token))["DEVICE_INFO"]?["SERIAL_KEY"]);
        if(serial!=target.Serial)throw new RouterException(serial.Length==0
            ? "The satellite at "+target.Address+" did not report its serial through the main router. Nothing was changed."
            : "The satellite at "+target.Address+" reports a different serial than the mesh map. Refresh the mesh. Nothing was changed.");
    }
    public async Task<Snapshot> ReadSatellitePageAsync(SatelliteTarget target,CancellationToken token=default)
    {
        await ConnectAsync(token);
        var page=new Page("satellite","Satellite · "+target.Name,"Information and the few settings a satellite controls. Network-wide settings stay on the main router.",SatelliteForwarding.ReadKeys);
        var data=new Dictionary<string,JsonObject>();var reads=new List<ReadResult>();var rows=new List<FieldRow>();
        foreach(var key in page.Keys)
        {
            Progress?.Invoke($"Reading {target.Name}: {reads.Count+1}/{page.Keys.Length} · {key}…");
            try{var value=await ReadSatelliteAsync(target,key,token);data[key]=value;reads.Add(new(key,200,"OK",DateTimeOffset.Now,true));rows.AddRange(Catalog.Flatten(value,key));}
            catch(RouterException ex){reads.Add(new(key,null,ex.Code.Length>0?ex.Code:ex.Message,DateTimeOffset.Now,false));if(ex.Code=="SessionTimeout"){authenticated=false;break;}}
            catch(HttpRequestException ex){authenticated=false;reads.Add(new(key,null,RouterDiscovery.ConnectionFailure(ex,record.Address),DateTimeOffset.Now,false));break;}
            catch(TaskCanceledException) when(!token.IsCancellationRequested){authenticated=false;reads.Add(new(key,null,"Timed out; remaining queries stopped",DateTimeOffset.Now,false));break;}
        }
        var serial=Catalog.Text(data.GetValueOrDefault("DEVICE_INFO_ALL")?["DEVICE_INFO"]?["SERIAL_KEY"]);
        if(serial.Length>0 && serial!=target.Serial)throw new RouterException("The satellite at "+target.Address+" reports a different serial than the mesh map. Refresh the mesh.");
        return new(page,data,reads,rows,DateTimeOffset.Now);
    }
    public async Task<PendingChange> PrepareSatelliteAsync(SatelliteTarget target,SettingSection section,Dictionary<string,string> edits,CancellationToken token=default)
    {
        await VerifySatelliteAsync(target,token);
        var current=Settings.Locate(await ReadSatelliteAsync(target,section.Definition.Key,token),section.Container,section.Index,section.Identity);
        if(!Settings.SameValues(current,section.Baseline))throw new RouterException("These satellite settings changed since the page was loaded. Refresh before saving.");
        var plan=Settings.Prepare(section.Definition,section.Container,current,edits,"MODIFY",section.Index,section.Identity);
        return plan with{Body=SatelliteForwarding.Forward(plan.Body,target.Address),Preview=target.Name+" ("+target.Serial+")\n"+plan.Preview};
    }
    public async Task<string> ApplySatelliteAsync(SatelliteTarget target,PendingChange plan,CancellationToken token=default)
    {
        Settings.ValidateEnvelope(plan.Body);
        if(Catalog.Text((JsonNode.Parse(plan.Body) as JsonObject)?["REQUEST"]?["HNEIPADDRESS"])!=target.Address)throw new RouterException("This change was prepared for a different satellite.");
        await VerifySatelliteAsync(target,token);
        if(!Settings.SameValues(Settings.Locate(await ReadSatelliteAsync(target,plan.Definition.Key,token),plan.Container,plan.Index,plan.Identity),plan.Before))
            throw new RouterException("Satellite settings changed after the preview. Refresh and review them again; no update was sent.");
        try{await wire.SendAsync("/setData",plan.Body,token);}
        catch(Exception ex) when(ex is HttpRequestException or TaskCanceledException)
        {throw new RouterException("The save request was sent, but its result is unknown. Refresh the satellite; do not assume it failed.");}
        try
        {
            var actual=Settings.Locate(await ReadSatelliteAsync(target,plan.Definition.Key,token),plan.Container,plan.Index,plan.Identity);
            return Settings.VerifyValues(actual,plan.Expected) ? "Saved on the satellite and verified by reading it back." : "The main router accepted the request, but the satellite's values were not verified. Refresh before another change.";
        }
        catch(Exception ex) when(ex is RouterException or HttpRequestException or TaskCanceledException)
        {return "The main router accepted the save, but satellite read-back failed. Refresh. No save was retried.";}
    }
    /// <summary>Plain restart only (SIMPLE_RESET). Sent once after identity checks; never retried.</summary>
    public async Task RebootSatelliteAsync(SatelliteTarget target,CancellationToken token=default)
    {
        await VerifySatelliteAsync(target,token);
        try{await wire.SendAsync("/setData",SatelliteForwarding.Reboot(target.Address),token);}
        catch(Exception ex) when(ex is HttpRequestException or TaskCanceledException)
        {throw new RouterException("The restart request was sent, but its result is unknown. Wait a few minutes and refresh the mesh; it was not retried.");}
    }
    /// <summary>EXPERIMENTAL: satellite DFS through its mesh agent, after a forwarded identity check.</summary>
    public async Task<string> SetSatelliteDfsAsync(SatelliteTarget target,bool enable,IMeshAgentWire? testAgent=null,CancellationToken token=default)
    {
        await VerifySatelliteAsync(target,token);
        using var agent=testAgent??new MeshAgentWire(target);
        return await MeshAgent.SetDfsAsync(agent,target,enable,token);
    }
    public async Task<SatelliteRadio> ReadSatelliteRadioAsync(SatelliteTarget target,IMeshAgentWire? testAgent=null,CancellationToken token=default)
    {
        using var agent=testAgent??new MeshAgentWire(target);
        return await MeshAgent.ReadRadioAsync(agent,target,token);
    }
    /// <summary>
    /// EXPERIMENTAL: measures the satellite's backhaul throughput with the firmware's iperf3 test.
    /// Starts an iperf3 server on the main node and a client on the satellite (one forwarded write per
    /// direction), polls the forwarded SPEEDTESTBH result until it completes or times out, and always
    /// stops the server afterwards. Each direction is a single run that is never retried.
    /// </summary>
    public async Task<BackhaulSpeedTest> RunBackhaulSpeedTestAsync(SatelliteTarget target,IProgress<string>? progress=null,
        Func<int,CancellationToken,Task>? delay=null,CancellationToken token=default)
    {
        delay??=Task.Delay;
        await VerifySatelliteAsync(target,token);
        if(!SatelliteForwarding.ValidAddress(record.Address))throw new RouterException("The main router's LAN address is unavailable to host the test.");
        double? down=null,up=null;var state="No result was returned.";
        try
        {
            foreach(var (reverse,label) in new[]{(true,"download"),(false,"upload")})
            {
                token.ThrowIfCancellationRequested();
                progress?.Report("Starting the "+label+" test on "+target.Name+"…");
                try{await wire.SendAsync("/setData",SatelliteForwarding.BackhaulSpeedTestStart(target.Address,record.Address,reverse),token);}
                catch(Exception ex) when(ex is HttpRequestException or TaskCanceledException && !token.IsCancellationRequested)
                {throw new RouterException("The speed-test request was sent, but its result is unknown. It was not retried.");}
                JsonNode? result=null;
                for(var attempt=0;attempt<20 && result is null;attempt++)
                {
                    await delay(2000,token);
                    JsonObject reading;
                    try{reading=await ReadSpeedTestAsync(target,token);}
                    catch(RouterException) when(!token.IsCancellationRequested){continue;}
                    var status=Catalog.Text(reading["SPEEDTESTBH"]?["DIAGSTATE"]);
                    progress?.Report("Backhaul "+label+" test… "+(status.Length>0?status:"running"));
                    if(status is "Complete" or "Completed"){result=reading["SPEEDTESTBH"]?["RESULT"];state="Completed.";}
                    else if(status.StartsWith("Error",StringComparison.OrdinalIgnoreCase) || status is "None"){state="The router reported: "+status;break;}
                }
                if(result is null && state=="No result was returned.")state="The "+label+" test did not finish in time.";
                var mbps=BackhaulSpeedTest.ParseMbps(result,reverse);
                if(reverse)down=mbps;else up=mbps;
            }
        }
        finally
        {
            // Always turn the iperf3 server back off, even on cancellation.
            try{await wire.SendAsync("/setData",SatelliteForwarding.BackhaulSpeedTestStop(target.Address),CancellationToken.None);}
            catch(Exception ex) when(ex is RouterException or HttpRequestException or TaskCanceledException){}
        }
        return new(target.Serial,down,up,state);
    }
    internal async Task<JsonObject> ReadSpeedTestAsync(SatelliteTarget target,CancellationToken token=default)
    {
        var value=await wire.SendAsync(SatelliteForwarding.SpeedTestReadPath(target.Address),null,token);
        var echo=Catalog.Text(value["HNEIPADDRESS"]);
        if(echo.Length>0 && echo!=target.Address)throw new RouterException("The main router answered for a different satellite address.");
        return value;
    }
    public void Dispose()=>wire.Dispose();
}

/// <summary>
/// Read-only feature check. Queries a fixed list of endpoints, then reports which ones answered
/// and the field names they returned, with anything identifying replaced. Never writes.
/// Credential, onboarding and cloud-configuration endpoints are deliberately excluded.
/// </summary>
internal static class Diagnostics
{
    public static readonly string[] Keys=[
        "DEVICE_INFO_ALL","FIRMWARE_ALL","DEVICEOPERMODE_ALL","DEVICESTATUS_ALL","CAPABILITIES_ALL","FEATURECAPABILITIES_ALL",
        "WIFISETTINGSFEATURE_ALL","WANSETTINGSFEATURE_ALL","LANSETTINGSFEATURE_ALL","DEVICESETTINGSFEATURE_ALL","PARENTALCONTROLFEATURE_ALL",
        "QoSFEATURE_ALL","DEVICEPRIORITYFEATURE_ALL","WANSPEEDTESTFEATURE_ALL","WIFISPEEDTESTFEATURE_ALL","SUBSCRIPTIONSFEATURE_ALL",
        "WIFI_24G_ALL","WIFI_5G_ALL","WIFI_GUEST_24G_ALL","WIFI_GUEST_5G_ALL","WIFI_FH_BANDSTEERING_ALL","WIFI_FH_DFS_ALL",
        "WIFI_FAST_LANE_ALL","WIFI_TRIBAND_ALL","HNC_CLIENT_STEERING_ALL","WIFI_BH_ALL","LINKSPEEDBH_ALL","SPEEDTESTBH_ALL",
        "NETWORKMAP_ALL","PLACEMENT_ALL","WPS","NETWORKDNS_ALL","NETWORKIP_ALL","NETWORKMISC_ALL","DNSPROXY_ALL",
        "WANSTATICIPV4_ALL","WANDYNAMICIPV6_ALL","WANSTATICIPV6_ALL","WANLAG_ALL","SPEEDTESTWAN_ALL",
        "IPV4DHCPRANGE_ALL","IPV6DHCPRANGE_ALL","IPV4SUBNET_ALL","IPV6SUBNET_ALL","STATICIP_ALL","PORTFORWARDING_ALL",
        "DEVICEPRIORITY_ALL","QoS_ALL","PARENTAL_CONTROL_ALL","PC_PROFILE_ALL","PC_URLS_BLOCKED_ALL","PARENT_URL_FILTER_ALL",
        "PARENT_KEYWORD_FILTER_ALL","TRUSTED_DEVICE_ALL","LED_DISPLAY_ALL","LEDRING_ALL","TIME_ALL","UPDATE_ALL"];
    public static readonly Page Page=new("diagnostics","Diagnostics",
        "Read-only check of which router features this firmware supports. Nothing is changed. Values that could identify you are replaced.",Keys);
    // Separate, user-selected report for software-access investigation. These
    // GET groups are observed in the official app; no setter is exposed here.
    public static readonly string[] AccessKeys=[
        "DEVICE_INFO_ALL","FIRMWARE_ALL","DEVICEOPERMODE_ALL","DEVICESTATUS_ALL","DEVICESETTINGSFEATURE_ALL",
        "LOGINCFG_ALL","REMOTE_CONFIG_ALL","VENDOR_INFO_ALL","CLOUDSETTINGSFEATURE_ALL",
        "GET_CAPABILITIES_ALL","METRICS_ALL","LASTACCESSTIME_ALL"];
    public static readonly Page AccessPage=new("accessdiagnostics","Software access diagnostics",
        "Read-only login, web-management and remote-access configuration. Passwords and identifying values are replaced in the report.",AccessKeys);
    const int MaxLinesPerKey=60;
    static readonly Regex Personal=new("SSID|NAME|ALIAS|HOST|URL|DESCRIPTION|SERIAL|FRIENDLY|TEXT|LABEL|EMAIL|USER|ADDRESS|MAC|BSSID|KEYWORD|ACCOUNT|ID$|IPV4|IPV6|GATEWAY|DNS",RegexOptions.IgnoreCase);
    static readonly Regex Ipv4=new(@"^\d{1,3}(?:\.\d{1,3}){3}$");
    static readonly Regex Mac=new("^(?:[0-9A-Fa-f]{2}[:-]?){5}[0-9A-Fa-f]{2}$");

    /// <summary>Describes one value without revealing anything identifying.</summary>
    internal static string Value(string field,string value)
    {
        if(Catalog.Secret.IsMatch(field))return "[hidden]";
        if(value.Length==0)return "(empty)";
        if(value.Split(',').All(v=>Ipv4.IsMatch(v.Trim())))return value.Contains(',')?"<ipv4 list>":"<ipv4>";
        if(value.Contains(':') && value.Split(',').All(v=>IPAddress.TryParse(v.Trim(),out var ip) && ip.AddressFamily==AddressFamily.InterNetworkV6))
            return value.Contains(',')?"<ipv6 list>":"<ipv6>";
        if(Mac.IsMatch(value))return "<mac>";
        if(Regex.IsMatch(field,"MODEL|VERSION",RegexOptions.IgnoreCase) && Regex.IsMatch(value,"^[A-Za-z0-9_.+ -]{1,40}$"))return value;
        if(Personal.IsMatch(field))return $"<text, {value.Length} chars>";
        if(Regex.IsMatch(value,"^[A-Za-z0-9_.+-]{1,20}$"))return value;
        return $"<text, {value.Length} chars>";
    }
    /// <summary>Field paths of a response with described values; lists show their length and first two items.</summary>
    internal static List<string> Describe(JsonNode node)
    {
        var lines=new List<string>();
        void Visit(JsonNode? n,string path,string leaf,int depth)
        {
            if(lines.Count>=MaxLinesPerKey || depth>12)return;
            // A secret may be an object/array instead of a scalar. Suppress its
            // entire subtree before inspecting descendants such as 'value'.
            if(Catalog.Secret.IsMatch(leaf)){lines.Add(path+" = [hidden]");return;}
            if((n is JsonObject or JsonArray) && Personal.IsMatch(leaf))
            {lines.Add(path+" = [identifying value withheld]");return;}
            if(n is JsonObject o)
            {
                foreach(var kv in o)if(!(path.Length==0 && kv.Key=="STATUS"))Visit(kv.Value,path.Length==0?kv.Key:path+"."+kv.Key,kv.Key,depth+1);
                if(o.Count==0)lines.Add(path+" = {}");
            }
            else if(n is JsonArray a)
            {
                lines.Add($"{path} = list of {a.Count}");
                for(var i=0;i<Math.Min(a.Count,2);i++)Visit(a[i],$"{path}[{i}]",leaf,depth+1);
            }
            else lines.Add(path+" = "+Value(leaf,n is null?"null":Catalog.Text(n)));
        }
        Visit(node,"","",0);
        if(lines.Count>=MaxLinesPerKey)lines.Add("… more fields not shown");
        return lines;
    }
    public static string Report(Snapshot snapshot,string platform,string version)
    {
        string Pick(string key,string leafPattern)
        {
            if(!snapshot.Data.TryGetValue(key,out var data))return "unknown";
            var row=Catalog.Flatten(data,key).FirstOrDefault(r=>Regex.IsMatch(r.Field.Split('.').Last(),leafPattern,RegexOptions.IgnoreCase) && r.Value!="[hidden]");
            return row is null ? "unknown" : Value(row.Field.Split('.').Last(),row.Value);
        }
        var sb=new StringBuilder();
        var title=snapshot.Page.Id==AccessPage.Id?"software access diagnostics":"diagnostics";
        sb.AppendLine($"Arris Control {title} · {platform} {version} · {snapshot.Time:yyyy-MM-dd HH:mm}");
        sb.AppendLine($"Router model {Pick("DEVICE_INFO_ALL","MODEL")} · firmware {Pick("FIRMWARE_ALL","VERSION")} · mode {Pick("DEVICEOPERMODE_ALL","^MODE$")}");
        sb.AppendLine($"{snapshot.Reads.Count(r=>r.Readable)}/{snapshot.Reads.Count} endpoints answered · read-only, nothing was changed");
        foreach(var read in snapshot.Reads)
        {
            sb.AppendLine();
            sb.AppendLine(read.Readable ? $"[OK] {read.Key}" : $"[--] {read.Key}  ({read.Status})");
            if(read.Readable && snapshot.Data.TryGetValue(read.Key,out var data))foreach(var line in Describe(data))sb.AppendLine("     "+line);
        }
        return sb.ToString();
    }
}
