global using System;
global using System.IO;
global using System.Linq;
global using System.Collections.Generic;
global using System.Threading;
global using System.Threading.Tasks;
global using System.Text.Json;
global using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json.Serialization;

namespace Mistline;

internal sealed class Notice(string message) : Exception(message);

internal record WindowLimit(int Left, long Until)
{
    public bool Valid => Until > DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    public string Countdown {
        get {
            var d = DateTimeOffset.FromUnixTimeSeconds(Until) - DateTimeOffset.UtcNow;
            return d.TotalSeconds <= 0 ? "待更新" : d.TotalDays >= 1 ? $"{d.Days} 天 {d.Hours} 时" :
                   d.TotalHours >= 1 ? $"{d.Hours} 时 {d.Minutes} 分" : $"{Math.Ceiling(d.TotalMinutes)} 分";
        }
    }
}

internal record Limits(WindowLimit? Short, WindowLimit? Week, DateTimeOffset At)
{
    public bool Fresh => DateTimeOffset.UtcNow - At <= TimeSpan.FromMinutes(30);
    public int Rank(int column) {
        int a = Fresh && Short?.Valid == true ? Short.Left : -1;
        int b = Fresh && Week?.Valid == true ? Week.Left : -1;
        return column == 1 ? a : column == 2 ? b : Math.Min(a,b);
    }

    public static Limits Parse(JsonElement data) {
        var source = data.TryGetProperty("rateLimitsByLimitId", out var all) &&
                     all.ValueKind == JsonValueKind.Object && all.TryGetProperty("codex",out var standard)
            ? standard : data.GetProperty("rateLimits");
        if(source.TryGetProperty("limitId",out var id) && id.ValueKind == JsonValueKind.String && id.GetString()!="codex")
            throw new Notice("没有 Codex 额度数据");
        WindowLimit? a=null,b=null;
        foreach(var label in new[]{"primary","secondary"}) {
            if(!source.TryGetProperty(label,out var item) || item.ValueKind!=JsonValueKind.Object ||
               !item.TryGetProperty("windowDurationMins",out var w) || w.ValueKind!=JsonValueKind.Number ||
               !item.TryGetProperty("resetsAt",out var t) || t.ValueKind!=JsonValueKind.Number ||
               !item.TryGetProperty("usedPercent",out var u) || u.ValueKind!=JsonValueKind.Number) continue;
            var until=t.GetInt64();
            if(until<0 || until>253402300799) continue;
            var value=new WindowLimit(100-Math.Clamp(u.GetInt32(),0,100),until);
            if(w.GetInt32()==300) a=value;
            if(w.GetInt32()==10080) b=value;
        }
        if(a==null && b==null) throw new Notice("未返回标准额度窗口");
        return new(a,b,DateTimeOffset.UtcNow);
    }
}

