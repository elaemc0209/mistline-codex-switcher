using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

namespace Mistline;

// Retain the start time as well as the PID across the confirmation dialog.
internal readonly record struct Instance(int Id,long Birth);
internal record RunningClient(Instance? App,Instance? Helper,int[] Outside) {
    public void Check() {
        if(Outside.Length!=0)throw new Notice("独立 CLI 或残留进程仍在运行（PID "+string.Join("、",Outside.Take(4))+"）。请等相关任务结束后再试。");
    }
}

internal static class Client {
    const string Family="OpenAI.Codex_2p2nqsd0c76g0";
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int GetPackageFamilyName(IntPtr process,ref uint length,StringBuilder name);
    static bool Packaged(Process p) {
        uint length=256;
        var family=new StringBuilder((int)length);
        int result=GetPackageFamilyName(p.Handle,ref length,family);
        if(result==15700)return false;
        if(result!=0)throw new Notice("无法验证桌面客户端的应用包。");
        return family.ToString().Equals(Family,StringComparison.OrdinalIgnoreCase);
    }
    static Instance Stamp(Process p)=>new(p.Id,p.StartTime.ToFileTimeUtc());
    static Process Exact(Instance app) {
        var p=Process.GetProcessById(app.Id);
        if(!p.HasExited && Stamp(p)==app)return p;
        p.Dispose();
        throw new Notice("进程已变化，请重新确认。");
    }

    internal record Entry(Instance Stamp,int Parent,bool App,bool Helper,bool Custom);
    internal static RunningClient Classify(List<Entry> entries) {
        var apps=entries.Where(e=>e.App).ToList();
        var main=apps.Where(e=>!apps.Any(parent=>parent.Stamp.Id==e.Parent)).ToList();
        var helpers=entries.Where(e=>e.Helper).ToList();
        if(main.Count>1 || helpers.Count>1 || apps.Count>0 && main.Count==0)
            throw new Notice("检测到多个实例或不完整的进程树，请关闭多余实例后重试。");
        if(main.Any(e=>e.Custom))throw new Notice("检测到独立配置或未退出的子进程，已停止切换。");
        var outside=entries.Where(e=>!e.App && !e.Helper &&
            !apps.Any(a=>a.Stamp.Id==e.Parent) && !helpers.Any(h=>h.Stamp.Id==e.Parent))
            .Select(e=>e.Stamp.Id).ToArray();
        return new(main.SingleOrDefault()?.Stamp,helpers.SingleOrDefault()?.Stamp,outside);
    }

