// 安装器三屏界面（主页/进度/完成）——按全保真原型 1:1 落码，材质取软件本体：石板蓝顶栏 #47688C、米白纸底 #F2F1EC。
// 授权模型：勾选「为所有人安装」＝点「立即安装」时 runas 提权重启一次（UAC 系统框仅此一弹）；不勾＝仅当前用户零弹窗。
using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace TaoDBM.Installer
{
    internal sealed class InstallerForm : Form
    {
        private static readonly Color Accent = Color.FromArgb(0x47, 0x68, 0x8C);
        private static readonly Color AccentDark = Color.FromArgb(0x2F, 0x4A, 0x66);
        private static readonly Color Paper = Color.FromArgb(0xF2, 0xF1, 0xEC);
        private static readonly Color CardBg = Color.White;
        private static readonly Color Ink = Color.FromArgb(0x2B, 0x32, 0x38);
        private static readonly Color InkSoft = Color.FromArgb(0x6B, 0x74, 0x80);
        private static readonly Color Line = Color.FromArgb(0xD9, 0xD7, 0xCF);
        private static readonly Color Good = Color.FromArgb(0x3E, 0x7D, 0x4E);

        private readonly bool _elevated;
        private readonly Panel _root = new() { Dock = DockStyle.Fill, BackColor = Paper };
        private Panel _main = null!, _progress = null!, _done = null!;

        private CheckBox _chkAllUsers = null!;
        private TextBox _txtDir = null!;
        private Label _hint = null!;
        private ProgressBar _pbar = null!;
        private Label _pPct = null!, _pMb = null!, _pFile = null!;
        private CheckBox _chkLaunch = null!;
        private Button _btnCancelInstall = null!;

        private CancellationTokenSource? _cts;
        private string _installDir = "";

        public InstallerForm(bool elevated)
        {
            _elevated = elevated;
            Text = "TaoDBM 安装程序";
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(560, 470);
            BackColor = Paper;
            try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? "") ?? Icon; } catch { }

            BuildMainScreen();
            BuildProgressScreen();
            BuildDoneScreen();
            ShowScreen(_main);
            if (_elevated) BeginInstall(); // 提权重启后直接续装
        }

        private Panel Header()
        {
            var h = new Panel { Dock = DockStyle.Top, Height = 34, BackColor = Accent };
            var t = new Label { Text = "TaoDBM 安装程序", ForeColor = Color.White, Font = new Font("Microsoft YaHei UI", 9.5f), AutoSize = true, Location = new Point(10, 8) };
            h.Controls.Add(t);
            return h;
        }

        private Button MakeButton(string text, bool primary)
        {
            var b = new Button
            {
                Text = text,
                FlatStyle = FlatStyle.Flat,
                Size = new Size(110, 32),
                BackColor = primary ? Accent : CardBg,
                ForeColor = primary ? Color.White : Ink,
                Font = new Font("Microsoft YaHei UI", 9.5f),
                Cursor = Cursors.Hand,
            };
            b.FlatAppearance.BorderColor = primary ? Accent : Line;
            b.FlatAppearance.BorderSize = 1;
            b.FlatAppearance.MouseOverBackColor = primary ? AccentDark : CardBg;
            return b;
        }

        private Panel BuildMainScreen()
        {
            _main = new Panel { Dock = DockStyle.Fill, BackColor = Paper, Padding = new Padding(20, 14, 20, 12) };

            var brand = new PictureBox { Size = new Size(34, 34), Location = new Point(20, 14), SizeMode = PictureBoxSizeMode.Zoom, Image = TryLoadIcon() };
            var title = new Label { Text = "安装 TaoDBM", Font = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold), ForeColor = Ink, AutoSize = true, Location = new Point(64, 14) };
            var ver = new Label { Text = "版本 2.0.0 · 数据库管理工具", Font = new Font("Microsoft YaHei UI", 8.5f), ForeColor = InkSoft, AutoSize = true, Location = new Point(64, 38) };

            var lic = new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                BackColor = CardBg, ForeColor = InkSoft, BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Microsoft YaHei UI", 8.5f),
                Location = new Point(20, 58), Size = new Size(500, 84),
                Text = "TaoDBM 2.0，版权所有 (c) 2026。本软件供个人与商业用途自由使用。继续安装即表示您接受：本软件按“现状”提供，作者不对使用本软件产生的任何损失承担责任。请仅连接您有权访问的数据库。",
            };

            _txtDir = new TextBox { Font = new Font("Consolas", 9.5f), BorderStyle = BorderStyle.FixedSingle, Location = new Point(20, 152), Size = new Size(420, 26), Text = InstallEngine.DefaultDir(true) };
            var browse = new Button { Text = "浏览…", FlatStyle = FlatStyle.Flat, Location = new Point(446, 151), Size = new Size(74, 27), BackColor = CardBg, ForeColor = Ink, Font = new Font("Microsoft YaHei UI", 9f), Cursor = Cursors.Hand };
            browse.FlatAppearance.BorderColor = Line; browse.FlatAppearance.BorderSize = 1;
            browse.Click += (s, e) =>
            {
                using var dlg = new FolderBrowserDialog { SelectedPath = _txtDir.Text };
                if (dlg.ShowDialog(this) == DialogResult.OK) _txtDir.Text = dlg.SelectedPath;
            };

            _chkAllUsers = new CheckBox
            {
                Text = "为所有人安装（点“立即安装”时授权一次）",
                Checked = true, AutoSize = true, Font = new Font("Microsoft YaHei UI", 9.5f),
                ForeColor = Ink, Location = new Point(20, 190),
            };
            _chkAllUsers.CheckedChanged += (s, e) => _txtDir.Text = InstallEngine.DefaultDir(_chkAllUsers.Checked);

            var chkDesktop = new CheckBox { Text = "创建桌面快捷方式", Checked = true, AutoSize = true, Font = new Font("Microsoft YaHei UI", 9.5f), ForeColor = Ink, Location = new Point(20, 218) };
            var chkStartMenu = new CheckBox { Text = "创建开始菜单快捷方式", Checked = true, AutoSize = true, Font = new Font("Microsoft YaHei UI", 9.5f), ForeColor = Ink, Location = new Point(20, 242) };
            var chkPath = new CheckBox { Text = "添加到 PATH（命令行直接运行 taodbm）", Checked = true, AutoSize = true, Font = new Font("Microsoft YaHei UI", 9.5f), ForeColor = Ink, Location = new Point(20, 266) };
            var chkSql = new CheckBox { Text = "关联 .sql 文件", Checked = true, AutoSize = true, Font = new Font("Microsoft YaHei UI", 9.5f), ForeColor = Ink, Location = new Point(20, 290) };

            var btnInstall = MakeButton("立即安装", primary: true);
            btnInstall.Location = new Point(410, 330);
            btnInstall.Click += (s, e) => OnInstallClick();

            var btnCancel = MakeButton("取消", primary: false);
            btnCancel.Location = new Point(294, 330);
            btnCancel.Click += (s, e) => Close();

            _hint = new Label { Font = new Font("Microsoft YaHei UI", 8.5f), ForeColor = InkSoft, AutoSize = false, Size = new Size(500, 40), Location = new Point(20, 372) };

            _main.Controls.AddRange(new Control[] { brand, title, ver, lic, _txtDir, browse, _chkAllUsers, chkDesktop, chkStartMenu, chkPath, chkSql, btnInstall, btnCancel, _hint });
            Controls.Add(_root);
            _root.Controls.Add(_main);
            _root.Controls.Add(Header());
            return _main;
        }

        private Image? TryLoadIcon()
        {
            // 单文件发布后无 Assets 目录，品牌图直接取自身 exe 内嵌图标（与窗口图标同源）
            try { return Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? "")?.ToBitmap(); }
            catch { return null; }
        }

        private void OnInstallClick()
        {
            _installDir = _txtDir.Text.Trim();
            if (string.IsNullOrWhiteSpace(_installDir))
            {
                _hint.Text = "请先选择安装目录。";
                return;
            }

            if (_chkAllUsers.Checked && !_elevated && !IsElevatedNow())
            {
                // 一次授权：以 runas 重启自身续装；用户在系统框点“否”则回到本页，不装任何东西
                try
                {
                    var psi = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = Environment.ProcessPath ?? Environment.CommandLine,
                        Arguments = "--elevated",
                        UseShellExecute = true,
                        Verb = "runas",
                    };
                    System.Diagnostics.Process.Start(psi);
                    Close();
                    return;
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    _hint.Text = "已取消授权，未开始安装。可再点“立即安装”重试，或取消勾选“为所有人安装”体验零弹窗路径。";
                    return;
                }
            }

            BeginInstall();
        }

        private static bool IsElevatedNow()
        {
            try { return new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator); }
            catch { return false; }
        }

        private async void BeginInstall()
        {
            ShowScreen(_progress);
            _cts = new CancellationTokenSource();
            var sync = SynchronizationContext.Current ?? new SynchronizationContext();

            try
            {
                // 解压在后台线程逐文件推进，UI 经同步上下文刷新——进度条从点“安装”起连续走到 100%
                long total = Math.Max(1, InstallEngine.PayloadTotalBytes());
                await Task.Run(() =>
                {
                    InstallEngine.Install(_installDir, _chkAllUsers.Checked,
                        (index, file, done, totalBytes) =>
                        {
                            sync.Post(_ =>
                            {
                                int pct = (int)(done * 100 / Math.Max(1, totalBytes));
                                _pbar.Value = Math.Min(100, pct);
                                _pPct.Text = $"{Math.Min(100, pct)}%";
                                _pMb.Text = $"{done / 1024.0 / 1024.0:0.0} MB / {totalBytes / 1024.0 / 1024.0:0.0} MB";
                                _pFile.Text = $"正在复制 {file}（第 {index} 个文件）";
                            }, null);
                        }, _cts.Token);
                });

                _pbar.Value = 100;
                ShowScreen(_done);
            }
            catch (OperationCanceledException)
            {
                ShowScreen(_main);
                _hint.Text = "安装已取消。";
            }
            catch (Exception ex)
            {
                ShowScreen(_main);
                _hint.Text = "安装失败：" + ex.Message;
            }
        }

        private Panel BuildProgressScreen()
        {
            _progress = new Panel { Dock = DockStyle.Fill, BackColor = Paper, Padding = new Padding(20, 14, 20, 12), Visible = false };

            var title = new Label { Text = "正在安装 TaoDBM", Font = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold), ForeColor = Ink, AutoSize = true, Location = new Point(20, 16) };
            _pbar = new ProgressBar { Location = new Point(20, 52), Size = new Size(500, 18) };
            _pPct = new Label { Text = "0%", Font = new Font("Microsoft YaHei UI", 8.5f), ForeColor = InkSoft, AutoSize = true, Location = new Point(20, 78) };
            _pMb = new Label { Text = "0.0 MB", Font = new Font("Microsoft YaHei UI", 8.5f), ForeColor = InkSoft, AutoSize = true, Location = new Point(460, 78) };
            _pFile = new Label { Text = "正在准备…", Font = new Font("Consolas", 9f), ForeColor = Ink, AutoSize = false, Size = new Size(500, 22), Location = new Point(20, 108) };
            var note = new Label { Text = "进度逐文件实时走动，准备阶段也显示状态，全程不再弹授权。", Font = new Font("Microsoft YaHei UI", 8.5f), ForeColor = InkSoft, AutoSize = false, Size = new Size(500, 22), Location = new Point(20, 134) };

            _btnCancelInstall = MakeButton("取消", primary: false);
            _btnCancelInstall.Location = new Point(410, 330);
            _btnCancelInstall.Click += (s, e) => _cts?.Cancel();

            _progress.Controls.AddRange(new Control[] { title, _pbar, _pPct, _pMb, _pFile, note, _btnCancelInstall });
            return _progress;
        }

        private Panel BuildDoneScreen()
        {
            _done = new Panel { Dock = DockStyle.Fill, BackColor = Paper, Padding = new Padding(20, 14, 20, 12), Visible = false };

            var tick = new Label { Text = "✓", Font = new Font("Segoe UI", 20f, FontStyle.Bold), ForeColor = Color.White, BackColor = Good, Size = new Size(52, 52), TextAlign = ContentAlignment.MiddleCenter, Location = new Point(244, 60) };
            var title = new Label { Text = "安装完成", Font = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold), ForeColor = Ink, AutoSize = true, Location = new Point(238, 128) };
            var sub = new Label { Text = "桌面或开始菜单即可打开 TaoDBM", Font = new Font("Microsoft YaHei UI", 9f), ForeColor = InkSoft, AutoSize = true, Location = new Point(196, 156) };
            _chkLaunch = new CheckBox { Text = "立即打开 TaoDBM", Checked = true, AutoSize = true, Font = new Font("Microsoft YaHei UI", 9.5f), ForeColor = Ink, Location = new Point(220, 190) };

            var btnFinish = MakeButton("完成", primary: true);
            btnFinish.Location = new Point(410, 330);
            btnFinish.Click += (s, e) =>
            {
                if (_chkLaunch.Checked)
                {
                    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = Path.Combine(_installDir, InstallEngine.AppExeName), UseShellExecute = true }); }
                    catch { }
                }
                Close();
            };

            _done.Controls.AddRange(new Control[] { tick, title, sub, _chkLaunch, btnFinish });
            return _done;
        }

        private void ShowScreen(Panel p)
        {
            _main.Visible = p == _main;
            _progress.Visible = p == _progress;
            _done.Visible = p == _done;
        }
    }
}
