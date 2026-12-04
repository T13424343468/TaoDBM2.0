// 安装引擎：payload 解压（逐文件真进度）＋系统区域写入（免授权/一次授权双模式）＋静默结束进程＋卸载。
// 纪律：零第三方包；结束进程不走 cmd.exe（黑框根除）；所有写系统区域的操作仅在提权实例或显式授权路径执行。
using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;

namespace TaoDBM.Installer
{
    internal sealed class InstallManifest
    {
        public string Version { get; set; } = "2.0.0";
        public string InstallDir { get; set; } = "";
        public bool AllUsers { get; set; }
        public List<string> Files { get; set; } = new();
    }

    internal sealed class InstallEngine
    {
        private const string PayloadResourceName = "TaoDBM.Installer.Payload.payload.zip";
        private const string UninstallKeyName = "TaoDBM-2.0.0_x64";
        private const string FileAssocProgId = "TaoDBM.sql.2";
        public const string AppExeName = "TaoDBM.exe";
        public const string SetupExeName = "TaoDBMSetup.exe";
        public const string ManifestFileName = "install.manifest.json";

        public static string DefaultDir(bool allUsers) => allUsers
            ? @"D:\TaoDBM"
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "TaoDBM");

        // ---- 结束运行中的 TaoDBM：Process API 静默收尾，零黑框 ----
        public static void KillRunningApp()
        {
            foreach (var p in Process.GetProcessesByName("TaoDBM"))
            {
                try
                {
                    if (!p.HasExited)
                    {
                        p.CloseMainWindow();
                        if (!p.WaitForExit(3000)) p.Kill(entireProcessTree: true);
                    }
                }
                catch { /* 进程已退出或不可访问，忽略 */ }
                finally { p.Dispose(); }
            }
        }

