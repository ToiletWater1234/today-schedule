using System;
using System.IO;
using System.Runtime.InteropServices;

namespace ReviewWidget
{
    sealed class StartupShortcut
    {
        readonly string folder;
        readonly string executable;

        public StartupShortcut(string folder, string executable)
        {
            this.folder = folder;
            this.executable = executable;
        }

        string ShortcutPath
        {
            get
            {
                if (string.IsNullOrEmpty(folder))
                    throw new InvalidOperationException("找不到当前用户的 Windows 启动文件夹。");
                return Path.Combine(folder, "TodaySchedule.lnk");
            }
        }

        public bool IsEnabled()
        {
            string path = ShortcutPath;
            return File.Exists(path) && WithShortcut(path, link =>
                string.Equals((string)link.TargetPath, executable, StringComparison.OrdinalIgnoreCase));
        }

        public bool Toggle()
        {
            string path = ShortcutPath;
            if (File.Exists(path))
            {
                if (!IsEnabled())
                    throw new InvalidOperationException("启动文件夹已有同名快捷方式，请先检查它的目标。");
                File.Delete(path);
                return false;
            }

            Directory.CreateDirectory(folder);
            // Save under a separate name first so another shortcut cannot be overwritten.
            string temporary = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".lnk");
            try
            {
                WithShortcut(temporary, link =>
                {
                    link.TargetPath = executable;
                    link.WorkingDirectory = Path.GetDirectoryName(executable);
                    link.IconLocation = executable + ",0";
                    link.Description = "在登录 Windows 时打开今日日程";
                    link.Save();
                    return true;
                });
                File.Move(temporary, path);
                return true;
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
        }

        static T WithShortcut<T>(string path, Func<dynamic, T> use)
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
            dynamic shortcut = null;
            try
            {
                shortcut = shell.CreateShortcut(path);
                return use(shortcut);
            }
            finally
            {
                if (shortcut != null)
                    Marshal.ReleaseComObject(shortcut);
                Marshal.ReleaseComObject(shell);
            }
        }
    }
}
