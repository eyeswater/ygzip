using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using ShapePath = System.Windows.Shapes.Path;
using YGZip.Setup.Services;

namespace YGZip.Setup;

public partial class SetupWindow : Window
{
    private readonly Installer _installer = new();
    private readonly string[] _args;
    private int _page = 1;
    private const int LastPage = 6;
    private CancellationTokenSource? _cts;
    private bool _installing;

    public SetupWindow(string[] args)
    {
        _args = args;
        InitializeComponent();
        VersionLabel.Text = "v" + Installer.Version;
        BuildComponentCards();
        LoadLicenseTexts();
        PathBox.Text = _installer.InstallDir;
        RefreshPathHint();
        ShowPage(1);
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        DwmInterop.TryApply(this);

        // 自动化截图/测试用：--page N 直接跳到第 N 页。
        if (int.TryParse(_args.FirstOrDefault(a => a.StartsWith("--page=", StringComparison.OrdinalIgnoreCase))?[7..], out var p))
            ShowPage(Math.Clamp(p, 1, LastPage));
    }

    // ═══════════════════════ 组件卡片 ═══════════════════════

    private void BuildComponentCards()
    {
        foreach (var c in _installer.Components)
        {
            var card = new ToggleButton
            {
                Style = (Style)FindResource("ComponentCard"),
                IsChecked = c.Selected,
                Tag = c
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var dot = new Border { Style = (Style)FindResource("CheckDot") };
            var tick = new ShapePath
            {
                Data = Geometry.Parse("M 0,4.5 L 3.5,8 L 9,1.5"),
                Stroke = Brushes.White,
                StrokeThickness = 1.8,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            dot.Child = tick;
            Grid.SetColumn(dot, 0);

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock
            {
                Text = c.Name,
                Style = (Style)FindResource("TextHeadline"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            text.Children.Add(new TextBlock
            {
                Text = c.Description,
                Style = (Style)FindResource("TextCaption"),
                // 说明给两行（30px = 2×LineCaption），不再压成一行：
                // 压成一行会把「完整功能：多页导航、批量操作、主题切换。推荐。」
                // 截成「…主题切」，用户等于看不到这个组件是干什么的。
                // 卡片高度同步从 56 提到 64，两行仍留 4px 余量。
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = 30,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2, 0, 0)
            });
            Grid.SetColumn(text, 2);

            grid.Children.Add(dot);
            grid.Children.Add(text);
            card.Content = grid;

            card.Checked += (_, _) => { c.Selected = true; SyncDot(card, dot, tick, true); RefreshPathHint(); };
            card.Unchecked += (_, _) => { c.Selected = false; SyncDot(card, dot, tick, false); RefreshPathHint(); };

            // 必须显式初始化一次：初始就是选中态时不会触发 Checked 事件，
            // 圆点会停在「未选」的灰描边状态，和实际状态对不上。
            SyncDot(card, dot, tick, c.Selected);

            ComponentHost.Items.Add(card);
        }
    }

    private static void SyncDot(ToggleButton card, Border dot, ShapePath tick, bool on)
    {
        dot.Background = on ? (Brush)card.FindResource("Primary") : Brushes.Transparent;
        dot.BorderBrush = on ? (Brush)card.FindResource("Primary") : (Brush)card.FindResource("Border");
        tick.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// 把纯文本灌进 RichTextBox，逐段设行距，并按结构区分层级。
    /// 直接赋 Text 属性会丢掉行距控制，所以走 Document。
    ///
    /// 结构识别规则（协议与许可文本都是同一套写法）：
    ///   · 「1. 标题」「2. 标题」这类数字编号行 → 小节标题，加粗 + 上间距
    ///   · 「====」「════」整行重复字符 → 丢弃，改用真正的分隔线 Border
    ///   · 空行 → 压缩成 8px 段间距，不再占满一整行行高
    /// 原先标题和正文同字号、分隔线用字符画，读起来像终端输出而不是文档。
    /// </summary>
    private static void FillDocument(RichTextBox box, string text)
    {
        var doc = new FlowDocument { PagePadding = new Thickness(0) };
        var lines = text.Replace("\r\n", "\n").Split('\n');

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();

            // 空行：只留 8px 呼吸间距。
            if (line.Length == 0)
            {
                doc.Blocks.Add(new Paragraph { Margin = new Thickness(0), LineHeight = 8,
                    LineStackingStrategy = LineStackingStrategy.BlockLineHeight });
                continue;
            }

            // 字符画分隔线：换成 1px 真分隔线，宽度跟随文本区。
            if (IsRuleLine(line))
            {
                doc.Blocks.Add(new BlockUIContainer(new Border
                {
                    Height = 1,
                    Margin = new Thickness(0, 10, 0, 10),
                    Background = (Brush)box.FindResource("Hairline")
                }));
                continue;
            }

            var heading = IsHeadingLine(line);
            var run = new Run(line);
            if (heading)
            {
                run.FontWeight = FontWeights.SemiBold;
                run.Foreground = (Brush)box.FindResource("Text");
            }

            doc.Blocks.Add(new Paragraph(run)
            {
                Margin = new Thickness(0, heading && i > 0 ? 10 : 0, 0, 0),
                LineHeight = heading ? 22 : 20,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight
            });
        }

        box.Document = doc;
    }

    /// <summary>整行都是同一个横线类字符（= ═ — 之一），且长度 ≥ 4，才算分隔线。</summary>
    private static bool IsRuleLine(string line)
    {
        if (line.Length < 4) return false;
        var c = line[0];
        if (c is not ('=' or '═' or '—' or '-')) return false;
        return line.All(ch => ch == c);
    }

    /// <summary>「1. 授权范围」这类编号小节标题。</summary>
    private static bool IsHeadingLine(string line)
    {
        var dot = line.IndexOf('.');
        if (dot is <= 0 or > 2) return false;
        for (var i = 0; i < dot; i++)
            if (!char.IsDigit(line[i])) return false;
        return line.Length > dot + 1 && line[dot + 1] == ' ';
    }

    private void LoadLicenseTexts()
    {
        var eula = """
            YGZip 用户协议
            ================

            1. 授权范围
            YGZip 按「现状」提供。你可以免费安装、使用、卸载本软件，包括用于个人和商业用途。

            2. 你的数据
            YGZip 不联网、不收集任何遥测数据。你的压缩包内容、文件名、路径都不会离开本机。
            配置文件与日志只写在 %LOCALAPPDATA%\YGZip\ 下，卸载时可以一并删除。

            3. 系统改动范围
            · 只写当前用户注册表（HKEY_CURRENT_USER），不写系统级注册表，不需要管理员权限。
            · 只在你选择的安装目录内写入文件。
            · 不注册任何开机自启动项，不安装后台服务，不修改系统默认打开方式。
            · 注册的资源管理器右键菜单可以随时在安装选项里取消，或在卸载时移除。

            4. 数据安全
            压缩与解压是有损操作风险的活动。请在处理重要数据前自行备份。
            YGZip 对解压出的文件做 CRC 校验，但不对你的原始数据承担保管责任。

            5. 责任限制
            在法律允许的最大范围内，本软件不提供任何明示或暗示的担保。
            因使用本软件造成的任何数据损失，作者不承担赔偿责任。

            6. 第三方组件
            本软件包含 7-Zip（LGPL）与 MinBit（MIT）等开源组件，其许可全文见下一步。


            ————————————————————————

            点击「我已阅读并同意」表示你接受以上条款。
            """;

        FillDocument(EulaBox, eula);

        var lic = "本软件包含以下开源组件：\n\n";
        lic += "════════════════════════════════════════\n";
        lic += "MinBit — MIT License\n";
        lic += "════════════════════════════════════════\n\n";
        lic += Installer.ReadEmbeddedText("YGZip.Setup.license.minbit.txt");
        lic += "\n\n════════════════════════════════════════\n";
        lic += "7-Zip — GNU LGPL\n";
        lic += "════════════════════════════════════════\n\n";
        lic += Installer.ReadEmbeddedText("YGZip.Setup.license.7zip.txt");
        lic += "\n\n════════════════════════════════════════\n";
        lic += "说明\n";
        lic += "════════════════════════════════════════\n\n";
        lic += "· 7-Zip 主体为 GNU LGPL，可随任意软件自由分发，需保留版权声明与许可全文。\n";
        lic += "· unRAR 条款限制：不得用 7-Zip 的 RAR 解码代码重新实现 RAR 压缩算法。\n";
        lic += "  因此 YGZip 只支持解压 RAR，不支持压缩为 RAR。这是上游限制，不是功能缺失。\n";
        lic += "· 7z.exe 随包原样分发，未作任何修改，未静态链接其代码。\n";
        lic += "· 图标与 Logo 由本项目自绘，不依赖第三方素材。\n";
        lic += "· 字体使用系统自带字体，不打包字体文件。\n";
        FillDocument(LicenseBox, lic);
    }

    // ═══════════════════════ 导航 ═══════════════════════

    private void ShowPage(int page)
    {
        _page = page;
        for (int i = 1; i <= LastPage; i++)
            ((UIElement)FindName("Page" + i)).Visibility = i == page ? Visibility.Visible : Visibility.Collapsed;

        UpdateSteps();
        UpdateButtons();
    }

    private void UpdateSteps()
    {
        // 安装中与完成后，步骤列表整体退到「已完成」，不再指示新的一步。
        var active = Math.Min(_page, 5);
        for (int i = 1; i <= 5; i++)
        {
            var dot = (Border)FindName("Dot" + i);
            var num = (TextBlock)FindName("Num" + i);
            var lab = (TextBlock)FindName("Lab" + i);

            if (i < active || _page >= 6)
            {
                // 已完成：主色描边 + 主色底 + 白勾
                dot.Background = (Brush)FindResource("Primary");
                dot.BorderBrush = (Brush)FindResource("Primary");
                num.Text = "✓";
                num.Foreground = (Brush)FindResource("OnPrimary");
                lab.Foreground = (Brush)FindResource("TextSubtle");
            }
            else if (i == active)
            {
                // 当前：主色实心
                dot.Background = (Brush)FindResource("Primary");
                dot.BorderBrush = (Brush)FindResource("Primary");
                num.Text = i.ToString();
                num.Foreground = (Brush)FindResource("OnPrimary");
                lab.Foreground = (Brush)FindResource("Text");
                lab.FontWeight = FontWeights.SemiBold;
            }
            else
            {
                dot.Background = Brushes.Transparent;
                dot.BorderBrush = (Brush)FindResource("Border");
                num.Text = i.ToString();
                num.Foreground = (Brush)FindResource("Muted");
                lab.Foreground = (Brush)FindResource("Muted");
                lab.FontWeight = FontWeights.Normal;
            }
        }
    }

    private void UpdateButtons()
    {
        BackButton.Visibility = _page > 1 && _page < 5 && !_installing ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.Visibility = _page is 1 or 4 ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.Content = _page == 4 ? "取消" : "取消";

        switch (_page)
        {
            case 1:
                NextButton.Content = "开始安装";
                NextButton.IsEnabled = true;
                break;
            case 2:
            case 3:
                NextButton.Content = "下一步";
                NextButton.IsEnabled = (_page == 2 ? EulaAgree.IsChecked : LicenseAgree.IsChecked) == true;
                break;
            case 4:
                NextButton.Content = "安装";
                NextButton.IsEnabled = _installer.HasSelection && PathOk();
                break;
            case 5:
                NextButton.Content = _installing ? "安装中…" : "下一步";
                NextButton.IsEnabled = !_installing;
                break;
            case 6:
                NextButton.Content = "完成";
                NextButton.IsEnabled = true;
                break;
        }

        // 安装进行中不允许关窗，避免留下半截安装。
        if (_installing)
        {
            NextButton.IsEnabled = false;
            BackButton.Visibility = Visibility.Collapsed;
        }
    }

    private bool PathOk() => _installer.ValidateInstallDir(PathBox.Text).Ok;

    private void Agree_Changed(object sender, RoutedEventArgs e) => UpdateButtons();

    private void Path_Changed(object sender, TextChangedEventArgs e)
    {
        _installer.InstallDir = PathBox.Text;
        RefreshPathHint();
        UpdateButtons();
    }

    private void RefreshPathHint()
    {
        var (ok, reason) = _installer.ValidateInstallDir(PathBox.Text);
        if (!ok)
        {
            PathHint.Text = reason;
            PathHint.Foreground = (Brush)FindResource("Danger");
            return;
        }

        var need = _installer.EstimatedBytes;
        var (enough, free) = _installer.CheckFreeSpace();
        var needText = FormatBytes(need);
        if (!enough)
        {
            PathHint.Text = $"空间不足：需要约 {needText}，可用 {FormatBytes(free)}。";
            PathHint.Foreground = (Brush)FindResource("Danger");
            return;
        }

        PathHint.Text = $"需要约 {needText}，当前可用 {FormatBytes(free)}。";
        PathHint.Foreground = (Brush)FindResource("Muted");
    }

    private static string FormatBytes(long n) =>
        n >= 1L << 30 ? $"{n / (double)(1 << 30):0.0} GB"
        : n >= 1L << 20 ? $"{n / (double)(1 << 20):0.0} MB"
        : n >= 1024 ? $"{n / 1024.0:0.0} KB" : $"{n} B";

    // ═══════════════════════ 事件 ═══════════════════════

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        // 用 WinForms 的 FolderBrowserDialog：WPF 没有原生目录选择器，
        // 而 UseWindowsForms=true 已经引入了它，不必再装第三方包。
        using var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "选择 YGZip 的安装位置",
            UseDescriptionForTitle = true,
            SelectedPath = PathBox.Text,
            ShowNewFolderButton = true
        };
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            PathBox.Text = dlg.SelectedPath;
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_page > 1 && !_installing) ShowPage(_page - 1);
    }

