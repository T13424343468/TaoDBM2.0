// TaoDBM 自研安装器入口（2026-12-05 老板拍板落码）
// 模式：默认＝三屏安装界面；--elevated＝提权重启后的续装标记；--silent＝云测装卸链无界面验证；--uninstall＝按安装清单卸载。
using System;
using System.Windows.Forms;

namespace TaoDBM.Installer
{
    internal static class Program
    {
        [STAThread]
        internal static int Main(string[] args)
        {
            ApplicationConfiguration.Initialize();

            if (args.Length >= 2 && string.Equals(args[0], "--uninstall", StringComparison.OrdinalIgnoreCase))
            {
                return InstallEngine.RunUninstall(args[1]);
            }

            if (args.Length >= 3 && string.Equals(args[0], "--silent", StringComparison.OrdinalIgnoreCase))
            {
                return InstallEngine.RunSilent(args[1], string.Equals(args[2], "true", StringComparison.OrdinalIgnoreCase));
            }

            bool elevated = args.Length >= 1 && string.Equals(args[0], "--elevated", StringComparison.OrdinalIgnoreCase);
            Application.Run(new InstallerForm(elevated));
            return 0;
        }
    }
}