// Local identity hints only. Authorization and online account verification belong to Codex.
internal record LocalId(string Key,string Mail,string Workspace) {
    static JsonDocument Claims(JsonElement tokens) {
        string payload=tokens.GetProperty("id_token").GetString()!.Split('.')[1].Replace('-','+').Replace('_','/');
        return JsonDocument.Parse(Convert.FromBase64String(payload.PadRight((payload.Length+3)/4*4,'=')));
    }
    // A display claim can change independently of the identity and workspace.
    public static string ReadName(byte[] login) {
        if(login.Length==0)return "";
        try {
            using var auth=JsonDocument.Parse(login);
            using var claims=Claims(auth.RootElement.GetProperty("tokens"));
            if(!claims.RootElement.TryGetProperty("name",out var property) ||
               property.ValueKind!=JsonValueKind.String)return "";
            var raw=property.GetString();
            if(string.IsNullOrWhiteSpace(raw) || raw.Length>128)return "";
            var name=Regex.Replace(raw,@"[\u061c\u200b\u200e\u200f\u202a-\u202e\u2066-\u2069\ufeff]","");
            return Regex.Replace(name,@"[\s\p{Cc}]+"," ").Trim();
        } catch(Exception e) when(e is JsonException or FormatException or InvalidOperationException
              or KeyNotFoundException or IndexOutOfRangeException or NullReferenceException) {
            return "";
        }
    }
    public static LocalId From(byte[] data) {
        try {
            using var auth=JsonDocument.Parse(data);
            var root=auth.RootElement;
            if(root.TryGetProperty("auth_mode",out var mode) && mode.GetString()!="chatgpt") throw new FormatException();
            var tokens=root.GetProperty("tokens");
            var workspace=tokens.GetProperty("account_id").GetString();
            using var claims=Claims(tokens);
            var sub=claims.RootElement.GetProperty("sub").GetString();
            var mail=claims.RootElement.GetProperty("email").GetString();
            if(string.IsNullOrWhiteSpace(workspace)||string.IsNullOrWhiteSpace(sub)||string.IsNullOrWhiteSpace(mail) ||
               mail.Any(char.IsControl) || mail.Length>320 || string.IsNullOrWhiteSpace(tokens.GetProperty("access_token").GetString()))
                throw new FormatException();
            var key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new[]{sub,workspace}))));
            return new(key,mail,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(workspace)))[..6]);
        } catch { throw new Notice("仅支持官方 ChatGPT 文件登录。请核对登录状态和存储方式。"); }
    }
}

internal sealed class Profile {
    public required LocalId User {get;set;}
    byte[] login=[];
    public required byte[] Login {
        get=>login;
        set { login=value; AccountName=LocalId.ReadName(value); }
    }
    [JsonIgnore] public string AccountName {get;internal set;}="";
    public string Label {get;set;}="";
    public string Plan {get;set;}="";
    public Limits? Usage {get;set;}
    [JsonIgnore] public string Problem {get;set;}="";
    [JsonIgnore] public string Title => Label.Length>0 ? Label : AccountName.Length>0 ? AccountName : User.Mail.Split('@')[0];
    [JsonIgnore] public string Caption => Label.Length>0 && AccountName.Length>0 && Label!=AccountName
        ? $"{Label}  ·  {AccountName}" : Title;
    public bool Matches(string query) => (User.Mail+" "+Label+" "+AccountName+" "+User.Workspace).Contains(query.Trim(),StringComparison.OrdinalIgnoreCase);
    public static IEnumerable<Profile> Select(IEnumerable<Profile> items,string search,int column,bool ascending,string? current) {
        int Score(Profile p)=> p.Problem.Length>0 ? -1 : p.Usage?.Rank(column)??-1;
        return items.Where(p=>p.Matches(search)).OrderByDescending(p=>p.User.Key==current)
            .ThenBy(p=>Score(p)<0).ThenBy(p=>ascending ? Score(p) : -Score(p)).ThenBy(p=>p.Title);
    }
}

internal sealed class Cabinet(string folder) {
    string PathName => Path.Combine(folder,"accounts.dpapi");
    public List<Profile> Items {get; private set;} = new();
    public void Load() {
        if(!File.Exists(PathName)) return;
        var clear=ProtectedData.Unprotect(File.ReadAllBytes(PathName),null,DataProtectionScope.CurrentUser);
        try {
            Items=JsonSerializer.Deserialize<List<Profile>>(clear) ?? throw new InvalidDataException();
            foreach(var p in Items) if(LocalId.From(p.Login).Key!=p.User.Key) throw new InvalidDataException();
        } finally { CryptographicOperations.ZeroMemory(clear); }
    }
    public void Save() {
        Directory.CreateDirectory(folder);
        var clear=JsonSerializer.SerializeToUtf8Bytes(Items);
        try { Write(PathName,ProtectedData.Protect(clear,null,DataProtectionScope.CurrentUser)); }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }
    public Profile Put(byte[] bytes) {
        var id=LocalId.From(bytes);
        var p=Items.SingleOrDefault(x=>x.User.Key==id.Key);
        if(p==null) {p=new Profile{User=id,Login=bytes}; Items.Add(p);}
        p.User=id; p.Login=bytes;
        return p;
    }

