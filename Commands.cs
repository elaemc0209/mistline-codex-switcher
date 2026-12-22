using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
namespace Mistline;

public partial class Desk {
    static string Friendly(Exception e)=>e switch {
        Notice n=>n.Message, OperationCanceledException=>"操作取消或超时",
        TimeoutException=>"检测客户端窗口超时。请恢复 Codex 工作窗口后重试。",
        System.Runtime.InteropServices.COMException=>"无法检查客户端进程或菜单。请恢复 Codex 工作窗口后重试。",
        UnauthorizedAccessException=>"没有访问权限，检查本地文件权限。",
        IOException=>"文件正被使用或写入失败，请检查磁盘和登录状态。",
        _=>"请求失败，请检查 Codex 版本和本地登录状态。"
    };
    void Dismiss() {
        ProxyPanel.Visibility=Visibility.Collapsed;
        Shade.Visibility=Visibility.Collapsed;Page.IsEnabled=true;escape=null;Actions.Children.Clear();
        Edit.Clear();Search.Focus();
    }
    void Dialog(string title,string body,string accept,Action action,string? extra=null,Action? other=null,bool input=false) {
        ProxyPanel.Visibility=Visibility.Collapsed;
        Page.IsEnabled=false;Shade.Visibility=Visibility.Visible;
        Heading.Text=title;Detail.Text=body;DetailScroll.ScrollToTop();EditBox.Visibility=input?Visibility.Visible:Visibility.Collapsed;
        Actions.Children.Clear();
        escape=()=>{if(working)pending?.Cancel();else Dismiss();};
        var back=Btn("取消",escape);
        if(accept!="知道了") Actions.Children.Add(back);
        void Choice(string name,Action a,bool primary) {
            var b=Btn(name,()=>{try {a();}catch(Exception e){Error(e);}});
            b.Margin=new Thickness(10,0,0,0);b.Padding=new Thickness(16,0,16,0);
            if(primary)b.Style=(Style)FindResource("Primary");
            Actions.Children.Add(b);
        }
        if(extra!=null)Choice(extra,other!,false);
        Choice(accept,action,true);
        if(input)Edit.Focus();else ((Button)Actions.Children[0]).Focus();
    }
    void EditProxy() {
        Dialog("代理设置","自动模式沿用官方 CLI 的网络设置。手动模式仅影响山岚的额度刷新和登录请求，请使用可信代理。","保存",SaveProxy,"测试连接",TestProxy);
        ProxyPanel.Visibility=Visibility.Visible;
        var saved=proxy??ProxySettings.Automatic;
        AutoProxy.IsChecked=!saved.Manual;
        ManualProxy.IsChecked=saved.Manual;
        Endpoint.Items.Clear();
        foreach(var address in saved.Endpoints)Endpoint.Items.Add(address);
        Endpoint.Text=saved.Endpoints.FirstOrDefault()??"";
        ProxyHint.Text=demo?"演示模式不联网，也不会写入本机设置。":"保存后下次请求生效。可从下拉列表选择最近 10 个地址。";
        ((Button)Actions.Children[1]).SetBinding(IsEnabledProperty,new System.Windows.Data.Binding("IsChecked"){Source=ManualProxy});
    }
    void RemoveEndpoint() {
        if(!Endpoint.Items.Contains(Endpoint.Text)){ProxyHint.Text="请从下拉列表选择要移除的地址。";return;}
        Endpoint.Items.Remove(Endpoint.Text);
        Endpoint.Text=Endpoint.Items.Count>0?(string)Endpoint.Items[0]:"";
        if(Endpoint.Items.Count==0)AutoProxy.IsChecked=true;
        ProxyHint.Text="保存后移除该地址。";
    }
    ProxySettings Draft()=>ProxySettings.Create(ManualProxy.IsChecked==true,Endpoint.Text,Endpoint.Items.Cast<string>());
    void SaveProxy() {
        try {
            var updated=Draft();
            if(!demo)updated.Save(Desktop.Root);
            proxy=updated;
            Dismiss();Draw();Tell(demo?"已模拟保存代理设置":"代理设置已保存，下次刷新或登录时生效。");
        } catch(Notice e){ProxyHint.Text=e.Message;}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){ProxyHint.Text="无法保存代理设置，请检查目录写入权限。";}
    }
    async void TestProxy() {
        if(demo){ProxyHint.Text="演示模式不会发起网络请求。";return;}
        using var stop=pending=new CancellationTokenSource();
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        working=true;
        ProxyPanel.IsEnabled=false;Actions.IsEnabled=false;
        ProxyHint.Text="正在通过代理连接 ChatGPT…   Esc 取消";
        try {ProxyHint.Text=await ProxySettings.Test(Endpoint.Text,timeout.Token);}
        catch(OperationCanceledException){ProxyHint.Text=stop.IsCancellationRequested?"已取消连接测试。":"连接超时，请检查代理和网络。";}
        catch(Exception e){ProxyHint.Text=Friendly(e);}
        finally {working=false;pending=null;ProxyPanel.IsEnabled=true;Actions.IsEnabled=true;}
    }
    void Error(Exception e) {
        Tell(Friendly(e));
        Dialog("操作未完成",Friendly(e),"知道了",Dismiss);
    }
    void Commit(string status) {
        if(!demo)db.Save();
        Dismiss();Identify();Draw();Tell(status);
    }
    void Rename(Profile p) {
        Dialog("编辑备注",p.User.Mail+"\n"+(p.AccountName.Length>0?"留空将显示账号姓名「"+p.AccountName+"」。":"未读取到账号姓名，留空将显示邮箱前缀。"),"保存",()=>{
            var old=p.Label;
            try {p.Label=Edit.Text.Trim();Commit("备注已保存");}
            catch {p.Label=old;throw;}
        },input:true);
        Edit.Text=p.Label;Edit.SelectAll();
    }
    void Details(Profile p)=>Dialog("账号详情",$"姓名   {(p.AccountName==""?"未提供":p.AccountName)}\n备注   {(p.Label==""?"无":p.Label)}\n邮箱   {p.User.Mail}\n工作区指纹   {p.User.Workspace}\n套餐   {(p.Plan==""?"未知":p.Plan)}\n最近更新   {p.Usage?.At.LocalDateTime.ToString("MM-dd HH:mm:ss")??"无"}\n{p.Problem}","知道了",Dismiss);
    void Forget(Profile p) {
        Dialog("从山岚移除？",p.User.Mail+"   ·   "+p.User.Workspace+"\n将删除本工具保存的登录副本和备注。当前 Codex 登录保持不变，已授予的访问权限仍然有效。","确认移除",()=>{
            db.Items.Remove(p);
            try {Commit("已从账号库移除");}catch{db.Items.Add(p);throw;}
        });
    }
    void Connect() {
        if(demo){Tell("演示模式不会读取真实账号");return;}
        Dialog("关联当前 Codex 登录","读取默认目录的登录文件，在本机加密保存一份副本。刷新时将通过官方 CLI 联网查询，窗口打开或收至托盘时每 5 分钟更新。请仅关联你有权使用的账号。","关联并刷新",()=>{
            var p=db.Put(Desktop.Current());Search.Clear();Commit("已关联当前账号");RefreshAll(p);
        });
    }
    void SignIn() {
        if(demo){Tell("演示模式无法连接登录服务");return;}
        Dialog("添加另一个账号","将通过官方 CLI 在独立目录发起登录。请核对浏览器中的邮箱和工作区，登录后将加密保存并定期查询额度。不会切换当前 Codex 登录。","获取登录链接",()=>LoginAsync());
    }
    async void LoginAsync() {
        using var lease=new EventWaitHandle(false,EventResetMode.ManualReset,Exclusive,out bool first);
        if(!first){Error(new Notice("切换器正忙，请稍后再登录。"));return;}
        working=true;
        using var stop=pending=new CancellationTokenSource(TimeSpan.FromMinutes(10));
        Detail.Text="正在连接官方 CLI…";
        Actions.Children.Clear();Actions.Children.Add(Btn("取消",()=>stop.Cancel()));
        try {
            using var scratch=new Scratch();
            using(var client=await Bridge.Open(scratch.Home,stop.Token,Network)){
                await client.Login(url=>{
                    void OpenWeb()=>Process.Start(new ProcessStartInfo(url){UseShellExecute=true});
                    void Copy(){
                        var data=new DataObject();
                        data.SetData(DataFormats.UnicodeText,url);
                        data.SetData("ExcludeClipboardContentFromMonitorProcessing",new MemoryStream([1,0,0,0]));
                        Clipboard.SetDataObject(data,true);
                        Detail.Text="链接已复制。请在本机浏览器打开，切勿分享。登录后请清空剪贴板。";
                    }
                    Dialog("等待浏览器授权","请在本机浏览器登录。链接含临时授权信息，请勿分享。10 分钟内未完成将自动取消。","打开浏览器",OpenWeb,"复制链接",Copy);
                });
                var bytes=File.ReadAllBytes(scratch.FileName);
                var id=LocalId.From(bytes);
                var plan=await client.Check(id);
                stop.Token.ThrowIfCancellationRequested();
                var final=File.ReadAllBytes(scratch.FileName);
                if(LocalId.From(final)!=id) throw new Notice("账号变化，已取消");
                var p=db.Put(final);p.Plan=plan;
                Search.Clear();Commit("登录成功，账号已保存。");next=DateTimeOffset.UtcNow;
            }
        }catch(OperationCanceledException){Dismiss();Tell("登录已取消或超时");}
        catch(Exception e){Error(e);}
        finally {working=false;pending=null;Draw();}
    }
    const string Exclusive=@"Local\Mistline_Codex_Switch";
    async void ApplySwitch(Profile p,byte[] bytes,RunningClient plan) {
        using var lease=new EventWaitHandle(false,EventResetMode.ManualReset,Exclusive,out bool first);
        if(!first){Error(new Notice("其他切换器正在工作，请等待完成。"));return;}
        working=true;
        escape=null;Actions.Children.Clear();
        Heading.Text="正在切换账号"; Detail.Text="检查当前登录与进程…";
        try {
            var status=await Task.Run(()=>Transition.Windows.Run(db,p,Desktop.Active,bytes,plan,
                text=>Dispatcher.Invoke(()=>{Detail.Text=text;})));
            Identify();Dismiss();Tell(status);
            if(plan.App==null) {
                Dialog("登录文件已更新",p.User.Mail+"\n启动后请核对账号和工作区。","打开 Codex",OpenClient);
            } else if(current!=p.User.Key || !status.StartsWith("已重新打开"))Dialog("请核对 Codex",status,"知道了",Dismiss);
        } catch(Exception ex) {Identify();Error(ex);}
        finally {working=false;Draw();}
    }

    async void OpenClient(){
        working=true;escape=null;Actions.Children.Clear();Detail.Text="正在打开 Codex…";
        try{await Task.Run(Client.Start);Dismiss();Tell("已打开 Codex，请核对账号与工作区。");}
        catch{Error(new Notice("登录文件已更新，未确认启动。请检查已打开的窗口，或从开始菜单打开 Codex。"));}
        finally{working=false;Draw();}
    }

    internal async void Switch(Profile p) => await ReviewSwitch(p);
    async Task<bool> ReviewSwitch(Profile p) {
        if(refreshing) {
            pending?.Cancel();
            Tell("正在停止额度查询…");
            await refreshDone!.Task;
        }
        if(working || !Page.IsEnabled)return false;
        try {
            var bytes=demo?Array.Empty<byte>():Desktop.Current();
            var source=demo?null:LocalId.From(bytes);
            var active=db.Items.FirstOrDefault(x=>x.User.Key==(source?.Key??current));
            var from=source??active?.User;
            var fromName=active?.Caption??LocalId.ReadName(bytes);
            RunningClient plan=new(null,null,[]);
            if(!demo) {
                working=true;Page.IsEnabled=false;
                try {
                    plan=await Task.Run(Client.Inspect).WaitAsync(TimeSpan.FromSeconds(8));
                    plan.Check();
                    if(plan.App is Instance app && !await Task.Run(()=>Client.Locate(app.Id)!=null).WaitAsync(TimeSpan.FromSeconds(8)))
                        throw new Notice("请先从托盘恢复 Codex 工作窗口，再重新选择账号。");
                }finally{working=false;Page.IsEnabled=true;}
            }
            string message=demo?"仅模拟列表变化。":
                (plan.Helper!=null?"将请求 CodexSwitch 空闲退出。两款工具的账号列表独立维护。\n":"")+
                (plan.App!=null?"将正常退出并重开 Codex。请先保存草稿，等待所有任务结束，运行中的任务可能中断。":"将备份当前登录并切换，之后可打开 Codex。")+
                "\n项目和历史共用。";
            Dialog("确认切换账号",$"从   {fromName}\n{from?.Mail}   ·   {from?.Workspace}\n\n到   {p.Caption}\n{p.User.Mail}   ·   {p.User.Workspace}\n\n"+message,
                plan.App!=null?"切换并重启":"确认切换",()=>{
                if(demo){current=p.User.Key;Commit("已模拟切换");return;}
                ApplySwitch(p,bytes,plan);
            });
            return true;
        } catch(Exception e){Error(e);return false;}
    }

    bool refreshing;
    TaskCompletionSource? refreshDone;

    async Task ReadOne(Profile p,CancellationToken stop) {
        bool live=File.Exists(Desktop.Active) && LocalId.From(Desktop.Current()).Key==p.User.Key;
        using var sandbox=live?null:new Scratch();
        var file=live?Desktop.Active:sandbox!.FileName;
        if(!live)File.WriteAllBytes(file,p.Login);
        try {
            using var bridge=await Bridge.Open(live?Desktop.Home:sandbox!.Home,stop,Network);
            p.Plan=await bridge.Check(p.User);
            var data=await bridge.Call("account/rateLimits/read");
            var limits=Limits.Parse(data);
            if(LocalId.From(File.ReadAllBytes(file))!=p.User)throw new Notice("账号已变化");
            p.Usage=limits;p.Problem="";
        } finally {
            if(File.Exists(file)){
                var bytes=File.ReadAllBytes(file);
                if(LocalId.From(bytes)==p.User) {p.Login=bytes;db.Save();}
            }
        }
    }
    async void RefreshAll(Profile? only) {
        if(working||db.Items.Count==0)return;
        if(demo) {Tell("模拟额度已更新");return;}
        if(proxy==null){Tell("请先修正代理设置，再刷新额度。");return;}
        using var lease=new EventWaitHandle(false,EventResetMode.ManualReset,Exclusive,out bool first);
        if(!first){Tell("正在切换账号，本轮暂停刷新。");return;}
        Identify();
        var now=DateTimeOffset.UtcNow;
        var jobs=db.Items.Where(x=>(only==null||x==only)&&retry.GetValueOrDefault(x.User.Key)<=now).ToList();
        if(jobs.Count==0){Tell("请稍候再刷新，同一账号至少间隔 15 秒。");return;}
        working=true;
        refreshing=true;refreshDone=new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop=pending=new CancellationTokenSource();
        var pause=ThreadPool.RegisterWaitForSingleObject(lease,(_,_)=>{
            try{stop.Cancel();}catch(ObjectDisposedException){}
        },null,Timeout.Infinite,true);
        int done=0,fail=0;
        Draw();Tell($"正在刷新  0 / {jobs.Count}   ·   Esc 取消");
        using var pool=new SemaphoreSlim(2);
        try {
            await Task.WhenAll(jobs.Select(async p=>{
                await pool.WaitAsync(stop.Token);
                try {
                    using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(75));
                    await ReadOne(p,timeout.Token);
                } catch(Exception ex) {
                    fail++;p.Problem=ex is OperationCanceledException?(stop.IsCancellationRequested?"未更新":"查询超时"):Friendly(ex);
                } finally {
                    retry[p.User.Key]=DateTimeOffset.UtcNow.AddSeconds(15);
                    pool.Release();
                    Tell($"正在刷新  {++done} / {jobs.Count}   ·   Esc 取消");
                }
            }));
        } catch(OperationCanceledException){}
        finally {
            pause.Unregister(null);
            refreshing=false;refreshDone!.TrySetResult();
            working=false;pending=null;next=DateTimeOffset.UtcNow.AddMinutes(5);
            Tell(stop.IsCancellationRequested?"已取消刷新":$"{DateTime.Now:HH:mm}   ·   已更新 {done-fail} 个账号"+(fail>0?$"   ·   {fail} 个未更新，查看账号详情":""));
            Identify();Draw();
        }
    }
}
