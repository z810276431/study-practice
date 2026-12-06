using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Collections.Generic;
using System.IO;
using System.Windows.Forms;

namespace PracticeControls
{
    /// <summary>同一份语音设置供所有工具使用；试听不保存，只有“保存并应用”才写配置。</summary>
    internal sealed class SpeechSettingsForm : Form
    {
        private sealed class VoiceChoice
        {
            public string Name, Id;
            public VoiceChoice(string name, string id) { Name = name; Id = id; }
            public override string ToString() { return Name; }
        }
        private readonly Dictionary<SpeechProvider, SpeechOptions> _drafts = new Dictionary<SpeechProvider, SpeechOptions>();
        private SpeechProvider _shownProvider;
        private readonly ComboBox _providerBox;
        private readonly ComboBox _systemBox;
        private readonly ComboBox _voiceBox;
        private readonly TextBox _endpointBox;
        private readonly TextBox _modelBox;
        private readonly TextBox _apiKeyBox;
        private readonly TextBox _testBox;
        private readonly Label _statusLabel;
        private readonly Label _noteLabel;
        private readonly Button _prepareButton;
        private readonly PracticeSpeech _preview;

        public SpeechSettingsForm(SpeechOptions options, string[] systemVoices)
        {
            Text = "语音设置";
            AccessibleName = "语音设置，适用于整合包及三个练习工具";
            StartPosition = FormStartPosition.CenterParent;
            MinimumSize = new Size(620, 640);
            Size = new Size(760, 730);
            Font = new Font("Microsoft YaHei UI", 11F);
            AutoScaleMode = AutoScaleMode.Dpi;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 12, Padding = new Padding(18), AutoScroll = true };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < layout.RowCount; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _providerBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top, AccessibleName = "播放语音来源" };
            _drafts[SpeechProvider.Volcengine] = new SpeechOptions { Provider = SpeechProvider.Volcengine };
            _drafts[SpeechProvider.Ai] = new SpeechOptions { Provider = SpeechProvider.Ai, Endpoint = string.Empty, Model = string.Empty, Voice = "紫薇" };
            _drafts[SpeechProvider.Kokoro] = new SpeechOptions { Provider = SpeechProvider.Kokoro, Voice = KokoroVoices.DefaultVoice, Endpoint = string.Empty, Model = string.Empty, ApiKey = string.Empty };
            SpeechProvider draftProvider = options.Provider;
            if (draftProvider == SpeechProvider.System)
                draftProvider = KokoroVoices.Find(options.Voice) != null && string.IsNullOrEmpty(options.Endpoint) ? SpeechProvider.Kokoro
                    : (options.Endpoint == SpeechOptions.DefaultEndpoint ? SpeechProvider.Volcengine : SpeechProvider.Ai);
            _drafts[draftProvider] = options.Copy();
            _shownProvider = options.Provider;
            _providerBox.Items.AddRange(new object[] { "Windows 系统语音（离线）", "火山引擎 / 豆包配音（在线）", "自定义兼容配音接口（在线）", "Kokoro xiaoxiao 中文语音（本地离线）" });
            _providerBox.SelectedIndex = options.Provider == SpeechProvider.Kokoro ? 3 : (options.Provider == SpeechProvider.Volcengine ? 1 : (options.Provider == SpeechProvider.Ai ? 2 : 0));
            AddRow(layout, 0, "语音来源：", _providerBox);

