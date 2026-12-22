using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;

namespace Mistline;

internal sealed record TokenStats(long Lifetime,SortedDictionary<DateOnly,long> Daily,DateTimeOffset At) {
    internal static TokenStats Parse(JsonElement root) {
        if(!root.TryGetProperty("stats",out var stats)||stats.ValueKind!=JsonValueKind.Object)
            throw new Notice("该账号未返回统计");
        var lifetime=TokenUsage.Count(stats,"lifetime_tokens");
        var days=new SortedDictionary<DateOnly,long>();
        if(stats.TryGetProperty("daily_usage_buckets",out var list)&&list.ValueKind!=JsonValueKind.Null)
            foreach(var item in list.EnumerateArray()) {
                var date=TokenUsage.Date(item.GetProperty("start_date").GetString());
                if(!days.TryAdd(date,TokenUsage.Count(item,"tokens")))throw new Notice("接口返回重复日期");
            }
        _=days.Values.Sum();
        return new(lifetime,days,DateTimeOffset.UtcNow);
    }
    public long? Sum(DateOnly start,DateOnly end) {
        var values=Daily.Where(x=>x.Key>=start && x.Key<=end).Select(x=>x.Value).ToList();
        return values.Count==0?null:values.Sum();
    }
}

internal record TokenRow(DateOnly Date,string Channel,string Model,long Input,long Read,long Write,long Output,long Requests) {
    public long Total=>checked(Input+Read+Write+Output);
    public string Hit=>Read+Input>0?$"{(double)Read/(Read+Input):P1}":"—";
    internal static TokenRow Merge(IEnumerable<TokenRow> rows) =>
        new(default,"","",rows.Sum(x=>x.Input),rows.Sum(x=>x.Read),rows.Sum(x=>x.Write),rows.Sum(x=>x.Output),rows.Sum(x=>x.Requests));
}

internal record CenterReport(List<TokenRow> Rows,DateTimeOffset At,string NoticeText,HashSet<string> Warnings) {
    public static CenterReport Parse(JsonElement root) {
        var rows=new List<TokenRow>();
        var warnings=new HashSet<string>();
        string[] channels=["codex-official","codex"];
        foreach(var channel in channels) {
            var meta=root.GetProperty("platforms").EnumerateArray().FirstOrDefault(x=>x.GetProperty("id").GetString()==channel);
            if(meta.ValueKind!=JsonValueKind.Object || meta.TryGetProperty("error",out _)||meta.TryGetProperty("warning",out _))
                warnings.Add(channel);
        }
        foreach(var day in root.GetProperty("days").EnumerateObject()) {
            foreach(var channel in channels) {
                if(!day.Value.TryGetProperty(channel,out var models))continue;
                foreach(var model in models.EnumerateObject()) {
                    long Field(string key)=>TokenUsage.Count(model.Value,key,optional:true);
                    var row=new TokenRow(TokenUsage.Date(day.Name),channel,model.Name,Field("input"),Field("cacheRead"),
                        Field("cacheWrite"),Field("output"),Field("requests"));
                    if(row.Total>0||row.Requests>0)rows.Add(row);
                }
            }
        }
        string note="未获取账户日结数据";
        if(root.TryGetProperty("codexAccount",out var info)&&info.ValueKind==JsonValueKind.Object &&
           info.TryGetProperty("settledTo",out var through)) {
            var stale=info.TryGetProperty("stale",out var flag)&&flag.ValueKind==JsonValueKind.True;
            note=$"账户{(stale?"缓存":"日结")}至 {TokenUsage.Date(through.GetString()):yyyy-MM-dd}，之后为本机数据";
        }
        _=TokenRow.Merge(rows).Total;
        return new(rows,root.GetProperty("generatedAt").GetDateTimeOffset(),note,warnings);
    }
}

internal static class TokenUsage {
    internal static DateOnly Date(string? raw)=>DateOnly.ParseExact(raw!,"yyyy-MM-dd",CultureInfo.InvariantCulture);
    internal static long Count(JsonElement item,string key,bool optional=false) {
        if(!item.TryGetProperty(key,out var field)&&optional)return 0;
        if(field.ValueKind!=JsonValueKind.Number||!field.TryGetInt64(out var n)||n<0)
            throw new Notice("统计数据格式异常");
        return n;
    }
    // The two requests never share an HTTP client, headers or credentials.
    internal static async Task<TokenStats> Account(Profile profile,ProxySettings proxy,CancellationToken cancel) {
        var login=profile.Login;
        if(File.Exists(Desktop.Active)) {
            var active=Desktop.Current();
            if(LocalId.From(active).Key==profile.User.Key)login=active;
        }
        if(LocalId.From(login).Key!=profile.User.Key)throw new Notice("账号已变化");
        using var auth=JsonDocument.Parse(login);
        var tokens=auth.RootElement.GetProperty("tokens");
        using var request=new HttpRequestMessage(HttpMethod.Get,"https://chatgpt.com/backend-api/codex/profiles/me");
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",tokens.GetProperty("access_token").GetString());
        request.Headers.Add("chatgpt-account-id",tokens.GetProperty("account_id").GetString());
        request.Headers.Add("originator","codex_cli_rs");
        request.Headers.UserAgent.ParseAdd("Mistline/"+typeof(TokenUsage).Assembly.GetName().Version!.ToString(3));
        using var client=new HttpClient(new HttpClientHandler {
            UseCookies=false,AllowAutoRedirect=false,Proxy=proxy.Selected is string url?new WebProxy(url):null
        }){Timeout=TimeSpan.FromSeconds(18),MaxResponseContentBufferSize=4*1024*1024};
        using var response=await client.SendAsync(request,cancel);
        if(!response.IsSuccessStatusCode)throw new Notice(response.StatusCode switch {
            HttpStatusCode.Unauthorized=>"登录失效，请重新关联",
            HttpStatusCode.Forbidden=>"访问受限 (403)",
            HttpStatusCode.TooManyRequests=>"请求过频，请稍后再试",
            _=>$"账户接口 HTTP {(int)response.StatusCode}"
        });
        using var body=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancel));
        return TokenStats.Parse(body.RootElement);
    }
    internal static async Task<CenterReport> Center(CancellationToken cancel) {
        using var client=new HttpClient(new HttpClientHandler {UseProxy=false,UseCookies=false,AllowAutoRedirect=false,
            AutomaticDecompression=DecompressionMethods.GZip}){Timeout=TimeSpan.FromSeconds(75),MaxResponseContentBufferSize=16*1024*1024};
        var bytes=await client.GetByteArrayAsync("http://127.0.0.1:17895/api/tokens?days=all",cancel);
        return await Task.Run(()=>{
            using var data=JsonDocument.Parse(bytes);
            return CenterReport.Parse(data.RootElement);
        },cancel);
    }
}