        // ---- payload 获取：优先内嵌资源，其次同目录 payload.zip（云测免重编场景） ----
        private static Stream? OpenPayload()
        {
            var asm = typeof(InstallEngine).Assembly;
            var res = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith("payload.zip", StringComparison.OrdinalIgnoreCase));
            if (res != null) return asm.GetManifestResourceStream(res);
            var local = Path.Combine(AppContext.BaseDirectory, "payload.zip");
            return File.Exists(local) ? File.OpenRead(local) : null;
        }

        public static long PayloadTotalBytes()
        {
            using var s = OpenPayload();
            return s?.Length ?? 0;
        }

        // ---- 安装主流程：结束进程 → 解压（逐文件回调）→ 注册表/PATH/快捷方式/文件关联 → 安装清单落盘 ----
        public static InstallManifest Install(string dir, bool allUsers, Action<int, string, long, long> onProgress, CancellationToken ct)
        {
            KillRunningApp();

            Directory.CreateDirectory(dir);
            var manifest = new InstallManifest { InstallDir = dir, AllUsers = allUsers };

            using var payload = OpenPayload() ?? throw new InvalidOperationException("安装包缺少内嵌 payload（payload.zip）。");
            using var zip = new ZipArchive(payload, ZipArchiveMode.Read, leaveOpen: true);

            long total = payload.Length, done = 0;
            int index = 0;
            foreach (var entry in zip.Entries)
            {
                ct.ThrowIfCancellationRequested();
                if (string.IsNullOrEmpty(entry.Name) && entry.FullName.EndsWith("/", StringComparison.Ordinal))
                {
                    Directory.CreateDirectory(Path.Combine(dir, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
                    continue;
                }
                string target = Path.Combine(dir, entry.FullName.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using (var es = entry.Open())
                using (var fs = File.Create(target))
                {
                    es.CopyTo(fs);
                }
                File.SetLastWriteTime(target, entry.LastWriteTime.DateTime);
                manifest.Files.Add(entry.FullName.Replace('/', Path.DirectorySeparatorChar));
                done += entry.Length;
                index++;
                onProgress(index, entry.Name, done, total);
            }

            CopySelfForUninstall(dir);
            WriteShortcuts(dir, allUsers);
            WriteFileAssociation(dir, allUsers);
            WritePath(dir, allUsers);
            WriteUninstallEntry(dir, allUsers);

            File.WriteAllText(Path.Combine(dir, ManifestFileName), JsonSerializer.Serialize(manifest));
            return manifest;
        }

        // ---- 卸载器自举：把安装器 exe 复制进安装目录，ARP「卸载」入口才有着落（升级重装时覆盖更新） ----
        private static void CopySelfForUninstall(string dir)
        {
            try
            {
                var self = Environment.ProcessPath;
                var target = Path.Combine(dir, SetupExeName);
                if (!string.IsNullOrEmpty(self) && !string.Equals(self, target, StringComparison.OrdinalIgnoreCase))
                    File.Copy(self, target, overwrite: true);
            }
            catch { /* 复制失败不阻断安装；云测静默链走原始路径不受影响 */ }
        }

        // ---- 卸载：按清单删文件 → 清注册表/PATH/快捷方式/关联 → 删目录 ----
        public static int RunUninstall(string dir)
        {
            try
            {
                string manifestPath = Path.Combine(dir, ManifestFileName);
                InstallManifest? m = File.Exists(manifestPath)
                    ? JsonSerializer.Deserialize<InstallManifest>(File.ReadAllText(manifestPath))
                    : null;
                bool allUsers = m?.AllUsers ?? false;

                KillRunningApp();

                if (m != null)
                {
                    foreach (var f in m.Files.AsEnumerable().Reverse())
                    {
                        try { var p = Path.Combine(dir, f); if (File.Exists(p)) File.Delete(p); } catch { }
                    }
                }

                RemoveFileAssociation(allUsers);
                RemovePath(dir, allUsers);
                RemoveShortcuts(dir, allUsers);
                RemoveUninstallEntry(allUsers);

                try
                {
                    if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
                }
                catch { /* 自身 exe 占用等残留，尽力而为 */ }
                return 0;
            }
            catch
            {
                return 1;
            }
        }

        // ---- 云测无界面装卸链验证 ----
        public static int RunSilent(string dir, bool allUsers)
        {
            try
            {
                // 升级场景：目标目录已有安装清单则先静默卸旧
                if (File.Exists(Path.Combine(dir, ManifestFileName))) RunUninstall(dir);
                Install(dir, allUsers, (_, _, _, _) => { }, CancellationToken.None);
                return 0;
            }
            catch
            {
                return 1;
            }
        }

        // ---- 注册表与快捷方式 ----
        private static Microsoft.Win32.RegistryKey UninstallRoot(bool allUsers) =>
            Microsoft.Win32.RegistryKey.OpenBaseKey(allUsers ? Microsoft.Win32.RegistryHive.LocalMachine : Microsoft.Win32.RegistryHive.CurrentUser,
                Microsoft.Win32.RegistryView.Registry64);

        private static void WriteUninstallEntry(string dir, bool allUsers)
        {
            using var root = UninstallRoot(allUsers);
            using var k = root.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + UninstallKeyName);
            string setup = Path.Combine(dir, SetupExeName);
            k.SetValue("DisplayName", "TaoDBM 2.0.0");
            k.SetValue("DisplayVersion", "2.0.0");
            k.SetValue("Publisher", "TaoDBM");
            k.SetValue("InstallLocation", dir);
            k.SetValue("DisplayIcon", Path.Combine(dir, AppExeName));
            k.SetValue("UninstallString", $"\"{setup}\" --uninstall \"{dir}\"");
            k.SetValue("NoModify", 1, Microsoft.Win32.RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, Microsoft.Win32.RegistryValueKind.DWord);
        }

        private static void RemoveUninstallEntry(bool allUsers)
        {
            using var root = UninstallRoot(allUsers);
            root.DeleteSubKeyTree(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + UninstallKeyName, false);
        }

        private static void WritePath(string dir, bool allUsers)
        {
            var target = allUsers ? EnvironmentVariableTarget.Machine : EnvironmentVariableTarget.User;
            string cur = Environment.GetEnvironmentVariable("Path", target) ?? "";
            if (!cur.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Contains(dir, StringComparer.OrdinalIgnoreCase))
            {
                Environment.SetEnvironmentVariable("Path",
                    string.IsNullOrEmpty(cur) ? dir : cur.TrimEnd(';') + ";" + dir, target);
            }
        }

        private static void RemovePath(string dir, bool allUsers)
        {
            var target = allUsers ? EnvironmentVariableTarget.Machine : EnvironmentVariableTarget.User;
            string cur = Environment.GetEnvironmentVariable("Path", target) ?? "";
            var parts = cur.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(p => !string.Equals(p, dir, StringComparison.OrdinalIgnoreCase));
            Environment.SetEnvironmentVariable("Path", string.Join(";", parts), target);
        }

        private static void WriteShortcuts(string dir, bool allUsers)
        {
            string exe = Path.Combine(dir, AppExeName);
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string programs = Environment.GetFolderPath(allUsers ? Environment.SpecialFolder.CommonStartMenu : Environment.SpecialFolder.StartMenu);
            CreateShortcut(Path.Combine(desktop, "TaoDBM.lnk"), exe, dir);
            Directory.CreateDirectory(Path.Combine(programs, "TaoDBM"));
            CreateShortcut(Path.Combine(programs, "TaoDBM", "TaoDBM.lnk"), exe, dir);
        }

        private static void RemoveShortcuts(string dir, bool allUsers)
        {
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string programs = Environment.GetFolderPath(allUsers ? Environment.SpecialFolder.CommonStartMenu : Environment.SpecialFolder.StartMenu);
            TryDelete(Path.Combine(desktop, "TaoDBM.lnk"));
            TryDelete(Path.Combine(programs, "TaoDBM", "TaoDBM.lnk"));
            TryDeleteDir(Path.Combine(programs, "TaoDBM"));
        }

        // .lnk 生成走 WScript.Shell COM（系统自带，零第三方包）
        private static void CreateShortcut(string lnkPath, string exePath, string workDir)
        {
            try
            {
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!)!;
                dynamic lnk = shell.CreateShortcut(lnkPath);
                lnk.TargetPath = exePath;
                lnk.WorkingDirectory = workDir;
                lnk.IconLocation = exePath + ",0";
                lnk.Save();
            }
            catch { /* 快捷方式失败不阻断安装 */ }
        }

        private static void WriteFileAssociation(string dir, bool allUsers)
        {
            using var root = UninstallRoot(allUsers);
            using var cls = root.CreateSubKey(@"Software\Classes\" + FileAssocProgId);
            cls.SetValue("", "TaoDBM SQL 脚本");
            using var cmd = cls.CreateSubKey(@"shell\open\command");
            cmd.SetValue("", $"\"{Path.Combine(dir, AppExeName)}\" \"%1\"");
            using var ext = root.CreateSubKey(@"Software\Classes\.sql");
            ext.SetValue("", FileAssocProgId);
        }

        private static void RemoveFileAssociation(bool allUsers)
        {
            using var root = UninstallRoot(allUsers);
            root.DeleteSubKeyTree(@"Software\Classes\" + FileAssocProgId, false);
            using var ext = root.OpenSubKey(@"Software\Classes\.sql", writable: true);
            if (ext != null && string.Equals(ext.GetValue("") as string, FileAssocProgId, StringComparison.Ordinal)) ext.DeleteValue("");
        }

        private static void TryDelete(string p) { try { if (File.Exists(p)) File.Delete(p); } catch { } }
        private static void TryDeleteDir(string p) { try { if (Directory.Exists(p)) Directory.Delete(p, recursive: true); } catch { } }
    }
}
