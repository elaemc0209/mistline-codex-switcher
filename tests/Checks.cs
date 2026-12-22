using Mistline;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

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
    static async Task Probe(string home) {
        Directory.CreateDirectory(home);
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        using var client=await Bridge.Open(home,stop.Token);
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
        w.Width=850;w.Height=560;Render(w,output==null?null:output+".small.png");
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
    [STAThread]
    static void Main(string[] args) {
        var folder=Directory.CreateTempSubdirectory("MistlineChecks-").FullName;
        try {
            Names(folder);
            Storage(folder);
            if(args.Contains("--probe"))Probe(Path.Combine(folder,"blank")).GetAwaiter().GetResult();
            Ui(args.FirstOrDefault(a=>a.EndsWith(".png")));
        }finally{Directory.Delete(folder,true);}
    }
}
