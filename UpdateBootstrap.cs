// 四个启动入口共用的安装保护与崩溃恢复。此文件不联网，不更改练习设置。
using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace PracticeUpdates
{
    /// <summary>协调启动入口和外部恢复进程，避免在占用自身程序文件时恢复。</summary>
    internal static class UpdateBootstrap
    {
        /// <summary>安装期间不进入练习；发现中断事务时先让外部更新器恢复，避免自身文件被锁定。</summary>
        internal static bool AllowStart(string root)
        {
            if (!Directory.Exists(Path.Combine(root, ".update"))) return true;
            try
            {
                string journal = UpdatePaths.Within(root, ".update/transaction.json");
                if (!File.Exists(journal))
                {
                    // 无待恢复事务时只探测现有锁，不要求目录可写，保持只读目录中的离线练习可用。
                    string existingLock = UpdatePaths.Within(root, ".update/install.lock");
                    if (File.Exists(existingLock))
                        using (new FileStream(existingLock, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) { }
                    return true;
                }
                using (UpdateStorage.Lock(root, "install"))
                {
                    if (!File.Exists(UpdatePaths.Within(root, ".update/transaction.json"))) return true;
                    var transaction = new UpdateTransaction(root);
                    transaction.Load();
                    if (transaction.Journal.State == "Committed" || transaction.Journal.State == "RolledBack")
                    { transaction.Finish(); return true; }
                    string runner = UpdatePaths.Within(root, ".update/" + transaction.Journal.Stage + "/runner.exe");
                    if (!File.Exists(runner)) runner = UpdatePaths.Within(root, "PracticeUpdater.exe");
                    using (StartRunner(runner, "--recover", root, null)) { }
                    return false;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("程序正在更新，或上次更新需要恢复。请先查看更新器窗口，再重新启动。\r\n" +
                    "请保留 .update 目录中的备份。\r\n" + ex.Message, "更新保护", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
        }

        /// <summary>复制到系统临时目录运行，根目录中的更新器也能安全替换。</summary>
        internal static Process StartRunner(string source, string mode, string root, string stage)
        {
            string directory = Path.Combine(Path.GetTempPath(), "PracticeToolkitUpdater-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            string runner = Path.Combine(directory, "PracticeUpdater.exe");
            File.Copy(source, runner);
            return Process.Start(new ProcessStartInfo { FileName = runner, WorkingDirectory = directory, UseShellExecute = false,
                Arguments = mode + " " + Quote(Path.GetFullPath(root)) + (stage == null ? "" : " " + Quote(stage)) });
        }

        /// <summary>按 Windows 参数规则转义反斜杠和引号，不经过命令解释器。</summary>
        internal static string Quote(string value)
        {
            var result = new StringBuilder("\"");
            int slashes = 0;
            foreach (char c in value)
            {
                if (c == '\\') { slashes++; continue; }
                if (c == '"') result.Append('\\', slashes * 2 + 1);
                else result.Append('\\', slashes);
                result.Append(c);
                slashes = 0;
            }
            result.Append('\\', slashes * 2);
            return result.Append('"').ToString();
        }
    }
}
