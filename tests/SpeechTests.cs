// Windows 离线语音回归：仅隔离目录、虚拟队列动作和未显示的设置窗口，不发声、不联网。
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using PracticeControls;

internal static class SpeechTests
{
    private const int Timeout = 5000;
    private static readonly string Root = AppDomain.CurrentDomain.BaseDirectory;
    private static readonly string SettingsPath = Path.Combine(Root, "conf", "speech.ini");
    private static readonly string[] ObsoleteKeys = { "provider", "voice", "endpoint", "model", "protectedApiKey", "ApiKey" };
    private static int _checks;

    [STAThread]
    private static int Main()
    {
        string previousDirectory = Environment.CurrentDirectory;
        try
        {
            var directory = new DirectoryInfo(Root);
            if (!directory.Name.StartsWith("test-run-", StringComparison.Ordinal) || directory.Parent == null
                || !string.Equals(directory.Parent.Name, "obj", StringComparison.OrdinalIgnoreCase)
                || !File.Exists(Path.Combine(Root, "test.cmd")))
                throw new InvalidOperationException("Run speech tests through test.cmd in an isolated obj/test-run-* directory.");
            Environment.CurrentDirectory = Path.GetTempPath();
            Application.SetCompatibleTextRenderingDefault(false);
            Options(); VoiceChoices(); WaveValidation(); SettingsDialog();
            QueueFifo(); QueueFlush(); QueueStop(); QueueDispose(); QueueConcurrentStopDispose(); QueueErrors();
            Console.WriteLine("SPEECH TESTS: PASS (" + _checks + " checks; Windows offline only, no playback or network)");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("SPEECH TESTS: FAIL\n" + ex);
            return 1;
        }
        finally { Environment.CurrentDirectory = previousDirectory; }
    }

    /// <summary>仅操作已验证的测试目录：默认值、单字段保存、旧配置清理和未知键保留。</summary>
    private static void Options()
    {
        if (File.Exists(SettingsPath)) File.Delete(SettingsPath);
        var defaults = SpeechOptions.Load();
        Assert(defaults.SystemVoice == string.Empty && defaults.Validate() == null, "missing settings default to automatic Windows speech");
        Assert(!File.Exists(SettingsPath), "loading missing settings does not create speech.ini");
        var fields = typeof(SpeechOptions).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);
        Assert(fields.Length == 1 && fields[0].Name == "SystemVoice" && fields[0].FieldType == typeof(string), "offline options expose only the saved system voice");

        string id = @"HKEY_LOCAL_MACHINE\SOFTWARE\SpeechTests\Voices\中文音色";
        var options = new SpeechOptions { SystemVoice = id };
        string error;
        Assert(options.Save(out error) && error == null, "valid installed voice ID saves");
        Assert(SpeechOptions.Load().SystemVoice == id, "installed voice ID restores independently of working directory");
        var copy = options.Copy();
        Assert(!object.ReferenceEquals(copy, options) && copy.SystemVoice == id, "copy preserves the selected voice in a separate options object");
        copy.SystemVoice = "different-installed-voice";
        Assert(options.SystemVoice == id, "changing a draft does not mutate live options");
        var settings = new PracticeSettings("speech");
        Assert(settings.GetString("systemVoice", null) == id, "saved configuration records systemVoice");
        AssertObsoleteKeysRemoved();

        foreach (bool mixedCase in new[] { false, true })
        {
            WriteLegacySettings(id, mixedCase);
            var loaded = SpeechOptions.Load();
            Assert(loaded.SystemVoice == id, "loading legacy settings retains the Windows voice selection");
            AssertObsoleteKeysRemoved();
            AssertUnknownSettingsPreserved();
            byte[] migrated = File.ReadAllBytes(SettingsPath);
            Assert(SpeechOptions.Load().SystemVoice == id && Equal(migrated, File.ReadAllBytes(SettingsPath)), "loading an already migrated file preserves its content");

            WriteLegacySettings("old-installed-voice", mixedCase);
            Assert(options.Save(out error) && error == null, "saving directly also migrates an existing legacy file");
            Assert(new PracticeSettings("speech").GetString("systemVoice", null) == id, "save replaces the selected Windows voice");
            AssertObsoleteKeysRemoved();
            AssertUnknownSettingsPreserved();
        }

