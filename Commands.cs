using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
namespace Mistline;

public partial class Desk {
    static string Friendly(Exception e)=>e switch {
        Notice n=>n.Message, OperationCanceledException=>"操作取消或超时",
        UnauthorizedAccessException=>"没有访问权限，检查本地文件权限。",
        IOException=>"文件正被使用或写入失败，请检查磁盘和登录状态。",
        _=>"请求失败，请检查 Codex 版本和本地登录状态。"
    };
    void Dismiss() {
        Shade.Visibility=Visibility.Collapsed;Page.IsEnabled=true;escape=null;Actions.Children.Clear();
        Edit.Clear();Search.Focus();
    }
    void Dialog(string title,string body,string accept,Action action,string? extra=null,Action? other=null,bool input=false) {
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
        working=true;
        using var stop=pending=new CancellationTokenSource(TimeSpan.FromMinutes(10));
        Detail.Text="正在连接官方 CLI…";
        Actions.Children.Clear();Actions.Children.Add(Btn("取消",()=>stop.Cancel()));
        try {
            using var scratch=new Scratch();
            using(var client=await Bridge.Open(scratch.Home,stop.Token)){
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
    internal void Switch(Profile p) {
        if(working)return;
        try {
            var bytes=demo?Array.Empty<byte>():Desktop.Current();
            var source=demo?null:LocalId.From(bytes);
            var active=db.Items.FirstOrDefault(x=>x.User.Key==(source?.Key??current));
            var from=source??active?.User;
            var fromName=active?.Caption??LocalId.ReadName(bytes);
            Dialog("确认切换账号",$"从   {fromName}\n{from?.Mail}   ·   {from?.Workspace}\n\n到   {p.Caption}\n{p.User.Mail}   ·   {p.User.Workspace}\n\n"+
                (demo?"仅模拟列表变化。":"请保存工作并完全退出 Codex、CLI 和旧切换器。确认后会备份当前登录并替换默认登录文件。项目和历史共用。"),"确认切换",()=>{
                if(demo){current=p.User.Key;Commit("已模拟切换");return;}
                db.Activate(p,Desktop.Active,bytes,Desktop.Busy);
                Commit("登录文件已切换，在线状态请在客户端中确认。");
                Dialog("登录文件已更新",p.User.Mail+"\n启动后请核对账号和工作区。","打开 Codex",()=>{
                    Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),
                        @"shell:AppsFolder\OpenAI.Codex_2p2nqsd0c76g0!App"){UseShellExecute=false});
                    Dismiss();
                });
            });
        } catch(Exception e){Error(e);}
    }

    async Task ReadOne(Profile p,CancellationToken stop) {
        bool live=File.Exists(Desktop.Active) && LocalId.From(Desktop.Current()).Key==p.User.Key;
        using var sandbox=live?null:new Scratch();
        var file=live?Desktop.Active:sandbox!.FileName;
        if(!live)File.WriteAllBytes(file,p.Login);
        try {
            using var bridge=await Bridge.Open(live?Desktop.Home:sandbox!.Home,stop);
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
        Identify();
        var now=DateTimeOffset.UtcNow;
        var jobs=db.Items.Where(x=>(only==null||x==only)&&retry.GetValueOrDefault(x.User.Key)<=now).ToList();
        if(jobs.Count==0){Tell("请稍候再刷新，同一账号至少间隔 15 秒。");return;}
        working=true;
        using var stop=pending=new CancellationTokenSource();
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
                    fail++;p.Problem=ex is OperationCanceledException?"未更新":Friendly(ex);
                } finally {
                    retry[p.User.Key]=DateTimeOffset.UtcNow.AddSeconds(15);
                    pool.Release();
                    Tell($"正在刷新  {++done} / {jobs.Count}   ·   Esc 取消");
                }
            }));
        } catch(OperationCanceledException){}
        finally {
            working=false;pending=null;next=DateTimeOffset.UtcNow.AddMinutes(5);
            Tell(stop.IsCancellationRequested?"已取消刷新":$"{DateTime.Now:HH:mm}   ·   已更新 {done-fail} 个账号"+(fail>0?$"   ·   {fail} 个未更新，查看账号详情":""));
            Identify();Draw();
        }
    }
}