    public static RunningClient Inspect() {
        using var me=Process.GetCurrentProcess();
        dynamic locator=Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator",true)!)!;
        dynamic service=locator.ConnectServer(".", @"root\cimv2");
        var list=new List<Entry>();
        string query=$"SELECT ProcessId, ParentProcessId, Name, CommandLine FROM Win32_Process WHERE SessionId={me.SessionId} AND (Name='ChatGPT.exe' OR Name='codex.exe' OR Name='CodexSwitch.exe')";
        foreach(dynamic row in service.ExecQuery(query)) {
            dynamic fields=row.Properties_;
            int id=Convert.ToInt32(fields.Item("ProcessId").Value);
            try {
                using var proc=Process.GetProcessById(id);
                string exe=proc.ProcessName;
                bool helper=exe.Equals("CodexSwitch",StringComparison.OrdinalIgnoreCase);
                bool app=exe.Equals("ChatGPT",StringComparison.OrdinalIgnoreCase);
                if(app && !Packaged(proc))continue;
                string args=fields.Item("CommandLine").Value??"";
                bool custom=app && (args.Length==0 || args.Contains("--user-data-dir",StringComparison.OrdinalIgnoreCase)
                                    || args.Contains("--type=",StringComparison.OrdinalIgnoreCase));
                if(!proc.HasExited) list.Add(new Entry(Stamp(proc),Convert.ToInt32(fields.Item("ParentProcessId").Value),app,helper,custom));
            }catch(ArgumentException){} // process ended during the snapshot
        }
        return Classify(list);
    }
    public static bool Occupied(){
        var state=Inspect();
        return state.App!=null || state.Helper!=null || state.Outside.Length>0;
    }
    static readonly string[] ProfileNames=["打开个人资料菜单","打开账号菜单","打开账户菜单","開啟個人資料選單","Open profile menu","Open account menu","Profile menu"];
    static AutomationElement? Element(AutomationElement parent,int pid,ControlType type,params string[] labels) {
        var choices=labels.Select(n=>(Condition)new PropertyCondition(AutomationElement.NameProperty,n,PropertyConditionFlags.IgnoreCase)).ToArray();
        var condition=new AndCondition(new PropertyCondition(AutomationElement.ProcessIdProperty,pid),
            new PropertyCondition(AutomationElement.ControlTypeProperty,type),new PropertyCondition(AutomationElement.IsEnabledProperty,true),
            new PropertyCondition(AutomationElement.IsOffscreenProperty,false),new OrCondition(choices));
        return parent.FindFirst(TreeScope.Descendants,condition);
    }
    internal static (AutomationElement Window,AutomationElement Menu)? Locate(int pid) {
        var owned=new PropertyCondition(AutomationElement.ProcessIdProperty,pid);
        foreach(AutomationElement win in AutomationElement.RootElement.FindAll(TreeScope.Children,owned)) {
            try{
                if(win.Current.NativeWindowHandle==0 || win.Current.IsOffscreen)continue;
                var menu=Element(win,pid,ControlType.MenuItem,"文件","File","檔案","文件(F)","File (F)");
                if(menu!=null && Element(win,pid,ControlType.Button,ProfileNames)!=null)return (win,menu);
            }catch(ElementNotAvailableException){}
        }
        return null;
    }
    // 退出改由隐藏的 PowerShell 完成：不经过 UI 自动化，不受窗口最小化或菜单展开状态影响。
    // 先向该进程的所有顶层窗口投递 WM_CLOSE，让客户端正常保存状态；超时仍未退出再结束该进程树。
    internal static void SilentExit(int pid) {
        string taskkill=Path.Combine(Environment.SystemDirectory,"taskkill.exe");
        string script=$$"""
            $ErrorActionPreference='Stop'
            Add-Type -TypeDefinition @'
            using System;
            using System.Runtime.InteropServices;
            public static class MistlineQuietClose {
                delegate bool EnumProc(IntPtr h, IntPtr l);
                [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
                [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
                [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
                public static void Send(uint target) {
                    EnumWindows((h, l) => {
                        uint p; GetWindowThreadProcessId(h, out p);
                        if (p == target) PostMessage(h, 0x0010, IntPtr.Zero, IntPtr.Zero);
                        return true;
                    }, IntPtr.Zero);
                }
            }
            '@
            [MistlineQuietClose]::Send({{pid}})
            $p=Get-Process -Id {{pid}} -ErrorAction SilentlyContinue
            if($p -and -not $p.WaitForExit(3000)){ & '{{taskkill}}' /PID {{pid}} /T /F | Out-Null }
            """;
        var info=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe")) {
            UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden
        };
        info.ArgumentList.Add("-NoProfile");
        info.ArgumentList.Add("-NonInteractive");
        info.ArgumentList.Add("-EncodedCommand");
        info.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));
        using var shell=Process.Start(info)!;
        if(!shell.WaitForExit(20000)){try{shell.Kill();}catch{}throw new Notice("退出请求超时，未更换登录。");}
    }

    public static void ExitHelper(Instance helper){
        using var p=Exact(helper);
        if(!EventWaitHandle.TryOpenExisting(@"Local\CodexSwitch_v2_ExitWhenIdle",out var request))
            throw new Notice("旧切换器不支持空闲退出，请从其管理页退出。");
        using(request)request.Set();
        if(!p.WaitForExit(5000))throw new Notice("CodexSwitch 正忙或正在等待确认，未关闭 Codex。");
        var clock=Stopwatch.StartNew();
        while(clock.ElapsedMilliseconds<3000 && Inspect().Outside.Length>0)Thread.Sleep(180);
    }
    public static void Exit(Instance app) {
        using var p=Exact(app);
        if(p.HasExited || !Packaged(p))throw new Notice("客户端已变化，未请求退出。");
        SilentExit(app.Id);
        if(!p.WaitForExit(45000))throw new Notice("客户端尚未退出，未更换登录。");
        var clock=Stopwatch.StartNew();
        while(Occupied()) {
            if(clock.Elapsed.TotalSeconds>15)throw new Notice("后台进程仍在运行，未更换登录。");
            Thread.Sleep(300);
        }
    }
    public static void Start(){
        if(Occupied())throw new Notice("已有客户端或后台进程，请检查当前窗口。");
        using var shell=Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),
            @"shell:AppsFolder\"+Family+"!App"){UseShellExecute=false});
        var clock=Stopwatch.StartNew();
        while(clock.Elapsed.TotalSeconds<35){
            Thread.Sleep(500);
            if(Inspect().App is Instance app && Task.Run(()=>Locate(app.Id)!=null)
                .WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult())return;
        }
        throw new Notice("尚未确认 Codex 窗口就绪，请检查任务栏。");
    }
}
