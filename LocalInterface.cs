using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Windows;

namespace Mistline;

// A single bounded command per connection. No login, email, free text or raw CLI
// response is part of this protocol. A review can only open the existing dialog.
internal static class LocalInterface {
    static readonly string Name = $"Mistline.v1.{WindowsIdentity.GetCurrent().User!.Value}.{Process.GetCurrentProcess().SessionId}";
    internal static string Id(Profile p)=>p.User.Key[..16];
    internal static string Error(string code)=>JsonSerializer.Serialize(new {ok=false,error=code});
    internal static bool Valid(string s)=>s.Length==16 && s.All(char.IsAsciiHexDigit);
    internal static string Snapshot(IEnumerable<Profile> profiles,string? active,DateTimeOffset now,bool refreshing) {
        var accounts=profiles.Select(p=>{
            var data=p.Usage;
            var state=p.Problem.Length!=0?"failed":data==null?"unknown":
                data.At>now || now-data.At>TimeSpan.FromMinutes(6)?"stale":"recent";
            object? Window(WindowLimit? value)=>state=="recent" && value is {Left:>=0 and <=100}
                && value.Until>now.ToUnixTimeSeconds() && value.Until<=253402300799
                ? new {leftPercent=value.Left,resetsAt=value.Until}:null;
            var fiveHour=Window(data?.Short);
            var weekly=Window(data?.Week);
            if(state=="recent" && (fiveHour==null || weekly==null))state="incomplete";
            return new {id=Id(p),current=p.User.Key==active,state,readAt=data?.At.ToUnixTimeSeconds(),fiveHour,weekly};
        }).ToArray();
        return JsonSerializer.Serialize(new {ok=true,version=1,asOf=now.ToUnixTimeSeconds(),refreshing,
            currentKnown=accounts.Count(x=>x.current)==1,accounts});
    }

    internal static async Task Listen(Desk window,CancellationToken stop) {
        while(!stop.IsCancellationRequested) {
            try {
                using var server=new NamedPipeServerStream(Name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(stop);
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(2000);
                var buf=new byte[16];
                await server.ReadExactlyAsync(buf,timeout.Token);
                timeout.CancelAfter(Timeout.Infinite);
                string reply=await window.HandleRequest(Encoding.ASCII.GetString(buf));
                timeout.CancelAfter(2000);
                await server.WriteAsync(Encoding.UTF8.GetBytes(reply+"\n"),timeout.Token);
            } catch when(stop.IsCancellationRequested) {return;}
              catch {await Task.Delay(250);}
        }
    }

    internal static async Task<int> Run(string[] args) {
        var request=args switch {
            ["--quota"]=>"quota".PadRight(16),
            ["--review-switch",var id] when Valid(id)=>id.ToUpperInvariant(),
            _=>null
        };
        if(request==null){Console.WriteLine(Error("invalid_arguments"));return 2;}
        try {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(22));
            using var pipe=new NamedPipeClientStream(".",Name,PipeDirection.InOut,
                PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly,TokenImpersonationLevel.Identification);
            await pipe.ConnectAsync(1800,timeout.Token);
            await pipe.WriteAsync(Encoding.ASCII.GetBytes(request),timeout.Token);
            using var reader=new StreamReader(pipe);
            string line=await reader.ReadLineAsync(timeout.Token)??throw new IOException();
            using var reply=JsonDocument.Parse(line);
            bool ok=reply.RootElement.GetProperty("ok").GetBoolean();
            Console.WriteLine(line);
            return ok?0:3;
        } catch {Console.WriteLine(Error("mistline_unavailable"));return 4;}
    }
}

public partial class Desk {
    internal async Task<string> HandleRequest(string request) {
        if(working && !refreshing)return LocalInterface.Error("busy");
        string? active=null;
        try {active=LocalId.From(Desktop.Current()).Key;} catch(Notice) {} catch(IOException) {}
        if(request=="quota".PadRight(16))
            return LocalInterface.Snapshot(db.Items,active,DateTimeOffset.UtcNow,refreshing);
        if(!LocalInterface.Valid(request))return LocalInterface.Error("invalid_arguments");
        if(working || Shade.IsVisible || TokenPage.IsVisible || !Page.IsEnabled)return LocalInterface.Error("busy");
        var matches=db.Items.Where(p=>LocalInterface.Id(p)==request).ToList();
        if(matches.Count!=1)return LocalInterface.Error("unknown_or_ambiguous");
        if(active==null)return LocalInterface.Error("unknown_current");
        if(matches[0].User.Key==active)return LocalInterface.Error("already_current");
        Show();WindowState=WindowState.Normal;Activate();
        return await ReviewSwitch(matches[0])
            ? JsonSerializer.Serialize(new {ok=true,status="confirmation_required",id=request})
            : LocalInterface.Error("preflight_failed");
    }
}
