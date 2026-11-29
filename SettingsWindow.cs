using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace CampusNetHelper
{
    /// <summary>
    /// 设置窗口：自动化、开机自启、关于。
    /// </summary>
    public class SettingsWindow : Window
    {
        private readonly MainWindow owner;
        private CheckBox chkAutoReconnect;
        private CheckBox chkSilent;
        private CheckBox chkCloseToTray;
        private CheckBox chkNightQuiet;
        private TextBox txtQuietStart;
        private TextBox txtQuietEnd;
        private CheckBox chkTimeOff;
        private TextBox txtTimeOffStart;
        private TextBox txtTimeOffEnd;
        /// <summary>检查更新开关（C5）。它跟连接行为完全无关，所以单独存、不进 ApplySettings 那串参数。</summary>
        private CheckBox chkCheckUpdate;
        /// <summary>验证码样本采集开关（C9）。同上，单独存。</summary>
        private CheckBox chkCaptchaSample;
        /// <summary>网页认证「自动填验证码并提交」开关（2026-10-12）。同上，单独存。</summary>
        private CheckBox chkAutoSubmit;
        /// <summary>「开机自动连接」开关（2026-10-13 海辰要求）。同上，单独存。</summary>
        private CheckBox chkPortalAutoConnect;
        /// <summary>「登录完成后」那两个单选项的容器 —— 只在开机自动连接开着时可点。</summary>
        private StackPanel panelPortalCloseOpts;
        private TextBox txtInterval;
        private CheckBox chkKeepAlive;
        private TextBox txtKeepAlive;
        private TextBlock lblKeepAliveHint;
        private ComboBox cmbTheme;
        private TextBlock lblThemeHint;
        private Button btnAutostart;
        private TextBlock lblAutostart;

        // 认证方式
        private RadioButton rbDial;
        private RadioButton rbPortal;
        private TextBlock lblAuthHint;
        private StackPanel panelPortalOpts;
        private RadioButton rbPortalAuto;
        private RadioButton rbPortalKeep;

        // 4 个标签页容器与导航按钮
        private readonly System.Collections.Generic.List<Button> _tabButtons =
            new System.Collections.Generic.List<Button>();
        private readonly System.Collections.Generic.List<UIElement> _tabPages =
            new System.Collections.Generic.List<UIElement>();
        private int _activeTab = 0;

        /// <summary>
        /// 装载配置期间置 true —— 这期间控件的赋值会触发变更事件，
        /// 不挡住的话会在窗口刚打开时反写一遍配置（还可能弹校验失败的框）。
        /// </summary>
        private bool _loading = false;

        /// <summary>自动保存的节流定时器：连点几下只写一次盘。</summary>
        private System.Windows.Threading.DispatcherTimer _autoSaveTimer;

        /// <summary>顶部那行"已自动保存 ✓"提示。</summary>
        private TextBlock lblAutoSaveHint;

        public SettingsWindow(MainWindow ownerWindow)
        {
            owner = ownerWindow;

            Title = "设置";
            Width = 580;
            Height = 590;
            MinWidth = 540;
            MinHeight = 480;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new SolidColorBrush(Theme.WindowBg);
            FontFamily = new FontFamily(MainWindow.FontUi);
            FontSize = 13;

            BuildUi();
            LoadFromOwner();
            HookAutoSave();          // 改动即存 —— 不用再滚到底找「保存」
            RefreshAutostartState();
            SwitchTab(0);

            Closing += delegate(object s, System.ComponentModel.CancelEventArgs e)
            {
                if (_autoSaveTimer != null && _autoSaveTimer.IsEnabled)
                {
                    _autoSaveTimer.Stop();
                    AutoSaveNow();
                }
            };
        }

        private void BuildUi()
        {
            var root = new Grid { Margin = new Thickness(18, 14, 18, 16) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // 0 自动保存提示
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // 1 标签导航条
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });  // 2 内容区

            lblAutoSaveHint = new TextBlock
            {
                Text = "改动会自动保存，改完直接关闭窗口即可。",
                FontSize = 12,
                Foreground = new SolidColorBrush(Theme.Accent),
                Margin = new Thickness(0, 0, 0, 10)
            };
            Grid.SetRow(lblAutoSaveHint, 0);
            root.Children.Add(lblAutoSaveHint);

            var navBar = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 0, 0, 12)
            };
            string[] tabTitles = new string[] { "连接方式", "自动与定时", "启动与外观", "关于与更新" };
            for (int i = 0; i < tabTitles.Length; i++)
            {
                int idx = i;
                var tb = MainWindow.MakeGhostButton(tabTitles[i], delegate() { SwitchTab(idx); });
                tb.FontSize = 12;
                tb.Padding = new Thickness(14, 6, 14, 6);
                if (i > 0) tb.Margin = new Thickness(8, 0, 0, 0);
                _tabButtons.Add(tb);
                navBar.Children.Add(tb);
            }
            Grid.SetRow(navBar, 1);
            root.Children.Add(navBar);

            var contentHost = new Grid();
            contentHost.Children.Add(BuildTabConnection());
            contentHost.Children.Add(BuildTabAutomation());
            contentHost.Children.Add(BuildTabStartupAndTheme());
            contentHost.Children.Add(BuildTabAbout());
            Grid.SetRow(contentHost, 2);
            root.Children.Add(contentHost);

            Content = root;
        }

        private void SwitchTab(int index)
        {
            _activeTab = index;
            for (int i = 0; i < _tabPages.Count; i++)
            {
                _tabPages[i].Visibility = (i == index) ? Visibility.Visible : Visibility.Collapsed;
            }
            for (int i = 0; i < _tabButtons.Count; i++)
            {
                Button b = _tabButtons[i];
                bool active = (i == index);
                b.Background = new SolidColorBrush(active ? Theme.Accent : Theme.GlassCard);
                b.Foreground = new SolidColorBrush(active ? Theme.OnAccent : Theme.TextPrimary);
                b.BorderBrush = new SolidColorBrush(active ? Theme.Accent : Theme.GlassBorder);
            }
        }

        private ScrollViewer WrapTabScroll(StackPanel stack)
        {
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Visibility = Visibility.Collapsed
            };
            scroll.Content = stack;
            _tabPages.Add(scroll);
            return scroll;
        }

        private static Border MakeSettingCard(UIElement child)
        {
            return new Border
            {
                Background = new SolidColorBrush(Theme.GlassCard),
                BorderBrush = new SolidColorBrush(Theme.GlassBorder),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 12, 14, 14),
                Margin = new Thickness(0, 0, 0, 12),
                Child = child
            };
        }

        private UIElement BuildTabConnection()
        {
            var stack = new StackPanel();
            var authPanel = new StackPanel();

            rbDial = new RadioButton
            {
                Content = "系统拨号（宽带连接）",
                GroupName = "AuthMode",
                Foreground = new SolidColorBrush(Theme.TextPrimary),
                FontSize = 13
            };
            rbDial.Checked += delegate(object s, RoutedEventArgs e) { OnAuthModeChanged(); };
            authPanel.Children.Add(rbDial);
            authPanel.Children.Add(HintLine("上网账号密码保存在本机，开机可以静默自动连接，掉线自动重连。"));

            rbPortal = new RadioButton
            {
                Content = "网页认证（打开认证页面登录）",
                GroupName = "AuthMode",
                Foreground = new SolidColorBrush(Theme.TextPrimary),
                FontSize = 13,
                Margin = new Thickness(0, 14, 0, 0)
            };
            rbPortal.Checked += delegate(object s, RoutedEventArgs e) { OnAuthModeChanged(); };
            authPanel.Children.Add(rbPortal);
            authPanel.Children.Add(HintLine("打开学校认证网页自动填表，认验证码并提交；拔插网线后也会自动刷新认证页。"));

            // 网页认证专属设置（原来散在顶部和底部的关于区，现在全部集中收在这里）
            panelPortalOpts = new StackPanel { Margin = new Thickness(20, 12, 0, 0) };

            chkAutoSubmit = MakeCheck("自动识别验证码并提交（一键登录不用再点网页里的登录）", true);
            chkAutoSubmit.Margin = new Thickness(0, 0, 0, 8);
            chkAutoSubmit.ToolTip = "打开后：填账号密码 → 自动识别验证码 → 自动点「登录」（没过会自动换图重试，最多 3 次）。\n"
                + "关掉则只帮你填账号密码，验证码和登录按钮自己点。";
            panelPortalOpts.Children.Add(chkAutoSubmit);

            chkPortalAutoConnect = MakeCheck("开机自动打开认证页并登录", true);
            chkPortalAutoConnect.Margin = new Thickness(0, 0, 0, 0);
            chkPortalAutoConnect.ToolTip = "打开后：每次开机自动打开认证页完成登录（夜间免打扰时段内不弹）。\n"
                + "关掉后：开机只在后台静默待命，需要上网时点主页「一键认证」。";
            panelPortalOpts.Children.Add(chkPortalAutoConnect);

            panelPortalCloseOpts = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            panelPortalCloseOpts.Children.Add(new TextBlock
            {
                Text = "登录完成后：",
                FontSize = 11,
                Foreground = new SolidColorBrush(Theme.TextMuted),
                Margin = new Thickness(0, 0, 0, 6)
            });

            rbPortalAuto = new RadioButton
            {
                Content = "自动关闭认证窗口",
                GroupName = "PortalStartup",
                Foreground = new SolidColorBrush(Theme.TextPrimary),
                FontSize = 12
            };
            panelPortalCloseOpts.Children.Add(rbPortalAuto);

            rbPortalKeep = new RadioButton
            {
                Content = "窗口保持打开，方便反复使用",
                GroupName = "PortalStartup",
                Foreground = new SolidColorBrush(Theme.TextPrimary),
                FontSize = 12,
                Margin = new Thickness(0, 6, 0, 0)
            };
            panelPortalCloseOpts.Children.Add(rbPortalKeep);
            panelPortalOpts.Children.Add(panelPortalCloseOpts);
            authPanel.Children.Add(panelPortalOpts);

            lblAuthHint = HintLine("");
            lblAuthHint.Margin = new Thickness(0, 12, 0, 0);
            authPanel.Children.Add(lblAuthHint);

            stack.Children.Add(MakeSettingCard(authPanel));
            return WrapTabScroll(stack);
        }

        private UIElement BuildTabAutomation()
        {
            var stack = new StackPanel();

            // 1) 重连与保活
            var cardConn = new StackPanel();
            cardConn.Children.Add(SectionTitle("重连与保活"));

            chkAutoReconnect = MakeCheck("断线或拔插网线后自动重连", true);
            cardConn.Children.Add(chkAutoReconnect);

            var rowIv = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(24, 8, 0, 0) };
            rowIv.Children.Add(new TextBlock
            {
                Text = "检测间隔（秒）",
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Theme.TextMuted),
                FontSize = 11
            });
            txtInterval = new TextBox
            {
                Width = 70,
                Margin = new Thickness(8, 0, 0, 0),
                Background = new SolidColorBrush(Theme.FieldBg),
                Foreground = new SolidColorBrush(Theme.TextPrimary),
                BorderBrush = new SolidColorBrush(Theme.GlassBorder),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 5, 8, 5),
                CaretBrush = new SolidColorBrush(Theme.TextPrimary)
            };
            rowIv.Children.Add(txtInterval);
            cardConn.Children.Add(rowIv);

            chkKeepAlive = MakeCheck("保持连接活跃（防学校空闲下线）", true);
            chkKeepAlive.Margin = new Thickness(0, 12, 0, 0);
            cardConn.Children.Add(chkKeepAlive);

            var rowKa = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(24, 8, 0, 0) };
            rowKa.Children.Add(new TextBlock
            {
                Text = "心跳间隔（分钟）",
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Theme.TextMuted),
                FontSize = 11
            });
            txtKeepAlive = new TextBox
            {
                Width = 70,
                Margin = new Thickness(8, 0, 0, 0),
                Background = new SolidColorBrush(Theme.FieldBg),
                Foreground = new SolidColorBrush(Theme.TextPrimary),
                BorderBrush = new SolidColorBrush(Theme.GlassBorder),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 5, 8, 5),
                CaretBrush = new SolidColorBrush(Theme.TextPrimary)
            };
            rowKa.Children.Add(txtKeepAlive);
            cardConn.Children.Add(rowKa);

            lblKeepAliveHint = new TextBlock
            {
                Text = "很多学校会在「空闲 N 分钟」后把连接踢掉。开启后每隔一段时间发一个空包，"
                     + "让设备认为链路一直是活的（流量可忽略）。",
                FontSize = 11,
                Foreground = new SolidColorBrush(Theme.TextFaint),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 18,
                Margin = new Thickness(24, 6, 0, 0)
            };
            cardConn.Children.Add(lblKeepAliveHint);
            stack.Children.Add(MakeSettingCard(cardConn));

            // 2) 夜间免打扰（修复原先说明错位贴到定时断网下面的问题）
            var cardQuiet = new StackPanel();
            cardQuiet.Children.Add(SectionTitle("夜间免打扰与定时断网"));

            chkNightQuiet = MakeCheck("夜间免打扰（时段内不检测、不重连、不弹提示）", false);
            cardQuiet.Children.Add(chkNightQuiet);

            var rowQuiet = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(24, 8, 0, 0) };
            rowQuiet.Children.Add(new TextBlock
            {
                Text = "免打扰时段",
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Theme.TextMuted),
                FontSize = 11
            });
            txtQuietStart = MakeTimeBox("23:30");
            rowQuiet.Children.Add(txtQuietStart);
            rowQuiet.Children.Add(new TextBlock
            {
                Text = "到",
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Theme.TextMuted),
                FontSize = 11,
                Margin = new Thickness(8, 0, 8, 0)
            });
            txtQuietEnd = MakeTimeBox("07:00");
            rowQuiet.Children.Add(txtQuietEnd);
            rowQuiet.Children.Add(new TextBlock
            {
                Text = "（可跨零点）",
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Theme.TextFaint),
                FontSize = 11,
                Margin = new Thickness(8, 0, 0, 0)
            });
            cardQuiet.Children.Add(rowQuiet);

            cardQuiet.Children.Add(new TextBlock
            {
                Text = "这段时间里程序完全不打扰：不检测网络、不自动重连、不弹任何提示。"
                     + "宿舍夜里断电断网时开着它最省心；已经连着的网络不会因此被断开。",
                FontSize = 11,
                Foreground = new SolidColorBrush(Theme.TextFaint),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 18,
                Margin = new Thickness(24, 6, 0, 0)
            });

            chkTimeOff = MakeCheck("定时断网（时段内主动断开，到点自动连回来）", false);
            chkTimeOff.Margin = new Thickness(0, 14, 0, 0);
            cardQuiet.Children.Add(chkTimeOff);

            var rowOff = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(24, 8, 0, 0) };
            rowOff.Children.Add(new TextBlock
            {
                Text = "断网时段",
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Theme.TextMuted),
                FontSize = 11
            });
            txtTimeOffStart = MakeTimeBox("01:00");
            rowOff.Children.Add(txtTimeOffStart);
            rowOff.Children.Add(new TextBlock
            {
                Text = "到",
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Theme.TextMuted),
                FontSize = 11,
                Margin = new Thickness(8, 0, 8, 0)
            });
            txtTimeOffEnd = MakeTimeBox("07:30");
            rowOff.Children.Add(txtTimeOffEnd);
            rowOff.Children.Add(new TextBlock
            {
                Text = "（可跨零点）",
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Theme.TextFaint),
                FontSize = 11,
                Margin = new Thickness(8, 0, 0, 0)
            });
            cardQuiet.Children.Add(rowOff);

            cardQuiet.Children.Add(new TextBlock
            {
                Text = "拨号模式下到达开始时间会主动断开宽带连接，结束时间后自动连回；"
                     + "网页认证模式下时段内暂停自动重连。",
                FontSize = 11,
                Foreground = new SolidColorBrush(Theme.TextFaint),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 18,
                Margin = new Thickness(24, 6, 0, 0)
            });

            stack.Children.Add(MakeSettingCard(cardQuiet));
            return WrapTabScroll(stack);
        }

        private UIElement BuildTabStartupAndTheme()
        {
            var stack = new StackPanel();

            // 1) 开机与托盘（把普通自启和管理员自启合并到同一张卡片讲清楚）
            var cardBoot = new StackPanel();
            cardBoot.Children.Add(SectionTitle("开机启动与托盘"));

            chkSilent = MakeCheck("开机自动静默启动（推荐：放入系统「启动」文件夹）", false);
            cardBoot.Children.Add(chkSilent);

            chkCloseToTray = MakeCheck("关闭主窗口时最小化到右下角托盘", true);
            cardBoot.Children.Add(chkCloseToTray);

            cardBoot.Children.Add(Divider());

            cardBoot.Children.Add(new TextBlock
            {
                Text = "进阶：计划任务自启（管理员权限，与上面的「启动文件夹」二选一）",
                FontSize = 12,
                FontWeight = FontWeights.Medium,
                Foreground = new SolidColorBrush(Theme.TextPrimary)
            });

            lblAutostart = new TextBlock
            {
                FontSize = 11,
                Foreground = new SolidColorBrush(Theme.TextMuted),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 19,
                Margin = new Thickness(0, 6, 0, 0)
            };
            cardBoot.Children.Add(lblAutostart);

            cardBoot.Children.Add(new TextBlock
            {
                Text = "仅在需要最高权限静默启动时才装这一项；普通上网用上面「启动文件夹」就够了。",
                FontSize = 11,
                Foreground = new SolidColorBrush(Theme.TextFaint),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 18,
                Margin = new Thickness(0, 6, 0, 0)
            });

            btnAutostart = MainWindow.MakeButton("以管理员身份安装自启",
                Theme.GlassCard, Theme.TextPrimary, Theme.GlassBorder, ToggleAutostart);
            btnAutostart.HorizontalAlignment = HorizontalAlignment.Left;
            btnAutostart.Margin = new Thickness(0, 10, 0, 0);
            cardBoot.Children.Add(btnAutostart);
            stack.Children.Add(MakeSettingCard(cardBoot));

            // 2) 外观
            var cardTheme = new StackPanel();
            cardTheme.Children.Add(SectionTitle("外观"));

            var themeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            themeRow.Children.Add(new TextBlock
            {
                Text = "主题",
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Theme.TextMuted),
                FontSize = 12
            });

            cmbTheme = MainWindow.MakeDarkCombo(170);
            cmbTheme.Margin = new Thickness(12, 0, 0, 0);
            cmbTheme.Items.Add("跟随系统");
            cmbTheme.Items.Add("固定浅色");
            cmbTheme.Items.Add("固定深色");
            cmbTheme.SelectedIndex = ThemeIndex(Theme.Preference);
            cmbTheme.SelectionChanged += CmbTheme_SelectionChanged;
            themeRow.Children.Add(cmbTheme);
            cardTheme.Children.Add(themeRow);

            lblThemeHint = new TextBlock
            {
                Text = "选「跟随系统」时，改 Windows 个性化颜色会自动跟着变；选固定则始终使用所选外观。",
                FontSize = 11,
                Foreground = new SolidColorBrush(Theme.TextFaint),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 18,
                Margin = new Thickness(0, 8, 0, 0)
            };
            cardTheme.Children.Add(lblThemeHint);
            stack.Children.Add(MakeSettingCard(cardTheme));

            return WrapTabScroll(stack);
        }

        private UIElement BuildTabAbout()
        {
            var stack = new StackPanel();

            var cardAbout = new StackPanel();
            cardAbout.Children.Add(SectionTitle("关于与更新"));

            var about = new TextBlock
            {
                FontSize = 11,
                Foreground = new SolidColorBrush(Theme.TextMuted),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 20,
                Margin = new Thickness(0, 8, 0, 0)
            };
            about.Text = "校园网助手 v" + MainWindow.VersionText + "\n"
                + "轻量免安装的校园网连接与诊断工具。\n\n"
                + "· 账号密码只保存在本机，不会上传到任何服务器\n"
                + "· 拨号使用 Windows 系统自带宽带连接，与「网络和共享中心」一致\n\n"
                + "配置与日志目录：\n" + ConfigStore.AppDataDir;
            cardAbout.Children.Add(about);

            var btnLog = MainWindow.MakeButton("打开配置与日志目录",
                Theme.GlassCard, Theme.TextPrimary, Theme.GlassBorder, OpenLogDir);
            btnLog.HorizontalAlignment = HorizontalAlignment.Left;
            btnLog.Margin = new Thickness(0, 10, 0, 0);
            cardAbout.Children.Add(btnLog);

            var rowUpd = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
            chkCheckUpdate = MakeCheck("自动检查更新（发现新版会问你要不要打开下载页）", true);
            chkCheckUpdate.Margin = new Thickness(0, 0, 0, 0);
            chkCheckUpdate.VerticalAlignment = VerticalAlignment.Center;
            rowUpd.Children.Add(chkCheckUpdate);

            var btnCheckNow = MainWindow.MakeButton("立即检查",
                Theme.GlassCard, Theme.TextPrimary, Theme.GlassBorder,
                delegate() { owner.RunUpdateCheck(true); });
            btnCheckNow.Margin = new Thickness(12, 0, 0, 0);
            rowUpd.Children.Add(btnCheckNow);
            cardAbout.Children.Add(rowUpd);

            // 验证码样本采集主要供开发测试用：仍保留控件以便读写，但正式版界面不再打扰普通用户
            chkCaptchaSample = MakeCheck("记下验证码样本（只存本机，不联网上传）", true);
            chkCaptchaSample.Margin = new Thickness(0, 12, 0, 0);
            chkCaptchaSample.ToolTip = "存在 %AppData%\\CampusNetHelper\\captcha-samples\\，用于优化识别模型。";
            chkCaptchaSample.Visibility = MainWindow.IsTestBuild() ? Visibility.Visible : Visibility.Collapsed;
            cardAbout.Children.Add(chkCaptchaSample);

            stack.Children.Add(MakeSettingCard(cardAbout));
            return WrapTabScroll(stack);
        }

        private static TextBlock SectionTitle(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 14,
                FontWeight = FontWeights.Medium,
                Foreground = new SolidColorBrush(Theme.TextPrimary)
            };
        }

        /// <summary>缩进的小字说明（挂在某个选项下面）。</summary>
        private static TextBlock HintLine(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 11,
                Foreground = new SolidColorBrush(Theme.TextFaint),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 17,
                Margin = new Thickness(20, 4, 0, 0)
            };
        }

        /// <summary>切换认证方式时：显隐"网页认证专属选项"、更新提示文案。</summary>
        private void OnAuthModeChanged()
        {
            bool portal = rbPortal != null && rbPortal.IsChecked == true;

            if (panelPortalOpts != null)
            {
                panelPortalOpts.Visibility = portal ? Visibility.Visible : Visibility.Collapsed;
            }

            // 「登录完成后」两个选项只在"开机自动连接"开着时才可点 ——
            // 关掉自动连接就压根不弹窗，那两个选项也就没意义了。
            if (panelPortalCloseOpts != null)
            {
                bool autoConnect = chkPortalAutoConnect != null && chkPortalAutoConnect.IsChecked == true;
                panelPortalCloseOpts.IsEnabled = portal && autoConnect;
                panelPortalCloseOpts.Opacity = (portal && autoConnect) ? 1.0 : 0.45;
            }

            if (lblAuthHint != null)
            {
                lblAuthHint.Text = portal
                    ? "选它之后：开机自启不再静默拨号，而是打开网页认证页并自动登录"
                      + "（想关掉就取消上面的「开机自动打开认证页并登录」；夜间免打扰时段内不弹）。"
                    : "选它之后：开机自启在后台静默拨号，保持原来的行为，不会弹窗打扰。";
            }
        }

        // ==================================================================
        // 自动保存
        //
        // 为什么改成自动保存：原来只有窗口最底部一个「保存设置」按钮，
        // 设置项一多就得往下滚很久才找得到，很容易改完以为生效了其实没保存。
        // 现在改成"改哪儿存哪儿"，底部那个按钮保留，作为"我就是要保存一下"的兜底。
        // ==================================================================

        /// <summary>给所有会改配置的控件挂上变更事件。</summary>
        private void HookAutoSave()
        {
            _autoSaveTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(600)
            };
            _autoSaveTimer.Tick += delegate(object s, EventArgs e)
            {
                _autoSaveTimer.Stop();
                AutoSaveNow();
            };

            if (chkAutoReconnect != null)
                chkAutoReconnect.Checked += delegate { RequestAutoSave(); };
            if (chkAutoReconnect != null)
                chkAutoReconnect.Unchecked += delegate { RequestAutoSave(); };
            if (chkKeepAlive != null)
                chkKeepAlive.Checked += delegate { RequestAutoSave(); };
            if (chkKeepAlive != null)
                chkKeepAlive.Unchecked += delegate { RequestAutoSave(); };
            if (chkCloseToTray != null)
                chkCloseToTray.Checked += delegate { RequestAutoSave(); };
            if (chkCloseToTray != null)
                chkCloseToTray.Unchecked += delegate { RequestAutoSave(); };

            // ⚠️ chkSilent 以前漏挂了（2026-10-01 审计确认）：
            //    这个页面承诺"改完即存"，唯独这个勾选要点「保存」按钮才生效，
            //    而且之后还会被加载回填逻辑悄悄改回去，用户完全摸不着头脑。
            //
            //    📌 新增任何开关时，这两点必须齐：
            //       ① 在这里挂 Checked/Unchecked 两个事件
            //       ② 在加载路径里回填（见 LoadFromOwner / 各处 IsChecked = ...）
            if (chkSilent != null)
                chkSilent.Checked += delegate { OnSilentChanged(); };
            if (chkSilent != null)
                chkSilent.Unchecked += delegate { OnSilentChanged(); };

            // 夜间免打扰：开关和时段都要存
            if (chkNightQuiet != null)
                chkNightQuiet.Checked += delegate { RequestAutoSave(); };
            if (chkNightQuiet != null)
                chkNightQuiet.Unchecked += delegate { RequestAutoSave(); };
            if (txtQuietStart != null)
                txtQuietStart.LostFocus += delegate { RequestAutoSave(); };
            if (txtQuietEnd != null)
                txtQuietEnd.LostFocus += delegate { RequestAutoSave(); };

            // 定时断网（C3）：和免打扰一样的挂法
            if (chkTimeOff != null)
                chkTimeOff.Checked += delegate { RequestAutoSave(); };
            if (chkTimeOff != null)
                chkTimeOff.Unchecked += delegate { RequestAutoSave(); };
            if (txtTimeOffStart != null)
                txtTimeOffStart.LostFocus += delegate { RequestAutoSave(); };
            if (txtTimeOffEnd != null)
                txtTimeOffEnd.LostFocus += delegate { RequestAutoSave(); };

            // 检查更新（C5）：跟别的设置没有耦合，改完直接单独存
            if (chkCheckUpdate != null)
                chkCheckUpdate.Checked += delegate { SaveCheckUpdateFlag(); };
            if (chkCheckUpdate != null)
                chkCheckUpdate.Unchecked += delegate { SaveCheckUpdateFlag(); };

            // 验证码样本采集（C9）：同上，单独存
            if (chkCaptchaSample != null)
                chkCaptchaSample.Checked += delegate { SaveCaptchaSampleFlag(); };
            if (chkCaptchaSample != null)
                chkCaptchaSample.Unchecked += delegate { SaveCaptchaSampleFlag(); };

            // 网页认证自动提交（2026-10-12）：同上，单独存
            if (chkAutoSubmit != null)
                chkAutoSubmit.Checked += delegate { SaveAutoSubmitFlag(); };
            if (chkAutoSubmit != null)
                chkAutoSubmit.Unchecked += delegate { SaveAutoSubmitFlag(); };

            // 开机自动连接（2026-10-13）：单独存；顺手刷一下下面两个选项的可用状态
            if (chkPortalAutoConnect != null)
                chkPortalAutoConnect.Checked += delegate { SavePortalAutoConnectFlag(); OnAuthModeChanged(); };
            if (chkPortalAutoConnect != null)
                chkPortalAutoConnect.Unchecked += delegate { SavePortalAutoConnectFlag(); OnAuthModeChanged(); };

            // 数字/文本输入框：失焦时才触发，避免边打字边存
            if (txtInterval != null)
                txtInterval.LostFocus += delegate { RequestAutoSave(); };
            if (txtKeepAlive != null)
                txtKeepAlive.LostFocus += delegate { RequestAutoSave(); };

            // 认证方式（RadioButton 的 Checked 事件在 BuildUi 里已挂 OnAuthModeChanged，
            // 这里再挂一个保存）
            if (rbDial != null)
                rbDial.Checked += delegate { RequestAutoSave(); };
            if (rbPortal != null)
                rbPortal.Checked += delegate { RequestAutoSave(); };
            if (rbPortalAuto != null)
                rbPortalAuto.Checked += delegate { RequestAutoSave(); };
            if (rbPortalKeep != null)
                rbPortalKeep.Checked += delegate { RequestAutoSave(); };
        }

        /// <summary>请求一次自动保存（600ms 内的多次请求合并成一次）。</summary>
        private void RequestAutoSave()
        {
            if (_loading) return;            // 装载阶段的赋值不触发保存
            if (_autoSaveTimer == null) return;
            _autoSaveTimer.Stop();
            _autoSaveTimer.Start();
        }

        /// <summary>
        /// 真正执行自动保存。
        ///
        /// ⚠️ 与手动保存的区别：**不弹任何对话框**，也不因为格式不合法而回退输入。
        ///    用户还在输入途中（比如时间只打了一半），这时候弹框或改他的字都很讨厌。
        ///    格式不合法就**跳过这次保存**，等他填完整再说 —— 界面上有底部按钮
        ///    负责"认真保存并校验"。
        /// </summary>
        private void AutoSaveNow()
        {
            if (_loading) return;

            int iv;
            if (!int.TryParse((txtInterval.Text ?? "").Trim(), out iv) || iv < 5 || iv > 600) return;

            int ka;
            if (!int.TryParse((txtKeepAlive.Text ?? "").Trim(), out ka) || ka < 1 || ka > 60) return;

            string qs = (txtQuietStart.Text ?? "").Trim();
            string qe = (txtQuietEnd.Text ?? "").Trim();
            if (chkNightQuiet.IsChecked == true)
            {
                if (!MainWindow.IsValidHm(qs) || !MainWindow.IsValidHm(qe)) return;
                if (qs == qe) return;
            }

            string os2 = (txtTimeOffStart.Text ?? "").Trim();
            string oe = (txtTimeOffEnd.Text ?? "").Trim();
            if (chkTimeOff.IsChecked == true)
            {
                if (!MainWindow.IsValidHm(os2) || !MainWindow.IsValidHm(oe)) return;
                if (os2 == oe) return;
            }

            try
            {
                owner.ApplySettingsFromWindowSilent(
                    chkAutoReconnect.IsChecked == true,
                    chkSilent.IsChecked == true,
                    chkCloseToTray.IsChecked == true,
                    iv,
                    chkKeepAlive.IsChecked == true,
                    ka,
                    chkNightQuiet.IsChecked == true,
                    qs,
                    qe,
                    chkTimeOff.IsChecked == true,
                    os2,
                    oe,
                    (rbPortal != null && rbPortal.IsChecked == true) ? "portal" : "dial",
                    (rbPortalKeep != null && rbPortalKeep.IsChecked == true) ? "keep" : "auto");

                // 静默保存不改勾选框（避免打断用户），但开机自启的实际状态要跟一下
                if (chkSilent != null) chkSilent.IsChecked = owner.SilentEnabled();

                SetSaveHint("已自动保存 ✓");
            }
            catch (Exception ex)
            {
                Log.Warn("自动保存设置失败: " + ex.Message);
            }
        }

        private void OnSilentChanged()
        {
            if (_loading) return;
            try
            {
                string note = owner.ApplySilentSettingFromWindow(chkSilent.IsChecked == true);
                _loading = true;
                try { chkSilent.IsChecked = owner.SilentEnabled(); }
                finally { _loading = false; }

                if (!string.IsNullOrEmpty(note))
                {
                    MessageBox.Show(note, "开机自启", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else
                {
                    SetSaveHint("已自动保存 ✓");
                }
            }
            catch (Exception ex)
            {
                Log.Warn("保存开机静默自启失败: " + ex.Message);
            }
        }

        private void SetSaveHint(string text)
        {
            if (lblAutoSaveHint == null) return;
            lblAutoSaveHint.Text = text;
        }

        /// <summary>给外面用的提示（主窗口做"立即检查更新"时显示"正在检查…"）。</summary>
        internal void ShowHint(string text)
        {
            SetSaveHint(text);
        }

        /// <summary>
        /// 存"网页认证自动提交"这个开关。做法和上面两个完全一致（读-合并-写）。
        /// </summary>
        private void SaveAutoSubmitFlag()
        {
            if (_loading) return;
            try
            {
                System.Collections.Generic.Dictionary<string, string> disk = ConfigStore.LoadSettings();
                ConfigStore.SetBool(disk, CaptchaAssist.AutoSubmitKey, chkAutoSubmit.IsChecked == true);
                string msg;
                ConfigStore.SaveSettings(disk, out msg);
                SetSaveHint("已自动保存 ✓");
            }
            catch (Exception ex)
            {
                Log.Warn("保存自动提交开关失败: " + ex.Message);
            }
        }

        /// <summary>
        /// 存「开机自动连接」这个开关（2026-10-13 海辰要求）。
        /// 做法和 SaveAutoSubmitFlag 完全一致（读-合并-写）。
        /// </summary>
        private void SavePortalAutoConnectFlag()
        {
            if (_loading) return;
            try
            {
                System.Collections.Generic.Dictionary<string, string> disk = ConfigStore.LoadSettings();
                ConfigStore.SetBool(disk, "PortalAutoConnect", chkPortalAutoConnect.IsChecked == true);
                string msg;
                ConfigStore.SaveSettings(disk, out msg);
                SetSaveHint(chkPortalAutoConnect.IsChecked == true
                    ? "已自动保存 ✓ 开机后会自动完成网页登录"
                    : "已自动保存 ✓ 开机后不再自动登录（需要时点「一键认证」）");
            }
            catch (Exception ex)
            {
                Log.Warn("保存开机自动连接开关失败: " + ex.Message);
            }
        }

        /// <summary>
        /// 存"验证码样本采集"这个开关。做法和 SaveCheckUpdateFlag 完全一致
        /// （同样与连接行为无关，同样单独读-合并-写）。
        /// </summary>
        private void SaveCaptchaSampleFlag()
        {
            if (_loading) return;
            try
            {
                System.Collections.Generic.Dictionary<string, string> disk = ConfigStore.LoadSettings();
                ConfigStore.SetBool(disk, CaptchaAssist.SampleCollectKey, chkCaptchaSample.IsChecked == true);
                string msg;
                ConfigStore.SaveSettings(disk, out msg);
                SetSaveHint("已自动保存 ✓");
            }
            catch (Exception ex)
            {
                Log.Warn("保存验证码采集开关失败: " + ex.Message);
            }
        }

        /// <summary>
        /// 存"检查更新"这个开关。
        ///
        /// ⚠️ 它没走 ApplySettings 那串参数（2026-10-02）：那个方法有十几个参数，
        ///    而这个开关跟连接行为**完全无关**，塞进去只会让签名更长、更容易出错。
        ///    单独读-改-写一次即可（读-合并-写，避免覆盖别处刚改的设置）。
        /// </summary>
        private void SaveCheckUpdateFlag()
        {
            if (_loading) return;
            try
            {
                System.Collections.Generic.Dictionary<string, string> disk = ConfigStore.LoadSettings();
                ConfigStore.SetBool(disk, UpdateChecker.EnabledKey, chkCheckUpdate.IsChecked == true);
                string msg;
                ConfigStore.SaveSettings(disk, out msg);
                SetSaveHint("已自动保存 ✓");
            }
            catch (Exception ex)
            {
                Log.Warn("保存检查更新开关失败: " + ex.Message);
            }
        }

        private static CheckBox MakeCheck(string text, bool initial)
        {
            return new CheckBox
            {
                Content = text,
                IsChecked = initial,
                Margin = new Thickness(0, 8, 0, 0),
                Foreground = new SolidColorBrush(Theme.TextPrimary),
                FontSize = 12
            };
        }

        private static Border Divider()
        {
            return new Border
            {
                Height = 1,
                Background = new SolidColorBrush(Theme.Divider),
                Margin = new Thickness(0, 18, 0, 18)
            };
        }

        private void LoadFromOwner()
        {
            _loading = true;
            try
            {
                chkAutoReconnect.IsChecked = owner.AutoReconnectEnabled();
                chkSilent.IsChecked = owner.SilentEnabled();
                chkCloseToTray.IsChecked = owner.CloseToTrayEnabled();
                txtInterval.Text = owner.ReconnectInterval().ToString();
                chkKeepAlive.IsChecked = owner.KeepAliveEnabled();
                txtKeepAlive.Text = owner.KeepAliveIntervalMinutes().ToString();

                chkNightQuiet.IsChecked = owner.NightQuietEnabled();
                txtQuietStart.Text = owner.NightQuietStart();
                txtQuietEnd.Text = owner.NightQuietEnd();

                chkTimeOff.IsChecked = owner.TimeOffEnabled();
                txtTimeOffStart.Text = owner.TimeOffStart();
                txtTimeOffEnd.Text = owner.TimeOffEnd();

                chkCheckUpdate.IsChecked = UpdateChecker.Enabled(ConfigStore.LoadSettings());
                chkCaptchaSample.IsChecked = CaptchaAssist.SampleCollectEnabled(ConfigStore.LoadSettings());
                chkAutoSubmit.IsChecked = CaptchaAssist.AutoSubmitEnabled(ConfigStore.LoadSettings());
                // 2026-10-13：开机自动连接（默认开）
                chkPortalAutoConnect.IsChecked =
                    ConfigStore.GetBool(ConfigStore.LoadSettings(), "PortalAutoConnect", true);

                // 认证方式
                bool portal = owner.IsPortalMode();
                rbDial.IsChecked = !portal;
                rbPortal.IsChecked = portal;
                bool keepOpen = owner.PortalStartupBehavior() == "keep";
                rbPortalKeep.IsChecked = keepOpen;
                rbPortalAuto.IsChecked = !keepOpen;
                OnAuthModeChanged();
            }
            finally { _loading = false; }
        }

        private void SaveToOwner()
        {
            int iv;
            if (!int.TryParse((txtInterval.Text ?? "").Trim(), out iv) || iv < 5 || iv > 600)
            {
                MessageBox.Show("检测间隔请填写 5 到 600 之间的整数（秒）。", "设置",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                txtInterval.Text = "30";
                return;
            }

            int ka;
            if (!int.TryParse((txtKeepAlive.Text ?? "").Trim(), out ka) || ka < 1 || ka > 60)
            {
                MessageBox.Show("心跳间隔请填写 1 到 60 之间的整数（分钟）。", "设置",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                txtKeepAlive.Text = "3";
                return;
            }

            // 免打扰时段：只在勾选时校验格式（没勾就不用管填了什么）
            string qs = (txtQuietStart.Text ?? "").Trim();
            string qe = (txtQuietEnd.Text ?? "").Trim();
            if (chkNightQuiet.IsChecked == true)
            {
                if (!MainWindow.IsValidHm(qs) || !MainWindow.IsValidHm(qe))
                {
                    MessageBox.Show("免打扰时段请按 24 小时制填写，形如 23:30。",
                        "设置", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                if (qs == qe)
                {
                    MessageBox.Show("免打扰的开始和结束时间不能一样。",
                        "设置", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
            }

            string os2 = (txtTimeOffStart.Text ?? "").Trim();
            string oe = (txtTimeOffEnd.Text ?? "").Trim();
            if (chkTimeOff.IsChecked == true)
            {
                if (!MainWindow.IsValidHm(os2) || !MainWindow.IsValidHm(oe))
                {
                    MessageBox.Show("定时断网时段请按 24 小时制填写，形如 01:00。",
                        "设置", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                if (os2 == oe)
                {
                    MessageBox.Show("定时断网的开始和结束时间不能一样。",
                        "设置", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
            }

            string note = owner.ApplySettingsFromWindow(
                chkAutoReconnect.IsChecked == true,
                chkSilent.IsChecked == true,
                chkCloseToTray.IsChecked == true,
                iv,
                chkKeepAlive.IsChecked == true,
                ka,
                chkNightQuiet.IsChecked == true,
                qs,
                qe,
                chkTimeOff.IsChecked == true,
                os2,
                oe,
                (rbPortal.IsChecked == true) ? "portal" : "dial",
                (rbPortalKeep.IsChecked == true) ? "keep" : "auto");

            // 勾选框以**实际结果**为准：装计划任务时会拒绝创建副本、从副本运行时删不掉，
            // 这两种情况都得让界面如实回退，不能让用户看着是勾上的却其实没生效。
            chkSilent.IsChecked = owner.SilentEnabled();

            MessageBox.Show(
                string.IsNullOrEmpty(note) ? "设置已保存。" : "设置已保存。\n\n" + note,
                "设置", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        /// <summary>时间输入框（HH:mm）。样式跟其它输入框保持一致。</summary>
        private static TextBox MakeTimeBox(string def)
        {
            return new TextBox
            {
                Width = 62,
                Text = def,
                TextAlignment = TextAlignment.Center,
                Background = new SolidColorBrush(Theme.FieldBg),
                Foreground = new SolidColorBrush(Theme.TextPrimary),
                BorderBrush = new SolidColorBrush(Theme.GlassBorder),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(6, 4, 6, 4),
                CaretBrush = new SolidColorBrush(Theme.TextPrimary)
            };
        }

        private void RefreshAutostartState()
        {
            try
            {
                bool task = AutostartHelper.IsTaskInstalled();
                if (task)
                {
                    lblAutostart.Text = "当前状态：已安装计划任务（每次登录静默以管理员权限启动）";
                    btnAutostart.Content = "卸载开机自启";
                }
                else
                {
                    lblAutostart.Text = "当前状态：未安装";
                    btnAutostart.Content = "以管理员身份安装自启";
                }

                // 计划任务与「启动」文件夹副本互斥：安装任务时会移除副本、卸载时会恢复副本，
                // 所以上面那个勾选框必须跟着一起刷新，否则界面会和实际状态对不上。
                if (chkSilent != null) chkSilent.IsChecked = owner.SilentEnabled();
            }
            catch (Exception ex)
            {
                lblAutostart.Text = "状态读取失败: " + ex.Message;
            }
        }

        private void ToggleAutostart()
        {
            bool installed = false;
            try { installed = AutostartHelper.IsTaskInstalled(); } catch { }

            string msg;
            bool ok;
            if (installed)
            {
                ok = AutostartHelper.Uninstall(out msg);
            }
            else
            {
                ok = AutostartHelper.Install(out msg);
            }

            Log.Info("开机自启操作: " + (installed ? "卸载" : "安装") + " ok=" + ok + " :: " + msg);

            if (!ok)
            {
                MessageBox.Show("操作未完成：\n\n" + msg
                    + "\n\n如果提示需要管理员权限，请重新点击并在弹出的系统对话框中点「是」。",
                    "开机自启", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else
            {
                MessageBox.Show(msg, "开机自启", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            RefreshAutostartState();
        }

        private static int ThemeIndex(ThemePreference p)
        {
            if (p == ThemePreference.Light) return 1;
            if (p == ThemePreference.Dark) return 2;
            return 0;
        }

        private void CmbTheme_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            int i = cmbTheme != null ? cmbTheme.SelectedIndex : 0;
            ThemePreference p = ThemePreference.System;
            if (i == 1) p = ThemePreference.Light;
            else if (i == 2) p = ThemePreference.Dark;

            Theme.SetPreference(p);

            if (lblThemeHint != null)
            {
                lblThemeHint.Text = "已切换为「" + Theme.PrefLabel(p) + "」，当前生效："
                    + Theme.Name(Theme.Current) + "。\n本窗口的配色需要重新打开才会更新。";
            }
        }

        private void OpenLogDir()
        {
            try
            {
                string dir = ConfigStore.AppDataDir;
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                Process.Start("explorer.exe", "\"" + dir + "\"");
            }
            catch (Exception ex)
            {
                MessageBox.Show("打开目录失败: " + ex.Message, "设置",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }
}