        byte[] saved = File.ReadAllBytes(SettingsPath);
        for (int value = 0; value <= 0x9f; value++)
        {
            char character = (char)value;
            if (!char.IsControl(character)) continue;
            var invalid = new SpeechOptions { SystemVoice = "installed" + character + "voice" };
            Assert(invalid.Validate() != null, "control characters in a voice ID are invalid");
            Assert(!invalid.Save(out error) && !string.IsNullOrEmpty(error), "invalid voice ID cannot save");
            Assert(Equal(saved, File.ReadAllBytes(SettingsPath)), "invalid save leaves the existing configuration unchanged");
        }
        Assert(new SpeechOptions().Save(out error) && error == null, "automatic voice selection saves without an installed voice requirement");
        Assert(SpeechOptions.Load().SystemVoice == string.Empty, "automatic selection restores as an empty ID");
        AssertUnknownSettingsPreserved();
        AssertObsoleteKeysRemoved();
        File.Delete(SettingsPath);
        Assert(!new SpeechOptions { SystemVoice = "bad\nvoice" }.Save(out error) && !File.Exists(SettingsPath), "invalid save cannot create a missing configuration");
        Assert(SpeechOptions.Load().SystemVoice == string.Empty && !File.Exists(SettingsPath), "loading after rejected save remains non-writing");
    }

    private static void WriteLegacySettings(string systemVoice, bool mixedCase)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath));
        string[] keys = mixedCase
            ? new[] { "PrOvIdEr", "VoIcE", "EnDpOiNt", "MoDeL", "PrOtEcTeDaPiKeY", "aPiKeY" }
            : ObsoleteKeys;
        var text = new StringBuilder("# Legacy migration fixture; no usable credentials.\r\n");
        for (int i = 0; i < keys.Length; i++) text.Append(keys[i]).Append("=obsolete-test-value-").Append(i).Append("\r\n");
        text.Append("systemVoice=").Append(systemVoice).Append("\r\n");
        text.Append("futureSpeechSetting=keep this 中文 value\r\ncustomFlag=alpha=beta\r\n");
        File.WriteAllText(SettingsPath, text.ToString(), new UTF8Encoding(true));
    }

    private static void AssertObsoleteKeysRemoved()
    {
        var settings = new PracticeSettings("speech");
        foreach (string key in ObsoleteKeys)
            Assert(settings.GetString(key, null) == null, "migration removes obsolete settings key " + key);
        Assert(!File.ReadAllText(SettingsPath, Encoding.UTF8).Contains("obsolete-test-value-"), "obsolete settings values are discarded instead of retained under another key");
    }

    private static void AssertUnknownSettingsPreserved()
    {
        var settings = new PracticeSettings("speech");
        Assert(settings.GetString("futureSpeechSetting", null) == "keep this 中文 value", "migration and save preserve unknown Unicode settings");
        Assert(settings.GetString("customFlag", null) == "alpha=beta", "migration and save preserve unknown values containing equals signs");
    }

    /// <summary>只使用假安装列表，不枚举本机、不创建合成器，也不依赖测试机安装哪些音色。</summary>
    private static void VoiceChoices()
    {
        var voices = FakeVoices();
        foreach (string name in new[] { "Id", "Name", "Language", "Gender" })
        {
            var field = typeof(SystemVoiceChoice).GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            Assert(field != null && field.FieldType == typeof(string) && field.IsInitOnly, "voice choice metadata is immutable: " + name);
        }
        Assert(voices[0].Id == "test-en-us" && voices[0].Name == "English voice - English (United States)"
            && voices[0].Language == "en-US" && voices[0].Gender == "Male", "voice choice retains its installed identity and metadata");
        for (int i = 0; i < voices.Length; i++)
        {
            var voice = voices[i];
            Assert(!string.IsNullOrWhiteSpace(voice.DisplayName) && voice.DisplayName.Contains(ShortName(voice.Name)), "display label contains a readable voice name");
            Assert(voice.ToString() == voice.DisplayName, "native voice selector uses the display label");
            Assert(voice.IsChinese == (i != 0), "Chinese classification follows installed language metadata");
            Assert(voice.Matches(voice.Id) && voice.Matches(voice.Name) && voice.Matches(ShortName(voice.Name)), "saved ID, full legacy name and short legacy name match a voice");
            Assert(!voice.Matches(null) && !voice.Matches(string.Empty) && !voice.Matches("uninstalled-voice"), "unrecognized saved selections do not match");
            Assert(object.ReferenceEquals(WindowsSpeechEngine.ChooseVoice(voices, voice.Id), voice), "every installed voice can be chosen independently by ID");
        }
        for (int i = 0; i < 3; i++)
        {
            Assert(object.ReferenceEquals(WindowsSpeechEngine.ChooseVoice(voices, voices[i].Name), voices[i]), "full legacy name selects the matching installed voice");
            Assert(object.ReferenceEquals(WindowsSpeechEngine.ChooseVoice(voices, ShortName(voices[i].Name)), voices[i]), "short legacy name selects the matching installed voice");
        }
        foreach (string saved in new[] { null, string.Empty, "removed-installed-voice" })
            Assert(object.ReferenceEquals(WindowsSpeechEngine.ChooseVoice(voices, saved), voices[1]), "automatic or stale selection prefers the first Chinese voice");
        var nonChinese = new[] { voices[0], new SystemVoiceChoice("test-fr-fr", "French voice", "fr-FR", "Female") };
        Assert(object.ReferenceEquals(WindowsSpeechEngine.ChooseVoice(nonChinese, string.Empty), nonChinese[0]), "without a Chinese voice automatic selection uses the first installed voice");
        Assert(object.ReferenceEquals(WindowsSpeechEngine.ChooseVoice(nonChinese, "removed-installed-voice"), nonChinese[0]), "stale selection without a Chinese voice uses the first installed voice");
        Assert(object.ReferenceEquals(WindowsSpeechEngine.ChooseVoice(nonChinese, nonChinese[1].Id), nonChinese[1]), "explicit non-Chinese voice overrides automatic fallback");
        Assert(WindowsSpeechEngine.ChooseVoice(new SystemVoiceChoice[0], string.Empty) == null, "empty installed list has no fallback voice");
        Assert(WindowsSpeechEngine.ChooseVoice(null, "removed-installed-voice") == null, "absent installed list has no fallback voice");

        var runtimeField = typeof(SystemVoiceChoice).GetField("IsWindowsRuntime", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert(runtimeField != null && runtimeField.FieldType == typeof(bool) && runtimeField.IsInitOnly, "native runtime identity is immutable voice metadata");
        foreach (var voice in voices)
            Assert(!voice.IsWindowsRuntime, "four-argument voice choices default to desktop Windows voices");
        string[] installedNames = { "Microsoft Huihui Desktop - Chinese (Simplified)", "Microsoft Kangkang - Chinese (Simplified)", "Microsoft Yaoyao - Chinese (Simplified)" };
        string[] chineseNames = { "慧慧", "康康", "瑶瑶" };
        string[] genders = { "Female", "Male", "Female" };
        for (int i = 0; i < installedNames.Length; i++)
        {
            var voice = new SystemVoiceChoice("test-runtime-" + i, installedNames[i], "zh-CN", genders[i], true);
            Assert(voice.IsWindowsRuntime && voice.IsChinese, "five-argument constructor preserves the native runtime flag and Chinese language");
            Assert(voice.DisplayName.Contains(chineseNames[i]) && voice.DisplayName.Contains(i == 1 ? "男声" : "女声"), "known Chinese voices display localized names and gender labels");
            Assert(voice.ToString() == voice.DisplayName, "localized runtime labels remain usable by the native selector");
            foreach (string saved in new[] { voice.Id, voice.Name, ShortName(voice.Name) })
            {
                Assert(voice.Matches(saved), "runtime flag and localized label do not change ID or legacy-name matching");
                Assert(object.ReferenceEquals(WindowsSpeechEngine.ChooseVoice(new[] { voices[0], voice }, saved), voice), "runtime voice can be selected by saved identity without synthesis");
            }
        }
        Assert(!new SystemVoiceChoice("test-explicit-desktop", "Desktop voice", "en-US", "Female", false).IsWindowsRuntime, "five-argument constructor also preserves an explicit desktop flag");
    }

    /// <summary>仅传入无效音频；断言在文件创建和原生播放之前拒绝，不提供任何可播放 WAV。</summary>
    private static void WaveValidation()
    {
        byte[] wrongRiff = new byte[44];
        Array.Copy(Encoding.ASCII.GetBytes("NOPE"), 0, wrongRiff, 0, 4);
        Array.Copy(Encoding.ASCII.GetBytes("WAVE"), 0, wrongRiff, 8, 4);
        byte[] wrongWave = new byte[44];
        Array.Copy(Encoding.ASCII.GetBytes("RIFF"), 0, wrongWave, 0, 4);
        Array.Copy(Encoding.ASCII.GetBytes("NOPE"), 0, wrongWave, 8, 4);
        byte[] oversized = new byte[8 * 1024 * 1024 + 1];
        Array.Copy(Encoding.ASCII.GetBytes("RIFF"), 0, oversized, 0, 4);
        Array.Copy(Encoding.ASCII.GetBytes("WAVE"), 0, oversized, 8, 4);
        foreach (byte[] invalid in new[] { null, new byte[0], new byte[1], new byte[43], wrongRiff, wrongWave, oversized })
        {
            var error = Throws<InvalidOperationException>(delegate { WindowsWavePlayer.Play(invalid, CancellationToken.None); }, "null, short, malformed and oversized WAV data are rejected");
            Assert(error.Message == "Windows 未生成有效的语音音频。", "invalid WAV fails validation before file creation or native playback");
        }
        using (var cancellation = new CancellationTokenSource())
        {
            cancellation.Cancel();
            foreach (byte[] invalid in new[] { null, new byte[0], oversized })
                Throws<OperationCanceledException>(delegate { WindowsWavePlayer.Play(invalid, cancellation.Token); }, "pre-cancellation is checked before even invalid or null WAV data");
        }
    }

    private static SystemVoiceChoice[] FakeVoices()
    {
        return new[]
        {
            new SystemVoiceChoice("test-en-us", "English voice - English (United States)", "en-US", "Male"),
            new SystemVoiceChoice("test-zh-cn", "简体中文音色 - Chinese (Simplified)", "zh-CN", "Female"),
            new SystemVoiceChoice("test-zh-tw", "繁體中文音色 - Chinese (Traditional)", "zh-TW", "Male"),
            new SystemVoiceChoice("test-duplicate-1", "同名中文音色", "zh-CN", "Female"),
            new SystemVoiceChoice("test-duplicate-2", "同名中文音色", "zh-CN", "Female")
        };
    }

    private static string ShortName(string name)
    { int suffix = name.IndexOf(" - ", StringComparison.Ordinal); return suffix < 0 ? name : name.Substring(0, suffix); }

    /// <summary>窗口不显示，不按试听；仅构造预览对象、选择假音色和验证保存/取消生命周期。</summary>
    private static void SettingsDialog()
    {
        byte[] original = File.Exists(SettingsPath) ? File.ReadAllBytes(SettingsPath) : null;
        try
        {
            var voices = FakeVoices();
            string chinesePreview = PreviewSample("ChinesePreview"), englishPreview = PreviewSample("EnglishPreview");
            Assert(!string.IsNullOrWhiteSpace(chinesePreview) && !string.IsNullOrWhiteSpace(englishPreview) && chinesePreview != englishPreview, "Chinese and English preview defaults are distinct nonempty samples");
            string error;
            Assert(new SpeechOptions { SystemVoice = voices[0].Id }.Save(out error), "dialog fixture saves only in the isolated directory");
            byte[] saved = File.ReadAllBytes(SettingsPath);
            var input = new SpeechOptions();
            PracticeSpeech preview;
            using (var form = new SpeechSettingsForm(input, voices))
            {
                var system = Field<ComboBox>(form, "_systemBox");
                var text = Field<TextBox>(form, "_testBox");
                var status = Field<Label>(form, "_statusLabel");
                preview = Field<PracticeSpeech>(form, "_preview");
                Assert(system.DropDownStyle == ComboBoxStyle.DropDownList && system.Enabled, "installed voice is an enabled native non-editable choice");
                Assert(system.Items.Count == voices.Length + 1 && system.SelectedIndex == 0 && ReadDialog(form).SystemVoice == string.Empty, "first selector entry is automatic and saves an empty ID");
                Assert(!string.IsNullOrWhiteSpace(Convert.ToString(system.Items[0])), "automatic selection has a readable label");
                Assert(!string.IsNullOrWhiteSpace(form.AccessibleName), "dialog has an accessible name");
                foreach (Control control in new Control[] { system, text })
                    Assert(control.TabStop && !string.IsNullOrWhiteSpace(control.AccessibleName), "voice and preview text support keyboard focus and accessibility");
                Assert(status != null && !string.IsNullOrWhiteSpace(status.AccessibleName), "speech status is an accessible native label");
                var controls = new List<Control>(); CollectControls(form, controls);
                int comboCount = 0, textCount = 0, buttonCount = 0;
                Button test = null, stop = null;
                foreach (Control control in controls)
                {
                    if (control is ComboBox) comboCount++;
                    if (control is TextBox) textCount++;
                    var button = control as Button;
                    if (button == null) continue;
                    buttonCount++;
                    if (button.Text.Contains("&T")) test = button;
                    if (button.Text.Contains("&S")) stop = button;
                }
                Assert(comboCount == 1 && textCount == 1 && buttonCount == 4, "dialog contains only the Windows voice choice, preview text and four native actions");
                foreach (string name in new[] { "_providerBox", "_voiceBox", "_endpointBox", "_modelBox", "_apiKeyBox", "_prepareButton" })
                    Assert(form.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic) == null, "removed service or resource-install control is absent: " + name);
                var save = form.AcceptButton as Button; var cancel = form.CancelButton as Button;
                Assert(test != null && stop != null && test.TabStop && stop.TabStop
                    && !string.IsNullOrWhiteSpace(test.AccessibleName) && !string.IsNullOrWhiteSpace(stop.AccessibleName), "preview Alt+T and stop Alt+S are accessible native buttons");
                Assert(save != null && save.TabStop && save.Text.Contains("&A") && !string.IsNullOrWhiteSpace(save.AccessibleName), "save Alt+A is the accessible default action");
                Assert(cancel != null && cancel.TabStop && cancel.DialogResult == DialogResult.Cancel, "native Cancel supports Escape");
                Assert(text.Text == chinesePreview, "automatic voice initially uses the Chinese preview sample");
                system.SelectedIndex = 1;
                Assert(text.Text == englishPreview, "selecting a non-Chinese voice switches the default preview to English");
                Assert(status.Text.Contains("中文") && status.Text.Contains("建议") && status.AccessibleName == status.Text, "non-Chinese voice selection accessibly recommends Chinese voices for Chinese practice");
                system.SelectedIndex = 2;
                Assert(text.Text == chinesePreview, "selecting a Chinese voice restores the Chinese default sample");
                system.SelectedIndex = 1;
                Assert(text.Text == englishPreview, "selecting English again restores its default sample");
                system.SelectedIndex = 0;
                Assert(text.Text == chinesePreview, "returning to Automatic restores the Chinese default sample");
                string customPreview = "Custom preview text，保留用户输入。";
                text.Text = customPreview;
                foreach (int index in new[] { 1, 2, 0 })
                {
                    system.SelectedIndex = index;
                    Assert(text.Text == customPreview, "switching English, Chinese and Automatic preserves custom preview text");
                }
                SelectionStopsPreview(form, 1);
                Assert(text.Text == customPreview, "stopping old preview on selection also preserves custom text");
                for (int i = 0; i < voices.Length; i++)
                {
                    Assert(Convert.ToString(system.Items[i + 1]) == voices[i].DisplayName, "selector displays each supplied installed voice label");
                    system.SelectedIndex = i + 1;
                    Assert(ReadDialog(form).SystemVoice == voices[i].Id, "all supplied voices remain independently selectable, including duplicate names");
                }
                system.SelectedIndex = 0;
                Assert(ReadDialog(form).SystemVoice == string.Empty && input.SystemVoice == string.Empty, "returning to automatic leaves the caller's options unchanged");
                text.Text = "仅修改草稿，不应朗读或保存。";
                Click(stop);
                Assert(!string.IsNullOrWhiteSpace(status.Text), "stopping an idle preview updates status safely");
                AssertPreviewIdle(preview);
                Assert(!form.IsHandleCreated, "dialog checks never display a window");
                Assert(Equal(saved, File.ReadAllBytes(SettingsPath)), "selection and preview-text changes do not save settings");
                Click(cancel);
                Assert(Equal(saved, File.ReadAllBytes(SettingsPath)), "Cancel does not persist draft settings");
            }
            AssertPreviewDisposed(preview);

            for (int i = 0; i < voices.Length; i++)
            using (var form = new SpeechSettingsForm(new SpeechOptions { SystemVoice = voices[i].Id }, voices))
            {
                Assert(Field<ComboBox>(form, "_systemBox").SelectedIndex == i + 1 && ReadDialog(form).SystemVoice == voices[i].Id, "opening saved IDs restores every installed entry independently");
                Assert(Field<TextBox>(form, "_testBox").Text == (voices[i].IsChinese ? chinesePreview : englishPreview), "initially saved voice receives the matching Chinese or English default sample");
                AssertPreviewIdle(Field<PracticeSpeech>(form, "_preview"));
            }
            for (int i = 0; i < 3; i++)
            foreach (string legacy in new[] { voices[i].Name, ShortName(voices[i].Name) })
            using (var form = new SpeechSettingsForm(new SpeechOptions { SystemVoice = legacy }, voices))
                Assert(Field<ComboBox>(form, "_systemBox").SelectedIndex == i + 1 && ReadDialog(form).SystemVoice == voices[i].Id, "dialog maps legacy voice names to installed IDs");

            using (var form = new SpeechSettingsForm(new SpeechOptions { SystemVoice = "removed-installed-voice" }, voices))
            {
                Assert(Field<ComboBox>(form, "_systemBox").SelectedIndex == 0 && ReadDialog(form).SystemVoice == string.Empty, "stale saved ID falls back to automatic in the dialog");
                Field<ComboBox>(form, "_systemBox").SelectedIndex = 2;
                preview = Field<PracticeSpeech>(form, "_preview");
                form.Close();
                Assert(Equal(saved, File.ReadAllBytes(SettingsPath)), "closing the dialog does not save the replacement voice");
            }
            AssertPreviewDisposed(preview);
            using (var form = new SpeechSettingsForm(new SpeechOptions { SystemVoice = "removed-installed-voice" }, new SystemVoiceChoice[0]))
                Assert(Field<ComboBox>(form, "_systemBox").Items.Count == 1 && ReadDialog(form).SystemVoice == string.Empty, "a machine without voices still offers automatic selection");
            Assert(Equal(saved, File.ReadAllBytes(SettingsPath)), "opening and disposing settings dialogs never writes configuration");

            File.WriteAllText(SettingsPath, "systemVoice=" + voices[0].Id + "\r\ncustomSpeechFlag=keep\r\n", new UTF8Encoding(true));
            saved = File.ReadAllBytes(SettingsPath);
            using (var form = new SpeechSettingsForm(new SpeechOptions { SystemVoice = voices[0].Id }, voices))
            {
                Field<ComboBox>(form, "_systemBox").SelectedIndex = voices.Length;
                Field<TextBox>(form, "_testBox").Text = "保存不得触发试听。";
                preview = Field<PracticeSpeech>(form, "_preview");
                Assert(Equal(saved, File.ReadAllBytes(SettingsPath)), "draft remains unsaved until Apply is clicked");
                Click((Button)form.AcceptButton);
                Assert(form.DialogResult == DialogResult.OK, "successful Apply completes the settings dialog");
                var settings = new PracticeSettings("speech");
                Assert(settings.GetString("systemVoice", null) == voices[voices.Length - 1].Id, "Apply persists the selected installed ID");
                Assert(settings.GetString("customSpeechFlag", null) == "keep", "Apply preserves unknown existing settings");
                AssertPreviewIdle(preview);
            }
            AssertPreviewDisposed(preview);
            File.Delete(SettingsPath);
            using (var form = new SpeechSettingsForm(new SpeechOptions(), voices))
            {
                Field<ComboBox>(form, "_systemBox").SelectedIndex = 1;
                Click((Button)form.CancelButton);
                form.Close();
            }
            Assert(!File.Exists(SettingsPath), "opening and cancelling settings does not create a missing configuration");
        }
        finally
        {
            if (original != null) File.WriteAllBytes(SettingsPath, original);
            else if (File.Exists(SettingsPath)) File.Delete(SettingsPath);
        }
    }

    private static string PreviewSample(string name)
    { return (string)typeof(SpeechSettingsForm).GetField(name, BindingFlags.Static | BindingFlags.NonPublic).GetRawConstantValue(); }

    private static void SelectionStopsPreview(SpeechSettingsForm form, int selectedIndex)
    {
        var system = Field<ComboBox>(form, "_systemBox");
        var preview = Field<PracticeSpeech>(form, "_preview");
        var queue = Field<SpeechPlaybackQueue>(preview, "_queue");
        object gate = Field<object>(queue, "_gate");
        int stale = 0;
        using (var started = new ManualResetEvent(false))
        using (var cancelled = new ManualResetEvent(false))
        using (var release = new ManualResetEvent(false))
        {
            try
            {
                Assert(system.SelectedIndex != selectedIndex, "preview-stop fixture changes the selected voice");
                // 只运行同步信号，不调用 Say、合成器或音频播放器。
                queue.Enqueue(delegate(CancellationToken token)
                {
                    started.Set(); WaitWorker(token.WaitHandle); cancelled.Set(); WaitWorker(release); token.ThrowIfCancellationRequested();
                }, false);
                Wait(started, "fake preview work is active before switching voice");
                queue.Enqueue(delegate { Interlocked.Increment(ref stale); }, false);
                system.SelectedIndex = selectedIndex;
                Wait(cancelled, "changing voice cancels active fake preview work");
                lock (gate)
                    Assert(Field<Queue<Action<CancellationToken>>>(queue, "_items").Count == 0, "changing voice clears stale work without queuing a new preview");
                release.Set();
                Assert(SpinWait.SpinUntil(delegate { lock (gate) return !Field<bool>(queue, "_running"); }, Timeout), "cancelled fake preview finishes without replacement playback");
                Assert(stale == 0, "voice selection never starts stale queued preview work");
            }
            finally
            {
                preview.Stop(); release.Set();
                Assert(SpinWait.SpinUntil(delegate { lock (gate) return !Field<bool>(queue, "_running"); }, Timeout), "fake preview cleanup finishes before test signals are disposed");
            }
        }
    }

    private static void AssertPreviewIdle(PracticeSpeech preview)
    {
        var queue = Field<SpeechPlaybackQueue>(preview, "_queue");
        Assert(!Field<bool>(queue, "_running") && Field<Queue<Action<CancellationToken>>>(queue, "_items").Count == 0, "constructing, editing, stopping or saving a dialog never queues playback");
    }

    private static void AssertPreviewDisposed(PracticeSpeech preview)
    {
        Assert(Field<bool>(preview, "_disposed") && Field<bool>(Field<SpeechPlaybackQueue>(preview, "_queue"), "_disposed"), "closing or disposing an unshown dialog disposes its preview queue");
    }

    private static T Field<T>(object target, string name)
    { return (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(target); }
    private static SpeechOptions ReadDialog(SpeechSettingsForm form)
    { return (SpeechOptions)typeof(SpeechSettingsForm).GetMethod("ReadOptions", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(form, null); }
    private static void CollectControls(Control parent, List<Control> result)
    { foreach (Control child in parent.Controls) { result.Add(child); CollectControls(child, result); } }
    private static void Click(Button button)
    { typeof(Button).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(button, new object[] { EventArgs.Empty }); }

    private static void QueueFifo()
    {
        using (var started = new ManualResetEvent(false))
        using (var release = new ManualResetEvent(false))
        using (var finished = new ManualResetEvent(false))
        using (var probe = new QueueProbe())
        {
            var order = new List<string>();
            try
            {
                probe.Queue.Enqueue(delegate(CancellationToken token)
                {
                    lock (order) order.Add("first-start"); started.Set();
                    WaitWorker(release); token.ThrowIfCancellationRequested();
                    lock (order) order.Add("first-end");
                }, false);
                Wait(started, "first FIFO item starts");
                probe.Queue.Enqueue(delegate { lock (order) order.Add("second"); }, false);
                probe.Queue.Enqueue(delegate { lock (order) order.Add("third"); finished.Set(); }, false);
                Assert(!finished.WaitOne(0), "queued work cannot overtake blocked first item");
                release.Set(); Wait(finished, "FIFO queue drains");
                lock (order) Assert(string.Join(",", order.ToArray()) == "first-start,first-end,second,third", "queue executes FIFO without overlap");
            }
            finally { release.Set(); }
        }
    }

    private static void QueueFlush()
    {
        using (var started = new ManualResetEvent(false))
        using (var cancelled = new ManualResetEvent(false))
        using (var release = new ManualResetEvent(false))
        using (var finished = new ManualResetEvent(false))
        using (var probe = new QueueProbe())
        {
            int stale = 0;
            var order = new List<string>();
            try
            {
                probe.Queue.Enqueue(delegate(CancellationToken token)
                {
                    started.Set(); WaitWorker(token.WaitHandle); cancelled.Set(); WaitWorker(release); token.ThrowIfCancellationRequested();
                }, false);
                Wait(started, "flush fixture has active work");
                probe.Queue.Enqueue(delegate { Interlocked.Increment(ref stale); }, false);
                probe.Queue.Enqueue(delegate { Interlocked.Increment(ref stale); }, false);
                probe.Queue.Enqueue(delegate { Interlocked.Increment(ref stale); }, true);
                Wait(cancelled, "flush cancels active token");
                probe.Queue.Enqueue(delegate { lock (order) order.Add("fresh"); }, true);
                probe.Queue.Enqueue(delegate { lock (order) order.Add("tail"); finished.Set(); }, false);
                Assert(!finished.WaitOne(0), "replacement waits for cancelled active item to exit");
                release.Set(); Wait(finished, "fresh work drains after flush");
                Assert(stale == 0, "flush discards original pending work and superseded replacement");
                lock (order) Assert(string.Join(",", order.ToArray()) == "fresh,tail", "flush retains FIFO for fresh generation");
            }
            finally { release.Set(); }
        }
    }

    private static void QueueStop()
    {
        using (var started = new ManualResetEvent(false))
        using (var cancelled = new ManualResetEvent(false))
        using (var release = new ManualResetEvent(false))
        using (var finished = new ManualResetEvent(false))
        using (var probe = new QueueProbe())
        {
            int stale = 0;
            try
            {
                probe.Queue.Enqueue(delegate(CancellationToken token)
                {
                    started.Set(); WaitWorker(token.WaitHandle); cancelled.Set(); WaitWorker(release); token.ThrowIfCancellationRequested();
                }, false);
                Wait(started, "stop fixture has active work");
                probe.Queue.Enqueue(delegate { Interlocked.Increment(ref stale); }, false);
                probe.Queue.Stop(); Wait(cancelled, "stop cancels active token");
                // Stop 用于换题和更改设置，允许之后的新工作；只有 Dispose 永久关闭。
                probe.Queue.Enqueue(delegate(CancellationToken token) { if (!token.IsCancellationRequested) finished.Set(); }, false);
                release.Set(); Wait(finished, "stop keeps queue reusable with a fresh token");
                Assert(stale == 0, "stop discards pending stale work");
                probe.Queue.Stop(); probe.Queue.Stop();
            }
            finally { release.Set(); }
        }
    }

    private static void QueueDispose()
    {
        using (var started = new ManualResetEvent(false))
        using (var cancelled = new ManualResetEvent(false))
        using (var release = new ManualResetEvent(false))
        using (var rejected = new ManualResetEvent(false))
        using (var probe = new QueueProbe())
        {
            int stale = 0;
            try
            {
                probe.Queue.Enqueue(delegate(CancellationToken token)
                {
                    started.Set(); WaitWorker(token.WaitHandle); cancelled.Set(); WaitWorker(release); token.ThrowIfCancellationRequested();
                }, false);
                Wait(started, "dispose fixture has active work");
                probe.Queue.Enqueue(delegate { Interlocked.Increment(ref stale); }, false);
                probe.Queue.Dispose(); Wait(cancelled, "dispose cancels active token");
                probe.Queue.Enqueue(delegate { rejected.Set(); }, true);
                Assert(!probe.Disposed.WaitOne(0), "resource disposal waits until active work exits");
                release.Set(); Wait(probe.Disposed, "dispose callback runs after worker exits");
                probe.Queue.Dispose(); probe.Queue.Stop();
                probe.Queue.Enqueue(delegate { rejected.Set(); }, false);
                Assert(!rejected.WaitOne(100) && stale == 0, "dispose rejects later work and discards queued stale work");
                Assert(probe.DisposeCount == 1, "dispose callback runs exactly once");
            }
            finally { release.Set(); }
        }
        using (var probe = new QueueProbe())
        {
            probe.Queue.Dispose(); probe.Queue.Dispose();
            Wait(probe.Disposed, "idle queue disposes immediately");
            Assert(probe.DisposeCount == 1, "idle repeated dispose is idempotent");
        }
    }

    private static void QueueConcurrentStopDispose()
    {
        using (var started = new ManualResetEvent(false))
        using (var cancelled = new ManualResetEvent(false))
        using (var release = new ManualResetEvent(false))
        using (var begin = new ManualResetEvent(false))
        using (var stopped = new ManualResetEvent(false))
        using (var disposed = new ManualResetEvent(false))
        using (var probe = new QueueProbe())
        {
            int stale = 0, rejected = 0;
            Exception stopError = null, disposeError = null;
            Thread stopper = null, disposer = null;
            try
            {
                probe.Queue.Enqueue(delegate(CancellationToken token)
                {
                    started.Set(); WaitWorker(token.WaitHandle); cancelled.Set(); WaitWorker(release); token.ThrowIfCancellationRequested();
                }, false);
                Wait(started, "concurrent fixture has active work");
                probe.Queue.Enqueue(delegate { Interlocked.Increment(ref stale); }, false);
                stopper = new Thread(delegate()
                {
                    try { WaitWorker(begin); for (int i = 0; i < 100; i++) probe.Queue.Stop(); }
                    catch (Exception ex) { stopError = ex; }
                    finally { stopped.Set(); }
                });
                disposer = new Thread(delegate()
                {
                    try { WaitWorker(begin); for (int i = 0; i < 100; i++) probe.Queue.Dispose(); }
                    catch (Exception ex) { disposeError = ex; }
                    finally { disposed.Set(); }
                });
                stopper.IsBackground = true; disposer.IsBackground = true;
                stopper.Start(); disposer.Start(); begin.Set();
                Wait(stopped, "concurrent Stop returns while active work unwinds");
                Wait(disposed, "concurrent Dispose returns while active work unwinds");
                Wait(cancelled, "concurrent stop and dispose cancel active work");
                Assert(stopError == null && disposeError == null, "concurrent repeated Stop and Dispose do not throw");
                Assert(!probe.Disposed.WaitOne(0), "concurrent disposal still waits for active work to exit");
                probe.Queue.Enqueue(delegate { Interlocked.Increment(ref rejected); }, false);
                probe.Queue.Enqueue(delegate { Interlocked.Increment(ref rejected); }, true);
                release.Set(); Wait(probe.Disposed, "concurrent disposal completes after cancellation unwinds");
                Assert(stale == 0 && rejected == 0 && probe.DisposeCount == 1, "concurrent disposal drops pending work, rejects replacements and disposes once");
            }
            finally
            {
                begin.Set(); release.Set();
                if (stopper != null && stopper.IsAlive) Assert(stopper.Join(Timeout), "concurrent Stop thread exits");
                if (disposer != null && disposer.IsAlive) Assert(disposer.Join(Timeout), "concurrent Dispose thread exits");
            }
        }
    }

    private static void QueueErrors()
    {
        using (var finished = new ManualResetEvent(false))
        using (var probe = new QueueProbe())
        {
            probe.Queue.Enqueue(delegate { throw new InvalidOperationException("synthetic playback failure"); }, false);
            probe.Queue.Enqueue(delegate { finished.Set(); }, false);
            Wait(finished, "queue continues after one playback failure");
            Assert(probe.ErrorCount == 1, "playback error reported exactly once");
            probe.ExpectErrors = 1;
        }
    }

    private static bool Equal(byte[] left, byte[] right)
    { if (left.Length != right.Length) return false; for (int i = 0; i < left.Length; i++) if (left[i] != right[i]) return false; return true; }
    private static void Wait(WaitHandle handle, string message) { Assert(handle.WaitOne(Timeout), message); }
    private static void WaitWorker(WaitHandle handle) { if (!handle.WaitOne(Timeout)) throw new TimeoutException("Speech test synchronization timed out."); }
    private static void Assert(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); _checks++; }
    private static T Throws<T>(Action action, string message) where T : Exception
    {
        try { action(); }
        catch (T error) { _checks++; return error; }
        throw new InvalidOperationException(message);
    }

    private sealed class QueueProbe : IDisposable
    {
        public readonly SpeechPlaybackQueue Queue;
        public readonly ManualResetEvent Disposed = new ManualResetEvent(false);
        public int ExpectErrors;
        private int _errors, _disposeCount;
        public int ErrorCount { get { return Interlocked.CompareExchange(ref _errors, 0, 0); } }
        public int DisposeCount { get { return Interlocked.CompareExchange(ref _disposeCount, 0, 0); } }
        public QueueProbe()
        {
            Queue = new SpeechPlaybackQueue(delegate { Interlocked.Increment(ref _errors); },
                delegate { Interlocked.Increment(ref _disposeCount); Disposed.Set(); });
        }
        public void Dispose()
        {
            Queue.Dispose(); Wait(Disposed, "queue cleanup completes");
            Assert(ErrorCount == ExpectErrors, "queue cancellation is not reported as an error");
            Disposed.Dispose();
        }
    }
}
