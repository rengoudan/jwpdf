using System.Net.Http;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using JwSteel.Data;
using Microsoft.Win32;
using Velopack;
using Velopack.Sources;

namespace JwSteel.App;

/// <summary>この実行ファイルの版・配布の管理サーバー・端末コード</summary>
public static class AppInfo
{
    /// <summary>版の番号（1.2.0 の形）</summary>
    public static string Version { get; } = ReadVersion();

    /// <summary>配布の管理サーバー（ビルド時に埋め込む）。空なら更新の確認も端末の登録もしない。</summary>
    public static string ServerUrl { get; } = (typeof(AppInfo).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "UpdateServerUrl")?.Value ?? "").Trim().TrimEnd('/');

    public static bool HasServer => ServerUrl != "";

    private static string? _machineCode;

    /// <summary>
    /// 端末コード（XXXXX-XXXXX-XXXXX-XXXXX）。Windows の端末 ID から作るので、入れ直しても同じ値になる。
    /// 管理サーバーにはこの値で登録され、停止／再開もこの値で指定する。
    /// </summary>
    public static string MachineCode => _machineCode ??= BuildMachineCode();

    private static string ReadVersion()
    {
        string v = typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        int plus = v.IndexOf('+');
        return plus >= 0 ? v[..plus] : v;
    }

    private static string BuildMachineCode()
    {
        string? id = null;
        try
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            id = key?.GetValue("MachineGuid") as string;
        }
        catch
        {
            // 読めない時は下の予備の ID を使う
        }
        if (string.IsNullOrWhiteSpace(id))
        {
            var config = Services.Config.Update;
            if (string.IsNullOrWhiteSpace(config.FallbackMachineId))
            {
                config.FallbackMachineId = Guid.NewGuid().ToString("N");
                try { AppConfigStore.Save(); } catch { /* 次の保存で残る */ }
            }
            id = config.FallbackMachineId;
        }
        string hex = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("JwSteel.Machine.v1|" + id!.Trim().ToLowerInvariant())), 0, 10);
        return string.Join("-", Enumerable.Range(0, 4).Select(i => hex.Substring(i * 5, 5)));
    }
}

/// <summary>管理サーバーの返事（/api/client/checkin）</summary>
public sealed class CheckInResult
{
    public bool Enabled { get; set; } = true;
    public string Message { get; set; } = "";
    public string LatestVersion { get; set; } = "";
    public string MinSupportedVersion { get; set; } = "";
    public bool MustUpdate { get; set; }
    public string Notice { get; set; } = "";
}

/// <summary>
/// 端末の登録と、利用の停止／再開の確認。
/// 起動のたびに端末コードを管理サーバーへ送る（初回に登録され、既定は利用可）。サーバー側で停止された端末は使えなくなる。
/// つながらない時は最後に確かめた結果に従う（停止中の端末は、つながって再開を確かめるまで使えない）。
/// </summary>
public static class License
{
    private static readonly HttpClient Http = CreateClient();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("JwSteel/" + AppInfo.Version);
        return http;
    }

    /// <summary>端末コードを送り、結果を返す。つながらない・返事がおかしい時は null。</summary>
    public static async Task<CheckInResult?> CheckInAsync()
    {
        if (!AppInfo.HasServer) return null;
        try
        {
            var body = new
            {
                machineCode = AppInfo.MachineCode,
                hostName = Environment.MachineName,
                appVersion = AppInfo.Version,
                channel = Services.Config.Update.Channel,
            };
            using var response = await Http.PostAsJsonAsync(AppInfo.ServerUrl + "/api/client/checkin", body).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                AppLog.Warn($"管理サーバーの返事が正しくありません（{(int)response.StatusCode}）");
                return null;
            }
            return await response.Content.ReadFromJsonAsync<CheckInResult>(Json).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            AppLog.Warn("管理サーバーにつながりません: " + ex.GetBaseException().Message);
            return null;
        }
    }

    /// <summary>結果を設定に覚える（つながらない時に使う）。変わった時だけ保存する。</summary>
    public static void Remember(CheckInResult result)
    {
        var config = Services.Config.Update;
        string message = result.Enabled ? "" : result.Message;
        if (config.Enabled == result.Enabled && config.DisabledMessage == message) return;
        config.Enabled = result.Enabled;
        config.DisabledMessage = message;
        try { AppConfigStore.Save(); } catch (Exception ex) { AppLog.Warn("設定を保存できません: " + ex.Message); }
        AppLog.Info(result.Enabled ? "この端末の利用が再開されました" : "この端末の利用が停止されました");
    }

    public static string DisabledText()
    {
        string message = Services.Config.Update.DisabledMessage;
        if (string.IsNullOrWhiteSpace(message)) message = "このパソコンでの利用は停止されています。販売元にお問い合わせください。";
        return message + "\n\n端末コード: " + AppInfo.MachineCode;
    }

    /// <summary>
    /// 起動時（画面を出す前）。前回「停止」だった端末は、再開されたことを確かめられた時だけ起動を続ける。
    /// 起動してよければ true。
    /// </summary>
    public static bool AllowStartup()
    {
        if (!AppInfo.HasServer || Services.Config.Update.Enabled) return true;
        // 画面のスレッドで待つので、通信は別のスレッドで行う
        var result = Task.Run(CheckInAsync).GetAwaiter().GetResult();
        if (result != null) Remember(result);
        if (Services.Config.Update.Enabled) return true;
        Dialogs.Ask(null, DisabledText(), "JwSteel", MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }
}

