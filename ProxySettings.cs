using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;

namespace Mistline;

// In manual mode the first saved endpoint is the active one.
internal sealed record ProxySettings(bool Manual,string[] Endpoints) {
    public static readonly ProxySettings Automatic=new(false,[]);
    public string? Selected=>Manual?Endpoints[0]:null;

    public static string Normalize(string input) {
        var value=input.Trim();
        if(Regex.IsMatch(value,@"^[0-9]{1,5}$"))value="127.0.0.1:"+value;
        if(!value.Contains("://"))value="http://"+value;
        if(value.Length>320 || !Regex.IsMatch(value,@"^https?://(?:[a-zA-Z0-9._-]+|\[[0-9a-fA-F:.]+\]):[0-9]{1,5}/?$",RegexOptions.IgnoreCase) ||
           !Uri.TryCreate(value,UriKind.Absolute,out var uri) || uri.Port<1 ||
           uri.HostNameType is not (UriHostNameType.IPv4 or UriHostNameType.IPv6 or UriHostNameType.Dns))
            throw new Notice("请输入 1–65535 的端口或 HTTP 代理地址，不含账号、密码和路径。");
        return $"{uri.Scheme}://{uri.Host}:{uri.Port}";
    }

    public static ProxySettings Create(bool manual,string value,IEnumerable<string> history) {
        var addresses=manual?history.Prepend(Normalize(value)):history;
        return new(manual,addresses.Select(Normalize).Distinct().Take(10).ToArray());
    }
    public static ProxySettings Load(string root) {
        var path=Path.Combine(root,"proxy.json");
        if(!File.Exists(path))return Automatic;
        var config=JsonSerializer.Deserialize<ProxySettings>(File.ReadAllBytes(path));
        if(config?.Endpoints==null || config.Endpoints.Any(string.IsNullOrWhiteSpace) ||
           (config.Manual && config.Endpoints.Length==0))throw new InvalidDataException();
        return Create(config.Manual,config.Selected??"",config.Endpoints);
    }
    public void Save(string root) {
        Directory.CreateDirectory(root);
        var path=Path.Combine(root,"proxy.json");
        var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            File.WriteAllBytes(tmp,JsonSerializer.SerializeToUtf8Bytes(new {Manual,Endpoints}));
            File.Move(tmp,path,true);
        } finally {if(File.Exists(tmp))File.Delete(tmp);}
    }
    public void Apply(ProcessStartInfo info) {
        if(Selected is not string address)return; // Keep the CLI's own automatic discovery intact.
        foreach(var key in new[]{"HTTP_PROXY","HTTPS_PROXY","ALL_PROXY","NO_PROXY"}) {
            // ProcessStartInfo on Windows uses a case-insensitive dictionary.
            info.Environment.Remove(key);
            info.Environment[key]=key=="NO_PROXY"?"localhost,127.0.0.1,::1":address;
        }
    }
    public static async Task<string> Test(string address,CancellationToken token) {
        using var http=new HttpClient(new HttpClientHandler {
            Proxy=new WebProxy(Normalize(address)),UseCookies=false,AllowAutoRedirect=false
        });
        using var request=new HttpRequestMessage(HttpMethod.Head,"https://chatgpt.com/");
        try {
            using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token);
            return $"已连通 ChatGPT（HTTP {(int)response.StatusCode}），未验证账号额度。";
        } catch(HttpRequestException e) {
            return e.HttpRequestError switch {
                HttpRequestError.SecureConnectionError=>"TLS 握手失败，请检查代理节点、网络和证书。",
                HttpRequestError.ProxyTunnelError=>"代理未能建立 HTTPS 隧道，请检查端口类型和代理规则。",
                HttpRequestError.NameResolutionError=>"无法解析代理主机名，请检查地址。",
                HttpRequestError.ConnectionError=>"无法建立连接，请检查代理是否运行及端口是否正确。",
                _=>"连接失败，请检查代理地址、端口和网络。"
            };
        }
    }
}
