// 仅用于隔离测试的练习进程替身：收到文件信号后正常退出，不创建练习或联网。
using System;
using System.IO;
using System.Threading;

internal static class UpdateHold
{
    /// <summary>使用文件信号模拟用户主动关闭，验证更新器只等待而不终止进程。</summary>
    private static void Main()
    {
        string root = AppDomain.CurrentDomain.BaseDirectory;
        File.WriteAllText(Path.Combine(root, "process-started"), "ready");
        for (int i = 0; i < 300 && !File.Exists(Path.Combine(root, "process-exit")); i++) Thread.Sleep(100);
    }
}
