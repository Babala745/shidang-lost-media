// 拾档 安装程序 — 单文件、无第三方依赖、支持覆盖升级
// 构建：csc -target:winexe -resource:dist\ShiDang.exe,app.bin Setup.cs
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]
[assembly: AssemblyTitle("拾档 安装程序")]
[assembly: AssemblyProduct("ShiDang Setup")]

namespace ShiDangSetup
{
    internal static class Program
    {
        const string AppName = "拾档";
        const string RegKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\ShiDang";
        const string PayloadRes = "app.bin";
        const string YtdlpRes = "ytdlp.bin";

        static string InstallDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\ShiDang"); }
        }

        static string DataDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ShiDang"); }
        }

        static string ExePath { get { return Path.Combine(InstallDir, "ShiDang.exe"); } }
        static string UninstallPath { get { return Path.Combine(InstallDir, "Uninstall.exe"); } }

        internal static string InstallDirText { get { return InstallDir; } }

        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            bool silent = Has(args, "--silent");
            bool noShortcut = Has(args, "--no-shortcut");
            bool noLaunch = Has(args, "--no-launch");

            if (Has(args, "--uninstall"))
            {
                if (!Has(args, "--from-temp"))
                {
                    try
                    {
                        var tmp = Path.Combine(Path.GetTempPath(), "ShiDangUninstall_" + Guid.NewGuid().ToString("N") + ".exe");
                        File.Copy(Application.ExecutablePath, tmp, true);
                        Process.Start(new ProcessStartInfo(tmp, "--uninstall --from-temp" + (silent ? " --silent" : "")) { UseShellExecute = true });
                    }
                    catch { }
                    return;
                }
                Uninstall(silent);
                return;
            }

            if (silent)
            {
                try { Install(noShortcut, !noLaunch, null); }
                catch (Exception ex)
                {
                    try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "ShiDangSetup.log"), DateTime.Now + "\r\n" + ex); } catch { }
                    Environment.Exit(1);
                }
                return;
            }

            Application.Run(new SetupForm());
        }

        static bool Has(string[] a, string flag)
        {
            foreach (var s in a) if (string.Equals(s, flag, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // ------------------------------------------------------------ install
        internal static string PayloadVersion(string tempFile)
        {
            try
            {
                var vi = FileVersionInfo.GetVersionInfo(tempFile);
                return vi.FileVersion ?? "1.0.0";
            }
            catch { return "1.0.0"; }
        }

        internal static string InstalledVersion()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RegKey))
                {
                    if (k != null) return Convert.ToString(k.GetValue("DisplayVersion"));
                }
            }
            catch { }
            if (File.Exists(ExePath))
            {
                try { return FileVersionInfo.GetVersionInfo(ExePath).FileVersion; } catch { }
            }
            return null;
        }

        internal static void Install(bool noShortcut, bool launch, Action<string> progress)
        {
            if (progress != null) progress("正在准备…");
            Directory.CreateDirectory(InstallDir);

            var tmp = Path.Combine(Path.GetTempPath(), "ShiDang_" + Guid.NewGuid().ToString("N") + ".exe");
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(PayloadRes))
            {
                if (s == null) throw new InvalidOperationException("安装包缺少主程序");
                using (var f = File.Create(tmp)) s.CopyTo(f);
            }

            var version = PayloadVersion(tmp);
            KillRunning();

            if (progress != null) progress("正在写入程序文件…");
            ReplaceFile(tmp, ExePath);
            try { File.Delete(tmp); } catch { }

            // 捆绑的 yt-dlp（构建时若有 vendor\yt-dlp.exe）：写入安装目录，供「下载媒体」使用
            using (var ys = Assembly.GetExecutingAssembly().GetManifestResourceStream(YtdlpRes))
            {
                if (ys != null)
                {
                    if (progress != null) progress("正在写入 yt-dlp…");
                    var ytmp = Path.Combine(Path.GetTempPath(), "ShiDang_yt_" + Guid.NewGuid().ToString("N") + ".exe");
                    using (var f = File.Create(ytmp)) ys.CopyTo(f);
                    ReplaceFile(ytmp, Path.Combine(InstallDir, "yt-dlp.exe"));
                    try { File.Delete(ytmp); } catch { }
                }
            }

            File.WriteAllText(Path.Combine(InstallDir, "version.txt"), version, Encoding.UTF8);
            try { File.Copy(Application.ExecutablePath, UninstallPath, true); } catch { }

            if (progress != null) progress("正在创建快捷方式…");
            if (!noShortcut)
            {
                var startMenu = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName + ".lnk");
                CreateShortcut(startMenu, ExePath, InstallDir, "拾档 · Internet Archive 中文检索");

                var desktop = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk");
                if (!File.Exists(desktop)) CreateShortcut(desktop, ExePath, InstallDir, "拾档 · Internet Archive 中文检索");
            }

            if (progress != null) progress("正在注册卸载信息…");
            WriteRegistry(version);

            if (progress != null) progress("完成");
            if (launch)
            {
                try { Process.Start(new ProcessStartInfo(ExePath) { UseShellExecute = true, WorkingDirectory = InstallDir }); } catch { }
            }
        }

        static void ReplaceFile(string src, string dest)
        {
            Exception last = null;
            for (int i = 0; i < 12; i++)
            {
                var tmp = dest + ".new";
                try
                {
                    File.Copy(src, tmp, true);
                    if (File.Exists(dest))
                    {
                        try { File.Replace(tmp, dest, null); }
                        catch { File.Delete(dest); File.Move(tmp, dest); }
                    }
                    else File.Move(tmp, dest);
                    return;
                }
                catch (Exception ex)
                {
                    last = ex;
                    Thread.Sleep(400);
                }
            }
            throw new IOException("无法写入 " + dest + "，文件可能被杀毒软件锁定。", last);
        }

        static void KillRunning()
        {
            try
            {
                foreach (var p in Process.GetProcessesByName("ShiDang"))
                {
                    try
                    {
                        string path = null;
                        try { path = p.MainModule.FileName; } catch { }
                        if (path == null || string.Equals(path, ExePath, StringComparison.OrdinalIgnoreCase))
                        {
                            p.Kill();
                            p.WaitForExit(3000);
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }

        static void CreateShortcut(string lnkPath, string target, string workDir, string desc)
        {
            try
            {
                var t = Type.GetTypeFromProgID("WScript.Shell");
                if (t == null) return;
                var shell = Activator.CreateInstance(t);
                var lnk = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
                var lt = lnk.GetType();
                lt.InvokeMember("TargetPath", BindingFlags.SetProperty, null, lnk, new object[] { target });
                lt.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, lnk, new object[] { workDir });
                lt.InvokeMember("IconLocation", BindingFlags.SetProperty, null, lnk, new object[] { target + ",0" });
                lt.InvokeMember("Description", BindingFlags.SetProperty, null, lnk, new object[] { desc });
                lt.InvokeMember("Save", BindingFlags.InvokeMethod, null, lnk, null);
            }
            catch { }
        }

        static void WriteRegistry(string version)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(RegKey))
            {
                if (k == null) return;
                k.SetValue("DisplayName", "拾档 (ShiDang)");
                k.SetValue("DisplayVersion", version);
                k.SetValue("Publisher", "ShiDang");
                k.SetValue("InstallLocation", InstallDir);
                k.SetValue("DisplayIcon", ExePath);
                k.SetValue("UninstallString", "\"" + UninstallPath + "\" --uninstall");
                k.SetValue("QuietUninstallString", "\"" + UninstallPath + "\" --uninstall --silent");
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                try
                {
                    long size = 0;
                    foreach (var f in Directory.GetFiles(InstallDir)) size += new FileInfo(f).Length;
                    k.SetValue("EstimatedSize", (int)(size / 1024), RegistryValueKind.DWord);
                }
                catch { }
            }
        }

        // ------------------------------------------------------------ uninstall
        static void Uninstall(bool silent)
        {
            if (!silent)
            {
                var r = MessageBox.Show("确定要卸载「拾档」吗？\n\n个人数据（收藏、历史、画像）将保留。",
                    "卸载 拾档", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (r != DialogResult.Yes) return;
            }

            KillRunning();
            try { Registry.CurrentUser.DeleteSubKeyTree(RegKey, false); } catch { }

            try
            {
                var startMenu = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName + ".lnk");
                if (File.Exists(startMenu)) File.Delete(startMenu);
                var desktop = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk");
                if (File.Exists(desktop)) File.Delete(desktop);
            }
            catch { }

            try
            {
                if (Directory.Exists(InstallDir)) Directory.Delete(InstallDir, true);
            }
            catch { }

            if (!silent)
                MessageBox.Show("已卸载。个人数据保留在：\n" + DataDir, "拾档", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    // ---------------------------------------------------------------- form
    internal class SetupForm : Form
    {
        readonly Label _sub = new Label();
        readonly Label _banner = new Label();
        readonly Label _status = new Label();
        readonly ProgressBar _bar = new ProgressBar();
        readonly CheckBox _desktop = new CheckBox();
        readonly CheckBox _launch = new CheckBox();
        readonly Button _install = new Button();
        readonly Button _cancel = new Button();
        string _existing;

        public SetupForm()
        {
            Text = "拾档 安装程序";
            ClientSize = new Size(560, 484);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(245, 241, 232);
            Font = new Font("Microsoft YaHei UI", 9f);
            AutoScaleMode = AutoScaleMode.Dpi;

            var title = new Label
            {
                Text = "拾档",
                Font = new Font("Microsoft YaHei UI", 26f, FontStyle.Bold),
                ForeColor = Color.FromArgb(25, 26, 24),
                AutoSize = true,
                Location = new Point(28, 22)
            };
            Controls.Add(title);

            var seal = new Label
            {
                Text = "档",
                Font = new Font("SimSun", 16f, FontStyle.Bold),
                ForeColor = Color.White,
                BackColor = Color.FromArgb(178, 58, 38),
                TextAlign = ContentAlignment.MiddleCenter,
                Size = new Size(38, 38),
                Location = new Point(150, 30)
            };
            Controls.Add(seal);

            _sub.Text = "Internet Archive 中文检索 · 网站时光机";
            _sub.ForeColor = Color.FromArgb(110, 108, 100);
            _sub.AutoSize = true;
            _sub.Location = new Point(31, 84);
            Controls.Add(_sub);

            _banner.AutoSize = false;
            _banner.Size = new Size(500, 62);
            _banner.Location = new Point(30, 112);
            _banner.TextAlign = ContentAlignment.MiddleLeft;
            _banner.Padding = new Padding(12, 0, 8, 0);
            _banner.Font = new Font("Microsoft YaHei UI", 8.8f);
            Controls.Add(_banner);

            _desktop.Text = "创建桌面快捷方式";
            _desktop.AutoSize = true;
            _desktop.Checked = true;
            _desktop.ForeColor = Color.FromArgb(60, 60, 56);
            _desktop.Location = new Point(32, 312);
            Controls.Add(_desktop);

            _launch.Text = "安装完成后启动";
            _launch.AutoSize = true;
            _launch.Checked = true;
            _launch.ForeColor = Color.FromArgb(60, 60, 56);
            _launch.Location = new Point(32, 340);
            Controls.Add(_launch);

            _bar.Style = ProgressBarStyle.Marquee;
            _bar.MarqueeAnimationSpeed = 0;
            _bar.Size = new Size(496, 6);
            _bar.Location = new Point(32, 384);
            Controls.Add(_bar);

            _status.Text = "准备安装";
            _status.ForeColor = Color.FromArgb(120, 118, 110);
            _status.AutoSize = true;
            _status.Location = new Point(32, 396);
            Controls.Add(_status);

            _install.Text = "安装";
            _install.Size = new Size(120, 36);
            _install.Location = new Point(288, 430);
            _install.FlatStyle = FlatStyle.Flat;
            _install.FlatAppearance.BorderSize = 0;
            _install.BackColor = Color.FromArgb(178, 58, 38);
            _install.ForeColor = Color.White;
            _install.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            _install.Click += (s, e) => DoInstall();
            Controls.Add(_install);

            _cancel.Text = "取消";
            _cancel.Size = new Size(100, 36);
            _cancel.Location = new Point(418, 430);
            _cancel.FlatStyle = FlatStyle.Flat;
            _cancel.FlatAppearance.BorderColor = Color.FromArgb(200, 194, 180);
            _cancel.BackColor = Color.FromArgb(255, 253, 247);
            _cancel.ForeColor = Color.FromArgb(60, 60, 56);
            _cancel.Click += (s, e) => Close();
            Controls.Add(_cancel);

            Load += (s, e) => Detect();
        }

        void Detect()
        {
            _existing = Program.InstalledVersion();
            if (!string.IsNullOrEmpty(_existing))
            {
                _banner.Text = "检测到已安装版本 " + _existing + "，本次将覆盖升级。\n个人数据（收藏、历史、画像）会完整保留。";
                _banner.BackColor = Color.FromArgb(252, 244, 228);
                _banner.ForeColor = Color.FromArgb(140, 90, 30);
                _install.Text = "升级";
            }
            else
            {
                _banner.Text = "将安装到：\n" + Program.InstallDirText;
                _banner.BackColor = Color.FromArgb(250, 247, 239);
                _banner.ForeColor = Color.FromArgb(110, 108, 100);
            }
        }

        void DoInstall()
        {
            _install.Enabled = false;
            _cancel.Enabled = false;
            _desktop.Enabled = false;
            _launch.Enabled = false;
            _bar.MarqueeAnimationSpeed = 30;
            _status.Text = "正在安装…";

            var t = new Thread(() =>
            {
                try
                {
                    Program.Install(!_desktop.Checked, _launch.Checked, msg =>
                    {
                        try { BeginInvoke(new Action(() => { _status.Text = msg; })); } catch { }
                    });
                    BeginInvoke(new Action(() =>
                    {
                        _bar.MarqueeAnimationSpeed = 0;
                        _bar.Style = ProgressBarStyle.Continuous;
                        _bar.Value = 100;
                        _status.Text = "安装完成";
                        var ver = Program.InstalledVersion();
                        MessageBox.Show("拾档 " + (ver ?? "") + " 已安装完成。\n\n开始菜单和桌面快捷方式已就绪。",
                            "安装完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        Close();
                    }));
                }
                catch (Exception ex)
                {
                    BeginInvoke(new Action(() =>
                    {
                        _bar.MarqueeAnimationSpeed = 0;
                        _status.Text = "安装失败";
                        MessageBox.Show("安装失败：\n" + ex.Message, "拾档", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        _install.Enabled = true;
                        _cancel.Enabled = true;
                    }));
                }
            });
            t.IsBackground = true;
            t.Start();
        }
    }
}
