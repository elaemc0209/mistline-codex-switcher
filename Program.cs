using System.Windows;
namespace Mistline;

internal static class Program {
    internal const string Product="Mistline for Codex";
    [STAThread]
    static int Main(string[] args) {
        if(args.Length>0 && args[0] is "--quota" or "--review-switch")
            return LocalInterface.Run(args).GetAwaiter().GetResult();
        bool check=args.SequenceEqual(new[]{"--check"});
        bool demo=check||args.SequenceEqual(new[]{"--demo"});
        using var guard=new Mutex(true,@"Local\Mistline_5f329974"+(check?"_Check":demo?"_Demo":""),out var first);
        if(!first) {MessageBox.Show("山岚已在运行，请从任务栏或托盘打开。",Product);return 0;}
        try {
            var app=new Application();
            var window=new Desk(demo);
            using var stop=new CancellationTokenSource();
            if(!demo) {
                window.Loaded+=(_,_)=>_ = LocalInterface.Listen(window,stop.Token);
                window.Closed+=(_,_)=>stop.Cancel();
            }
            if(check) {
                window.ShowInTaskbar=false;
                window.ShowActivated=false;
                window.WindowStartupLocation=WindowStartupLocation.Manual;
                window.Left=-10000;window.Top=-10000;
                window.ContentRendered+=(_,_)=>app.Shutdown(window.Rows.Children.Count==6?0:2);
            }
            return app.Run(window);
        } catch {
            if(check)return 1;
            MessageBox.Show("无法打开山岚。请检查本机账号库与 Windows 用户权限。请勿删除现有账号库。",Product);
            return 1;
        }
    }
}
