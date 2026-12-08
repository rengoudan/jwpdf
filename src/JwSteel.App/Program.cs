using System.Diagnostics;
using System.Runtime.InteropServices;
using Velopack;

namespace JwSteel.App;

public static class Program
{
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    private const int SwRestore = 9;

    [STAThread]
    public static void Main(string[] args)
    {
        // インストール・更新・アンインストールの時は、ここで必要な処理をして終了する。必ず最初に呼ぶ。
        VelopackApp.Build().Run();

        // 同時に 2 つ起動しない（同じデータベースファイルへの書き込みと、更新時のファイルの入れ替えがぶつかるため）。
        // 動作確認（--smoke）は別のデータで動くので対象外。
        bool smoke = args.Contains("--smoke");

        // 試験用：データの場所を変える（普段のデータに触れずに、インストールや更新を試すため）
        if (Environment.GetEnvironmentVariable("JWSTEEL_DATA") is { Length: > 0 } data) JwSteel.Data.AppPaths.DataDirectory = Path.GetFullPath(data);
        using var mutex = new Mutex(true, @"Local\JwSteel.App.SingleInstance", out bool first);
        if (!first && !smoke)
        {
            ActivateRunning();
            return;
        }

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }

    /// <summary>すでに動いている JwSteel の画面を前に出す</summary>
    private static void ActivateRunning()
    {
        try
        {
            using var me = Process.GetCurrentProcess();
            foreach (var p in Process.GetProcessesByName(me.ProcessName))
            {
                using (p)
                {
                    if (p.Id == me.Id || p.MainWindowHandle == IntPtr.Zero) continue;
                    if (IsIconic(p.MainWindowHandle)) ShowWindow(p.MainWindowHandle, SwRestore);
                    SetForegroundWindow(p.MainWindowHandle);
                    return;
                }
            }
        }
        catch
        {
            // 前に出せなくても、2 つ目は起動しない
        }
    }
}
