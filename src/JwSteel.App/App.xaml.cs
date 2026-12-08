using System.Text;
using System.Windows;
using System.Windows.Threading;
using JwSteel.Core.Output;
using JwSteel.Data;
using JwSteel.Data.Export;

namespace JwSteel.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool smoke = SmokeTest.TryPrepare(e.Args, out var smokeJww, out var smokeDir);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        DispatcherUnhandledException += OnUnhandled;
        string templates = Path.Combine(AppContext.BaseDirectory, "Templates");
        JwwExporter.TemplateDirectory = templates;
        ExcelExporter.TemplateDirectory = templates;
        AppLog.Info($"起動（バージョン {AppInfo.Version}）");

        // 配色：これまでの青をアクセント色として使う（テーマはライト固定）
        Wpf.Ui.Appearance.ApplicationAccentColorManager.Apply(System.Windows.Media.Color.FromRgb(0x1F, 0x6F, 0xEB), Wpf.Ui.Appearance.ApplicationTheme.Light);

        // 管理サーバーで利用を停止された端末は、ここで終了する
        if (!smoke && !License.AllowStartup())
        {
            Shutdown();
            return;
        }

        string? error = Services.Connect();
        var window = new MainWindow();
        Services.Shell = window;
        MainWindow = window;
        window.Show();
        window.Start(error);
        // 起動時にデータベースの構造を直したときは知らせる（内容はログに残してある）
        if (Services.Database?.SchemaChanges is { Count: > 0 } changes)
            Ui.Status($"新しい版に合わせてデータベースの構造を更新しました（{changes.Count(c => !c.StartsWith("更新前"))} 件。詳細は「ログ」）。");
        if (smoke) _ = SmokeTest.RunAsync(window, smokeJww, smokeDir);
        else OnlineChecks.Start();
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppLog.Error("未処理の例外", e.Exception);
        string message = "予期しないエラーが発生しました。\n" + e.Exception.GetBaseException().Message;
        try { Dialogs.Ask(MainWindow, message, "エラー", MessageBoxButton.OK, MessageBoxImage.Error); }
        catch { MessageBox.Show(message, "エラー", MessageBoxButton.OK, MessageBoxImage.Error); } // 画面を作れない時は標準のメッセージで知らせる
        e.Handled = true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { AppConfigStore.Save(); } catch { /* 終了時の保存失敗は無視 */ }
        Updater.ApplyOnExit();
        AppLog.Info("終了");
        base.OnExit(e);
    }
}