            _systemBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top, AccessibleName = "系统语音音色", AccessibleDescription = "选择本机安装的声音；AI 配音失败时也使用此音色。" };
            _systemBox.Items.Add("自动选择中文语音");
            _systemBox.Items.AddRange(systemVoices);
            int voiceIndex = Array.IndexOf(systemVoices, options.SystemVoice);
            _systemBox.SelectedIndex = voiceIndex + 1;
            AddRow(layout, 1, "系统音色：", _systemBox);

            _voiceBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Dock = DockStyle.Top, AccessibleName = "AI 配音音色", AccessibleDescription = "火山引擎提供熊二和咆哮小哥。紫薇需自备支持该音色的兼容接口；也可输入音色 ID。" };
            SetVoiceChoices(options.Provider, options.Voice);
            AddRow(layout, 2, "AI 音色：", _voiceBox);
            _endpointBox = Input("语音接口完整地址", options.Endpoint);
            AddRow(layout, 3, "接口地址：", _endpointBox);
            _modelBox = Input("语音模型名称或火山引擎资源 ID", options.Model);
            AddRow(layout, 4, "模型/资源 ID：", _modelBox);
            _apiKeyBox = Input("配音服务 API Key", options.ApiKey);
            _apiKeyBox.UseSystemPasswordChar = true;
            AddRow(layout, 5, "API Key：", _apiKeyBox);

            _noteLabel = new Label
            {
                AutoSize = true, Dock = DockStyle.Top, MaximumSize = new Size(680, 0),
                AccessibleName = "语音来源说明", Margin = new Padding(0, 12, 0, 12)
            };
            layout.Controls.Add(_noteLabel, 0, 6); layout.SetColumnSpan(_noteLabel, 2);
            _testBox = Input("试听文本", "你好，欢迎来练习拼音和数学。请听题，二加三等于几？");
            AddRow(layout, 7, "试听文本：", _testBox);
            var previewButtons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, WrapContents = true };
            var previewButton = new Button { Text = "试听 (&T)", AutoSize = true, AccessibleName = "试听当前设置，不保存" };
            var stopButton = new Button { Text = "停止试听 (&S)", AutoSize = true, AccessibleName = "停止试听" };
            _prepareButton = new Button { Text = "准备离线资源 (&D)", AutoSize = true, AccessibleName = "准备 Kokoro 离线资源", AccessibleDescription = "打开本机资源准备脚本；仅安装资源时需要联网，朗读时离线。" };
            previewButtons.Controls.Add(previewButton); previewButtons.Controls.Add(stopButton); previewButtons.Controls.Add(_prepareButton);
            layout.Controls.Add(previewButtons, 0, 8); layout.SetColumnSpan(previewButtons, 2);
            _statusLabel = new Label { Text = "设置供所有工具共用。保存后当前窗口立即生效，其他已打开的窗口重新启动后生效。", AutoSize = true, Dock = DockStyle.Top, MaximumSize = new Size(680, 0), AccessibleName = "语音设置状态", Margin = new Padding(0, 8, 0, 12) };
            layout.Controls.Add(_statusLabel, 0, 9); layout.SetColumnSpan(_statusLabel, 2);
            var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, WrapContents = true };
            var save = new Button { Text = "保存并应用 (&A)", AutoSize = true, AccessibleName = "保存并应用语音设置" };
            var cancel = new Button { Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel };
            actions.Controls.Add(save); actions.Controls.Add(cancel);
            layout.Controls.Add(actions, 0, 10); layout.SetColumnSpan(actions, 2);
            Controls.Add(layout);
            AcceptButton = save; CancelButton = cancel;

            _preview = new PracticeSpeech(this, SetStatus);
            previewButton.Click += delegate
            {
                _preview.Stop();
                SpeechOptions selected = ReadOptions();
                string error = selected.Validate();
                if (error != null) { SetStatus(error); return; }
                if (string.IsNullOrWhiteSpace(_testBox.Text)) { SetStatus("请填写试听文本。"); _testBox.Focus(); return; }
                if (selected.Provider == SpeechProvider.Kokoro)
                {
                    error = KokoroSpeechClient.InstallationError(AppDomain.CurrentDomain.BaseDirectory);
                    if (error != null) { SetStatus(error); return; }
                }
                _preview.Apply(selected);
                if (!_preview.Available) { SetStatus("未检测到可用的系统语音，请安装语音或配置在线配音。"); return; }
                SetStatus("正在试听当前设置；可以按 Alt+S 停止。试听不会保存设置。");
                _preview.Say(_testBox.Text, true);
            };
            stopButton.Click += delegate { _preview.Stop(); SetStatus("试听已停止。"); };
            _prepareButton.Click += delegate
            {
                string root = AppDomain.CurrentDomain.BaseDirectory;
                string installer = Path.Combine(root, "install-kokoro.cmd");
                if (!File.Exists(installer)) { SetStatus("缺少 install-kokoro.cmd，请重新完整编译或解压程序。"); return; }
                try
                {
                    using (Process process = Process.Start(new ProcessStartInfo { FileName = installer, WorkingDirectory = root, UseShellExecute = true })) { }
                    SetStatus("已打开 Kokoro 离线资源准备程序；下载和安装完成后再试听。");
                }
                catch (Win32Exception) { SetStatus("无法打开离线资源准备程序，请手动运行程序目录中的 install-kokoro.cmd。"); }
                catch (InvalidOperationException) { SetStatus("无法打开离线资源准备程序，请手动运行程序目录中的 install-kokoro.cmd。"); }
            };
            save.Click += delegate
            {
                string error;
                if (!ReadOptions().Save(out error)) { SetStatus(error); return; }
                DialogResult = DialogResult.OK; Close();
            };
            _providerBox.SelectedIndexChanged += delegate { UpdateEnabled(); };
            FormClosed += delegate { _preview.Dispose(); };
            UpdateEnabled();
        }

        private SpeechOptions ReadOptions()
        {
            return new SpeechOptions
            {
                Provider = SelectedProvider,
                SystemVoice = _systemBox.SelectedIndex > 0 ? Convert.ToString(_systemBox.SelectedItem) : string.Empty,
                Voice = SelectedVoice, Endpoint = _endpointBox.Text.Trim(), Model = _modelBox.Text.Trim(), ApiKey = _apiKeyBox.Text.Trim()
            };
        }

        private void UpdateEnabled()
        {
            SpeechProvider provider = SelectedProvider;
            if (provider != _shownProvider)
            {
                if (_shownProvider != SpeechProvider.System)
                {
                    SpeechOptions previous = ReadOptions(); previous.Provider = _shownProvider;
                    _drafts[_shownProvider] = previous;
                }
                if (provider != SpeechProvider.System)
                {
                    SpeechOptions draft = _drafts[provider];
                    SetVoiceChoices(provider, draft.Voice);
                    _endpointBox.Text = draft.Endpoint; _modelBox.Text = draft.Model; _apiKeyBox.Text = draft.ApiKey;
                }
                _shownProvider = provider;
            }
            bool online = provider == SpeechProvider.Ai || provider == SpeechProvider.Volcengine;
            _voiceBox.Enabled = provider != SpeechProvider.System;
            SetRowVisible(_voiceBox, provider != SpeechProvider.System);
            _endpointBox.Enabled = _modelBox.Enabled = _apiKeyBox.Enabled = online;
            SetRowVisible(_endpointBox, online); SetRowVisible(_modelBox, online); SetRowVisible(_apiKeyBox, online);
            _prepareButton.Visible = provider == SpeechProvider.Kokoro;
            if (provider == SpeechProvider.Kokoro)
                _noteLabel.Text = "Kokoro xiaoxiao（晓晓）在本机离线合成中文，不需要 API Key，也不会发送朗读文本。首次使用需准备约 357 MiB 资源；准备完成后无需联网。首次加载可能需要数秒。";
            else if (provider == SpeechProvider.System)
                _noteLabel.Text = "Windows 系统语音使用本机已安装的声音，完全离线，不需要 API Key。也可选择 Kokoro xiaoxiao 本地离线语音。";
            else
                _noteLabel.Text = "在线配音会把朗读文本发送给所选服务，可能产生费用。火山引擎使用新版控制台 API Key，内置熊二 2.0、咆哮小哥 2.0；资源 ID 默认为 seed-tts-2.0。紫薇需自备支持该音色的兼容接口（Bearer 密钥、model/input/voice 参数，返回 MP3/WAV），名称或 ID 以服务商文档为准。密钥仅在本机用当前 Windows 账号加密保存。";
            _noteLabel.AccessibleName = _noteLabel.Text;
        }

        private SpeechProvider SelectedProvider { get { return _providerBox.SelectedIndex == 3 ? SpeechProvider.Kokoro : (_providerBox.SelectedIndex == 1 ? SpeechProvider.Volcengine : (_providerBox.SelectedIndex == 2 ? SpeechProvider.Ai : SpeechProvider.System)); } }
        private string SelectedVoice
        {
            get
            {
                var choice = _voiceBox.SelectedItem as VoiceChoice;
                return choice != null && _voiceBox.Text == choice.Name ? choice.Id : _voiceBox.Text.Trim();
            }
        }

        private void SetVoiceChoices(SpeechProvider provider, string voice)
        {
            _voiceBox.Items.Clear();
            _voiceBox.DropDownStyle = provider == SpeechProvider.Kokoro ? ComboBoxStyle.DropDownList : ComboBoxStyle.DropDown;
            _voiceBox.AccessibleName = provider == SpeechProvider.Kokoro ? "Kokoro 离线音色" : "AI 配音音色";
            _voiceBox.AccessibleDescription = provider == SpeechProvider.Kokoro ? "选择本机 Kokoro 离线音色 xiaoxiao，无需 API Key。" : "火山引擎提供熊二和咆哮小哥。紫薇需自备支持该音色的兼容接口；也可输入音色 ID。";
            if (provider == SpeechProvider.Kokoro)
            {
                foreach (var item in KokoroVoices.All) _voiceBox.Items.Add(new VoiceChoice(item.Name, item.Id));
            }
            else if (provider == SpeechProvider.Ai)
                _voiceBox.Items.AddRange(new object[] { "紫薇", "咆哮哥", "熊二" });
            else _voiceBox.Items.AddRange(new object[]
            {
                new VoiceChoice("熊二 2.0", SpeechOptions.BearVoice),
                new VoiceChoice("咆哮小哥 2.0", SpeechOptions.RoaringVoice)
            });
            _voiceBox.Text = voice;
            foreach (object item in _voiceBox.Items)
            {
                var choice = item as VoiceChoice;
                if (choice != null && choice.Id == voice) { _voiceBox.SelectedItem = item; break; }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _preview != null) _preview.Dispose();
            base.Dispose(disposing);
        }

        private void SetStatus(string text) { _statusLabel.Text = text; _statusLabel.AccessibleName = text; }
        private static TextBox Input(string name, string value) { return new TextBox { Text = value, Dock = DockStyle.Top, AccessibleName = name }; }
        private static void AddRow(TableLayoutPanel layout, int row, string label, Control control)
        {
            var caption = new Label { Text = label, AutoSize = true, Margin = new Padding(0, 6, 10, 10) };
            control.Tag = caption;
            layout.Controls.Add(caption, 0, row);
            control.Margin = new Padding(0, 0, 0, 10);
            layout.Controls.Add(control, 1, row);
        }

        private static void SetRowVisible(Control control, bool visible)
        {
            control.Visible = visible;
            var caption = control.Tag as Label;
            if (caption != null) caption.Visible = visible;
        }

        public static void ShowSettings(Form owner, PracticeSpeech speech)
        {
            speech.Stop();
            using (var dialog = new SpeechSettingsForm(speech.Options, speech.SystemVoices))
                if (dialog.ShowDialog(owner) == DialogResult.OK) speech.Reload();
        }
    }
}