    static void Write(string file,byte[] bytes,byte[]? expected=null) {
        var tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            using(var output=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                output.Write(bytes); output.Flush(true);
            }
            if(expected!=null && !File.ReadAllBytes(file).SequenceEqual(expected))
                throw new Notice("当前登录刚刚变化，已停止切换。请重新确认。");
            if(File.Exists(file)) File.Replace(tmp,file,null);
            else File.Move(tmp,file);
        } finally { if(File.Exists(tmp)) File.Delete(tmp); }
    }

    public void Activate(Profile target,string file,byte[] expected,Func<bool> occupied,Action? verify=null) {
        if(occupied()) throw new Notice("请先退出 Codex 桌面端、CLI 和旧切换器，再重新确认。");
        if(!Items.Contains(target)||LocalId.From(target.Login)!=target.User) throw new Notice("目标登录与账号不匹配");
        var old=LocalId.From(expected);
        if(old.Key==target.User.Key) throw new Notice("已经在使用这个账号");
        if(!File.ReadAllBytes(file).SequenceEqual(expected)) throw new Notice("登录已变化，请重新确认。");
        Put(expected);
        Save(); // Recovery copy must be durable before touching the active login.
        if(occupied()) throw new Notice("检测到客户端启动，已取消。");
        Write(file,target.Login,expected);
        try {
            verify?.Invoke();
            if(!File.ReadAllBytes(file).SequenceEqual(target.Login)) throw new IOException();
        } catch {
            if(!occupied() && File.ReadAllBytes(file).SequenceEqual(target.Login)) {
                Write(file,expected,target.Login);
                throw new Notice("写入校验失败，原登录已恢复。");
            }
            throw new Notice("检测到外部修改，未覆盖新文件。原登录已保存在本地账号库。");
        }
    }
}

internal static class Desktop {
    public static string Home => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex");
    public static string Active => Path.Combine(Home,"auth.json");
    public static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Mistline");
    public static byte[] Current() {
        if(!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CODEX_HOME")) &&
           !Path.GetFullPath(Environment.GetEnvironmentVariable("CODEX_HOME")!).Equals(Home,StringComparison.OrdinalIgnoreCase))
            throw new Notice("当前使用自定义 CODEX_HOME，已停用默认目录操作。");
        var config=Path.Combine(Home,"config.toml");
        if(File.Exists(config) && File.ReadLines(config).Any(l=>l.Contains("cli_auth_credentials_store") &&
           !l.TrimStart().StartsWith('#') && !Regex.IsMatch(l,"^\\s*cli_auth_credentials_store\\s*=\\s*['\"]file['\"]\\s*(#.*)?$")))
            throw new Notice("只支持 file 存储模式，未操作系统凭据库。");
        if(!File.Exists(Active)) throw new Notice("请先在 Codex 桌面端登录，再关联当前账号。");
        if((File.GetAttributes(Active)&FileAttributes.ReparsePoint)!=0 || (File.GetAttributes(Home)&FileAttributes.ReparsePoint)!=0)
            throw new Notice("登录目录或文件为链接，已停止。");
        return File.ReadAllBytes(Active);
    }
    public static bool Busy() {
        foreach(var name in new[]{"codex","CodexSwitch","ChatGPT"}) {
            foreach(var proc in Process.GetProcessesByName(name)) using(proc) {
                if(name!="ChatGPT") return true;
                try {if(proc.MainModule?.FileName.Contains("OpenAI.Codex_",StringComparison.OrdinalIgnoreCase)!=false) return true;}
                catch {return true;}
            }
        }
        return false;
    }
}
