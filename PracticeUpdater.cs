// 独立更新器：从临时目录运行，等待练习退出后安装，异常时恢复旧版。
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Speech.Synthesis;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace PracticeUpdates
{
    /// <summary>更新器独立进程入口，和练习进程保持不同的生命周期。</summary>
    internal static class UpdaterProgram
    {
        /// <summary>只接受本地安装或恢复请求；不会自行检查或下载版本。</summary>
        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (args.Length < 2 || (args[0] != "--install" && args[0] != "--recover") || (args[0] == "--install" && args.Length != 3))
            { MessageBox.Show("请从整合包启动器中选择“立即更新”，无需单独运行更新器。", "学习练习更新器"); return; }
            Application.Run(new UpdaterForm(Path.GetFullPath(args[1]), args.Length > 2 ? args[2] : null, args[0] == "--recover"));
        }
    }

    /// <summary>事务是否完成及能否安全重启分开表达，恢复失败时不能贸然启动练习。</summary>
    internal sealed class InstallResult
    {
        internal bool Success;
        internal bool Restart;
        internal string Message;
    }

    /// <summary>安装协调与界面分离，隔离测试可直接覆盖等待、取消、提交和恢复。</summary>
    internal static class UpdateInstaller
    {
        /// <summary>锁竞争短暂重试，兼容启动保护交接；不会越过另一更新任务安装。</summary>
        private static FileStream Acquire(string root, CancellationToken token)
        {
            for (int i = 0; ; i++)
            {
                token.ThrowIfCancellationRequested();
                try { return UpdateStorage.Lock(root, "install"); }
                catch (IOException) { if (i >= 100) throw; Thread.Sleep(100); }
            }
        }

        /// <summary>等待时允许取消，写入后只执行完整提交或回滚，不强杀任何练习进程。</summary>
        internal static InstallResult Run(string root, string stage, bool recover, CancellationToken token, Action<int, string> progress)
        {
            var transaction = new UpdateTransaction(root);
            bool ready = false;
            bool mayWrite = false;
            using (Acquire(root, token))
            {
                try
                {
                    if (recover) transaction.Load();
                    else
                    {
                        string manifestPath = UpdatePaths.Within(root, ".update/" + stage + "/manifest.json");
                        var manifest = UpdateStorage.Read<UpdateManifest>(manifestPath);
                        UpdateStorage.Validate(manifest);
                        if (UpdateVersion.Parse(manifest.Version) <= UpdateVersion.Parse(UpdateVersion.Current))
                            throw new InvalidDataException("只能安装更高的正式版本。");
                        transaction.Begin(stage, manifest.Version);
                        File.WriteAllText(UpdatePaths.Within(root, ".update/" + stage + "/ready"), "ready", new UTF8Encoding(false));
                        ready = true;
                    }
                    while (true)
                    {
                        token.ThrowIfCancellationRequested();
                        var running = UpdateProcesses.Running(root);
                        if (running.Count == 0) break;
                        progress(5, "请保存练习并关闭这些窗口，更新器会自动继续：" + string.Join("、", running.ToArray()) + "。可按 Esc 取消。");
                        Thread.Sleep(250);
                    }
                    token.ThrowIfCancellationRequested();
                    mayWrite = true;
                    progress(30, recover ? "正在恢复上次中断的更新，请稍候。" : "正在安装并校验文件，请稍候；此阶段请勿断电。");
                    if (recover) transaction.Rollback();
                    else transaction.Apply(null);
                    bool installed = transaction.Journal.State == "Committed";
                    string message = installed ? "已更新到 " + transaction.Journal.Version + "。" : "已恢复上次更新前的版本。";
                    if (installed && transaction.Journal.Preserved.Count > 0)
                        message += " 已保留自定义文件：" + string.Join("、", transaction.Journal.Preserved.ToArray()) +
                            "；新版内置文件在 defaults/" + transaction.Journal.Version + " 文件夹，可按需导入。";
                    transaction.Finish();
                    SaveResult(root, message);
                    progress(100, message);
                    return new InstallResult { Success = true, Restart = true, Message = message };
                }
                catch (Exception ex)
                {
                    string message = ex is OperationCanceledException ? "已取消更新，当前版本继续使用。" : "更新未完成：" + ex.Message;
                    bool restored = false;
                    if (transaction.Journal != null && (mayWrite || transaction.Journal.State == "Waiting"))
                    {
                        try
                        {
                            transaction.Rollback();
                            transaction.Finish();
                            restored = true;
                            message += " 已保留或恢复原版本。";
                        }
                        catch (Exception restoreError)
                        { message += " 自动恢复暂未完成：" + restoreError.Message + "。请保留 .update 目录，下次启动将继续恢复。"; }
                    }
                    if (restored) SaveResult(root, message);
                    return new InstallResult { Success = false, Restart = restored && (ready || recover), Message = message };
                }
            }
        }

        /// <summary>结果仅用于重启后的提示，写入失败不影响已经完成的事务。</summary>
        private static void SaveResult(string root, string message)
        {
            try { File.WriteAllText(UpdatePaths.Within(root, ".update/result.txt"), message, new UTF8Encoding(false)); }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>单一状态区和取消按钮，保持正常 Tab 顺序，读屏与系统语音都可获取进度。</summary>
    internal sealed class UpdaterForm : Form
    {
        private readonly string _root;
        private readonly string _stage;
        private readonly bool _recover;
        private readonly Label _status;
        private readonly ProgressBar _progress;
        private readonly Button _cancel;
        private readonly CancellationTokenSource _cancellation = new CancellationTokenSource();
        private SpeechSynthesizer _speech;
        private bool _running = true;
        private bool _installing;

        /// <summary>构造只建立界面，显示后才开始等待和安装，避免阻塞读屏。</summary>
        internal UpdaterForm(string root, string stage, bool recover)
        {
            _root = root; _stage = stage; _recover = recover;
            Text = recover ? "恢复学习练习程序" : "更新学习练习程序";
            AccessibleName = Text;
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Microsoft YaHei UI", 12F);
            Size = new Size(680, 320);
            MinimumSize = new Size(560, 300);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(24), ColumnCount = 1, RowCount = 3 };
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _status = new Label { AutoSize = true, Dock = DockStyle.Fill, Text = "正在准备更新。", AccessibleName = "正在准备更新。" };
            _progress = new ProgressBar { Dock = DockStyle.Top, Height = 24, AccessibleName = "更新进度" };
            _cancel = new Button { AutoSize = true, Text = "取消更新 (Esc)", AccessibleName = "取消更新，继续使用原版本", Margin = new Padding(0, 16, 0, 0) };
            _cancel.Click += delegate { if (!_installing) _cancellation.Cancel(); };
            layout.Controls.Add(_status, 0, 0); layout.Controls.Add(_progress, 0, 1); layout.Controls.Add(_cancel, 0, 2);
            Controls.Add(layout); CancelButton = _cancel;
            Shown += delegate { Start(); };
            FormClosing += delegate(object sender, FormClosingEventArgs e)
            { if (_running) { e.Cancel = true; if (!_installing) _cancellation.Cancel(); } };
            FormClosed += delegate { if (_speech != null) _speech.Dispose(); _cancellation.Dispose(); };
        }

        /// <summary>界面线程只接收状态；安装锁和文件操作都在同一后台任务内完成。</summary>
        private void Start()
        {
            try { _speech = new SpeechSynthesizer(); _speech.SetOutputToDefaultAudioDevice(); } catch { _speech = null; }
            var worker = new BackgroundWorker { WorkerReportsProgress = true };
            worker.DoWork += delegate(object sender, DoWorkEventArgs e)
            { e.Result = UpdateInstaller.Run(_root, _stage, _recover, _cancellation.Token, delegate(int percent, string text) { worker.ReportProgress(percent, text); }); };
            worker.ProgressChanged += delegate(object sender, ProgressChangedEventArgs e)
            {
                string text = Convert.ToString(e.UserState);
                _progress.Value = e.ProgressPercentage;
                _progress.AccessibleName = "更新进度 " + e.ProgressPercentage + "%";
                _installing = e.ProgressPercentage >= 30;
                _cancel.Enabled = !_installing;
                if (_status.Text != text)
                {
                    _status.Text = text; _status.AccessibleName = text;
                    AccessibilityNotifyClients(AccessibleEvents.NameChange, -1);
                    if (_speech != null) try { _speech.SpeakAsyncCancelAll(); _speech.SpeakAsync(text); } catch { }
                }
            };
            worker.RunWorkerCompleted += delegate(object sender, RunWorkerCompletedEventArgs e)
            {
                _running = false;
                var result = e.Error == null ? (InstallResult)e.Result : new InstallResult { Message = "更新器无法继续：" + e.Error.Message };
                if (!result.Success) MessageBox.Show(this, result.Message, "更新结果", MessageBoxButtons.OK, MessageBoxIcon.Information);
                if (result.Restart)
                    try { Process.Start(new ProcessStartInfo { FileName = Path.Combine(_root, "PracticeToolkit.exe"), WorkingDirectory = _root, UseShellExecute = false }); }
                    catch (Exception ex) { MessageBox.Show(this, "请手动打开整合包：" + ex.Message, "重启提示"); }
                worker.Dispose(); Close();
            };
            worker.RunWorkerAsync();
        }
    }
}
