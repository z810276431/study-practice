// 自动更新回归：假网络、独占测试目录和故障注入，不触碰用户配置或真实 Release。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using PracticeUpdates;

internal static class UpdateTests
{
    private static int _checks;
    private static readonly string TestRoot = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "obj", "update-tests");

    /// <summary>顺序运行跨进程和 UI 检查，避免焦点及进程状态互相干扰。</summary>
    [STAThread]
    private static int Main()
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Control.CheckForIllegalCrossThreadCalls = true;
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        try
        {
            Protocol(); Downloads(); Protection(); CrashRecovery(); Installer(); Interface();
            Console.WriteLine("UPDATE TESTS: PASS (" + _checks + " checks)");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine("UPDATE TESTS: FAIL\n" + ex); return 1; }
    }

    /// <summary>数字版本、Gitee 主源、GitHub 回退与旧 Release 兼容均由假响应验证。</summary>
    private static void Protocol()
    {
        Assert(UpdateVersion.Parse("v1.10.0") > UpdateVersion.Parse("1.9.9"), "versions compare numerically");
        foreach (string value in new[] { "1.0", "1.0.0.1", "1.0.0-beta", "../1.0.0", "65535.0.0" })
            Throws<InvalidDataException>(delegate { UpdateVersion.Parse(value); }, "reject unsupported version " + value);
        var validateUrl = typeof(HttpUpdateTransport).GetMethod("ValidateUrl", BindingFlags.Static | BindingFlags.NonPublic);
        foreach (string url in new[] {
            UpdateClient.GiteeLatestUrl,
            "https://raw.giteeusercontent.com/zhao-yuhai/study-practice/main/updates/latest.json",
            "https://foruda.gitee.com/attachment/update.json",
            "https://api.github.com/repos/test/releases/latest" })
            validateUrl.Invoke(null, new object[] { url });
        bool rejectedUrl = false;
        try { validateUrl.Invoke(null, new object[] { "https://evil.example/update.json" }); }
        catch (TargetInvocationException ex) { rejectedUrl = ex.InnerException is InvalidDataException; }
        Assert(rejectedUrl, "update URL allowlist rejects unrelated hosts");
        foreach (string unsupported in new[] { "other.ps1", "voices/model.onnx", "conf/speech.ini", "PracticeKokoro.exe", "install-kokoro.ps1" })
            Assert(!UpdatePaths.IsPayload(unsupported), "model resources and unrelated scripts stay outside update payload " + unsupported);
        Assert(UpdateBootstrap.Quote("E:\\folder name\\") == "\"E:\\folder name\\\\\"", "Windows argument quoting preserves trailing slash");
        using (var fixture = new Fixture())
        {
            var transport = fixture.Transport();
            var client = new UpdateClient(transport);
            transport.ErrorUrl = UpdateClient.GiteeLatestUrl;
            Assert(client.Check("1.0.0", CancellationToken.None).Manifest.Version == "9.9.9", "GitHub fallback works when Gitee primary source is unavailable");
            transport = fixture.Transport(); client = new UpdateClient(transport);
            var newerGitee = fixture.Release(); newerGitee.Tag = "v10.0.0";
            var newerManifest = new UpdateManifest { Schema=fixture.Next.Schema, Version="10.0.0", Files=fixture.Next.Files };
            transport.Bytes[UpdateClient.GiteeLatestUrl] = Json(newerGitee);
            transport.Bytes["https://github.com/test/update.json"] = Json(newerManifest);
            foreach (var asset in newerGitee.Assets) if (asset.Name == "update.json") asset.Size = Json(newerManifest).Length;
            Assert(client.Check("1.0.0", CancellationToken.None).Manifest.Version == "10.0.0", "Gitee primary source update is accepted");
            transport = fixture.Transport(); client = new UpdateClient(transport);
            var newerGithub = fixture.Release(); newerGithub.Tag = "v10.0.0";
            transport.Bytes[UpdateClient.LatestUrl] = Json(newerGithub);
            transport.Bytes["https://github.com/test/update.json"] = Json(newerManifest);
            foreach (var asset in newerGithub.Assets) if (asset.Name == "update.json") asset.Size = Json(newerManifest).Length;
            Assert(client.Check("1.0.0", CancellationToken.None).Manifest.Version == "10.0.0", "highest verified source version is selected");
            transport = fixture.Transport(); client = new UpdateClient(transport);
            Assert(client.Check("9.9.9", CancellationToken.None) == null, "same version does not update");
            Assert(client.Check("10.0.0", CancellationToken.None) == null, "older release does not downgrade");
            Assert(client.Check("1.0.0", CancellationToken.None).Manifest.Version == "9.9.9", "new stable release returns verified manifest");
            var release = fixture.Release(); release.Prerelease = true;
            transport.Bytes[UpdateClient.GiteeLatestUrl] = Json(release);
            transport.Bytes[UpdateClient.LatestUrl] = Json(release);
            Assert(client.Check("1.0.0", CancellationToken.None) == null, "prerelease ignored");
            release.Prerelease = false; release.Draft = true;
            transport.Bytes[UpdateClient.GiteeLatestUrl] = Json(release);
            transport.Bytes[UpdateClient.LatestUrl] = Json(release);
            Assert(client.Check("1.0.0", CancellationToken.None) == null, "draft ignored");
            release.Draft = false; release.Assets.RemoveAt(release.Assets.Count - 1);
            transport.Bytes[UpdateClient.GiteeLatestUrl] = Json(release);
            transport.Bytes[UpdateClient.LatestUrl] = Json(release);
            Throws<InvalidDataException>(delegate { client.Check("1.0.0", CancellationToken.None); }, "old release without manifest requires manual download");
            transport = fixture.Transport(); client = new UpdateClient(transport);
            transport.Bytes[UpdateClient.GiteeLatestUrl] = Encoding.UTF8.GetBytes("broken JSON");
            transport.Bytes[UpdateClient.LatestUrl] = Encoding.UTF8.GetBytes("broken JSON");
            Throws<Exception>(delegate { client.Check("1.0.0", CancellationToken.None); }, "invalid JSON is not an update");
            var manifest = fixture.Next;
            manifest.Files.Add(manifest.Files[0]);
            Throws<InvalidDataException>(delegate { UpdateStorage.Validate(manifest); }, "duplicate path rejected");
            manifest.Files.RemoveAt(manifest.Files.Count - 1);
            string path = manifest.Files[0].Path; manifest.Files[0].Path = "conf/arithmetic.ini";
            Throws<InvalidDataException>(delegate { UpdateStorage.Validate(manifest); }, "configuration paths cannot enter payload");
            manifest.Files[0].Path = path;
            foreach (string unsafePath in new[] { "../outside", "C:/outside", "a/../b", "a\\b", "/outside", "a./b" })
                Throws<InvalidDataException>(delegate { UpdatePaths.Within(fixture.Root, unsafePath); }, "path traversal rejected " + unsafePath);
            transport = fixture.Transport(); transport.Error = new WebException("test timeout", WebExceptionStatus.Timeout);
            Throws<WebException>(delegate { new UpdateClient(transport).Check("1.0.0", CancellationToken.None); }, "timeout propagated instead of reporting latest");
            using (var cancelled = new CancellationTokenSource())
            { cancelled.Cancel(); Throws<OperationCanceledException>(delegate { new UpdateClient(fixture.Transport()).Check("1.0.0", cancelled.Token); }, "check can cancel"); }
        }
    }

    /// <summary>验证下载、取消、坏哈希和锁冲突都不会修改正式目录中的任何文件。</summary>
    private static void Downloads()
    {
        using (var fixture = new Fixture())
        {
            var original = fixture.Snapshot();
            var transport = fixture.Transport(); var client = new UpdateClient(transport);
            var offer = client.Check("1.0.0", CancellationToken.None);
            int percent = 0;
            using (var downloaded = client.Download(fixture.Root, offer, delegate(int p) { percent = p; }, CancellationToken.None))
            {
                Assert(percent == 100 && File.Exists(fixture.At(".update/" + downloaded.Stage + "/manifest.json")), "all downloads verified before returning");
                Throws<IOException>(delegate { client.Download(fixture.Root, offer, null, CancellationToken.None); }, "second update cannot download concurrently");
                fixture.AssertSnapshot(original, "downloading leaves installed files unchanged");
            }
            transport.Corrupt = true;
            Throws<InvalidDataException>(delegate { client.Download(fixture.Root, offer, null, CancellationToken.None); }, "bad checksum prevents installation");
            transport.Corrupt = false;
            using (var cancel = new CancellationTokenSource())
            {
                transport.BeforeDownload = delegate { cancel.Cancel(); };
                Throws<OperationCanceledException>(delegate { client.Download(fixture.Root, offer, null, cancel.Token); }, "cancelled download cleaned up");
            }
            transport.BeforeDownload = null;
            transport.DownloadError = new UnauthorizedAccessException("test directory is not writable");
            Throws<UnauthorizedAccessException>(delegate { client.Download(fixture.Root, offer, null, CancellationToken.None); }, "permission failure keeps current installation");
            transport.DownloadError = null;
            string installLock = fixture.At(".update/install.lock");
            File.SetAttributes(installLock, FileAttributes.ReadOnly);
            try
            {
                Throws<UnauthorizedAccessException>(delegate { client.Download(fixture.Root, offer, null, CancellationToken.None); }, "real read-only lock prevents installation writes");
                Assert(UpdateBootstrap.AllowStart(fixture.Root), "read-only staging without a transaction allows offline startup");
            }
            finally { File.SetAttributes(installLock, FileAttributes.Normal); }
            using (UpdateStorage.Lock(fixture.Root, "install"))
                Throws<IOException>(delegate { client.Download(fixture.Root, offer, null, CancellationToken.None); }, "active installer blocks another download");
            Assert(Directory.GetDirectories(fixture.At(".update"), "work-*").Length == 1, "failed downloads remove only their own stage");
            fixture.AssertSnapshot(original, "failed and cancelled downloads preserve every installed file");
        }
    }

    /// <summary>默认文件升级，自定义和无法识别的旧文件都保留，配置及任意文件不在更新范围。</summary>
    private static void Protection()
    {
        for (int mode = 0; mode < 5; mode++)
            using (var fixture = new Fixture())
            {
                bool customWords = mode == 1 || mode == 3;
                bool customBank = mode == 2 || mode == 3;
                if (customWords) Write(fixture.At("words.txt"), "老师的词库");
                if (customBank) Write(fixture.At("情景题库.txt"), "老师的题库");
                if (mode == 4) File.Delete(fixture.At("update.json"));
                string words = File.ReadAllText(fixture.At("words.txt"), Encoding.UTF8);
                string bank = File.ReadAllText(fixture.At("情景题库.txt"), Encoding.UTF8);
                var tx = fixture.Begin(); tx.Apply(null);
                Assert(tx.Journal.State == "Committed", "complete transaction commits mode " + mode);
                Assert(File.ReadAllText(fixture.At("words.txt"), Encoding.UTF8) == (customWords || mode == 4 ? words : "new:words.txt"), "word data policy mode " + mode);
                Assert(File.ReadAllText(fixture.At("情景题库.txt"), Encoding.UTF8) == (customBank || mode == 4 ? bank : "new:情景题库.txt"), "scenario data policy mode " + mode);
                if (customWords || mode == 4) Assert(File.ReadAllText(fixture.At("defaults/9.9.9/words.txt"), Encoding.UTF8) == "new:words.txt", "new stock words available separately");
                if (customBank || mode == 4) Assert(File.ReadAllText(fixture.At("defaults/9.9.9/情景题库.txt"), Encoding.UTF8) == "new:情景题库.txt", "new stock bank available separately");
                Assert(File.ReadAllText(fixture.At("conf/arithmetic.ini"), Encoding.UTF8) == "level=Advanced", "personal INI retained");
                Assert(File.ReadAllText(fixture.At("teacher-note.txt"), Encoding.UTF8) == "keep me", "unlisted files retained");
                Assert(UpdateStorage.Read<UpdateManifest>(fixture.At("update.json")).Version == "9.9.9", "baseline updated only on commit");
                // 已提交事务即使下次启动才清理，也不能退回旧程序。
                var recovered = new UpdateTransaction(fixture.Root); recovered.Load(); recovered.Rollback(); recovered.Finish();
                Assert(File.ReadAllText(fixture.At("PracticeUpdater.exe"), Encoding.UTF8) == "new:PracticeUpdater.exe", "updater itself replaced and committed recovery preserved");
                Assert(!File.Exists(fixture.At(".update/transaction.json")), "terminal journal cleaned up");
            }
    }

    /// <summary>在每个写入边界模拟断电，重新加载磁盘记录而不是依赖内存进行恢复。</summary>
    private static void CrashRecovery()
    {
        for (int fault = 0; fault <= UpdatePaths.Required.Length; fault++)
            using (var fixture = new Fixture())
            {
                var before = fixture.Snapshot(); var tx = fixture.Begin(); int failAt = fault;
                Throws<IOException>(delegate { tx.Apply(delegate(int index) { if (index == failAt) throw new IOException("simulated power loss"); }); }, "fault injected at file boundary " + fault);
                var recovered = new UpdateTransaction(fixture.Root); recovered.Load(); recovered.Rollback(); recovered.Rollback();
                fixture.AssertSnapshot(before, "disk journal restores all files at boundary " + fault);
                recovered.Finish();
            }
        using (var fixture = new Fixture())
        {
            var before = fixture.Snapshot(); var tx = fixture.Begin();
            using (File.Open(fixture.At("PinyinPractice.exe"), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Throws<IOException>(delegate { tx.Apply(null); }, "locked executable stops replacement");
                tx.Rollback();
            }
            fixture.AssertSnapshot(before, "locked executable rolls back preceding replacement"); tx.Finish();
        }
        using (var fixture = new Fixture())
        {
            var before = fixture.Snapshot(); var tx = fixture.Begin();
            Throws<IOException>(delegate { tx.Apply(delegate(int i) { if (i == 2) throw new IOException("power loss"); }); }, "interrupted update prepared for recovery");
            var recovery = new UpdateTransaction(fixture.Root); recovery.Load();
            using (File.Open(fixture.At("PinyinPractice.exe"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Throws<IOException>(delegate { recovery.Rollback(); }, "interrupted recovery retains its journal and backups");
            recovery = new UpdateTransaction(fixture.Root); recovery.Load(); recovery.Rollback();
            fixture.AssertSnapshot(before, "recovery can resume after partial rollback"); recovery.Finish();
        }
        using (var fixture = new Fixture())
        {
            var tx = fixture.Begin();
            Throws<IOException>(delegate { tx.Apply(delegate(int i) { if (i == 0) throw new IOException("power loss"); }); }, "unknown edit recovery fixture");
            Write(fixture.At("PracticeToolkit.exe"), "externally modified");
            var recovery = new UpdateTransaction(fixture.Root); recovery.Load();
            Throws<IOException>(delegate { recovery.Rollback(); }, "unknown file edits are not overwritten by recovery");
            Assert(File.Exists(fixture.At(".update/transaction.json")), "unresolved recovery retains transaction");
        }
    }

    /// <summary>真实的隔离进程模拟未关闭窗口，验证等待、主动退出和取消。</summary>
    private static void Installer()
    {
        for (int mode = 0; mode < 2; mode++)
            using (var fixture = new Fixture())
            using (var cancel = new CancellationTokenSource())
            {
                File.Copy(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "UpdateHold.exe"), fixture.At("PinyinPractice.exe"), true);
                using (var process = Process.Start(new ProcessStartInfo { FileName = fixture.At("PinyinPractice.exe"), UseShellExecute = false, CreateNoWindow = true }))
                {
                    try
                    {
                        Wait(delegate { return File.Exists(fixture.At("process-started")); }, "isolated practice process starts");
                        Assert(UpdateProcesses.Running(fixture.Root).Contains("PinyinPractice"), "same-directory running process detected");
                        Assert(UpdateProcesses.Running(Path.Combine(fixture.Root, "another-install")).Count == 0, "other installation process ignored");
                        int waited = 0; int selected = mode;
                        var result = UpdateInstaller.Run(fixture.Root, fixture.Stage, false, cancel.Token, delegate(int percent, string status)
                        {
                            if (percent == 5)
                            {
                                waited++;
                                Assert(!process.HasExited, "installer does not kill active practice");
                                if (selected == 0) Write(fixture.At("process-exit"), "close normally");
                                else cancel.Cancel();
                            }
                        });
                        Assert(waited > 0, "installer waits before writing");
                        Assert(result.Success == (mode == 0), "wait or cancel produces correct result");
                        Assert(!File.Exists(fixture.At(".update/transaction.json")), "installer terminal state cleaned");
                        if (mode == 1) Assert(File.ReadAllText(fixture.At("ArithmeticPractice.exe"), Encoding.UTF8) == "old:ArithmeticPractice.exe", "cancel while waiting leaves old files intact");
                    }
                    finally
                    {
                        Write(fixture.At("process-exit"), "close normally");
                        if (!process.WaitForExit(5000)) { process.Kill(); process.WaitForExit(); }
                    }
                }
            }
        using (var fixture = new Fixture())
        {
            var before = fixture.Snapshot(); var tx = fixture.Begin();
            Throws<IOException>(delegate { tx.Apply(delegate(int i) { if (i == 3) throw new IOException("power loss"); }); }, "installer recovery fixture");
            var result = UpdateInstaller.Run(fixture.Root, null, true, CancellationToken.None, delegate { });
            Assert(result.Success && result.Restart, "startup recovery permits restart after restoring");
            fixture.AssertSnapshot(before, "recovery coordinator restores old installation");
        }
        using (var fixture = new Fixture())
        {
            string source = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "UpdateHold.exe");
            using (var process = UpdateBootstrap.StartRunner(source, "--recover", fixture.Root, null))
            {
                string runner = null;
                try
                {
                    Wait(delegate { try { runner = process.MainModule.FileName; return File.Exists(Path.Combine(Path.GetDirectoryName(runner), "process-started")); } catch { return false; } }, "temporary updater copy starts");
                    Assert(!runner.StartsWith(fixture.Root, StringComparison.OrdinalIgnoreCase), "updater runs outside installation directory");
                    string current = fixture.At("PracticeUpdater.exe");
                    File.Move(current, fixture.At("updater-old.bak"));
                    Write(current, "updated helper");
                    Assert(File.ReadAllText(current, Encoding.UTF8) == "updated helper", "running temporary helper does not lock installed updater");
                }
                finally
                {
                    if (runner != null) Write(Path.Combine(Path.GetDirectoryName(runner), "process-exit"), "close normally");
                    if (!process.WaitForExit(5000)) { process.Kill(); process.WaitForExit(); }
                    if (runner != null)
                    {
                        string temporary = Path.GetFullPath(Path.GetDirectoryName(runner));
                        if (temporary.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) && Path.GetFileName(temporary).StartsWith("PracticeToolkitUpdater-"))
                            Directory.Delete(temporary, true);
                    }
                }
            }
        }
    }

    /// <summary>实际 WinForms 控件验证后台不抢焦点、可访问说明和取消路径，完全不联网或朗读。</summary>
    private static void Interface()
    {
        using (var fixture = new Fixture())
        using (var form = new Form { Size = new Size(720, 460), Font = new Font("Microsoft YaHei UI", 12F), Text = "更新界面隔离测试" })
        {
            var focus = new Button { Text = "练习", Dock = DockStyle.Bottom };
            var transport = fixture.Transport();
            var panel = new UpdatePanel(fixture.Root, transport, delegate { });
            form.Controls.Add(panel); form.Controls.Add(focus); form.Show(); focus.Focus();
            panel.Check(false);
            Wait(delegate { return Field<Button>(panel, "_check").Enabled; }, "background check completes");
            Assert(focus.Focused, "new release does not steal practice-button focus");
            Assert(Field<Button>(panel, "_install").Visible && Field<Button>(panel, "_later").Visible, "new release exposes update and later actions");
            var notes = Field<TextBox>(panel, "_notes");
            Assert(notes.ReadOnly && notes.AccessibleName.Contains("更新说明"), "release notes are keyboard-readable and accessible");
            var status = Field<Label>(panel, "_status");
            Assert(status.Text == status.AccessibleName && status.Text.Contains("9.9.9"), "new version status shared with screen reader");
            using (var bitmap = new Bitmap(form.Width, form.Height))
            { form.DrawToBitmap(bitmap, form.ClientRectangle); bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "update-panel-test.png")); }
            Field<Button>(panel, "_later").PerformClick();
            Assert(!Field<Button>(panel, "_install").Visible && Field<Button>(panel, "_check").Focused, "later dismisses offer and restores useful focus");
            transport.Block = true; panel.Check(true);
            Assert(Field<Button>(panel, "_cancel").Visible, "busy check exposes keyboard-accessible cancel");
            Field<Button>(panel, "_cancel").PerformClick();
            Wait(delegate { return Field<Button>(panel, "_check").Enabled; }, "cancelled background check completes");
            Assert(status.Text.Contains("取消"), "cancelled check does not report latest version: " + status.Text);
            transport.Block = false;
            Write(fixture.At(".update/result.txt"), "已保留个人题库，新版在 defaults 文件夹。");
            panel.OnLauncherShown();
            Wait(delegate { return Field<Button>(panel, "_check").Enabled; }, "launcher checks after displaying previous update result");
            Assert(status.Text.Contains("已保留个人题库") && status.Text.Contains("发现新版本"), "update result remains readable alongside new check result");
            Assert(!File.Exists(fixture.At(".update/result.txt")), "update result notification consumed once");
            form.Close();
        }
        using (var fixture = new Fixture())
        using (var form = new Form { Size = new Size(720, 460) })
        {
            var before = fixture.Snapshot(); var transport = fixture.Transport();
            var panel = new UpdatePanel(fixture.Root, transport, delegate { });
            form.Controls.Add(panel); form.Show(); panel.Check(false);
            Wait(delegate { return Field<Button>(panel, "_check").Enabled; }, "close-during-download offer ready");
            transport.BlockDownload = true; Field<Button>(panel, "_install").PerformClick();
            Wait(delegate { return transport.DownloadStarted; }, "background download started before close");
            form.Close();
            Wait(delegate { return Directory.GetDirectories(fixture.At(".update"), "work-*").Length == 1; }, "closing launcher cancels and cleans its download");
            using (UpdateStorage.Lock(fixture.Root, "download")) Assert(true, "closing launcher releases download lease");
            fixture.AssertSnapshot(before, "close during download preserves installation");
        }
    }

    /// <summary>只访问测试类自己的私有控件，避免增加产品对外接口。</summary>
    private static T Field<T>(object owner, string name) { return (T)owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(owner); }

    /// <summary>有界泵送窗口消息，验证真实后台完成事件而非同步模拟结果。</summary>
    private static void Wait(Func<bool> condition, string name)
    {
        for (int i = 0; i < 150; i++) { Application.DoEvents(); if (condition()) { Assert(true, name); return; } Thread.Sleep(20); }
        throw new InvalidOperationException(name + " timed out");
    }

    /// <summary>与运行时代码使用同一序列化器生成假服务响应。</summary>
    private static byte[] Json<T>(T value)
    { using (var stream = new MemoryStream()) { new DataContractJsonSerializer(typeof(T)).WriteObject(stream, value); return stream.ToArray(); } }

    /// <summary>所有中文测试数据显式写为 UTF-8，避免系统代码页影响断言。</summary>
    private static void Write(string path, string value)
    { Directory.CreateDirectory(Path.GetDirectoryName(path)); File.WriteAllText(path, value, new UTF8Encoding(false)); }

    /// <summary>失败路径必须实际抛出指定类型，而不是被当作无更新吞掉。</summary>
    private static void Throws<T>(Action action, string name) where T : Exception
    { try { action(); } catch (T) { Assert(true, name); return; } throw new InvalidOperationException("Expected failure: " + name); }

    /// <summary>只打印行为名称，不输出用户路径、凭据或配置内容。</summary>
    private static void Assert(bool value, string name)
    { if (!value) throw new InvalidOperationException(name); _checks++; Console.WriteLine("PASS: " + name); }

    /// <summary>可控的内存传输，覆盖网络故障而不联系任何真实服务器。</summary>
    private sealed class FakeTransport : IUpdateTransport
    {
        internal readonly Dictionary<string, byte[]> Bytes = new Dictionary<string, byte[]>();
        internal bool Corrupt;
        internal bool Block;
        internal bool BlockDownload;
        internal volatile bool DownloadStarted;
        internal string ErrorUrl;
        internal Exception Error;
        internal Exception DownloadError;
        internal Action BeforeDownload;

        /// <summary>阻塞模式仅等取消信号，用于验证 UI 不因检查而卡住。</summary>
        public byte[] Read(string url, int limit, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (Block) { token.WaitHandle.WaitOne(5000); token.ThrowIfCancellationRequested(); throw new TimeoutException(); }
            if (url == ErrorUrl) throw new WebException("injected source failure", WebExceptionStatus.ConnectFailure);
            if (Error != null) throw Error;
            return Bytes[url];
        }

        /// <summary>故意损坏字节或注入权限错误，覆盖安装之前的失败路径。</summary>
        public void Download(string url, string path, long size, Action<long> progress, CancellationToken token)
        {
            if (BeforeDownload != null) BeforeDownload();
            DownloadStarted = true;
            token.ThrowIfCancellationRequested();
            if (BlockDownload) { token.WaitHandle.WaitOne(5000); token.ThrowIfCancellationRequested(); throw new TimeoutException(); }
            if (DownloadError != null) throw DownloadError;
            byte[] bytes = (byte[])Bytes[url].Clone();
            if (Corrupt) bytes[0] ^= 1;
            File.WriteAllBytes(path, bytes); if (progress != null) progress(bytes.Length);
        }
    }

    /// <summary>每例拥有自己的完整旧版、默认清单和新版暂存，测试后仅清理该随机目录。</summary>
    private sealed class Fixture : IDisposable
    {
        internal readonly string Root = Path.Combine(TestRoot, "case-" + Guid.NewGuid().ToString("N"));
        internal readonly string Stage = "work-" + Guid.NewGuid().ToString("N");
        internal readonly UpdateManifest Next;

        /// <summary>所有路径均位于 obj 下，测试不会接触项目根目录的词库和配置。</summary>
        internal Fixture()
        {
            var old = new UpdateManifest { Schema = 1, Version = "1.0.0", Files = new List<UpdateFile>() };
            Next = new UpdateManifest { Schema = 1, Version = "9.9.9", Files = new List<UpdateFile>() };
            for (int i = 0; i < UpdatePaths.Required.Length; i++)
            {
                string path = UpdatePaths.Required[i];
                Write(At(path), "old:" + path);
                old.Files.Add(Entry(path, At(path)));
                string source = At(".update/" + Stage + "/files/" + i);
                Write(source, "new:" + path); Next.Files.Add(Entry(path, source));
            }
            UpdateStorage.Write(At("update.json"), old);
            UpdateStorage.Write(At(".update/" + Stage + "/manifest.json"), Next);
            Write(At("conf/arithmetic.ini"), "level=Advanced"); Write(At("teacher-note.txt"), "keep me");
        }

        /// <summary>路径校验复用产品实现，测试数据也不能越出隔离目录。</summary>
        internal string At(string relative) { return UpdatePaths.Within(Root, relative); }

        /// <summary>创建安装事务前重新写入清单，以支持测试修改后的边界条件。</summary>
        internal UpdateTransaction Begin()
        {
            UpdateStorage.Write(At(".update/" + Stage + "/manifest.json"), Next);
            var tx = new UpdateTransaction(Root); tx.Begin(Stage, Next.Version); return tx;
        }

        /// <summary>默认包中也包含清单附件；附件 URL 仅作为假传输层字典键。</summary>
        internal ReleaseInfo Release()
        {
            var release = new ReleaseInfo { Tag = "v9.9.9", Notes = "新版更新说明\r\n键盘和题库改进。", Assets = new List<ReleaseAsset>() };
            foreach (var file in Next.Files) release.Assets.Add(new ReleaseAsset { Name = file.Asset, Size = file.Size, Url = "https://github.com/test/" + file.Asset });
            release.Assets.Add(new ReleaseAsset { Name = "update.json", Url = "https://github.com/test/update.json", Size = Json(Next).Length });
            return release;
        }

        /// <summary>每次返回独立假网络，避免上一项错误配置污染下一项。</summary>
        internal FakeTransport Transport()
        {
            var transport = new FakeTransport();
            transport.Bytes[UpdateClient.LatestUrl] = Json(Release());
            transport.Bytes[UpdateClient.GiteeLatestUrl] = Json(Release());
            transport.Bytes["https://github.com/test/update.json"] = Json(Next);
            for (int i = 0; i < Next.Files.Count; i++) transport.Bytes["https://github.com/test/" + Next.Files[i].Asset] = File.ReadAllBytes(At(".update/" + Stage + "/files/" + i));
            return transport;
        }

        /// <summary>全量记录正式文件哈希，恢复断言不只检查某一个程序。</summary>
        internal Dictionary<string, string> Snapshot()
        {
            var files = new Dictionary<string, string>();
            foreach (string path in UpdatePaths.Required) files[path] = UpdateStorage.Hash(At(path));
            foreach (string path in new[] { "update.json", "conf/arithmetic.ini", "teacher-note.txt" }) files[path] = UpdateStorage.Hash(At(path));
            return files;
        }

        /// <summary>单项断言比较所有原文件，失败时只输出相对文件名。</summary>
        internal void AssertSnapshot(Dictionary<string, string> expected, string name)
        {
            foreach (var file in expected) if (!File.Exists(At(file.Key)) || UpdateStorage.Hash(At(file.Key)) != file.Value) throw new InvalidOperationException(name + ": " + file.Key);
            Assert(true, name);
        }

        /// <summary>清单哈希和大小从真实字节生成，避免测试跳过完整性约束。</summary>
        private static UpdateFile Entry(string relative, string path)
        { return new UpdateFile { Path = relative, Asset = UpdatePaths.AssetName(relative), Size = new FileInfo(path).Length, Sha256 = UpdateStorage.Hash(path) }; }

        /// <summary>删除前验证绝对路径、固定测试父目录和随机名称。</summary>
        public void Dispose()
        {
            string full = Path.GetFullPath(Root);
            if (!full.StartsWith(Path.GetFullPath(TestRoot) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(full).StartsWith("case-"))
                throw new InvalidOperationException("Unsafe test cleanup");
            if (Directory.Exists(full)) Directory.Delete(full, true);
        }
    }
}
