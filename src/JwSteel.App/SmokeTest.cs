using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using JwSteel.App.Pages;
using JwSteel.Core;
using JwSteel.Core.Storage;
using JwSteel.Data;

namespace JwSteel.App;

/// <summary>
/// 動作確認用（JwSteel.exe --smoke 図面.jww 出力フォルダ）。一時的なデータで全画面を開き、画面の画像と出力ファイルを残して終了する。
/// 普段のデータ（%LocalAppData%\JwSteel）には触れない。
/// </summary>
public static class SmokeTest
{
    public static bool TryPrepare(string[] args, out string jww, out string outDir)
    {
        jww = outDir = "";
        int i = Array.IndexOf(args, "--smoke");
        if (i < 0 || args.Length < i + 3) return false;
        jww = args[i + 1];
        outDir = Path.GetFullPath(args[i + 2]);
        if (Directory.Exists(outDir)) Directory.Delete(outDir, true);
        Directory.CreateDirectory(outDir);
        AppPaths.DataDirectory = Path.Combine(outDir, "data");
        return true;
    }

    private static T? FindVisual<T>(DependencyObject d) where T : DependencyObject
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = System.Windows.Media.VisualTreeHelper.GetChild(d, i);
            if (c is T t) return t;
            if (FindVisual<T>(c) is { } r) return r;
        }
        return null;
    }

    private static async Task ShotAsync(Window w, string outDir, string name, int delay = 700)
    {
        await Task.Delay(delay);
        w.UpdateLayout();
        var root = (FrameworkElement)w.Content;
        var bmp = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(root);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(Path.Combine(outDir, name + ".png"));
        enc.Save(fs);
    }

    public static async Task RunAsync(MainWindow w, string jww, string outDir)
    {
        var log = new List<string>();
        try
        {
            var store = Services.Store;
            Services.Config.Ui.ExportRoot = Path.Combine(outDir, "out");
            var customer = new Customer { CompanyName = "テスト工務店", Contact = "山田" };
            await store.SaveCustomerAsync(customer);
            var project = new Project { ProjectName = "テスト邸", SiteAddress = "東京都", FloorQuantity = 2, CustomerId = customer.Id };
            await store.SaveProjectAsync(project);

            // 取り込みの画面（解析の過程の表示）で取り込む
            var import = new ImportWindow(project, new[] { jww }, null) { Owner = w };
            import.Show();
            var item = ((IEnumerable<ImportItem>)import.Files.ItemsSource).First();
            item.FloorName = "2F";
            import.StartButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            await ShotAsync(import, outDir, "00-import-running", 1200);
            for (int i = 0; i < 6000 && item.State is "待機" or "解析中…"; i++) await Task.Delay(100);
            log.Add($"import state: {item.State}");
            await ShotAsync(import, outDir, "00-import-replay", 900);
            await ShotAsync(import, outDir, "00-import-done", 9000);
            if (import.ProcessHost.Content is Controls.ParseProcessView view)
                foreach (var line in view.LogLines) log.Add("  | " + line);
            import.Close();
            await Task.Delay(300);

            var projects = new ProjectsPage();
            w.Push(projects, "工事");
            await ShotAsync(w, outDir, "01-projects");

            var floor = (await store.GetFloorsAsync(project.Id)).First();
            var floorPage = new FloorPage(project, floor.Id, false);
            w.Push(floorPage, "階");
            await ShotAsync(w, outDir, "02-floor");

            // 範囲選択 → Enter → 工区のダイアログ → OK、を左半分（A）・右半分（B）で行う
            {
                var all = (await ExportService.LoadModelAsync(project, floor.Id))!.Beams;
                double minX = all.Min(b => b.TopLeft.X) - 1, maxX = all.Max(b => b.TopRight.X) + 1, midX = (minX + maxX) / 2;
                double minY = all.Min(b => Math.Min(b.TopLeft.Y, b.BottomLeft.Y)) - 1, maxY = all.Max(b => Math.Max(b.TopLeft.Y, b.BottomLeft.Y)) + 1;
                async Task ZoneAsync(System.Windows.Rect rect, int index, string shot)
                {
                    int n = floorPage.SelectRange(rect);
                    await ShotAsync(w, outDir, shot + "-selected", 300);
                    // Enter でダイアログ（モーダル）が開くので、開いた後に項目を選んで OK を押す
                    var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
                    timer.Tick += async (_, _) =>
                    {
                        timer.Stop();
                        var dlg = Application.Current.Windows.OfType<Window>().Last(x => x != w && x.IsVisible);
                        var combo = FindVisual<System.Windows.Controls.ComboBox>(dlg)!;
                        log.Add($"zone dialog: \"{dlg.Title}\" items={combo.Items.Count} initial={combo.SelectedIndex}");
                        combo.SelectedIndex = index;
                        await ShotAsync(dlg, outDir, shot + "-dialog", 200);
                        dlg.DialogResult = true;
                    };
                    timer.Start();
                    floorPage.Canvas.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                        PresentationSource.FromVisual(floorPage.Canvas)!, 0, System.Windows.Input.Key.Enter) { RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent });
                    await Task.Delay(600);
                    await ShotAsync(w, outDir, shot + "-done", 300);
                    log.Add($"range {shot}: selected {n}");
                }
                await ZoneAsync(new System.Windows.Rect(new System.Windows.Point(minX, minY), new System.Windows.Point(midX, maxY)), 0, "02a-zone-left");
                await ZoneAsync(new System.Windows.Rect(new System.Windows.Point(midX, minY), new System.Windows.Point(maxX, maxY)), 1, "02b-zone-right");
                var saved = (await ExportService.LoadModelAsync(project, floor.Id))!.Beams;
                log.Add("zones saved: " + string.Join(" ", saved.GroupBy(b => b.Zone == "" ? "未設定" : b.Zone).OrderBy(g => g.Key).Select(g => $"{g.Key}={g.Count()}")));
            }

            // 表示の切替（プリセット・レイヤー）、梁番号の検索、要確認の梁へ移動
            {
                string[] names = { "standard", "zone", "hardware", "dimension" };
                for (int i = 1; i < 4; i++)
                {
                    floorPage.SelectPreset(i);
                    await ShotAsync(w, outDir, "02c-view-" + names[i], 300);
                }
                floorPage.SelectPreset(0);
                floorPage.LayerButton.IsChecked = true;
                await ShotAsync(w, outDir, "02d-view-layers", 400);
                floorPage.LayerButton.IsChecked = false;
                string code = (await ExportService.LoadModelAsync(project, floor.Id))!.Beams.Select(b => b.Code).First(c => c.Length > 0);
                floorPage.Search(code);
                await ShotAsync(w, outDir, "02e-search", 300);
                floorPage.Search("");
                floorPage.StepCheck(+1);
                await ShotAsync(w, outDir, "02f-check-next", 300);
                log.Add($"view: search \"{code}\" selected {floorPage.Beams.SelectedItems.Count}, check label \"{floorPage.CheckLabel.Text}\"");
                floorPage.Canvas.Fit();
                // 「柱」タブ：一覧と、選んだ柱の強調
                int pillars = floorPage.SelectPillars(1);
                await ShotAsync(w, outDir, "02g-pillars", 400);
                log.Add($"pillars: {pillars} rows, selected {floorPage.Pillars.SelectedItems.Count}, tab \"{floorPage.PillarTab.Header}\"");
                floorPage.Tabs.SelectedItem = floorPage.BeamTab;
                floorPage.Canvas.Fit();
            }

            var model = (await ExportService.LoadModelAsync(project, floor.Id))!;
            var beam =model.Beams.Where(b => b.IsAxisAligned && b.Columns.Count >= 4).OrderByDescending(b => b.Length).First();
            var beamPage = new BeamPage(project, model, model.Beams, beam);
            w.Push(beamPage, "梁");
            await ShotAsync(w, outDir, "03-beam");
            int before = beam.Columns.Count;
            var (min, max) = beam.ManualRange();
            beam.AddManualHole(Math.Round((min + max) / 2 + 31), true, true, false, true);
            var col = beam.Columns.OrderBy(c => c.FromStart).First(c => c.Origin != HoleOrigin.Manual);
            beamPage.Move(col, col.FromStart + 12);
            var col2 = beam.Columns.OrderBy(c => c.FromStart).Last(c => c.Origin != HoleOrigin.Manual);
            beamPage.SetFaces(col2, false, col2.Right, true);
            await ShotAsync(w, outDir, "04-beam-edited");
            // 3D 表示（取付けの姿勢 → 列を選択 → 加工機の向き）
            beamPage.View3DToggle.IsChecked = true;
            beamPage.View3DToggle.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            await ShotAsync(w, outDir, "04a-beam-3d");
            beamPage.Columns.SelectedIndex = 1;
            var view3D = FindVisual<Controls.Beam3DView>(beamPage)!;
            view3D.MachineOrientation = true;
            await ShotAsync(w, outDir, "04b-beam-3d-machine");
            view3D.MachineOrientation = false;
            for (int i = 0; i < 16; i++)
                view3D.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, 120) { RoutedEvent = UIElement.MouseWheelEvent });
            await ShotAsync(w, outDir, "04c-beam-3d-zoom");
            beamPage.View3DToggle.IsChecked = false;
            beamPage.View3DToggle.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            await store.SaveBeamAsync(FloorMapper.ToRecord(beam));
            var again = (await ExportService.LoadModelAsync(project, floor.Id))!.Beams.First(b => b.Id == beam.Id);
            log.Add($"beam {beam.Code}: columns {before} -> {beam.Columns.Count}, reloaded {again.Columns.Count}, adjustments {again.Adjustments.Count}, manual {again.Holes.Count(h => h.Origin == HoleOrigin.Manual)}" +
                    $", csv same={again.ToProcessCsv(1, "2F") == beam.ToProcessCsv(1, "2F")}");

            w.Push(new BeamListPage(project), "梁統計");
            await ShotAsync(w, outDir, "05-beamlist");
            var page3D = new View3DPage(project);
            w.Push(page3D, "3D");
            await ShotAsync(w, outDir, "06-3d");
            // 近寄って H 形鋼の断面（フランジ水平・ウェブ鉛直）を確かめる
            for (int i = 0; i < 20; i++)
                page3D.Surface.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, 120) { RoutedEvent = UIElement.MouseWheelEvent });
            await ShotAsync(w, outDir, "06a-3d-zoom");
            // 金物（BG と背面の B、B の対）の形を近くで確かめる
            if (page3D.FocusLinkPart(LinkPartKind.BG)) await ShotAsync(w, outDir, "06b-3d-bg");
            if (page3D.FocusLinkPart(LinkPartKind.BG, 145)) await ShotAsync(w, outDir, "06c-3d-bg-back");
            if (page3D.FocusLinkPart(LinkPartKind.B, 20, 15)) await ShotAsync(w, outDir, "06d-3d-b");
            w.Push(new CustomersPage(), "顧客");
            await ShotAsync(w, outDir, "07-customers");
            w.Push(new MaterialsPage(), "基礎データ");
            await ShotAsync(w, outDir, "08-materials");
            w.Push(new BudgetPage(), "予算");
            await ShotAsync(w, outDir, "09-budget");
            w.Push(new SettingsPage(), "設定");
            await ShotAsync(w, outDir, "10-settings");
            w.Push(new LogPage(), "ログ");
            await ShotAsync(w, outDir, "11-log");

            var root = await ExportService.AllAsync(project);
            log.Add("export root: " + root);
            if (root != null)
                foreach (var f in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
                    log.Add($"  {Path.GetRelativePath(root, f)}  {new FileInfo(f).Length}");
            log.Add("OK");
        }
        catch (Exception ex)
        {
            log.Add("FAILED: " + ex);
        }
        File.WriteAllLines(Path.Combine(outDir, "smoke.log"), log);
        Application.Current.Shutdown();
    }
}