public enum UpdateState
{
    /// <summary>まだ確認していない</summary>
    Idle,
    /// <summary>更新できない（開発中のビルド、またはインストールしていないコピー）</summary>
    Unavailable,
    Checking,
    UpToDate,
    Downloading,
    /// <summary>ダウンロード済み。再起動するか、終了した時に入れ替わる。</summary>
    Ready,
    Failed,
}

/// <summary>更新の確認・ダウンロード・適用（Velopack）。更新元は管理サーバーの /feed/{種類}。</summary>
public static class Updater
{
    private static UpdateManager? _manager;
    private static UpdateInfo? _pending;

    public static UpdateState State { get; private set; } = UpdateState.Idle;
    public static string Message { get; private set; } = "";
    /// <summary>見つかった新しい版（無ければ空）</summary>
    public static string NewVersion { get; private set; } = "";
    /// <summary>新しい版の説明（管理サーバーに書いた更新内容）</summary>
    public static string Notes { get; private set; } = "";
    /// <summary>状態が変わった（画面のスレッドで呼ばれる）</summary>
    public static event Action? Changed;

    private static void Set(UpdateState state, string message)
    {
        State = state;
        Message = message;
        Changed?.Invoke();
    }

    /// <summary>更新の種類を変えた時：ダウンロード済みのものを捨てて、確認し直せるようにする</summary>
    public static void Reset()
    {
        if (State is UpdateState.Checking or UpdateState.Downloading) return;
        _manager = null;
        _pending = null;
        NewVersion = Notes = "";
        Set(UpdateState.Idle, "");
    }

    /// <summary>新しい版があればダウンロードまで行う。画面のスレッドから呼ぶ。</summary>
    public static async Task CheckAsync()
    {
        if (State is UpdateState.Checking or UpdateState.Downloading or UpdateState.Ready) return;
        if (!AppInfo.HasServer)
        {
            Set(UpdateState.Unavailable, "このビルドには更新元が設定されていません（開発用）。");
            return;
        }
        try
        {
            string channel = Services.Config.Update.Channel == UpdateConfig.ChannelBeta ? UpdateConfig.ChannelBeta : UpdateConfig.ChannelStable;
            var manager = new UpdateManager(new SimpleWebSource($"{AppInfo.ServerUrl}/feed/{channel}"), new UpdateOptions { ExplicitChannel = channel });
            if (!manager.IsInstalled)
            {
                Set(UpdateState.Unavailable, "インストールしたものだけが更新できます。インストーラーから入れ直してください。");
                return;
            }
            Set(UpdateState.Checking, "更新を確認しています…");
            var info = await manager.CheckForUpdatesAsync();
            if (info == null)
            {
                Set(UpdateState.UpToDate, $"最新の版です（{AppInfo.Version}）。");
                return;
            }
            NewVersion = info.TargetFullRelease.Version.ToString();
            Notes = info.TargetFullRelease.NotesMarkdown ?? "";
            AppLog.Info($"新しい版 {NewVersion} をダウンロードします");
            Set(UpdateState.Downloading, $"バージョン {NewVersion} をダウンロードしています…");
            var dispatcher = Application.Current.Dispatcher;
            await manager.DownloadUpdatesAsync(info, percent => dispatcher.BeginInvoke(() =>
            {
                if (State == UpdateState.Downloading) Set(UpdateState.Downloading, $"バージョン {NewVersion} をダウンロードしています… {percent}%");
            }));
            _manager = manager;
            _pending = info;
            AppLog.Info($"新しい版 {NewVersion} の準備ができました");
            Set(UpdateState.Ready, $"バージョン {NewVersion} の準備ができました。再起動するか、終了した時に更新されます。");
        }
        catch (Exception ex)
        {
            AppLog.Warn("更新を確認できません: " + ex.GetBaseException().Message);
            Set(UpdateState.Failed, "更新を確認できませんでした: " + ex.GetBaseException().Message);
        }
    }

