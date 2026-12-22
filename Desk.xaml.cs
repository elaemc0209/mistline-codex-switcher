using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Automation;
using System.Windows.Threading;
using Forms=System.Windows.Forms;
namespace Mistline;

public partial class Desk : Window {
    readonly Cabinet db=new(Desktop.Root);
    readonly bool demo;
    string? current;
    int column;
    bool ascending;
    bool working;
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(30)};
    Forms.NotifyIcon? icon;
    Action? escape;
    CancellationTokenSource? pending;
    DateTimeOffset next=DateTimeOffset.UtcNow.AddMinutes(5);
    readonly Dictionary<string,DateTimeOffset> retry=new();
    ProxySettings? proxy=ProxySettings.Automatic;
    ProxySettings Network=>proxy??throw new Notice("请先修正代理设置");

    public Desk(bool preview) {
        InitializeComponent();
        Height=Math.Min(Height,SystemParameters.WorkArea.Height);
        demo=preview;
        if(demo) Sample();
        else {
            Scratch.Clean();
            db.Load();
            try {proxy=ProxySettings.Load(Desktop.Root);}
            catch(Exception e) when(e is Notice or IOException or JsonException or UnauthorizedAccessException) {proxy=null;}
            Identify();
            DemoTag.Visibility=Visibility.Collapsed;
        }
        Search.TextChanged+=(_,_)=>{Scroll.ScrollToTop();Draw();};
        Clear.Click+=(_,_)=>{Search.Clear();Search.Focus();};
        FiveSort.Click+=(_,_)=>Order(1);
        WeekSort.Click+=(_,_)=>Order(2);
        Sort.Click+=(_,_)=>Menu(Sort,("综合剩余",()=>Order(0)),("5 小时剩余",()=>Order(1)),("每周剩余",()=>Order(2)),
              (ascending?"改为从高到低":"改为从低到高",()=>Order(column)));
        Add.Click+=(_,_)=>Menu(Add,("关联当前 Codex 账号",Connect),("登录另一个账号",SignIn));
        Sync.Click+=(_,_)=>RefreshAll(null);
        SetupTokenPage();
        ProxyButton.Click+=(_,_)=>EditProxy();
        RemoveProxy.Click+=(_,_)=>RemoveEndpoint();
        Endpoint.AddHandler(TextBox.TextChangedEvent,new TextChangedEventHandler((_,_)=>{
            if(ProxyPanel.IsVisible&&!working)ProxyHint.Text="保存后下次请求生效。";
        }));
        Link.Click+=(_,_)=>{if(db.Items.Count>0) Search.Clear();else Connect();};
        Explore.Click+=(_,_)=>{if(demo) Sample(); else Process.Start(new ProcessStartInfo(Environment.ProcessPath!,"--demo"){UseShellExecute=false});Draw();};
        Tray.Click+=(_,_)=>MinimizeToTray();
        Help.Click+=(_,_)=>Dialog("使用山岚",
           "关联当前账号，或在官方网页授权新账号。账号仅保存在本机，按 Windows 用户加密。仅支持默认目录的 ChatGPT 文件登录。\n\n综合排序取两个窗口剩余比例的较小值。首行固定当前账号，灰色数据仅供参考。窗口打开或收至托盘后每 5 分钟检查一次。\n\n切换前请保存草稿并等待任务结束。确认后将正常退出并重开 Codex。项目与历史仍共用，切换无法保证任务恢复。\n\nCtrl + F 搜索，F5 刷新，Esc 取消或清空搜索。","知道了",Dismiss);
        PreviewKeyDown+=(_,e)=>{
            if(TokenPage.IsVisible) {
                if(e.Key==Key.Escape){CloseTokens();e.Handled=true;}
                if(e.Key==Key.F5){UpdateTokens();e.Handled=true;}
                return;
            }
            if(e.Key==Key.Escape) {if(Shade.IsVisible)escape?.Invoke();else if(working)pending?.Cancel();else Search.Clear();e.Handled=true;}
            else if(Page.IsEnabled && e.Key==Key.F && Keyboard.Modifiers==ModifierKeys.Control){Search.Focus();Search.SelectAll();e.Handled=true;}
            else if(Page.IsEnabled && e.Key==Key.F5){RefreshAll(null);e.Handled=true;}
        };
        Closing+=(_,e)=>{if(working){pending?.Cancel();e.Cancel=true;Tell(pending==null?"操作进行中，请稍后关闭。":"正在取消操作，请稍后关闭。");}};
        Closed+=(_,_)=>{timer.Stop();icon?.Dispose();};
        timer.Tick+=(_,_)=>{
            if(working||Shade.IsVisible||Rows.IsKeyboardFocusWithin)return;
            Identify();Draw();
            if(!demo && db.Items.Count>0 && DateTimeOffset.UtcNow>=next)RefreshAll(null);
        };
        Loaded+=(_,_)=>timer.Start();
        Tell(demo?"演示模式 · 仅使用虚构数据，所有操作均为模拟":proxy==null?"代理配置无法读取，请重新设置":"本机存储   ·   Windows 用户加密");
        Draw();
    }
    void Sample() {
        db.Items.Clear();
        var sample=new (string title,string name,string mail,string plan,int a,int b,int h,int w)[]{
            ("日常开发","林夏","lin@example.com","Plus",64,81,137,4420),
            ("实验室","许青","lab@example.org","Business",96,92,283,8120),
            ("","Alex Lee","studio@example.net","Pro",86,58,94,3080),
            ("","何雨辰","oss@example.org","Plus",38,73,45,1720),
            ("文献整理","陈晓","read@example.com","Plus",12,47,26,5280),
            ("访客","","guest@example.net","Free",-1,30,0,320)
        };
        var now=DateTimeOffset.UtcNow;
        foreach(var x in sample) {
            var id=Guid.NewGuid().ToString("N");
            db.Items.Add(new Profile{User=new(id,x.mail,"DEMO0"+db.Items.Count),Label=x.title,Plan=x.plan,Login=[],AccountName=x.name,
                Usage=new(x.a<0?null:new(x.a,now.AddMinutes(x.h).ToUnixTimeSeconds()),new(x.b,now.AddMinutes(x.w).ToUnixTimeSeconds()),now)});
        }
        current=db.Items[0].User.Key;
    }
    void Identify() {
        if(demo)return;
        current=null;
        if(db.Items.Count==0)return;
        try{current=LocalId.From(Desktop.Current()).Key;}catch{}
    }
    void Order(int index) {
        ascending=index==column && !ascending;column=index;
        Sort.Content=new[]{"综合剩余","5 小时剩余","每周剩余"}[column]+(ascending?" ↑":" ↓");
        FiveSort.Content="5 小时剩余"+(column==1?ascending?" ↑":" ↓":"");
        WeekSort.Content="每周剩余"+(column==2?ascending?" ↑":" ↓":"");
        Scroll.ScrollToTop();Draw();
    }
    void MinimizeToTray() {
        if(icon==null) {
            icon=new Forms.NotifyIcon{Text=Program.Product+" · 山岚",Icon=System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!),Visible=true};
            icon.MouseClick+=(_,_)=>{Show();WindowState=WindowState.Normal;Activate();};
        }
        Hide();
    }
    void Tell(string value) {Status.Text=value;Status.ToolTip=value;}
    static Brush Paint(string hex)=>(Brush)new BrushConverter().ConvertFromString(hex)!;
    static TextBlock Text(string s,double size=14,string ink="#173D37",bool bold=false)=>new(){
        Text=s,FontSize=size,Foreground=Paint(ink),FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,
        TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center
    };
    static Button Btn(string name,Action action,string? tip=null) {
        var b=new Button{Content=name,ToolTip=tip??name,Padding=new Thickness(10,0,10,0)};
        AutomationProperties.SetName(b,tip??name);
        b.Click+=(_,_)=>action();
        return b;
    }
    static void Menu(Button b,params (string text,Action click)[] items) {
        var m=new ContextMenu{PlacementTarget=b,Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom,Padding=new Thickness(4)};
        foreach(var entry in items) {
            var mi=new MenuItem{Header=entry.text,Padding=new Thickness(10,7,12,7)};
            mi.Click+=(_,_)=>entry.click();
            m.Items.Add(mi);
        }
        m.IsOpen=true;
    }
    void Draw() {
        var data=Profile.Select(db.Items,Search.Text,column,ascending,current).ToArray();
        var active=db.Items.FirstOrDefault(p=>p.User.Key==current);
        Summary.Text=active!=null?"正在使用   "+active.Caption+"    ·    "+active.User.Mail:
            db.Items.Count==0?"在一个窗口里管理你的 Codex 账号":"当前登录未关联，或无法识别";
        Summary.MaxWidth=405; Summary.TextTrimming=TextTrimming.CharacterEllipsis; Summary.HorizontalAlignment=HorizontalAlignment.Left;
        Summary.ToolTip=Summary.Text;
        Hint.Visibility=Search.Text.Length==0?Visibility.Visible:Visibility.Hidden;
        Clear.Content=Search.Text.Length==0?"Ctrl F":"✕";
        Total.Text="账号   "+(data.Length==db.Items.Count?data.Length:$"{data.Length} / {db.Items.Count}");
        Rows.Children.Clear();
        foreach(var p in data) Rows.Children.Add(Row(p));
        bool empty=db.Items.Count==0;
        Sync.IsEnabled=!empty&&!working;Sort.IsEnabled=!empty;Add.IsEnabled=!working;
        TokenButton.IsEnabled=!working||refreshing;
        ProxyButton.IsEnabled=!working;
        ProxyButton.Content=proxy==null?"代理 · 待修正":proxy.Selected is string endpoint?$"代理 · {new Uri(endpoint).Port}":"代理 · 自动";
        ProxyButton.ToolTip=proxy?.Selected??"代理设置";
        Head.Visibility=empty?Visibility.Hidden:Visibility.Visible;
        Scroll.Visibility=data.Length>0?Visibility.Visible:Visibility.Hidden;
        Empty.Visibility=data.Length==0?Visibility.Visible:Visibility.Collapsed;
        EmptyTitle.Text=empty?"从你的第一个账号开始":"没有找到匹配的账号";
        EmptyHelp.Text=empty?"关联现有的 Codex 登录，或用右上角添加其他账号。\n登录资料只会保存在此 Windows 用户下。":"试试姓名或邮箱的一部分，或者清空搜索条件。";
        Link.Content=empty?"关联当前账号":"清空搜索";
        Explore.Visibility=empty?Visibility.Visible:Visibility.Collapsed;
    }
    Border Row(Profile p) {
        bool now=p.User.Key==current;
        var grid=new Grid();
        foreach(int n in new[]{2,1,1,166})grid.ColumnDefinitions.Add(new(){Width=new GridLength(n,n==166?GridUnitType.Pixel:GridUnitType.Star)});
        var info=new DockPanel{Margin=new Thickness(14,0,10,0),VerticalAlignment=VerticalAlignment.Center};
        var letter=Text(System.Globalization.StringInfo.GetNextTextElement(p.Title).ToUpperInvariant(),16,now?"#FFFFFF":"#2E554B",true);
        letter.HorizontalAlignment=HorizontalAlignment.Center;
        var colors=new[]{"#EDE3CD","#DCECE2","#DCE6F2","#F7E0CF","#E9E2F3"};
        info.Children.Add(new Border{Width=40,Height=40,CornerRadius=new CornerRadius(20),Background=Paint(now?"#175C50":colors[db.Items.IndexOf(p)%colors.Length]),Child=letter,Margin=new Thickness(0,0,12,0)});
        var names=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        var line=new DockPanel();
        string plan=p.Plan.Length>0?char.ToUpperInvariant(p.Plan[0])+p.Plan[1..]:"";
        var tag=Text(now?"使用中":plan,12,now?"#12684D":"#566F69");
        var label=new Border{Child=tag,Background=Paint(now?"#D3EBDE":"#EFF3F1"),Padding=new Thickness(6,2,6,2),CornerRadius=new CornerRadius(5),Margin=new Thickness(9,0,8,0),Visibility=tag.Text.Length>0?Visibility.Visible:Visibility.Collapsed};
        DockPanel.SetDock(label,Dock.Right);line.Children.Add(label);
        line.Children.Add(Text(p.Caption,15,"#183D36",true)); names.Children.Add(line);
        bool duplicate=db.Items.Count(q=>q.User.Mail==p.User.Mail)>1;
        var sub=Text((duplicate?p.User.Workspace+" · ":"")+p.User.Mail,12,"#506C66");
        sub.Margin=new Thickness(0,4,0,0);names.Children.Add(sub);info.Children.Add(names);
        info.ToolTip=$"{p.Caption}\n{p.User.Mail}  ·  {plan}\n工作区指纹  {p.User.Workspace}\n"+(p.Usage==null?"未刷新":$"最近更新  {p.Usage.At.LocalDateTime:MM-dd HH:mm:ss}")+"\n"+p.Problem;
        grid.Children.Add(info);
        void Cell(UIElement child,int index){Grid.SetColumn(child,index);grid.Children.Add(child);}
        Cell(Meter(p,p.Usage?.Short,"#197C69"),1);
        Cell(Meter(p,p.Usage?.Week,"#4979A0"),2);
        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,0,9,0),IsEnabled=!working||refreshing};
        var refresh=Btn("↻",()=>RefreshAll(p),"刷新此账号额度");refresh.IsEnabled=!working;refresh.FontSize=19;refresh.BorderThickness=new Thickness(0);refresh.Background=Brushes.Transparent;refresh.Width=36;refresh.Padding=new Thickness(0);
        var change=Btn(now?"当前":"切换",()=>Switch(p));change.Width=68;change.IsEnabled=!now;change.Margin=new Thickness(3,0,5,0);
        var more=Btn("•••",()=>{},"账号选项");more.IsEnabled=!working;more.BorderThickness=new Thickness(0);more.Background=Brushes.Transparent;more.Width=34;more.Padding=new Thickness(0);
        more.Click+=(_,_)=>Menu(more,("Token 统计",()=>OpenTokens(p)),("账号详情",()=>Details(p)),("编辑备注",()=>Rename(p)),("移出山岚",()=>Forget(p)));
        actions.Children.Add(refresh);actions.Children.Add(change);actions.Children.Add(more);Cell(actions,3);
        return new Border{Child=grid,Height=75,Margin=new Thickness(0,0,0,6),Background=Paint(now?"#ECF6EF":"#FFFFFF"),BorderBrush=Paint(now?"#A2CCB8":"#DFE7E2"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(12)};
    }
    static UIElement Meter(Profile p,WindowLimit? w,string color) {
        var box=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,24,0)};
        bool stale=p.Problem!=""||p.Usage?.Fresh!=true || w?.Valid!=true;
        if(stale)color="#72807D";
        else if(w!.Left<=15)color="#AE501C";
        var line=new DockPanel();
        var val=Text(w?.Valid==true?$"{w.Left}%":"—",15,color,true);
        val.Margin=new Thickness(0,0,8,0);line.Children.Add(val);
        string caption=p.Problem!=""?p.Problem:w==null?p.Usage==null?"未查询":"无窗口":!w.Valid?"待更新":stale?"旧数据":w.Countdown;
        var note=Text(caption,12,"#526B65");note.HorizontalAlignment=HorizontalAlignment.Right;note.ToolTip=caption;line.Children.Add(note);box.Children.Add(line);
        var track=new Grid{Height=6,Margin=new Thickness(0,8,0,0)};
        track.Children.Add(new Border{Background=Paint("#E6EEEA"),CornerRadius=new CornerRadius(3)});
        var bar=new Border{Background=Paint(color),CornerRadius=new CornerRadius(3),HorizontalAlignment=HorizontalAlignment.Left};
        track.Children.Add(bar);
        track.SizeChanged+=(_,_)=>bar.Width=track.ActualWidth*(w?.Valid==true?w.Left:0)/100;
        box.Children.Add(track);
        if(w!=null)box.ToolTip=$"重置时间  {DateTimeOffset.FromUnixTimeSeconds(w.Until).LocalDateTime:MM-dd HH:mm}";
        return box;
    }
}
