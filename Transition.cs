namespace Mistline;

internal sealed class Transition(
    Func<RunningClient> inspect, Action<Instance> stopHelper,Action<Instance> stopDesktop,
    Action launch,Func<bool> occupied) {
    internal static readonly Transition Windows=new(Client.Inspect,Client.ExitHelper,Client.Exit,Client.Start,Client.Occupied);

    static FileStream Hold(string folder,string name){
        string path=Path.Combine(folder,name);
        if(File.Exists(path) && (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
            throw new Notice("登录锁文件是链接，已停止。");
        return new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    }

    public string Run(Cabinet db,Profile target,string file,byte[] original,RunningClient plan,Action<string> progress) {
        var source=LocalId.From(original);
        void CheckFiles() {
            if(!db.Items.Contains(target) || LocalId.From(target.Login)!=target.User || target.User.Key==source.Key)
                throw new Notice("目标账号已变化，请重新选择。");
            if(!File.ReadAllBytes(file).SequenceEqual(original))throw new Notice("当前登录已更新，请重新确认。");
        }
        void VerifyClient(Instance? helper) {
            var now=inspect();
            now.Check();
            if(now.App!=plan.App || now.Helper!=helper)throw new Notice("客户端或切换器已变化，请重新确认。");
        }
        CheckFiles();VerifyClient(plan.Helper);
        if(plan.Helper is Instance helper) {
            progress("正在等待 CodexSwitch 空闲退出…");
            stopHelper(helper);
            VerifyClient(null);
        }
        CheckFiles();
        bool closed=false;
        try {
            if(plan.App is Instance app) {
                progress("正在请求 Codex 正常退出，请留意客户端的保存提示…");
                stopDesktop(app);
                closed=true;
            }
            progress("正在核对账号并保存原登录…");
            var folder=Path.GetDirectoryName(file)!;
            using var first=Hold(folder,"auth.lock");
            using var second=Hold(folder,"auth.json.lock");
            CheckFiles();
            db.Activate(target,file,original,occupied);
        } catch(Exception error) {
            if(closed && File.ReadAllBytes(file).SequenceEqual(original) && !occupied()) {
                try {launch();}
                catch {throw new Notice("登录未更改，恢复原窗口未确认。请检查任务栏。");}
                throw new Notice("切换未完成，已重新打开原账号。"+(error is Notice?error.Message:"请检查文件占用或权限。"));
            }
            throw;
        }
        if(!closed)return "登录文件已切换。";
        progress("已切换登录文件，正在重新打开 Codex…");
        try{
            launch();
            if(LocalId.From(File.ReadAllBytes(file)).Key!=target.User.Key)
                return "客户端已打开，但登录状态发生变化。请核对实际账号，勿重复切换。";
            return "已重新打开 Codex，本地账号与工作区匹配。请在客户端确认在线状态。";
        }catch{return "登录文件已切换，尚未确认窗口就绪。请检查任务栏或从开始菜单打开 Codex，勿重复切换。";}
    }
}