    /// <summary>ダウンロード済みの版に入れ替えて、すぐに起動し直す（この呼び出しでアプリは終了する）。</summary>
    public static void RestartNow()
    {
        if (_manager == null || _pending == null) return;
        try { AppConfigStore.Save(); } catch { /* 終了時の保存失敗は無視 */ }
        AppLog.Info($"更新のため再起動します（{AppInfo.Version} → {NewVersion}）");
        _manager.ApplyUpdatesAndRestart(_pending);
    }

    /// <summary>アプリの終了時：ダウンロード済みの版があれば、終了後に入れ替える（起動し直さない）。</summary>
    public static void ApplyOnExit()
    {
        if (_manager == null || _pending == null) return;
        try
        {
            AppLog.Info($"終了後に更新します（{AppInfo.Version} → {NewVersion}）");
            _manager.WaitExitThenApplyUpdates(_pending, silent: true, restart: false);
        }
        catch (Exception ex)
        {
            AppLog.Warn("終了時の更新を始められません: " + ex.Message);
        }
    }
}

/// <summary>起動後と一定時間ごとに、端末の確認 → お知らせ → 更新の確認を順に行う。</summary>
public static class OnlineChecks
{
    private static DispatcherTimer? _timer;
    private static bool _running;

    public static void Start()
    {
        if (!AppInfo.HasServer) return;
        _ = RunAsync();
        // 起動したままのパソコンでも、停止や新しい版が届くようにする
        _timer = new DispatcherTimer { Interval = TimeSpan.FromHours(6) };
        _timer.Tick += (_, _) => _ = RunAsync();
        _timer.Start();
    }

    private static async Task RunAsync()
    {
        if (_running) return;
        _running = true;
        try
        {
            var result = await License.CheckInAsync();
            if (result != null)
            {
                License.Remember(result);
                if (!result.Enabled)
                {
                    _timer?.Stop();
                    Ui.Warn(License.DisabledText(), "JwSteel");
                    Application.Current.Shutdown();
                    return;
                }
                ShowNotice(result.Notice);
                if (result.MustUpdate)
                {
                    await ForceUpdateAsync(result.MinSupportedVersion);
                    return;
                }
            }
            await Updater.CheckAsync();
            if (Updater.State == UpdateState.Ready) Ui.Status(Updater.Message);
        }
        catch (Exception ex)
        {
            AppLog.Error("オンラインの確認に失敗しました", ex);
        }
        finally { _running = false; }
    }

    private static void ShowNotice(string notice)
    {
        notice = notice.Trim();
        var config = Services.Config.Update;
        if (notice == config.LastNotice) return;
        config.LastNotice = notice;
        try { AppConfigStore.Save(); } catch { /* 次の保存で残る */ }
        if (notice != "") Ui.Info(notice, "お知らせ");
    }

    /// <summary>この版が使えなくなった時：更新して起動し直す。更新できなければ終了する。</summary>
    private static async Task ForceUpdateAsync(string minVersion)
    {
        AppLog.Warn($"この版（{AppInfo.Version}）は使えなくなりました。必要な版: {minVersion} 以上");
        await Updater.CheckAsync();
        if (Updater.State == UpdateState.Ready)
        {
            Ui.Info($"このバージョン（{AppInfo.Version}）は使えなくなりました。\nバージョン {Updater.NewVersion} に更新して起動し直します。", "更新");
            Updater.RestartNow();
            return;
        }
        if (Updater.State == UpdateState.UpToDate) return; // 管理サーバーに必要な版がまだ無い。使い続けられるようにしておく。
        _timer?.Stop();
        Ui.Warn($"このバージョン（{AppInfo.Version}）は使えなくなりました。バージョン {minVersion} 以上が必要です。\n\n" +
                $"{Updater.Message}\n\n最新のインストーラー: {AppInfo.ServerUrl}/download/latest", "更新");
        Application.Current.Shutdown();
    }
}