    private async void Next_Click(object sender, RoutedEventArgs e)
    {
        switch (_page)
        {
            case 1: ShowPage(2); break;
            case 2: ShowPage(3); break;
            case 3: ShowPage(4); break;
            case 4: await StartInstallAsync(); break;
            case 5: ShowPage(6); break;
            case 6: Finish(); break;
        }
    }

    private async Task StartInstallAsync()
    {
        _installer.InstallDir = PathBox.Text;
        _installer.CreateDesktopShortcut = OptDesktop.IsChecked == true;
        _installer.CreateStartMenuShortcut = OptStartMenu.IsChecked == true;
        _installer.RegisterShellMenu = OptShell.IsChecked == true;

        _installing = true;
        _cts = new CancellationTokenSource();
        ShowPage(5);
        UpdateButtons();

        var progress = new Progress<InstallProgress>(p =>
        {
            Bar.Value = p.Percent;
            PercentText.Text = p.Percent + "%";
            PhaseText.Text = p.Phase;
            FileText.Text = p.CurrentFile;
        });

        var result = await _installer.InstallAsync(progress, _cts.Token);
        _installing = false;

        if (result.Ok)
        {
            DonePath.Text = result.InstallDir;
            if (result.Warnings.Count > 0)
            {
                WarnCard.Visibility = Visibility.Visible;
                WarnText.Text = string.Join("\n", result.Warnings.Select(w => "· " + w));
            }
            ShowPage(6);
        }
        else
        {
            PhaseText.Text = result.Message;
            FileText.Text = "";
            MessageBox.Show(result.Message, "安装失败", MessageBoxButton.OK, MessageBoxImage.Error);
            ShowPage(4);
        }
        UpdateButtons();
    }

    private void Finish()
    {
        if (OptLaunch.IsChecked == true)
        {
            // 扁平目录：exe 直接在安装根下。
            // 按用户装了什么依次找，找不到就不启动（安装器正常退出）。
            var exe = Path.Combine(DonePath.Text, "ygz-pro.exe");
            if (!File.Exists(exe)) exe = Path.Combine(DonePath.Text, "ygz-std.exe");
            if (!File.Exists(exe)) exe = Path.Combine(DonePath.Text, "ygz-lite.exe");
            if (File.Exists(exe))
            {
                try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true }); }
                catch { /* 启动失败不该阻止安装器正常退出 */ }
            }
        }
        Close();
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (_installing)
        {
            var r = MessageBox.Show("安装正在进行，确定要中止吗？\n中止后可能留下不完整的安装。",
                "中止安装", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (r != MessageBoxResult.Yes) return;
            _cts?.Cancel();
        }
        Close();
    }
}
