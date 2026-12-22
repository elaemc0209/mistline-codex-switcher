using System.Text;
namespace Mistline;

internal sealed class Bridge : IDisposable {
    readonly Process process;
    readonly CancellationToken cancel;
    int id;
    static readonly string Cli=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","OpenAI","Codex","bin","codex.exe");
    static async Task Verify(string file) {
        var info=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe")){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true
        };
        info.ArgumentList.Add("-NoProfile");
        info.ArgumentList.Add("-NonInteractive");
        info.ArgumentList.Add("-Command");
        info.ArgumentList.Add("$s=Get-AuthenticodeSignature -LiteralPath $env:MISTLINE_CLI; if($s.Status -eq 'Valid' -and $s.SignerCertificate.GetNameInfo('SimpleName',$false) -eq 'OpenAI OpCo, LLC'){exit 0};exit 1");
        info.Environment["MISTLINE_CLI"]=file;
        // PowerShell 7 module paths break Windows PowerShell's built-in signing module.
        info.Environment["PSModulePath"]=Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\Modules");
        using var test=Process.Start(info)!;
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        try {await test.WaitForExitAsync(timeout.Token);}
        catch {try{test.Kill();}catch{} throw new Notice("验证 CLI 签名超时");}
        if(test.ExitCode!=0) throw new Notice("官方 CLI 签名未通过验证");
    }
    Bridge(string file,string home,CancellationToken token,ProxySettings proxy) {
        cancel=token;
        var info=new ProcessStartInfo(file) {
            WorkingDirectory=home,UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
            RedirectStandardOutput=true,RedirectStandardError=true,StandardInputEncoding=new UTF8Encoding(false),
            StandardOutputEncoding=Encoding.UTF8
        };
        foreach(var arg in new[]{"app-server","-c","cli_auth_credentials_store=\"file\""}) info.ArgumentList.Add(arg);
        foreach(var key in info.Environment.Keys.ToArray())
            if(key.StartsWith("OPENAI_",StringComparison.OrdinalIgnoreCase)||key.StartsWith("CODEX_",StringComparison.OrdinalIgnoreCase))
                info.Environment.Remove(key);
        info.Environment["CODEX_HOME"]=home;
        proxy.Apply(info);
        process=Process.Start(info)!;
        process.BeginErrorReadLine();
    }
    public static async Task<Bridge> Open(string home,CancellationToken token,ProxySettings proxy) {
        if(!File.Exists(Cli)) throw new Notice("找不到官方 Codex CLI，请更新 Windows 桌面版并安装官方命令行工具。");
        using var locked=File.Open(Cli,FileMode.Open,FileAccess.Read,FileShare.Read);
        await Verify(Cli);
        token.ThrowIfCancellationRequested();
        var session=new Bridge(Cli,home,token,proxy);
        try {
            var hello=await session.Call("initialize",new{clientInfo=new{name="mistline",title=Program.Product,version=typeof(Bridge).Assembly.GetName().Version!.ToString(3)}});
            if(!string.Equals(Path.GetFullPath(hello.GetProperty("codexHome").GetString()!),Path.GetFullPath(home),StringComparison.OrdinalIgnoreCase))
                throw new Notice("CLI 使用了其他登录目录，已中止。");
            await session.Send(new{method="initialized"});
            return session;
        } catch {session.Dispose();throw;}
    }
    async Task Send(object value) {
        await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(value).AsMemory(),cancel);
        await process.StandardInput.FlushAsync(cancel);
    }
    async Task<JsonElement> Receive() {
        var line=await process.StandardOutput.ReadLineAsync(cancel);
        if(line==null) throw new Notice("Codex CLI 已关闭");
        return JsonSerializer.Deserialize<JsonElement>(line);
    }
    public async Task<JsonElement> Call(string method,object? args=null) {
        id++;
        if(args==null) await Send(new{id,method});
        else await Send(new{id,method,@params=args});
        while(true) {
            var msg=await Receive();
            if(!msg.TryGetProperty("id",out var n)||n.ValueKind!=JsonValueKind.Number||n.GetInt32()!=id) continue;
            if(msg.TryGetProperty("error",out var error)) throw new Notice(Failure(method,error));
            return msg.GetProperty("result");
        }
    }
    internal static string Failure(string method,JsonElement error) {
        // Never display CLI response bodies, URLs or tokens.
        string message=error.ValueKind==JsonValueKind.Object && error.TryGetProperty("message",out var m)
            && m.ValueKind==JsonValueKind.String ? m.GetString()!.ToLowerInvariant() : "";
        bool Has(params string[] terms)=>terms.Any(message.Contains);
        if(Has("407 proxy","proxy authentication"))return "代理需要认证";
        if(Has("401 unauthorized","status 401","status: 401","invalid_grant","refresh_token_reused","refresh token has","please log in again","not logged in"))return "需重新登录";
        if(Has("403 forbidden","status 403","status: 403"))return "访问受限 (403)";
        if(Has("429 too many","status 429","status: 429"))return "请求过频 (429)";
        if(Has("timed out","timeout"))return "网络超时";
        if(Has("proxy","error sending request","connection refused","connect error","dns error"))return "请检查网络或代理";
        return method=="account/rateLimits/read"?"额度暂不可用":"官方服务未完成请求";
    }
    internal static bool Allowed(string link) =>
        Uri.TryCreate(link,UriKind.Absolute,out var uri) && uri.Scheme=="https" &&
        uri.IsDefaultPort && uri.UserInfo.Length==0 && uri.Host=="auth.openai.com";

    public async Task Login(Action<string> show) {
        var result=await Call("account/login/start",new{type="chatgpt"});
        var link=result.GetProperty("authUrl").GetString()!;
        if(!Allowed(link)) throw new Notice("登录地址未通过安全检查");
        show(link);
        while(true) {
            var msg=await Receive();
            if(!msg.TryGetProperty("method",out var m)||m.GetString()!="account/login/completed") continue;
            var done=msg.GetProperty("params");
            if(done.GetProperty("loginId").GetString()!=result.GetProperty("loginId").GetString()) continue;
            if(!done.GetProperty("success").GetBoolean()) throw new Notice("未完成授权");
            return;
        }
    }
    public async Task<string> Check(LocalId user) {
        var result=await Call("account/read",new{refreshToken=false});
        var account=result.GetProperty("account");
        if(account.ValueKind!=JsonValueKind.Object||account.GetProperty("type").GetString()!="chatgpt"||
           !string.Equals(account.GetProperty("email").GetString(),user.Mail,StringComparison.OrdinalIgnoreCase))
            throw new Notice("需重新登录");
        return account.TryGetProperty("planType",out var plan) ? plan.GetString()??"" : "";
    }
    public void Dispose() {
        try {process.StandardInput.Close();}catch{}
        try {if(!process.HasExited)process.Kill(true);process.WaitForExit(2000);}catch{}
        process.Dispose();
    }
}

internal sealed class Scratch : IDisposable {
    public readonly string Home;
    public string FileName=>Path.Combine(Home,"auth.json");
    public Scratch() {
        Home=Path.Combine(Desktop.Root,"sessions",Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Home);
    }
    public void Dispose() {
        if(File.Exists(FileName)) File.Delete(FileName);
        try {Directory.Delete(Home,true);} catch(IOException) {}
    }
    public static void Clean() {
        string root=Path.Combine(Desktop.Root,"sessions");
        if(!Directory.Exists(root))return;
        if((File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0) throw new Notice("会话目录为链接");
        foreach(var path in Directory.GetDirectories(root)) {
            if(!Guid.TryParseExact(Path.GetFileName(path),"N",out _) || (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)continue;
            File.Delete(Path.Combine(path,"auth.json"));
        }
    }
}
