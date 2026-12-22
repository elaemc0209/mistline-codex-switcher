using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Mistline;

public partial class Desk {
    enum TokenTab { Accounts, Daily, Models, Center }
    TokenTab tokenTab;
    Profile? selectedProfile;
    CenterReport? center,local;
    bool ModelView=>tokenTab is TokenTab.Models or TokenTab.Center;
    CenterReport? Report=>tokenTab==TokenTab.Models?local:center;
    string? selectedModel;
    string channel="codex-official";
    bool byDay;
    int period=30;
    CancellationTokenSource? tokenPending;
    bool exitAfterCancel;
    static DateOnly Today=>DateOnly.FromDateTime(DateTime.Today);
    DateOnly Start=>period==0?DateOnly.MinValue:Today.AddDays(1-period);
    static string Number(long? value)=>value?.ToString("N0")??"—";
    static string Label(Profile p)=>p.Caption+"  ·  "+p.User.Workspace;

    void SetupTokenPage() {
        TokenButton.Click+=(_,_)=>OpenTokens();
        TokenBack.Click+=(_,_)=>CloseTokens();
        TokenRefresh.Click+=(_,_)=>UpdateTokens();
        AccountTab.Click+=(_,_)=>ShowTokens(TokenTab.Accounts);
        DailyTab.Click+=(_,_)=>ShowTokens(TokenTab.Daily);
        ModelsTab.Click+=(_,_)=>ShowTokens(TokenTab.Models);
        CenterTab.Click+=(_,_)=>ShowTokens(TokenTab.Center);
        TokenGroup.Click+=(_,_)=>{byDay=!byDay;DrawTokens();};
        ModelFilter.Click+=(_,_)=>{
            var options=new List<(string,Action)>{("全部模型",()=>SelectModel(null))};
            foreach(var model in ModelNames())options.Add((model,()=>SelectModel(model)));
            Menu(ModelFilter,options.ToArray());
        };
        TokenPeriod.Click+=(_,_)=>{
            void Set(int days) {
                period=days;
                TokenPeriod.Content=(days switch {0=>"全部日期",1=>"今天",_=>$"近 {days} 天"})+" ▾";
                DrawTokens();
            }
            Menu(TokenPeriod,("今天",()=>Set(1)),("近 7 天",()=>Set(7)),("近 30 天",()=>Set(30)),("近 90 天",()=>Set(90)),("全部日期",()=>Set(0)));
        };
        TokenPick.Click+=(_,_)=>{
            if(ModelView)Menu(TokenPick,("官方订阅",()=>{channel="codex-official";SelectModel(null);}),
                ("其他渠道",()=>{channel="codex";SelectModel(null);}));
            else Menu(TokenPick,db.Items.Select(p=>(Label(p),(Action)(()=>{selectedProfile=p;DrawTokens();}))).ToArray());
        };
        Closed+=(_,_)=>tokenPending?.Cancel();
    }
    IEnumerable<string> ModelNames()=>Report?.Rows.Where(r=>r.Channel==channel).Select(r=>r.Model)
        .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)??Enumerable.Empty<string>();
    void SelectModel(string? model) {
        selectedModel=model;byDay=model!=null;DrawTokens();
    }
    void OpenTokens(Profile? profile=null) {
        Page.Visibility=Visibility.Collapsed;
        TokenPage.Visibility=Visibility.Visible;
        selectedProfile=profile??db.Items.FirstOrDefault(p=>p.User.Key==current)??db.Items.FirstOrDefault();
        if(demo) {
            TokenDemo.Visibility=Visibility.Visible;
            var rows=new List<TokenRow>();
            for(int j=0;j<db.Items.Count;j++) {
                var daily=new SortedDictionary<DateOnly,long>();
                for(int i=0;i<30;i++) {
                    long n=(37+i*17+j*23)%89+8;
                    daily[Today.AddDays(-i)]=n*7102;
                    rows.Add(new(Today.AddDays(-i),j==5?"codex":"codex-official","demo-"+(j%3+1),n*910,n*6061,0,n*131,n));
                }
                db.Items[j].Tokens=new(daily.Values.Sum()+j*908120,daily,DateTimeOffset.Now);
            }
            local=center=new(rows,DateTimeOffset.Now,"演示数据",[]);
        }
        ShowTokens(profile==null?TokenTab.Accounts:TokenTab.Daily);
        TokenBack.Focus();
    }
    void CloseTokens() {
        if(tokenPending!=null){exitAfterCancel=true;tokenPending.Cancel();return;}
        TokenPage.Visibility=Visibility.Collapsed;Page.Visibility=Visibility.Visible;
        TokenButton.Focus();
    }
    async void UpdateTokens() {
        if(tokenPending!=null){tokenPending.Cancel();return;}
        if(demo){TokenStatus.Text="演示模式 · 数据已模拟更新";return;}
        using var stop=tokenPending=new CancellationTokenSource();
        bool site=tokenTab==TokenTab.Center;
        TokenStatus.Text=site?"正在读取本机积分中心…":ModelView?"正在统计本机会话…":"正在读取账户统计…";
        DrawTokens();
        try {
            if(ModelView) {
                var result=site?await TokenUsage.Center(stop.Token):await Task.Run(()=>LocalModels.Scan(Desktop.Home,stop.Token),stop.Token);
                stop.Token.ThrowIfCancellationRequested();
                if(site)center=result;else local=result;
                if(selectedModel!=null&&!ModelNames().Contains(selectedModel))SelectModel(null);
                TokenStatus.Text=$"{(site?"积分中心":"本机")}扫描于 {result.At.LocalDateTime:yyyy-MM-dd HH:mm}";
                return;
            }
            var profiles=tokenTab==TokenTab.Accounts?db.Items.ToArray():new[]{selectedProfile!};
            int done=0,success=0;
            using var pool=new SemaphoreSlim(2);
            await Task.WhenAll(profiles.Select(async p=>{
                await pool.WaitAsync(stop.Token);
                try {
                    var result=await TokenUsage.Account(p,Network,stop.Token);
                    stop.Token.ThrowIfCancellationRequested();
                    var old=p.Tokens;
                    p.Tokens=result;
                    try {db.Save();}
                    catch {p.Tokens=old;throw new Notice("无法保存统计");}
                    p.TokenProblem="";success++;
                } catch(OperationCanceledException) when(stop.IsCancellationRequested){throw;}
                catch(Exception ex){
                    p.TokenProblem=ex switch {
                        Notice n=>n.Message,OperationCanceledException=>"网络超时",
                        HttpRequestException=>"请检查网络或代理",_=>"统计读取失败"
                    };
                } finally {
                    pool.Release();
                    TokenStatus.Text=$"正在读取账户统计  {++done} / {profiles.Length}   ·   Esc 取消";
                }
            }));
            TokenStatus.Text=$"已更新 {success} / {done} 个账号"+(success<done?"  ·  失败时保留上次结果":"");
        } catch(OperationCanceledException) when(stop.IsCancellationRequested){TokenStatus.Text="已取消更新";}
        catch(Exception ex) {
            TokenStatus.Text=site?(ex is HttpRequestException or OperationCanceledException?"积分中心连接失败，请检查本机 17895 端口。":"积分中心数据格式异常。")+
                (center==null?"":$" 显示 {center.At.LocalDateTime:MM-dd HH:mm} 的旧数据。"):
                ModelView?"会话扫描失败，请检查读取权限。"+(local==null?"":" 显示上次结果。"):"未完成账号更新。";
        } finally {
            tokenPending=null;
            if(exitAfterCancel){exitAfterCancel=false;CloseTokens();}
            else DrawTokens();
        }
    }
    void ShowTokens(TokenTab tab) {
        if(tokenTab!=tab){selectedModel=null;byDay=false;}
        tokenTab=tab;
        TokenStatus.Text=demo?"演示模式 · 虚构数据，不联网":tab!=TokenTab.Center?"按需查询 ChatGPT 账户统计，结果按用户与工作区加密保存。":
            center==null?"仅从本机 Agent 积分中心读取汇总，不向它发送登录资料。":$"积分中心扫描于 {center.At.LocalDateTime:yyyy-MM-dd HH:mm}  ·  点「读取中心」更新";
        if(tab==TokenTab.Models&&!demo)TokenStatus.Text=local==null?"按本机时间统计模型用量":$"本机扫描于 {local.At.LocalDateTime:yyyy-MM-dd HH:mm}";
        DrawTokens();
        if(ModelView && Report==null)UpdateTokens();
    }
    void Metric(string label,string value) {
        var stack=new StackPanel{Margin=new Thickness(0,0,8,0)};
        stack.Children.Add(Text(label,13,"#56746C"));
        var figure=Text(value,19,"#145B50",true);
        figure.ToolTip=value;figure.Margin=new Thickness(0,4,0,0);
        stack.Children.Add(figure);TokenSummary.Children.Add(stack);
    }
    void Columns(int[] widths,params string[] labels) {
        TokenHead.ColumnDefinitions.Clear();TokenHead.Children.Clear();
        for(int i=0;i<labels.Length;i++) {
            TokenHead.ColumnDefinitions.Add(new(){Width=new GridLength(widths[i],GridUnitType.Star)});
            var label=Text(labels[i],13,"#537168");
            label.Margin=new Thickness(12,0,0,0);Grid.SetColumn(label,i);TokenHead.Children.Add(label);
        }
    }
    void TokenLine(string[] cells,double share=0,Profile? drill=null,string? tip=null,string? model=null) {
        var grid=new Grid{Height=47};
        for(int i=0;i<cells.Length;i++) {
            grid.ColumnDefinitions.Add(new(){Width=TokenHead.ColumnDefinitions[i].Width});
            var item=Text(cells[i],13,i==1?"#116853":"#244D45",i<=1);
            item.ToolTip=tip??cells[i];item.Margin=new Thickness(12,0,1,0);
            Grid.SetColumn(item,i);grid.Children.Add(item);
        }
        if(share>0) {
            var line=new Grid{Height=3,VerticalAlignment=VerticalAlignment.Bottom,Margin=new Thickness(12,0,10,5)};
            line.ColumnDefinitions.Add(new(){Width=new GridLength(share,GridUnitType.Star)});
            line.ColumnDefinitions.Add(new(){Width=new GridLength(Math.Max(0,1-share),GridUnitType.Star)});
            line.Children.Add(new Border{Background=Paint("#38917B"),CornerRadius=new CornerRadius(1.5)});
            Grid.SetColumn(line,1);grid.Children.Add(line);
        }
        var row=new Border{Child=grid,Background=Brushes.White,Margin=new Thickness(0,0,0,4),CornerRadius=new CornerRadius(7)};
        if(model!=null) {
            var choice=Btn(model+"  ›",()=>SelectModel(model),tip);
            choice.Content=Text(model+"  ›",13,"#116853",true);
            choice.Background=Brushes.Transparent;choice.BorderThickness=new Thickness(0);
            choice.Padding=new Thickness(0);choice.Margin=new Thickness(12,0,4,0);
            choice.HorizontalAlignment=HorizontalAlignment.Left;
            grid.Children.RemoveAt(0);grid.Children.Add(choice);
        }
        if(drill!=null) {
            var go=Btn("每日 ›",()=>{selectedProfile=drill;ShowTokens(TokenTab.Daily);},"按天查看此账号");
            go.IsEnabled=tokenPending==null;
            go.Height=29;go.Margin=new Thickness(3,0,8,0);go.Padding=new Thickness(0);
            Grid.SetColumn(go,cells.Length-1);grid.Children.Add(go);
        }
        TokenRows.Children.Add(row);
    }
    void DrawTokens() {
        TokenScroll.ScrollToTop();TokenRows.Children.Clear();TokenSummary.Children.Clear();
        bool all=tokenTab==TokenTab.Accounts,site=tokenTab==TokenTab.Center;
        foreach(var (button,tab) in new[]{(AccountTab,TokenTab.Accounts),(DailyTab,TokenTab.Daily),(ModelsTab,TokenTab.Models),(CenterTab,TokenTab.Center)}) {
            button.Style=tab==tokenTab?(Style)FindResource("Primary"):(Style)FindResource(typeof(Button));
            button.IsEnabled=tokenPending==null;
        }
        TokenPick.Visibility=all?Visibility.Hidden:Visibility.Visible;
        TokenPick.IsEnabled=tokenPending==null;
        DailyTab.IsEnabled=selectedProfile!=null && tokenPending==null;
        TokenGroup.Visibility=ModelFilter.Visibility=ModelView?Visibility.Visible:Visibility.Collapsed;
        ModelFilter.Content=(selectedModel??"全部模型")+" ▾";
        ModelFilter.IsEnabled=ModelView&&tokenPending==null&&ModelNames().Any();
        TokenGroup.Content=byDay?"按模型查看":"按日期查看";
        TokenRefresh.Content=tokenPending!=null?"取消更新":all?"更新全部":site?"读取中心":ModelView?"重新扫描":"更新账号";
        TokenBack.Content=tokenPending==null?"返回账号":"取消更新并返回";
        TokenRefresh.IsEnabled=ModelView||db.Items.Count>0;
        TokenPickLabel.Text=(ModelView?(channel=="codex-official"?"官方订阅":"其他渠道"):selectedProfile==null?"":Label(selectedProfile))+" ▾";
        TokenPick.ToolTip=TokenPickLabel.Text;
        if(ModelView)DrawModels();
        else if(all)DrawAccountTokens();
        else if(selectedProfile!=null)DrawDaily(selectedProfile);
        if(TokenRows.Children.Count==0) {
            var empty=Text(tokenPending!=null?"正在读取统计…":site&&center==null?"请启动 Agent 积分中心，再点「读取中心」。":
                db.Items.Count==0&&!ModelView?"请先关联一个 Codex 账号。":"所选时间内没有记录，可更新数据或更换日期范围。",14,"#537168");
            empty.Margin=new Thickness(12,20,0,0);TokenRows.Children.Add(empty);
        }
    }
    void DrawAccountTokens() {
        var accounts=db.Items.OrderByDescending(p=>p.User.Key==current).ThenByDescending(p=>p.Tokens?.Sum(Start,Today)).ToList();
        var known=accounts.Where(p=>p.Tokens!=null).ToList();
        var last=known.Select(p=>p.Tokens!.At).DefaultIfEmpty().Max();
        var max=known.Select(p=>p.Tokens!.Sum(Start,Today)).Max();
        Metric("已获取账号",$"{known.Count} / {accounts.Count}");
        var sums=known.Select(p=>p.Tokens!.Sum(Start,Today)).Where(x=>x.HasValue).ToList();
        Metric($"区间合计 · {sums.Count} 个账号",sums.Count==0?"—":sums.Sum(n=>(decimal)n!.Value).ToString("N0"));
        Metric("累计合计",known.Count==0?"—":known.Sum(p=>(decimal)p.Tokens!.Lifetime).ToString("N0"));
        Metric("最近获取",known.Count==0?"—":last.LocalDateTime.ToString("MM-dd HH:mm"));
        TokenNote.Text="按已获取的账号记录相加，含旧值，跨工作区未去重。区间只计返回的日期，累计值不受筛选影响。";
        Columns([25,18,18,14,22,9],"账号","区间 Token","累计 Token","最新数据日","获取状态","");
        foreach(var p in accounts) {
            var t=p.Tokens;
            var sum=t?.Sum(Start,Today);
            string status=p.TokenProblem!=""?(t==null?"":"旧值 · ")+p.TokenProblem:t==null?"未获取":t.At.LocalDateTime.ToString("MM-dd HH:mm");
            TokenLine([(p.User.Key==current?"●  ":"")+p.Caption,Number(sum),Number(t?.Lifetime),
                t?.Daily.Count>0?t.Daily.Keys.Last().ToString("yyyy-MM-dd"):"—",status,""],
                max>0?(sum??0)/(double)max:0,p,$"{Label(p)}\n{p.User.Mail}\n{status}\n区间 {Number(sum)}  ·  累计 {Number(t?.Lifetime)}");
        }
    }
    void DrawDaily(Profile p) {
        var t=p.Tokens;
        var days=t?.Daily.Where(x=>x.Key>=Start&&x.Key<=Today).Reverse().ToList()??[];
        var peak=days.Count>0?days.Max(x=>x.Value):(long?)null;
        var sum=t?.Sum(Start,Today);
        Metric("区间 Token",Number(sum));Metric("账号累计",Number(t?.Lifetime));
        Metric("单日最高",Number(peak));Metric("有记录的日期",days.Count+" 天");
        TokenNote.Text=(p.TokenProblem!=""?p.TokenProblem+"  ·  ":"")+(t==null?"点「更新账号」获取用量。":$"获取于 {t.At.LocalDateTime:yyyy-MM-dd HH:mm}  ·  按账户返回的日期展示，空缺不补零。");
        Columns([28,45,27],"日期","Token","占区间用量");
        foreach(var item in days)TokenLine([item.Key.ToString("yyyy-MM-dd"),Number(item.Value),sum>0?$"{item.Value/(double)sum:P1}":"—"],
            peak>0?item.Value/(double)peak:0);
    }
    void DrawModels() {
        var rows=Report?.Rows.Where(r=>r.Channel==channel&&r.Date>=Start&&r.Date<=Today&&
            (selectedModel==null||r.Model==selectedModel)).ToList()??[];
        var total=TokenRow.Merge(rows);
        Metric("区间 Token",rows.Count>0?Number(total.Total):"—");
        Metric("缓存命中率",total.Hit);Metric("缓存写入",rows.Count>0?Number(total.Write):"—");Metric("请求数",rows.Count>0?Number(total.Requests):"—");
        TokenNote.Text=(selectedModel!=null?$"当前模型  {selectedModel}   ·   ":"")+(Report?.Warnings.Contains(channel)==true?"部分数据缺失。":"")+
            (tokenTab==TokenTab.Models?$"{local?.NoticeText}。按每轮记录的模型统计，可能跨账号。":
            "积分中心汇总可能跨账号，模型与缓存拆分含估算。"+(channel=="codex-official"?center?.NoticeText:"其他渠道含未识别来源。"))+
            (byDay?"":" 点模型名查看每日明细。");
        Columns([22,19,15,17,13,10],byDay?"日期":"模型","总 Token","未命中输入","缓存读取","输出","请求数");
        var groups=rows.GroupBy(x=>byDay?x.Date.ToString("yyyy-MM-dd"):x.Model).Select(g=>(g.Key,T:TokenRow.Merge(g)));
        foreach(var (key,t) in byDay?groups.OrderByDescending(x=>x.Key):groups.OrderByDescending(x=>x.T.Total))
            TokenLine([key,Number(t.Total),Number(t.Input),Number(t.Read),Number(t.Output),Number(t.Requests)],
                total.Total>0?t.Total/(double)total.Total:0,tip:$"{key}  ·  总计 {Number(t.Total)}\n未命中输入 {Number(t.Input)}  ·  缓存读取 {Number(t.Read)}  ·  写入 {Number(t.Write)}\n输出 {Number(t.Output)}  ·  命中率 {t.Hit}  ·  请求 {Number(t.Requests)}",model:byDay?null:key);
    }
}
