// 启动器的更新界面：检查与下载均在后台，未经用户确认不会安装或关闭窗口。
using System;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace PracticeUpdates
{
    internal sealed class UpdatePanel : UserControl
    {
        private readonly Action<string> _say;
        private readonly UpdateClient _client;
        private readonly string _root;
        private readonly Label _status;
        private readonly TextBox _notes;
        private readonly Button _check;
        private readonly Button _install;
        private readonly Button _later;
        private readonly Button _cancel;
        private readonly ProgressBar _progress;
        private CancellationTokenSource _cancellation;
        private bool _busy;
        private bool _handoff;
        private UpdateOffer _offer;
        private PreparedUpdate _downloaded;
        private string _lastResult;

        /// <summary>显式传入传输层，自动化测试不会发出真实检查请求。</summary>
        internal UpdatePanel(string root, IUpdateTransport transport, Action<string> say)
        {
            _root = root; _client = new UpdateClient(transport); _say = say;
            AutoSize = true; Dock = DockStyle.Top; AccessibleName = "程序版本和更新";
            var layout = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 1, RowCount = 5 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var version = new Label { AutoSize = true, Text = "当前版本：" + UpdateVersion.Current, AccessibleName = "当前版本 " + UpdateVersion.Current };
            _status = new Label { AutoSize = true, Dock = DockStyle.Top, Text = "更新：启动时后台检查，也可手动检查。", AccessibleName = "启动时后台检查更新" };
            SizeChanged += delegate { _status.MaximumSize = new Size(Math.Max(200, ClientSize.Width - 12), 0); };
            _notes = new TextBox { ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Top, Height = 90,
                Visible = false, AccessibleName = "新版本更新说明", TabIndex = 1 };
            _progress = new ProgressBar { Dock = DockStyle.Top, Height = 20, Visible = false, AccessibleName = "下载进度" };
            var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, WrapContents = true, TabIndex = 0 };
            _check = new Button { Text = "检查更新 (&U)", AutoSize = true, AccessibleName = "检查更新", TabIndex = 0 };
            _install = new Button { Text = "立即更新 (&I)", AutoSize = true, AccessibleName = "立即下载并更新", Visible = false, TabIndex = 1 };
            _later = new Button { Text = "稍后 (&L)", AutoSize = true, AccessibleName = "本次稍后更新", Visible = false, TabIndex = 2 };
            _cancel = new Button { Text = "取消 (&C)", AutoSize = true, AccessibleName = "取消检查或下载", Visible = false, TabIndex = 3 };
            _check.Click += delegate { Check(true); };
            _install.Click += delegate { Download(); };
            _later.Click += delegate { _offer = null; ShowOffer(false); Status("本次稍后更新，下次启动仍会检查。", true); _check.Focus(); };
            _cancel.Click += delegate { CancelCurrent(); };
            buttons.Controls.AddRange(new Control[] { _check, _install, _later, _cancel });
            layout.Controls.Add(version, 0, 0); layout.Controls.Add(_status, 0, 1); layout.Controls.Add(buttons, 0, 2);
            layout.Controls.Add(_notes, 0, 3); layout.Controls.Add(_progress, 0, 4); Controls.Add(layout);
        }

        /// <summary>保留上次安装结果并后台检查，不抢占工具按钮的焦点。</summary>
        internal void OnLauncherShown()
        {
            string result = Path.Combine(_root, ".update", "result.txt");
            try
            {
                if (File.Exists(result) && new FileInfo(result).Length <= 65536)
                { _lastResult = File.ReadAllText(result, System.Text.Encoding.UTF8); File.Delete(result); if (_say != null) _say(_lastResult); }
            }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
            Check(false);
        }

        /// <summary>手动检查可播报结果，自动检查失败只更新状态，不打断练习。</summary>
        internal void Check(bool manual)
        {
            if (_busy) return;
            Status("正在检查更新，可继续打开练习。", false);
            StartWork(delegate { return _client.Check(UpdateVersion.Current, _cancellation.Token); },
                delegate(object result, Exception error)
                {
                    if (error != null) { Status(ErrorText(error), manual); return; }
                    _offer = (UpdateOffer)result;
                    ShowOffer(_offer != null);
                    if (_offer == null) Status("当前已是最新正式版本。", manual);
                    else
                    {
                        _notes.Text = _offer.Release.Notes ?? "此版本未提供更新说明。";
                        Status("发现新版本 " + _offer.Manifest.Version + "，可选择立即更新或稍后。", manual || ContainsFocus);
                    }
                });
        }

        /// <summary>下载完成后二次确认关闭启动器，练习窗口始终由用户自行结束。</summary>
        private void Download()
        {
            if (_busy || _offer == null) return;
            _progress.Value = 0; _progress.Visible = true;
            int spoken = -1;
            Status("开始下载，可按 Alt+C 取消。", true);
            StartWork(delegate
                { return _client.Download(_root, _offer, delegate(int percent)
                    { Post(delegate { _progress.Value = Math.Max(0, Math.Min(100, percent));
                        _progress.AccessibleName = "下载进度 " + percent + "%";
                        if (percent / 25 != spoken) { spoken = percent / 25; Status("下载进度 " + percent + "%。", true); } }); }, _cancellation.Token); },
                delegate(object result, Exception error)
                {
                    _progress.Visible = false;
                    if (error != null) { Status(ErrorText(error), true); return; }
                    _downloaded = (PreparedUpdate)result;
                    Status("下载已完成并通过校验。", true);
                    if (MessageBox.Show(this, "更新已下载并校验。继续后将关闭整合包启动器。\r\n请保存并关闭其他练习窗口，更新器会等待它们退出，再安装并重启整合包。\r\n现在继续吗？",
                        "安装更新", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                    { _downloaded.Dispose(); _downloaded = null; Status("已取消安装，当前版本继续使用。", true); return; }
                    StartWork(delegate { _downloaded.StartInstaller(); return null; }, delegate(object unused, Exception startError)
                    {
                        _downloaded.Dispose(); _downloaded = null;
                        if (startError != null) { Status(ErrorText(startError), true); return; }
                        _handoff = true; FindForm().Close();
                    });
                    _cancel.Enabled = false;
                });
        }

        /// <summary>所有工作均可取消，关闭界面后仍负责释放后台返回的下载会话。</summary>
        private void StartWork(Func<object> work, Action<object, Exception> completed)
        {
            _busy = true; SetBusy(true);
            _cancellation = new CancellationTokenSource();
            var cancellation = _cancellation;
            var worker = new BackgroundWorker();
            worker.DoWork += delegate(object sender, DoWorkEventArgs e) { e.Result = work(); };
            worker.RunWorkerCompleted += delegate(object sender, RunWorkerCompletedEventArgs e)
            {
                object result = e.Error == null ? e.Result : null;
                Exception error = e.Error;
                cancellation.Dispose();
                worker.Dispose();
                if (IsDisposed) { DiscardResult(result); return; }
                // 不依赖调用者的 SynchronizationContext，嵌入窗口或测试消息循环也回到控件线程。
                Post(delegate
                {
                    _busy = false; _cancellation = null;
                    completed(result, error);
                    if (!IsDisposed && !_busy) SetBusy(false);
                }, delegate { DiscardResult(result); });
            };
            worker.RunWorkerAsync();
        }

        /// <summary>焦点只由用户操作移动，后台状态变化不调用 Focus。</summary>
        private void SetBusy(bool busy)
        { _check.Enabled = !busy; _install.Enabled = !busy; _later.Enabled = !busy; _cancel.Enabled = true; _cancel.Visible = busy; }

        /// <summary>新版说明在需要时才进入 Tab 顺序。</summary>
        private void ShowOffer(bool show) { _install.Visible = show; _later.Visible = show; _notes.Visible = show; }

        /// <summary>状态文字与可访问名称同步，手动操作和关键进度可语音播报。</summary>
        private void Status(string text, bool speak)
        { string display = string.IsNullOrEmpty(_lastResult) ? text : "上次更新：" + _lastResult + "\r\n" + text;
            _status.Text = display; _status.AccessibleName = display; AccessibilityNotifyClients(AccessibleEvents.NameChange, -1); if (speak && _say != null) _say(text); }

        /// <summary>取消与网络错误都保持当前安装；不把联网失败误报为已是最新版。</summary>
        private static string ErrorText(Exception error)
        { return error is OperationCanceledException ? "已取消检查或下载，当前版本继续使用。" : "更新未完成，当前版本继续使用：" + error.Message; }

        /// <summary>后台回调在窗口关闭的竞争条件下可安全丢弃。</summary>
        private void Post(Action action, Action discarded = null)
        {
            if (IsDisposed || Disposing || !IsHandleCreated) { if (discarded != null) discarded(); return; }
            try
            {
                BeginInvoke((Action)delegate
                { if (!IsDisposed && !Disposing) action(); else if (discarded != null) discarded(); });
            }
            catch (InvalidOperationException) { if (discarded != null) discarded(); }
        }

        /// <summary>窗口已经关闭时也释放下载锁，安装交接中的会话同样由后台完成回收。</summary>
        private void DiscardResult(object result)
        {
            if (result is IDisposable) ((IDisposable)result).Dispose();
            if (_downloaded != null) { _downloaded.Dispose(); _downloaded = null; }
        }

        /// <summary>完成回调正在投递时取消令牌可能已释放，该竞争不影响结果或当前版本。</summary>
        private void CancelCurrent()
        { if (_cancellation != null) try { _cancellation.Cancel(); } catch (ObjectDisposedException) { } }

        /// <summary>关闭启动器时中断网络；已经交给独立更新器的任务由它继续管理。</summary>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (!_handoff) CancelCurrent();
                if (_downloaded != null && !_busy) { _downloaded.Dispose(); _downloaded = null; }
            }
            base.Dispose(disposing);
        }
    }
}
