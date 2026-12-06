using System;
using System.Drawing;
using System.Windows.Forms;

namespace PracticeControls
{
    /// <summary>只提供 Windows 本机离线音色；试听不保存，确认后统一应用。</summary>
    internal sealed class SpeechSettingsForm : Form
    {
        private const string ChinesePreview = "你好，欢迎来练习拼音和数学。请听题，二加三等于几？";
        private const string EnglishPreview = "Hello, welcome to spelling and maths practice. What is two plus three?";
        private readonly ComboBox _systemBox;
        private readonly TextBox _testBox;
        private readonly Label _statusLabel;
        private readonly PracticeSpeech _preview;

        public SpeechSettingsForm(SpeechOptions options, SystemVoiceChoice[] systemVoices)
        {
            Text = "Windows 离线语音设置";
            AccessibleName = "Windows 离线语音设置，适用于整合包及三个练习工具";
            StartPosition = FormStartPosition.CenterParent;
            MinimumSize = new Size(600, 420);
            Size = new Size(760, 490);
            Font = new Font("Microsoft YaHei UI", 11F);
            AutoScaleMode = AutoScaleMode.Dpi;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 6, Padding = new Padding(18), AutoScroll = true };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < layout.RowCount; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _systemBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top, AccessibleName = "Windows 离线音色", AccessibleDescription = "用上下方向键选择本机已安装的音色，包括慧慧、康康、瑶瑶等；实际选项以本机为准。" };
            _systemBox.Items.Add("自动选择（优先中文）");
            _systemBox.SelectedIndex = 0;
            if (systemVoices != null)
                foreach (var voice in systemVoices)
                {
                    int index = _systemBox.Items.Add(voice);
                    if (voice.Matches(options.SystemVoice) && _systemBox.SelectedIndex == 0) _systemBox.SelectedIndex = index;
                }
            AddRow(layout, 0, "系统音色：", _systemBox);
            var note = new Label
            {
                AutoSize = true, Dock = DockStyle.Top, MaximumSize = new Size(680, 0), Margin = new Padding(0, 8, 0, 14),
                Text = "使用 Windows 已安装的离线语音，朗读不需要联网或密钥。下拉列表显示本机可用的桌面及系统音色，并标注语言和男女声；桌面版会单独标明。",
                AccessibleName = "Windows 离线语音说明"
            };
            layout.Controls.Add(note, 0, 1); layout.SetColumnSpan(note, 2);
            _testBox = new TextBox { Text = ChinesePreview, Dock = DockStyle.Top, AccessibleName = "试听文本" };
            AddRow(layout, 2, "试听文本：", _testBox);
            var previews = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, WrapContents = true };
            var previewButton = new Button { Text = "试听 (&T)", AutoSize = true, AccessibleName = "试听当前音色，不保存" };
            var stopButton = new Button { Text = "停止试听 (&S)", AutoSize = true, AccessibleName = "停止试听" };
            previews.Controls.Add(previewButton); previews.Controls.Add(stopButton);
            layout.Controls.Add(previews, 0, 3); layout.SetColumnSpan(previews, 2);
            _statusLabel = new Label
            {
                Text = systemVoices == null || systemVoices.Length == 0 ? "未检测到可用音色，请先在 Windows 中安装语音；仍可继续键盘练习。"
                    : "已找到 " + systemVoices.Length + " 个离线音色。试听不保存；保存后当前窗口立即生效，其他已打开窗口重新启动后生效。",
                AutoSize = true, Dock = DockStyle.Top, MaximumSize = new Size(680, 0), AccessibleName = "语音设置状态", Margin = new Padding(0, 8, 0, 14)
            };
            layout.Controls.Add(_statusLabel, 0, 4); layout.SetColumnSpan(_statusLabel, 2);
            var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, WrapContents = true };
            var save = new Button { Text = "保存并应用 (&A)", AutoSize = true, AccessibleName = "保存并应用语音设置" };
            var cancel = new Button { Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel, AccessibleName = "取消，不保存" };
            actions.Controls.Add(save); actions.Controls.Add(cancel);
            layout.Controls.Add(actions, 0, 5); layout.SetColumnSpan(actions, 2);
            Controls.Add(layout);
            AcceptButton = save; CancelButton = cancel;
            _preview = new PracticeSpeech(this, SetStatus);
            _systemBox.SelectedIndexChanged += delegate { UpdatePreviewLanguage(); };
            UpdatePreviewLanguage();
            previewButton.Click += delegate
            {
                _preview.Stop();
                if (string.IsNullOrWhiteSpace(_testBox.Text)) { SetStatus("请填写试听文本。"); _testBox.Focus(); return; }
                _preview.Apply(ReadOptions());
                if (!_preview.Available) { SetStatus("未检测到可用的 Windows 离线音色，请先在系统中安装语音。"); return; }
                SetStatus("正在试听当前音色；可按 Alt+S 停止。试听不会保存设置。");
                _preview.Say(_testBox.Text, true);
            };
            stopButton.Click += delegate { _preview.Stop(); SetStatus("试听已停止。"); };
            save.Click += delegate
            {
                string error;
                if (!ReadOptions().Save(out error)) { SetStatus(error); return; }
                DialogResult = DialogResult.OK; Close();
            };
            FormClosed += delegate { _preview.Dispose(); };
        }

        private void UpdatePreviewLanguage()
        {
            _preview.Stop();
            var voice = _systemBox.SelectedItem as SystemVoiceChoice;
            if (_testBox.Text == ChinesePreview || _testBox.Text == EnglishPreview)
                _testBox.Text = voice != null && !voice.IsChinese ? EnglishPreview : ChinesePreview;
            if (voice != null && !voice.IsChinese)
                SetStatus("已选择 " + voice.DisplayName + "。已准备英文试听；中文练习建议选择中文音色。试听不会保存设置。");
            else
                SetStatus(_systemBox.Items.Count <= 1 ? "未检测到可用音色，请先在 Windows 中安装语音；仍可继续键盘练习。"
                    : "已找到 " + (_systemBox.Items.Count - 1) + " 个离线音色。试听不保存；保存后当前窗口立即生效，其他已打开窗口重新启动后生效。");
        }

        private SpeechOptions ReadOptions()
        {
            var voice = _systemBox.SelectedItem as SystemVoiceChoice;
            return new SpeechOptions { SystemVoice = voice == null ? string.Empty : voice.Id };
        }
        private void SetStatus(string text) { _statusLabel.Text = text; _statusLabel.AccessibleName = text; }
        private static void AddRow(TableLayoutPanel layout, int row, string label, Control control)
        {
            layout.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(0, 6, 10, 10) }, 0, row);
            control.Margin = new Padding(0, 0, 0, 10);
            layout.Controls.Add(control, 1, row);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing && _preview != null) _preview.Dispose();
            base.Dispose(disposing);
        }
        public static void ShowSettings(Form owner, PracticeSpeech speech)
        {
            speech.Stop();
            using (var dialog = new SpeechSettingsForm(speech.Options, speech.SystemVoices))
                if (dialog.ShowDialog(owner) == DialogResult.OK) speech.Reload();
        }
    }
}
