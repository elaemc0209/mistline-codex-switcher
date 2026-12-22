using Mistline;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Automation;
using System.Diagnostics;

internal static class Checks {
    static int count;
    static void Test(bool condition,string name) {
        if(!condition)throw new Exception(name);
        Console.WriteLine($"PASS {++count} {name}");
    }
    static void Rejected(Action action,string name){
        try{action();}catch(Notice){Test(true,name);return;}
        throw new Exception(name);
    }
    static byte[] Fixture(string sub,string workspace,string stamp="dummy",object? name=null) {
        var claims=new Dictionary<string,object>{{"sub",sub},{"email","demo@example.org"}};
        if(name!=null)claims["name"]=name;
        string data=Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(claims));
        return JsonSerializer.SerializeToUtf8Bytes(new{auth_mode="chatgpt",tokens=new{account_id=workspace,id_token="stub."+data+".sample",access_token="fixture-"+stamp}});
    }
    static void Names(string path) {
        var store=new Cabinet(Path.Combine(path,"names"));
        var p=store.Put(Fixture("one","lab"));
        Test(p.Title=="demo" && p.AccountName=="","mail fallback without name");
        var old=p.User;
        store.Put(Fixture("one","lab",name:"  周\n明  "));
        Test(p.AccountName=="周 明" && p.User==old && p.Title=="周 明","name is display-only");
        p.Label="项目一";
        Test(p.Caption=="项目一  ·  周 明" && p.Matches("周 明") && p.Matches("项目一"),"remark and name coexist");
        p.Login=Fixture("one","lab",name:"Alex Lee");
        Test(p.Matches("alex leE") && p.Title=="项目一" && !p.Matches("周 明"),"rename on credential rotation");
        Test(!JsonSerializer.Serialize(p).Contains("Alex Lee"),"no extra persisted name");
        store.Put(Fixture("one","other",name:"Alex Lee"));
        store.Save();store.Load();
        Test(store.Items.Count==2 && store.Items.All(x=>x.AccountName=="Alex Lee"),"names restored on load, workspaces distinct");
        var item=store.Items[0];
        item.Label="";
        Test(item.Caption=="Alex Lee","remove remark reveals name");
        foreach(var bad in new object[]{"  ",129,new string('a',130),"\u202E\u200B"}) {
            item.Login=Fixture("one","lab",name:bad);
            Test(item.Title=="demo" && LocalId.From(item.Login)==old,"unsuitable display name ignored");
        }
    }
    static void Storage(string path) {
        var f=Path.Combine(path,"auth.json");
        var a=Fixture("a","lab");
        var b=Fixture("a","studio");
        var c=Fixture("b","lab");
        File.WriteAllBytes(f,a);
        var store=new Cabinet(path);
        var one=store.Put(a);
        var two=store.Put(b);
        store.Put(c);
        Test(store.Items.Count==3,"different workspaces and users with shared email");
        Test(store.Put(a)==one && store.Items.Count==3,"deduplication");
        Rejected(()=>store.Put("{}"u8.ToArray()),"malformed identity");
        Rejected(()=>store.Activate(two,f,a,()=>true),"busy guard");
        int call=0;
        Rejected(()=>store.Activate(two,f,a,()=>++call==2),"recheck after backup");
        Test(File.ReadAllBytes(f).SequenceEqual(a),"busy leaves active untouched");
        Rejected(()=>store.Activate(two,f,c,()=>false),"active changed since confirmation");
        Rejected(()=>store.Activate(two,f,a,()=>false,()=>throw new IOException()),"forced failure");
        Test(File.ReadAllBytes(f).SequenceEqual(a),"rollback");
        store.Activate(two,f,a,()=>false);
        Test(File.ReadAllBytes(f).SequenceEqual(b),"switch");
        var disk=File.ReadAllBytes(Path.Combine(path,"accounts.dpapi"));
        Test(!Encoding.UTF8.GetString(disk).Contains("demo@example.org"),"no plaintext email");
        var loaded=new Cabinet(path);loaded.Load();
        Test(loaded.Items.Single(x=>x.User==one.User).Login.SequenceEqual(a),"DPAPI round trip");
        var newer=Fixture("a","studio","updated");
        File.WriteAllBytes(f,newer);
        loaded.Activate(loaded.Items.First(),f,newer,()=>false);
        loaded.Load();
        Test(loaded.Items[1].Login.SequenceEqual(newer),"preserve rotated credentials");
        Rejected(()=>store.Activate(two,f,a,()=>false,()=>File.WriteAllBytes(f,c)),"external write");
        Test(File.ReadAllBytes(f).SequenceEqual(c),"do not overwrite external changes");
        var time=DateTimeOffset.UtcNow.AddHours(2).ToUnixTimeSeconds();
        var limits=Limits.Parse(JsonSerializer.SerializeToElement(new{rateLimits=new{primary=new{windowDurationMins=10080,usedPercent=97,resetsAt=time},secondary=new{windowDurationMins=300,usedPercent=23,resetsAt=time}}}));
        Test(limits.Rank(1)==77 && limits.Rank(2)==3 && limits.Rank(0)==3,"reverse window order");
        Test((limits with{Week=null}).Rank(0)==-1,"missing window");
        Test((limits with{At=DateTimeOffset.UtcNow.AddHours(-1)}).Rank(0)==-1,"stale data");
        Test((limits with{Short=new(99,5)}).Rank(0)==-1,"expired window");
        one.Usage=limits;two.Usage=limits with{Short=new(82,time),Week=new(30,time)};
        Test(Profile.Select(store.Items,"",0,false,null).First()==two,"combined ranking");
        Test(Profile.Select(store.Items,"",0,true,null).Last().Usage==null,"unavailable always last");
        Test(Profile.Select(store.Items,"",2,false,one.User.Key).First()==one,"current pinned");
        Test(!Bridge.Allowed("https://auth.openai.com.example.org/")&&!Bridge.Allowed("file:///test")&&Bridge.Allowed("https://auth.openai.com/oauth/authorize"),"login URL validation");
    }
    static void InterfaceChecks(string root) {
        var store=new Cabinet(Path.Combine(root,"interface"));
        var a=store.Put(Fixture("alice","office",name:"SecretName"));
        var b=store.Put(Fixture("bob","office"));
        var now=DateTimeOffset.UtcNow;
        long reset=now.ToUnixTimeSeconds()+600;
        var live=new Limits(new(0,reset),new(23,reset),now);
        a.Usage=live;b.Label="PrivateLabel";
        string Read()=>LocalInterface.Snapshot(store.Items,a.User.Key,now,false);
        JsonElement First()=>JsonSerializer.Deserialize<JsonElement>(Read()).GetProperty("accounts")[0];
        string raw=Read();
        Test(!new[]{"@","SecretName","PrivateLabel","fixture","access_token",a.User.Key,"demo"}.Any(raw.Contains),"only redacted quota fields");
        Test(First().GetProperty("current").GetBoolean() && First().GetProperty("fiveHour").GetProperty("leftPercent").GetInt32()==0,"zero is a real reading");
        Test(JsonSerializer.Deserialize<JsonElement>(raw).GetProperty("accounts")[1].GetProperty("state").GetString()=="unknown","unknown is distinct from zero");
        Test(LocalInterface.Valid(LocalInterface.Id(a)) && LocalInterface.Id(a)!=LocalInterface.Id(b) &&
            !LocalInterface.Valid("wrong") && !LocalInterface.Valid("123456789012345!"),"bounded identifiers");
        a.Problem="private error";
        Test(!Read().Contains("private error") && First().GetProperty("weekly").ValueKind==JsonValueKind.Null,"failed query suppresses last successful reading");
        a.Problem="";
        foreach(var delta in new[]{-361,1}) {
            a.Usage=live with{At=now.AddSeconds(delta)};
            Test(First().GetProperty("state").GetString()=="stale" && First().GetProperty("fiveHour").ValueKind==JsonValueKind.Null,"stale or future clock");
        }
        a.Usage=live with{Short=new(99,reset-600)};
        Test(First().GetProperty("fiveHour").ValueKind==JsonValueKind.Null && First().GetProperty("weekly").GetProperty("leftPercent").GetInt32()==23,"reset boundary preserves other window");
        Rejected(()=>Limits.Parse(JsonSerializer.SerializeToElement(new{rateLimits=new{primary=new{windowDurationMins=300,usedPercent=101,resetsAt=reset}}})),"invalid usage cannot become exhausted");
    }
    static void TokenChecks(string root) {
        var day=new DateOnly(2026,12,20);
        var stats=TokenStats.Parse(JsonSerializer.SerializeToElement(new{stats=new{
            lifetime_tokens=6000000000L,daily_usage_buckets=new[]{new{start_date="2026-12-21",tokens=31},new{start_date="2026-12-20",tokens=50}}
        }}));
        Test(stats.Lifetime==6000000000L && stats.Sum(day,day.AddDays(1))==81 && stats.Sum(day,day)==50,"lifetime independent from inclusive date filter");
        Test(stats.Sum(day.AddDays(2),day.AddDays(3))==null,"missing day is not zero");
        Rejected(()=>TokenStats.Parse(JsonSerializer.SerializeToElement(new {stats=new {lifetime_tokens=-1}})),"negative stats rejected");
        var store=new Cabinet(Path.Combine(root,"tokens"));
        var a=store.Put(Fixture("same","lab"));a.Tokens=stats;
        store.Put(Fixture("same","studio"));store.Save();store.Load();
        Test(store.Items.Single(x=>x.User==a.User).Tokens!.Sum(day,day)==50 && store.Items.Single(x=>x.User!=a.User).Tokens==null,
            "encrypted account stats isolated by workspace");
        using var sample=JsonDocument.Parse("""
        {"generatedAt":"2026-12-22T02:00:00Z","codexAccount":{"settledTo":"2026-12-19","stale":true},
         "platforms":[{"id":"codex-official"},{"id":"codex","warning":"incomplete"}],
         "days":{"2026-12-20":{"codex-official":{"demo":{"input":20,"cacheRead":80,"cacheWrite":5,"output":12,"requests":1,"estimated":900}},
                                "codex":{"abc":{"output":100}},"workbuddy":{"abc":{"input":1000}}},
                 "2026-12-21":{"codex-official":{"demo":{"input":30,"output":10,"requests":1}}}}}
        """);
        var center=CenterReport.Parse(sample.RootElement);
        var total=TokenRow.Merge(center.Rows.Where(r=>r.Channel=="codex-official"));
        Test(total.Total==157 && total.Requests==2 && total.Input==50 && total.Read==80,"center four buckets, no estimates or cross-channel doubles");
        Test(center.Rows.Count==3 && center.NoticeText.Contains("缓存") && center.Warnings.SetEquals(["codex"]),"center warnings and stale account metadata");
        var dir=Directory.CreateDirectory(Path.Combine(root,"sessions","2026","12","20")).FullName;
        var file=Path.Combine(dir,"rollout-check.jsonl");
        string Usage(int input,int cache,int output)=>JsonSerializer.Serialize(new{timestamp="2026-12-20T02:00:00Z",type="event_msg",payload=new{
            type="token_count",info=new{total_token_usage=new{input_tokens=input,cached_input_tokens=cache,output_tokens=output,reasoning_output_tokens=3}}}});
        string Model(string model)=>JsonSerializer.Serialize(new{type="turn_context",payload=new{model}});
        File.WriteAllLines(file,[
            """{"type":"session_meta","payload":{"model_provider":"openai"}}""",
            Model("variant-a"),Usage(200,150,50),Usage(200,150,50),
            JsonSerializer.Serialize(new{type="response_item",payload=new{body=new string('a',150000)}}),
            Model("variant-b"),Usage(230,170,60),Usage(15,5,6),
            Model("variant-a"),Usage(30,10,10),"""{"type":"turn_context","payload":"""]);
        var archive=Directory.CreateDirectory(Path.Combine(root,"archived_sessions")).FullName;
        File.Copy(file,Path.Combine(archive,Path.GetFileName(file)));
        var report=LocalModels.Scan(root,CancellationToken.None);
        var first=report.Rows.Single(x=>x.Model=="variant-a");
        var second=report.Rows.Single(x=>x.Model=="variant-b");
        Test(first.Channel=="codex-official" && first.Total==269 && first.Requests==2,"model switch and duplicate events across archived copy");
        Test(second.Total==61 && second.Input==20 && second.Read==25 && second.Output==16 && second.Requests==2,"model delta, cache split and reset");
        Test(report.Warnings.Count>0,"partial record marked incomplete");
    }
    static void Proxies(string root) {
        var start=new ProcessStartInfo();
        start.Environment["https_proxy"]="http://old:8888";
        start.Environment["NO_PROXY"]="*";
        ProxySettings.Load(root).Apply(start);
        Test(start.Environment["HTTPS_PROXY"]=="http://old:8888" && start.Environment["NO_PROXY"]=="*","default inherits CLI environment");
        foreach(var invalid in new[]{"","0","65536","http://localhost","user:pass@localhost:1234","socks5://localhost:9999","http://x:8080/?token=abc","1234\nother","http://host:443/log"})
            Rejected(()=>ProxySettings.Normalize(invalid),"reject invalid proxy");
        Test(ProxySettings.Normalize("[::1]:8080")=="http://[::1]:8080" && ProxySettings.Normalize("https://PROXY:443/")=="https://proxy:443","IPv6 and explicit default ports");
        var chosen=ProxySettings.Create(true," 7897 ",["127.0.0.1:7897","localhost:8888"]);
        chosen.Save(root);
        var loaded=ProxySettings.Load(root);
        Test(loaded.Selected=="http://127.0.0.1:7897" && loaded.Endpoints.Length==2,"persist selection and deduplicate");
        loaded.Apply(start);
        Test(new[]{"http_proxy","https_proxy","all_proxy"}.All(k=>start.Environment[k]==loaded.Selected) &&
            start.Environment["no_proxy"]=="localhost,127.0.0.1,::1","manual route overrides per-process proxy and bypass list");
        ProxySettings.Create(false,"",loaded.Endpoints).Save(root);
        Test(ProxySettings.Load(root) is {Selected:null,Endpoints.Length:2},"automatic retains manual choices");
        File.WriteAllText(Path.Combine(root,"proxy.json"),"""{"Manual":true,"Endpoints":["bad"]}""");
        Rejected(()=>ProxySettings.Load(root),"revalidate saved settings");
        string Failure(string message)=>Bridge.Failure("account/rateLimits/read",JsonSerializer.SerializeToElement(new{message}));
        Test(Failure("status 401: secret")=="需重新登录" && Failure("error sending request for url (secret)")=="请检查网络或代理" &&
             Failure("secret")=="额度暂不可用","safe network and auth errors");
        Test(Failure("operation timed out")=="网络超时" && Failure("request timeout: secret")=="网络超时","network timeout diagnosis");
    }
    static async Task Probe(string home) {
        Directory.CreateDirectory(home);
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        using var client=await Bridge.Open(home,stop.Token,ProxySettings.Automatic);
        var result=await client.Call("account/read",new{refreshToken=false});
        Test(result.GetProperty("account").ValueKind==JsonValueKind.Null,"signed CLI empty home handshake");
        var login=await client.Call("account/login/start",new{type="chatgpt"});
        Test(Bridge.Allowed(login.GetProperty("authUrl").GetString()!),"official sign-in URL, browser not opened");
        var canceled=await client.Call("account/login/cancel",new{loginId=login.GetProperty("loginId").GetString()});
        Test(canceled.GetProperty("status").GetString()=="canceled"&&!File.Exists(Path.Combine(home,"auth.json")),"official cancel without authorization");
    }
    static T Find<T>(Desk w,string name)=>(T)w.FindName(name);
    static void Press(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    static void Render(Desk w,string? file) {
        w.UpdateLayout();
        w.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
        w.UpdateLayout();
        if(file==null)return;
        var root=Find<Grid>(w,"Root");
        var bmp=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
        bmp.Render(root);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var output=File.Create(file);
        encoder.Save(output);
    }
    static void Ui(string? output) {
        var app=new Application();
        var w=new Desk(true){ShowInTaskbar=false,ShowActivated=false,Left=-6000,Top=-6000,WindowStartupLocation=WindowStartupLocation.Manual};
        w.Show();Render(w,output);
        var search=Find<TextBox>(w,"Search");
        var rows=Find<StackPanel>(w,"Rows");
        Test(rows.Children.Count==6,"demo list");
        Test(w.Title.Contains("Mistline for Codex") && Find<TextBlock>(w,"Summary").Text.Contains("林夏"),"branding and active name");
        search.Text="许青";Test(rows.Children.Count==1,"Chinese name with remark");
        search.Text="alex";Test(rows.Children.Count==1,"case insensitive name");
        search.Text="LAB@EXAMPLE";Test(rows.Children.Count==1,"case insensitive search");
        search.Text="文献";Test(rows.Children.Count==1,"remark search");
        search.Text="absent";Test(Find<StackPanel>(w,"Empty").IsVisible,"empty state");
        Press(Find<Button>(w,"Clear"));Test(rows.Children.Count==6,"clear search");
        Press(Find<Button>(w,"WeekSort"));
        Press(Find<Button>(w,"WeekSort"));
        Test(Find<Button>(w,"Sort").Content.ToString()=="每周剩余 ↑","header toggle");
        Press(Find<Button>(w,"FiveSort"));
        Press(Find<Button>(w,"TokenButton"));Render(w,output==null?null:output+".accounts.png");
        var tokens=Find<StackPanel>(w,"TokenRows");
        Test(tokens.Children.Count==6 && !Find<Grid>(w,"Page").IsVisible,"token overview");
        Press(Find<Button>(w,"DailyTab"));Render(w,output==null?null:output+".daily.png");
        Test(tokens.Children.Count==30,"account daily range");
        Press(Find<Button>(w,"TokenBack"));
        w.Width=850;w.Height=560;Render(w,output==null?null:output+".small.png");
        Press(Find<Button>(w,"TokenButton"));Press(Find<Button>(w,"ModelsTab"));
        Render(w,output==null?null:output+".models.png");
        var modelButton=((Grid)((Border)tokens.Children[0]).Child).Children.OfType<Button>().Single();
        Press(modelButton);Render(w,output==null?null:output+".filtered.png");
        Test(tokens.Children.Count==30 && Find<Button>(w,"ModelFilter").Content.ToString()!.StartsWith("demo-") &&
            Find<TextBlock>(w,"TokenNote").Text.Contains("当前模型"),"selected model opens daily breakdown");
        Press(Find<Button>(w,"CenterTab"));
        Render(w,output==null?null:output+".center.png");
        Test(tokens.Children.Count==3 && Find<Button>(w,"TokenGroup").IsVisible,"model breakdown");
        Press(Find<Button>(w,"TokenGroup"));
        Test(tokens.Children.Count==30,"center daily breakdown");
        Press(Find<Button>(w,"TokenBack"));
        Test(Find<Grid>(w,"Page").IsVisible && rows.Children.Count==6,"return to quota list");
        var proxy=Find<Button>(w,"ProxyButton");
        var actions=Find<StackPanel>(w,"Actions");
        var manual=Find<RadioButton>(w,"ManualProxy");
        var endpoint=Find<ComboBox>(w,"Endpoint");
        Press(proxy);
        Test(manual.IsChecked==false && !endpoint.IsEnabled,"automatic by default");
        manual.IsChecked=true;endpoint.Text="65536";Press((Button)actions.Children[2]);
        Test(endpoint.IsEnabled && Find<TextBlock>(w,"ProxyHint").Text.Contains("65535"),"invalid port stays editable");
        endpoint.Text="7897";Press((Button)actions.Children[2]);Press(proxy);
        Render(w,output==null?null:output+".proxy.png");
        Test(manual.IsChecked==true && endpoint.Text=="http://127.0.0.1:7897" && endpoint.Items.Count==1,"manual port retained in demo");
        Press(Find<Button>(w,"RemoveProxy"));Press((Button)actions.Children[0]);Press(proxy);
        Test(endpoint.Items.Count==1 && manual.IsChecked==true,"cancel discards deletion");
        Press(Find<Button>(w,"RemoveProxy"));Press((Button)actions.Children[2]);Press(proxy);
        Test(endpoint.Items.Count==0 && manual.IsChecked==false,"remove last proxy and restore automatic");
        Press((Button)actions.Children[0]);
        void Switch(){
            var grid=(Grid)((Border)rows.Children[1]).Child;
            var bar=(StackPanel)grid.Children[3];Press((Button)bar.Children[1]);
        }
        Switch();Render(w,output==null?null:output+".dialog.png");
        var buttons=Find<StackPanel>(w,"Actions");
        Test(buttons.IsVisible,"switch confirmation");
        var detail=Find<TextBlock>(w,"Detail").Text;
        Test(detail.Contains("林夏") && detail.Contains("许青") && detail.Contains("lab@example.org"),"switch shows both names and target email");
        Press((Button)buttons.Children[0]);Test(Find<TextBlock>(w,"Summary").Text.Contains("日常开发"),"cancel");
        Switch();Press((Button)buttons.Children[1]);Test(Find<TextBlock>(w,"Summary").Text.Contains("实验室"),"demo switch");
        w.Close();
    }
    static void MockClient(){
        var app=new Application{ShutdownMode=ShutdownMode.OnMainWindowClose};
        var main=new Window{Title="Sample workspace",ShowActivated=false,ShowInTaskbar=false,
            Width=310,Height=120,Left=5,Top=5,WindowStartupLocation=WindowStartupLocation.Manual};
        var file=new MenuItem{Header="文件"};
        var exit=new MenuItem{Header="退出 Codex Ctrl+Q"};
        AutomationProperties.SetName(file,"文件");
        AutomationProperties.SetName(exit,"退出 Codex Ctrl+Q");
        exit.Click+=(_,_)=>main.Dispatcher.BeginInvoke(main.Close);
        file.Items.Add(new MenuItem{Header="退出登录"});
        file.Items.Add(exit);
        var bar=new Menu();bar.Items.Add(file);
        var profile=new Button{Content="打开个人资料菜单"};
        var panel=new StackPanel();panel.Children.Add(bar);panel.Children.Add(profile);
        main.Content=panel;
        var overlay=new Window{Title="Activity",Topmost=true,ShowActivated=false,ShowInTaskbar=false,
            Width=130,Height=70,Left=350,Top=5,Content=new Button{Content="隐藏活动"}};
        main.ContentRendered+=(_,_)=>overlay.Show();
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(20)};
        timer.Tick+=(_,_)=>app.Shutdown(3);timer.Start();
        app.Run(main);
    }
    static void DesktopFlow(string path){
        Test(!Client.IsExit("退出登录","Ctrl+Q") && !Client.IsExit("Close","Ctrl+Q") &&
            !Client.IsExit("退出 Codex","Ctrl+W") && Client.IsExit("Quit ChatGPT","Ctrl+Q") &&
            Client.IsExit("退出 ChatGPT Ctrl+Q",""),"only exact quit and shortcut");
        var main=new Instance(111,1);
        var helper=new Instance(222,2);
        var plan=Client.Classify([new(main,1,true,false,false),new(new(112,3),111,true,false,true),
            new(new(115,4),112,false,false,false),new(helper,1,false,true,false),new(new(223,6),222,false,false,false)]);
        Test(plan.App==main && plan.Helper==helper && plan.Outside.Length==0,"desktop and helper workers grouped");
        Rejected(()=>Client.Classify([new(new(302,2),1,false,false,false)]).Check(),"unrelated CLI blocks quit");
        Rejected(()=>Client.Classify([new(main,1,true,false,true)]),"custom desktop not selected");
        Rejected(()=>Client.Classify([new(main,1,true,false,false),new(new(332,5),1,true,false,false)]),"multiple instances blocked");
        var dir=Directory.CreateDirectory(Path.Combine(path,"transition")).FullName;
        var file=Path.Combine(dir,"auth.json");
        var a=Fixture("one","lab");var b=Fixture("two","studio");
        File.WriteAllBytes(file,a);
        var store=new Cabinet(dir);
        var target=store.Put(b);
        string log="";
        RunningClient state=plan;
        var flow=new Transition(()=>state,h=>{log+="H";state=state with{Helper=null};},
            p=>{log+="Q";state=state with{App=null};},()=>log+="R",()=>state.App!=null);
        var message=flow.Run(store,target,file,a,plan,_=>{});
        Test(log=="HQR" && File.ReadAllBytes(file).SequenceEqual(b) && message.Contains("重新打开"),"helper exit, desktop quit, swap, reopen");
        var original=store.Items.Single(x=>x.User==LocalId.From(a));
        log="";state=plan;
        using(var held=File.Open(Path.Combine(dir,"auth.lock"),FileMode.Open,FileAccess.ReadWrite,FileShare.None))
            Rejected(()=>flow.Run(store,original,file,b,plan,_=>{}),"lock after quit");
        Test(log=="HQR" && File.ReadAllBytes(file).SequenceEqual(b),"reopen previous login after lock failure");
        state=plan;log="";
        Rejected(()=>flow.Run(store,original,file,a,plan,_=>{}),"stale login rejected before quit");
        Test(log=="","stale login does not close anything");
        var refused=new Transition(()=>plan,_=>{},_=>log+="Q",()=>log+="R",()=>false);
        Rejected(()=>refused.Run(store,original,file,b,plan,_=>{}),"busy helper blocks operation");
        Test(log=="" && File.ReadAllBytes(file).SequenceEqual(b),"helper refused before quit");
        var launchFail=new Transition(()=>plan with{Helper=null},_=>{},_=>{},()=>throw new IOException(),()=>false);
        message=launchFail.Run(store,original,file,b,plan with{Helper=null},_=>{});
        Test(message.Contains("勿重复切换") && File.ReadAllBytes(file).SequenceEqual(a),"restart failure does not replay login change");

        var start=new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"Mistline.Tests.exe"),"--mock-window"){UseShellExecute=false};
        using var child=Process.Start(start)!;
        try {
            var elapsed=Stopwatch.StartNew();
            while(Client.Locate(child.Id)==null && elapsed.Elapsed.TotalSeconds<8)Thread.Sleep(120);
            var doc=Client.Locate(child.Id);
            Test(doc!=null && doc.Value.Window.Current.Name=="Sample workspace","select work window despite overlay");
            Client.ExitAction(child.Id).Invoke();
            Test(child.WaitForExit(4500) && child.ExitCode==0,"quit fixture via UI Automation");
        } finally {if(!child.HasExited)child.Kill();}
    }

    [STAThread]
    static void Main(string[] args) {
        if(args.SequenceEqual(new[]{"--mock-window"})){MockClient();return;}
        if(args.SequenceEqual(new[]{"--inspect-desktop"})){
            var snapshot=Task.Run(Client.Inspect).GetAwaiter().GetResult();
            Console.WriteLine($"Desktop={snapshot.App?.Id} helper={snapshot.Helper?.Id} other={snapshot.Outside.Length}");
            if(snapshot.App is Instance instance) {
                var doc=Client.Locate(instance.Id);
                Console.WriteLine($"Selected={doc?.Window.Current.NativeWindowHandle} FileExpandable={doc?.Menu.TryGetCurrentPattern(ExpandCollapsePattern.Pattern,out _)}");
            }
            return;
        }
        var folder=Directory.CreateTempSubdirectory("MistlineChecks-").FullName;
        try {
            Names(folder);
            Storage(folder);
            InterfaceChecks(folder);
            Proxies(folder);
            TokenChecks(folder);
            DesktopFlow(folder);
            if(args.Contains("--probe"))Probe(Path.Combine(folder,"blank")).GetAwaiter().GetResult();
            Ui(args.FirstOrDefault(a=>a.EndsWith(".png")));
        }finally{Directory.Delete(folder,true);}
    }
}
