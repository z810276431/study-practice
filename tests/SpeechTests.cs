// 共用语音回归：仅隔离目录、虚拟播放动作及本机 HTTP，不发声、不访问外网、不输出密钥。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using PracticeControls;

internal static class SpeechTests
{
    private const int Timeout = 5000;
    private static readonly string Root = AppDomain.CurrentDomain.BaseDirectory;
    private static readonly List<string> Secrets = new List<string>();
    private static int _checks;

    [STAThread]
    private static int Main()
    {
        string previousDirectory = Environment.CurrentDirectory;
        try
        {
            if (!new DirectoryInfo(Root).Name.StartsWith("test-run-", StringComparison.Ordinal))
                throw new InvalidOperationException("Run speech tests through test.cmd in an isolated test-run-* directory.");
            // HTTP 测试只允许回环地址；意外使用默认 HTTPS 接口会直接失败，不会联网。
            var network = new LocalOnlyRequests();
            Assert(WebRequest.RegisterPrefix("http://", network) && WebRequest.RegisterPrefix("https://", network),
                "network guard registered");
            Environment.CurrentDirectory = Path.GetTempPath();
            Application.SetCompatibleTextRenderingDefault(false);
            Options(network); SettingsDialog(); Kokoro();
            TextAndAudio();
            QueueFifo(); QueueFlush(); QueueStop(); QueueDispose(); QueueErrors();
            ClientRequests(); ClientErrors(); OfficialClient();
            ClientCancellation(SpeechProvider.Ai); ClientCancellation(SpeechProvider.Volcengine);
            Assert(network.Rejected == 0, "no external network was attempted");
            Console.WriteLine("SPEECH TESTS: PASS (" + _checks + " checks; loopback only, no playback)");
            return 0;
        }
        catch (Exception ex)
        {
            string message = ex.ToString();
            foreach (string secret in Secrets) message = message.Replace(secret, "[redacted]");
            Console.Error.WriteLine("SPEECH TESTS: FAIL\n" + message);
            return 1;
        }
        finally { Environment.CurrentDirectory = previousDirectory; }
    }

    /// <summary>首次离线、DPAPI 往返、逐字段恢复及损坏密文；仅操作已验证的测试程序目录。</summary>
    private static void Options(LocalOnlyRequests network)
    {
        string path = Path.Combine(Root, "conf", "speech.ini");
        if (File.Exists(path)) File.Delete(path);
        var defaults = SpeechOptions.Load();
        Assert(defaults.Provider == SpeechProvider.System && string.IsNullOrEmpty(defaults.ApiKey), "missing speech.ini defaults to offline system speech without a key");
        Assert(defaults.Validate() == null && network.Rejected == 0 && !File.Exists(path), "loading missing settings neither connects nor writes configuration");

        var options = ValidOptions("https://speech.example.invalid/custom/audio/speech");
        options.Model = "custom-model-测试"; options.Voice = "自定义音色"; options.SystemVoice = "Test installed voice";
        string error;
        Assert(options.Save(out error) && error == null, "valid custom settings save");
        string saved = File.ReadAllText(path, Encoding.UTF8);
        Assert(!saved.Contains(options.ApiKey) && !saved.Contains(Convert.ToBase64String(Encoding.UTF8.GetBytes(options.ApiKey))), "saved settings contain neither plaintext nor merely base64-encoded key");
        var settings = new PracticeSettings("speech");
        string protectedKey = settings.GetString("protectedApiKey", string.Empty);
        Assert(protectedKey.Length > 0, "saved key has protected payload");
        byte[] clear = ProtectedData.Unprotect(Convert.FromBase64String(protectedKey), null, DataProtectionScope.CurrentUser);
        Assert(Encoding.UTF8.GetString(clear) == options.ApiKey, "saved key is current-user DPAPI ciphertext");
        Array.Clear(clear, 0, clear.Length);
        var loaded = SpeechOptions.Load();
        Assert(loaded.Provider == SpeechProvider.Ai && loaded.Endpoint == options.Endpoint && loaded.Model == options.Model
            && loaded.Voice == options.Voice && loaded.SystemVoice == options.SystemVoice && loaded.ApiKey == options.ApiKey,
            "all custom fields and secret restore independently of working directory");
        var copy = loaded.Copy(); copy.Voice = "different"; copy.ApiKey = string.Empty;
        Assert(loaded.Voice == options.Voice && loaded.ApiKey == options.ApiKey, "copy is independent from live options");

        foreach (string endpoint in new[] { "", "/relative", "https://", "ftp://example.invalid/speech", "http://example.invalid/speech",
            "https://user:password@example.invalid/speech", "https://example.invalid/speech#fragment" })
        {
            var invalid = options.Copy(); invalid.Endpoint = endpoint;
            Assert(invalid.Validate() != null, "invalid scheme, URI, userinfo or fragment rejected");
            Assert(!invalid.Save(out error) && error != null && File.ReadAllText(path, Encoding.UTF8) == saved, "invalid endpoint cannot overwrite saved configuration");
        }
        foreach (string key in new[] { "", "  ", null, "bad\rkey", "bad\nkey", "bad\r\nInjected: value", "bad\0key" })
        {
            var invalid = options.Copy(); invalid.ApiKey = key;
            Assert(invalid.Validate() != null && !invalid.Save(out error), "empty or header-injection key rejected before save");
        }
        var invalidField = options.Copy(); invalidField.Model = "bad\nmodel";
        Assert(invalidField.Validate() != null, "multiline model rejected");
        invalidField = options.Copy(); invalidField.Voice = "bad\rvoice";
        Assert(invalidField.Validate() != null, "multiline voice rejected");
        invalidField = options.Copy(); invalidField.SystemVoice = "bad\nvoice";
        Assert(invalidField.Validate() != null, "multiline system voice rejected");
        invalidField = options.Copy(); invalidField.Model = " ";
        Assert(invalidField.Validate() != null, "empty model rejected");
        invalidField = options.Copy(); invalidField.Voice = " ";
        Assert(invalidField.Validate() != null, "empty voice rejected");
        foreach (SpeechProvider provider in new[] { SpeechProvider.System, SpeechProvider.Ai, SpeechProvider.Volcengine })
        foreach (string field in new[] { "ApiKey", "Endpoint", "Model", "Voice", "SystemVoice" })
        {
            invalidField = options.Copy(); invalidField.Provider = provider;
            typeof(SpeechOptions).GetField(field).SetValue(invalidField, "bad\tvalue");
            Assert(invalidField.Validate() != null && !invalidField.Save(out error), "control characters rejected in every stored field even while offline");
        }

        foreach (string damaged in new[] { "not base64@@", Convert.ToBase64String(new byte[] { 1, 2, 3, 4 }), string.Empty })
        {
            settings.Set("protectedApiKey", damaged);
            Assert(settings.Save(), "corrupted-key fixture saved");
            loaded = SpeechOptions.Load();
            Assert(loaded.ApiKey == string.Empty && loaded.Provider == SpeechProvider.Ai && loaded.Model == options.Model && loaded.Voice == options.Voice,
                "corrupt or absent protected key does not crash or erase other fields");
            Assert(loaded.Validate() != null, "corrupt AI key requires correction instead of a network request");
        }
        settings.Set("provider", "999"); Assert(settings.Save(), "invalid-provider fixture saved");
        Assert(SpeechOptions.Load().Provider == SpeechProvider.System, "invalid provider falls back offline");
        Assert(network.Rejected == 0, "configuration validation and DPAPI loading make no network requests");
        File.Delete(path);
    }

    /// <summary>不显示窗口、不触发试听；检查真实控件、音色映射、各服务草稿和销毁路径。</summary>
    private static void SettingsDialog()
    {
        string path = Path.Combine(Root, "conf", "speech.ini");
        byte[] original = File.Exists(path) ? File.ReadAllBytes(path) : null;
        try
        {
            PracticeSpeech preview;
            using (var form = new SpeechSettingsForm(new SpeechOptions(), new[] { "Installed voice A", "Installed voice B" }))
            {
                var provider = Field<ComboBox>(form, "_providerBox");
                var voice = Field<ComboBox>(form, "_voiceBox");
                var system = Field<ComboBox>(form, "_systemBox");
                var endpoint = Field<TextBox>(form, "_endpointBox");
                var model = Field<TextBox>(form, "_modelBox");
                var key = Field<TextBox>(form, "_apiKeyBox");
                preview = Field<PracticeSpeech>(form, "_preview");
                Assert(provider.SelectedIndex == 0 && ReadDialog(form).Provider == SpeechProvider.System, "dialog defaults to offline provider");
                Assert(!voice.Enabled && !endpoint.Enabled && !model.Enabled && !key.Enabled && system.Enabled, "offline mode disables online fields and retains system voice selection");
                Assert(provider.DropDownStyle == ComboBoxStyle.DropDownList && key.UseSystemPasswordChar && !key.Multiline, "provider is a native choice and credential is masked single-line input");
                Assert(system.Items.Count == 3 && system.SelectedIndex == 0, "native system voice selector includes auto and installed voices");
                Assert(!string.IsNullOrEmpty(form.AccessibleName), "dialog has an accessible name");
                foreach (Control control in new Control[] { provider, voice, system, endpoint, model, key, Field<TextBox>(form, "_testBox") })
                    Assert(control.TabStop && !string.IsNullOrEmpty(control.AccessibleName), "settings inputs have keyboard focus and accessible names");
                var controls = new List<Control>(); CollectControls(form, controls);
                Button test = null, stop = null;
                foreach (Control control in controls)
                {
                    var button = control as Button;
                    if (button != null && button.AccessibleName == "试听当前设置，不保存") test = button;
                    if (button != null && button.AccessibleName == "停止试听") stop = button;
                }
                var save = form.AcceptButton as Button; var cancel = form.CancelButton as Button;
                Assert(test != null && stop != null && test.TabStop && stop.TabStop && test.Text.Contains("&T") && stop.Text.Contains("&S"), "preview and stop are accessible native keyboard buttons");
                Assert(save != null && save.TabStop && save.AccessibleName == "保存并应用语音设置" && save.Text.Contains("&A"), "native accessible save is default keyboard action");
                Assert(cancel != null && cancel.DialogResult == DialogResult.Cancel && cancel.TabStop, "native cancel supports Escape");

                provider.SelectedIndex = 1;
                Assert(ReadDialog(form).Provider == SpeechProvider.Volcengine && voice.Enabled && endpoint.Enabled && model.Enabled && key.Enabled, "official online provider enables its fields");
                Assert(voice.Items.Count == 2 && Convert.ToString(voice.Items[0]) == "熊二 2.0" && Convert.ToString(voice.Items[1]) == "咆哮小哥 2.0", "official presets display readable names");
                voice.SelectedIndex = 0; Assert(ReadDialog(form).Voice == SpeechOptions.BearVoice, "bear preset maps display name to actual voice ID");
                voice.SelectedIndex = 1; Assert(ReadDialog(form).Voice == SpeechOptions.RoaringVoice, "roaring preset maps display name to actual voice ID");
                Assert(endpoint.Text == SpeechOptions.DefaultEndpoint && model.Text == "seed-tts-2.0" && key.Text.Length == 0, "official endpoint/resource defaults have no credential");
                string officialKey = "speech-test-" + Guid.NewGuid().ToString("N"); Secrets.Add(officialKey);
                endpoint.Text = "https://official.example.invalid/speech"; model.Text = "official-resource"; key.Text = officialKey;
                var official = ReadDialog(form);

                provider.SelectedIndex = 2;
                Assert(ReadDialog(form).Provider == SpeechProvider.Ai && endpoint.Text.Length == 0 && model.Text.Length == 0 && key.Text.Length == 0, "switching to compatible service never transfers official endpoint/resource/key");
                Assert(voice.DropDownStyle == ComboBoxStyle.DropDown && voice.Items.Count == 3 && Convert.ToString(voice.Items[0]) == "紫薇"
                    && Convert.ToString(voice.Items[1]) == "咆哮哥" && Convert.ToString(voice.Items[2]) == "熊二", "compatible service keeps editable native presets");
                voice.SelectedIndex = 0; Assert(ReadDialog(form).Voice == "紫薇", "compatible preset preserves provider-facing voice value");
                voice.Text = " custom-compatible-id "; endpoint.Text = " https://compatible.example.invalid/speech "; model.Text = " compatible-model ";
                string compatibleKey = "speech-test-" + Guid.NewGuid().ToString("N"); Secrets.Add(compatibleKey); key.Text = compatibleKey;
                system.SelectedIndex = 2;
                var compatible = ReadDialog(form);
                Assert(compatible.Voice == "custom-compatible-id" && compatible.Model == "compatible-model" && compatible.Endpoint == "https://compatible.example.invalid/speech",
                    "custom voice IDs remain editable and fields are trimmed");
                Assert(compatible.SystemVoice == "Installed voice B", "fallback system voice is independently selected");
                provider.SelectedIndex = 0; Assert(ReadDialog(form).Provider == SpeechProvider.System && !key.Enabled, "return to offline mode disables online use");
                provider.SelectedIndex = 1;
                var restored = ReadDialog(form);
                Assert(restored.Endpoint == official.Endpoint && restored.Model == official.Model && restored.Voice == official.Voice && restored.ApiKey == officialKey, "official draft and key restore after compatible/offline switches");
                provider.SelectedIndex = 2; restored = ReadDialog(form);
                Assert(restored.Endpoint == compatible.Endpoint && restored.Model == compatible.Model && restored.Voice == compatible.Voice && restored.ApiKey == compatibleKey, "compatible draft and key restore without official credential transfer");
                Assert(!Field<bool>(preview, "_disposed") && !form.IsHandleCreated, "unshown dialog preview remains inactive without window handle");
            }
            Assert(Field<bool>(preview, "_disposed") && Field<bool>(Field<SpeechPlaybackQueue>(preview, "_queue"), "_disposed"), "disposing unshown dialog closes preview and rejects queued speech");
            foreach (SpeechProvider source in new[] { SpeechProvider.Ai, SpeechProvider.Volcengine })
            {
                var saved = ValidOptions(source == SpeechProvider.Ai ? "https://custom.example.invalid/speech" : SpeechOptions.DefaultEndpoint);
                saved.Provider = source;
                using (var form = new SpeechSettingsForm(saved, new string[0]))
                {
                    var provider = Field<ComboBox>(form, "_providerBox");
                    Assert(ReadDialog(form).Provider == source && ReadDialog(form).ApiKey == saved.ApiKey, "dialog restores initially selected provider credential");
                    provider.SelectedIndex = source == SpeechProvider.Ai ? 1 : 2;
                    Assert(ReadDialog(form).ApiKey.Length == 0, "saved credential never migrates into another provider");
                    provider.SelectedIndex = source == SpeechProvider.Ai ? 2 : 1;
                    Assert(ReadDialog(form).ApiKey == saved.ApiKey, "initial provider credential survives round-trip switching");
                }
            }
            Assert(original == null ? !File.Exists(path) : Equal(original, File.ReadAllBytes(path)), "editing or cancelling dialogs never persists draft settings");
        }
        finally
        {
            if (original != null) File.WriteAllBytes(path, original);
            else if (File.Exists(path)) File.Delete(path);
        }
    }

    /// <summary>Kokoro 首期仅晓晓；测试不安装模型、不启动真实工作进程、不播放音频。</summary>
    private static void Kokoro()
    {
        Assert((int)SpeechProvider.System == 0 && (int)SpeechProvider.Ai == 1 && (int)SpeechProvider.Volcengine == 2
            && (int)SpeechProvider.Kokoro == 3, "Kokoro appends provider without changing existing persisted enum values");
        Assert(KokoroVoices.All.Length == 1, "first offline Kokoro release exposes only the requested voice");
        var voice = KokoroVoices.Find("zf_xiaoxiao");
        Assert(voice != null && voice.Id == "zf_xiaoxiao" && voice.SpeakerId == 47 && !string.IsNullOrWhiteSpace(voice.Name), "Kokoro xiaoxiao registry maps readable name to ID and speaker 47");
        foreach (string unsupported in new[] { null, string.Empty, "unknown", "zf_xiaobei", "zf_xiaoni", "zf_xiaoyi", "zm_yunjian", "zm_yunxi", "zm_yunxia", "zm_yunyang" })
            Assert(KokoroVoices.Find(unsupported) == null, "unknown and deferred Kokoro voices are unavailable");

        string path = Path.Combine(Root, "conf", "speech.ini");
        byte[] original = File.Exists(path) ? File.ReadAllBytes(path) : null;
        try
        {
            var options = new SpeechOptions { Provider = SpeechProvider.Kokoro, Voice = "zf_xiaoxiao", ApiKey = string.Empty,
                Endpoint = string.Empty, Model = string.Empty, SystemVoice = "Local fallback voice" };
            Assert(options.Validate() == null, "Kokoro requires no endpoint, model or API key");
            string error;
            Assert(options.Save(out error) && error == null, "keyless Kokoro settings save without an installed model");
            string saved = File.ReadAllText(path, Encoding.UTF8);
            Assert(saved.Contains("provider=Kokoro") && saved.Contains("voice=zf_xiaoxiao") && new PracticeSettings("speech").GetString("protectedApiKey", "missing") == string.Empty,
                "Kokoro persists readable enum and voice with no protected credential");
            var loaded = SpeechOptions.Load();
            Assert(loaded.Provider == SpeechProvider.Kokoro && loaded.Voice == "zf_xiaoxiao" && loaded.SystemVoice == options.SystemVoice
                && loaded.Endpoint.Length == 0 && loaded.Model.Length == 0 && loaded.ApiKey.Length == 0, "Kokoro configuration restores local voice and system fallback without online credentials");
            foreach (string invalid in new[] { string.Empty, "unknown", "zf_xiaobei", "zf_xiaoxiao\r\n" })
            {
                var bad = options.Copy(); bad.Voice = invalid;
                Assert(bad.Validate() != null && !bad.Save(out error) && File.ReadAllText(path, Encoding.UTF8) == saved, "unsupported Kokoro voice cannot replace saved configuration");
            }
            using (var form = new SpeechSettingsForm(new SpeechOptions(), new[] { "Local fallback voice" }))
            {
                var provider = Field<ComboBox>(form, "_providerBox");
                var voices = Field<ComboBox>(form, "_voiceBox");
                var key = Field<TextBox>(form, "_apiKeyBox");
                var endpoint = Field<TextBox>(form, "_endpointBox");
                var model = Field<TextBox>(form, "_modelBox");
                Assert(provider.Items.Count == 4 && provider.SelectedIndex == 0, "Kokoro appends fourth UI provider while default remains offline system");
                Assert(!LocallyVisible(endpoint) && !LocallyVisible(model) && !LocallyVisible(key), "system provider hides online credential controls");
                provider.SelectedIndex = 3;
                var selected = ReadDialog(form);
                Assert(selected.Provider == SpeechProvider.Kokoro && selected.Voice == "zf_xiaoxiao" && selected.Validate() == null, "selecting Kokoro defaults directly to valid keyless xiaoxiao");
                Assert(voices.Enabled && voices.Items.Count == 1 && Convert.ToString(voices.Items[0]) == voice.Name, "offline selector exposes only readable xiaoxiao preset");
                voices.SelectedIndex = 0;
                Assert(ReadDialog(form).Voice == "zf_xiaoxiao", "offline preset resolves to worker voice ID");
                Assert(!endpoint.Enabled && !model.Enabled && !key.Enabled && !LocallyVisible(endpoint) && !LocallyVisible(model) && !LocallyVisible(key), "Kokoro hides and disables all online fields");
                Field<ComboBox>(form, "_systemBox").SelectedIndex = 1;
                Assert(ReadDialog(form).SystemVoice == "Local fallback voice", "Kokoro retains selectable system fallback voice");
                provider.SelectedIndex = 1;
                Assert(LocallyVisible(endpoint) && LocallyVisible(model) && LocallyVisible(key) && endpoint.Enabled && key.Enabled, "online provider restores online fields");
                string secret = "speech-test-" + Guid.NewGuid().ToString("N"); Secrets.Add(secret); key.Text = secret;
                provider.SelectedIndex = 3;
                Assert(ReadDialog(form).ApiKey.Length == 0 && ReadDialog(form).Voice == "zf_xiaoxiao", "online credential never transfers into Kokoro draft");
                provider.SelectedIndex = 1; Assert(ReadDialog(form).ApiKey == secret, "online draft credential survives Kokoro round trip");
            }
            using (var form = new SpeechSettingsForm(loaded, new[] { "Local fallback voice" }))
                Assert(Field<ComboBox>(form, "_providerBox").SelectedIndex == 3 && ReadDialog(form).Voice == "zf_xiaoxiao", "saved Kokoro opens selected with actual voice ID");
            Assert(File.ReadAllText(path, Encoding.UTF8) == saved, "offline UI draft editing never writes configuration");
        }
        finally
        {
            if (original != null) File.WriteAllBytes(path, original);
            else if (File.Exists(path)) File.Delete(path);
        }
        string missing = Path.Combine(Root, "obj", "kokoro-missing-" + Guid.NewGuid().ToString("N"));
        Assert(!Directory.Exists(missing), "Kokoro missing-installation fixture starts absent");
        Assert(!string.IsNullOrWhiteSpace(KokoroSpeechClient.InstallationError(missing)), "missing local Kokoro installation has readable error instead of crashing");
        var client = new KokoroSpeechClient(missing);
        try
        {
            using (var cancellation = new CancellationTokenSource())
            {
                cancellation.Cancel();
                Throws<OperationCanceledException>(delegate { client.Synthesize("你好", "zf_xiaoxiao", cancellation.Token); }, "pre-cancelled Kokoro synthesis aborts before installation check or worker startup");
            }
            Throws<ArgumentException>(delegate { client.Synthesize("你好", "unknown", CancellationToken.None); }, "worker path rejects unsupported voice");
            Throws<InvalidOperationException>(delegate { client.Synthesize("你好", "zf_xiaoxiao", CancellationToken.None); }, "missing local resources fail safely without download or playback");
            Assert(!Directory.Exists(missing), "failed or cancelled Kokoro synthesis creates no installation or worker artifacts");
        }
        finally { client.Dispose(); }
        client.Dispose();
        Throws<ObjectDisposedException>(delegate { client.Synthesize("你好", "zf_xiaoxiao", CancellationToken.None); }, "disposed local client rejects further synthesis");
    }

    // Control.Visible 包含未显示父窗口的状态；只检查控件自己的可见位，不必显示或试听窗口。
    private static bool LocallyVisible(Control control)
    { return (bool)typeof(Control).GetMethod("GetState", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(control, new object[] { 2 }); }

    private static T Field<T>(object target, string name)
    { return (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(target); }
    private static SpeechOptions ReadDialog(SpeechSettingsForm form)
    { return (SpeechOptions)typeof(SpeechSettingsForm).GetMethod("ReadOptions", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(form, null); }
    private static void CollectControls(Control parent, List<Control> result)
    { foreach (Control child in parent.Controls) { result.Add(child); CollectControls(child, result); } }

    /// <summary>分段逐字重组，不丢空白、标点或代理对；只验二进制签名，绝不播放声音。</summary>
    private static void TextAndAudio()
    {
        string emoji = char.ConvertFromUtf32(0x1F600);
        foreach (string text in new[] { string.Empty, "短句", new string('甲', 160), new string('甲', 39) + emoji + new string('乙', 80),
            Repeat(emoji, 57), "  第一段，保留空格。\r\n" + Repeat("第二段、第三段！", 20) + "\t尾部  ",
            new string('甲', 12) + "，" + new string('乙', 26) + emoji + "。" + new string('丙', 45) })
        {
            var parts = new List<string>(AiSpeechClient.SplitText(text));
            Assert(string.Concat(parts.ToArray()) == text, "split rejoins exactly, including whitespace and surrogate pairs");
            Assert(text.Length != 0 || parts.Count == 0, "empty input yields no segments");
            foreach (string part in parts)
            {
                Assert(part.Length > 0 && part.Length <= 40, "each speech segment is nonempty and at most 40 UTF-16 code units");
                Assert(!char.IsLowSurrogate(part[0]) && !char.IsHighSurrogate(part[part.Length - 1]), "segment boundaries never bisect surrogate pairs");
            }
        }
        Assert(AiSpeechClient.AudioExtension(Mp3()) == ".mp3", "ID3 MP3 binary accepted");
        Assert(AiSpeechClient.AudioExtension(new byte[] { 255, 251, 144, 0 }) == ".mp3", "MP3 frame sync accepted without ID3");
        Assert(AiSpeechClient.AudioExtension(Wave()) == ".wav", "PCM WAV binary accepted");
        foreach (byte[] bytes in new[] { null, new byte[0], Encoding.UTF8.GetBytes("{\"audio\":\"https://example.invalid/file.mp3\"}"),
            Encoding.UTF8.GetBytes("<html>error</html>"), new byte[] { 73, 68, 51 }, new byte[] { 255, 224, 0, 0 } })
            Throws<InvalidOperationException>(delegate { AiSpeechClient.AudioExtension(bytes); }, "JSON, links, HTML, empty and invalid audio rejected");
    }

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

    /// <summary>真实 HttpWebRequest/HttpListener 回环，独立 DTO 验证发送字段，不复用生产序列化类型。</summary>
    private static void ClientRequests()
    {
        foreach (byte[] binary in new[] { Mp3(), Wave() })
        using (var server = new LoopbackServer(delegate(HttpListenerContext context) { Respond(context, 200, "application/octet-stream", binary); }))
        {
            var options = ValidOptions(server.Endpoint);
            options.Model = "loopback-model"; options.Voice = "测试音色";
            string input = "测试 \"quoted\" \\ slash\r\n" + char.ConvertFromUtf32(0x1F600);
            byte[] result = AiSpeechClient.Synthesize(options, input, CancellationToken.None);
            Wait(server.Arrived, "loopback receives request");
            Assert(Equal(result, binary), "client returns MP3/WAV response bytes unchanged");
            Assert(server.Count == 1 && server.Method == "POST", "client sends one POST");
            Assert(server.Authorization == "Bearer " + options.ApiKey, "Authorization carries bearer credential");
            Assert(server.ContentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase), "request uses JSON content type");
            Assert(server.Accept.Contains("audio/mpeg") && server.Accept.Contains("audio/wav"), "request accepts MP3 and WAV");
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(server.Body)))
            {
                var payload = (CapturedRequest)new DataContractJsonSerializer(typeof(CapturedRequest)).ReadObject(stream);
                Assert(payload.Model == options.Model && payload.Input == input && payload.Voice == options.Voice, "actual JSON contains exact model, input and voice including escaped Unicode");
            }
            Assert(!server.Body.Contains(options.ApiKey), "credential never appears in JSON body");
            using (var cancellation = new CancellationTokenSource())
            {
                cancellation.Cancel();
                Throws<OperationCanceledException>(delegate { AiSpeechClient.Synthesize(options, input, cancellation.Token); }, "pre-cancelled synthesis rejected");
            }
            Assert(server.Count == 1, "pre-cancellation sends no request");
            options.ApiKey = "bad\r\nInjected: value";
            Throws<InvalidOperationException>(delegate { AiSpeechClient.Synthesize(options, input, CancellationToken.None); }, "invalid key rejected before request creation");
            Assert(server.Count == 1, "invalid key sends no request");
        }
    }

    private static void ClientErrors()
    {
        foreach (int status in new[] { 401, 429 })
        using (var server = new LoopbackServer(delegate(HttpListenerContext context) { Respond(context, status, "application/json", Encoding.UTF8.GetBytes("{\"error\":\"test only\"}")); }))
        {
            var options = ValidOptions(server.Endpoint);
            var error = Throws<InvalidOperationException>(delegate { AiSpeechClient.Synthesize(options, "test", CancellationToken.None); }, "HTTP authentication or rate-limit error is not audio");
            Assert(server.Count == 1 && !error.Message.Contains(options.ApiKey), "HTTP error is sanitized and not retried");
            Assert(status == 401 ? error.Message.Contains("API Key") : error.Message.Contains("额度"), "HTTP 401 and 429 produce actionable distinct errors");
        }
        using (var server = new LoopbackServer(delegate(HttpListenerContext context)
        {
            if (context.Request.Url.AbsolutePath == "/speech")
            {
                context.Response.RedirectLocation = new Uri(context.Request.Url, "/redirect-target").AbsoluteUri;
                Respond(context, 302, "text/plain", new byte[0]);
            }
            else Respond(context, 200, "audio/mpeg", Mp3());
        }))
        {
            var options = ValidOptions(server.Endpoint);
            var error = Throws<InvalidOperationException>(delegate { AiSpeechClient.Synthesize(options, "test", CancellationToken.None); }, "redirect response rejected");
            Assert(server.Count == 1 && error.Message.Contains("302"), "redirect never followed even to another loopback path");
        }
        using (var server = new LoopbackServer(delegate(HttpListenerContext context)
        { Respond(context, 200, "audio/mpeg", Encoding.UTF8.GetBytes("{\"url\":\"https://example.invalid/audio.mp3\"}")); }))
        {
            var options = ValidOptions(server.Endpoint);
            Throws<InvalidOperationException>(delegate { AiSpeechClient.Synthesize(options, "test", CancellationToken.None); }, "JSON rejected despite audio MIME type");
            Assert(server.Count == 1, "JSON audio link never requested");
        }
        using (var release = new ManualResetEvent(false))
        using (var server = new LoopbackServer(delegate(HttpListenerContext context)
        {
            context.Response.StatusCode = 200;
            context.Response.ContentType = "audio/mpeg";
            context.Response.ContentLength64 = (long)AiSpeechClient.MaximumAudioBytes + 1;
            context.Response.OutputStream.WriteByte(0);
            WaitWorker(release); context.Response.Abort();
        }))
        {
            try
            {
                var options = ValidOptions(server.Endpoint);
                var error = Throws<InvalidOperationException>(delegate { AiSpeechClient.Synthesize(options, "test", CancellationToken.None); }, "oversized declared response rejected before body allocation");
                Assert(error.Message.Contains("大"), "oversized response reports size limit rather than a transport failure");
            }
            finally { release.Set(); }
        }
    }

    /// <summary>官方 SSE 拼接多个音频块，要求明确的结束码；错误或截断不能当成成功。</summary>
    private static void OfficialClient()
    {
        byte[] binary = Mp3();
        string complete = ": heartbeat\r\n\r\n" + SseAudio(binary, 0, 3) + SseAudio(binary, 3, binary.Length - 3) + SseEnd;
        using (var server = new LoopbackServer(delegate(HttpListenerContext context)
        { Respond(context, 200, "text/event-stream; charset=utf-8", Encoding.UTF8.GetBytes(complete)); }))
        {
            var options = ValidOptions(server.Endpoint); options.Provider = SpeechProvider.Volcengine;
            options.Model = "seed-tts-2.0"; options.Voice = "official-test-speaker";
            string input = "官方 SSE 测试 \"quote\"\n" + char.ConvertFromUtf32(0x1F600);
            byte[] result = AiSpeechClient.Synthesize(options, input, CancellationToken.None);
            Wait(server.Arrived, "official SSE server captures request");
            Assert(Equal(result, binary), "official SSE joins independently base64-encoded audio chunks before validating audio");
            Assert(server.Count == 1 && server.Method == "POST", "official client sends one POST");
            Assert(server.ApiKey == options.ApiKey && string.IsNullOrEmpty(server.Authorization), "official authentication uses X-Api-Key, never bearer");
            Assert(server.ResourceId == options.Model, "official X-Api-Resource-Id uses selected model/resource");
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(server.Body)))
            {
                var payload = (CapturedOfficialRequest)new DataContractJsonSerializer(typeof(CapturedOfficialRequest)).ReadObject(stream);
                Assert(payload.Parameters.Text == input && payload.Parameters.Speaker == options.Voice && payload.Parameters.Audio.Format == "mp3",
                    "official JSON nests req_params.text, speaker and audio_params.format");
            }
            Assert(!server.Body.Contains(options.ApiKey), "official JSON never contains credential");
        }
        foreach (string invalid in new[] { SseAudio(binary, 0, binary.Length),
            "data: {\"code\":45000000,\"message\":\"synthetic service failure\"}\n\n",
            SseAudio(binary, 0, binary.Length) + "data: {\"code\":45000000,\"message\":\"synthetic partial failure\"}\n\n",
            "data: not-json\n\n" + SseEnd, "data: {}\n\n" + SseEnd,
            "data: {\"code\":0,\"data\":\"not-base64@@\"}\n\n" + SseEnd, SseEnd })
        using (var server = new LoopbackServer(delegate(HttpListenerContext context)
        { Respond(context, 200, "text/event-stream", Encoding.UTF8.GetBytes(invalid)); }))
        {
            var options = ValidOptions(server.Endpoint); options.Provider = SpeechProvider.Volcengine;
            var error = Throws<InvalidOperationException>(delegate { AiSpeechClient.Synthesize(options, "test", CancellationToken.None); },
                "official missing terminal or error code rejects partial audio");
            Assert(server.Count == 1 && !error.Message.Contains(options.ApiKey), "official failure is sanitized and not retried");
        }
    }

    private const string SseEnd = "event: message\r\ndata: {\"code\":20000000}\r\n\r\n";
    private static string SseAudio(byte[] bytes, int offset, int count)
    { return "event: message\r\ndata: {\"code\":0,\"data\":\"" + Convert.ToBase64String(bytes, offset, count) + "\"}\r\n\r\n"; }

    /// <summary>已发送响应头和部分音频后阻塞，取消必须中止实际响应读取，而非等待二十秒超时。</summary>
    private static void ClientCancellation(SpeechProvider provider)
    {
        using (var bodyStarted = new ManualResetEvent(false))
        using (var release = new ManualResetEvent(false))
        using (var completed = new ManualResetEvent(false))
        using (var cancellation = new CancellationTokenSource())
        using (var server = new LoopbackServer(delegate(HttpListenerContext context)
        {
            byte[] audio = Mp3();
            int prefixLength = 4;
            if (provider == SpeechProvider.Volcengine)
            {
                string prefix = SseAudio(audio, 0, audio.Length);
                audio = Encoding.UTF8.GetBytes(prefix + SseEnd); prefixLength = Encoding.UTF8.GetByteCount(prefix);
            }
            context.Response.StatusCode = 200; context.Response.ContentType = provider == SpeechProvider.Ai ? "audio/mpeg" : "text/event-stream";
            context.Response.ContentLength64 = audio.Length;
            context.Response.OutputStream.Write(audio, 0, prefixLength); context.Response.OutputStream.Flush();
            bodyStarted.Set(); WaitWorker(release);
            try { context.Response.OutputStream.Write(audio, prefixLength, audio.Length - prefixLength); context.Response.Close(); }
            catch (IOException) { } catch (HttpListenerException) { }
        }))
        {
            Exception failure = null;
            var options = ValidOptions(server.Endpoint); options.Provider = provider;
            var client = new Thread(delegate()
            {
                try { AiSpeechClient.Synthesize(options, "slow response", cancellation.Token); }
                catch (Exception ex) { failure = ex; }
                finally { completed.Set(); }
            });
            client.IsBackground = true; client.Start();
            try
            {
                Wait(bodyStarted, "slow server flushes partial response");
                var watch = Stopwatch.StartNew(); cancellation.Cancel();
                Wait(completed, "cancellation aborts stalled response read");
                Assert(failure is OperationCanceledException, "cancelled network read reports cancellation, not playback/network failure");
                Assert(watch.ElapsedMilliseconds < Timeout && server.Count == 1, "slow response aborted promptly without retry");
            }
            finally { cancellation.Cancel(); release.Set(); client.Join(Timeout); }
        }
    }

    private static SpeechOptions ValidOptions(string endpoint)
    {
        string secret = "speech-test-" + Guid.NewGuid().ToString("N"); Secrets.Add(secret);
        return new SpeechOptions { Provider = SpeechProvider.Ai, Endpoint = endpoint, Model = "test-model", Voice = "test-voice", ApiKey = secret };
    }

    private static byte[] Mp3() { return new byte[] { 73, 68, 51, 3, 0, 0, 0, 0, 0, 0, 255, 251, 144, 0, 0, 0 }; }

    private static byte[] Wave()
    {
        using (var memory = new MemoryStream())
        {
            using (var writer = new BinaryWriter(memory))
            {
                writer.Write(Encoding.ASCII.GetBytes("RIFF")); writer.Write(38); writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
                writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(8000); writer.Write(16000);
                writer.Write((short)2); writer.Write((short)16); writer.Write(Encoding.ASCII.GetBytes("data")); writer.Write(2); writer.Write((short)0);
                writer.Flush(); return memory.ToArray();
            }
        }
    }

    private static string Repeat(string text, int count) { var result = new StringBuilder(); for (int i = 0; i < count; i++) result.Append(text); return result.ToString(); }
    private static bool Equal(byte[] left, byte[] right) { if (left.Length != right.Length) return false; for (int i = 0; i < left.Length; i++) if (left[i] != right[i]) return false; return true; }
    private static void Wait(WaitHandle handle, string message) { Assert(handle.WaitOne(Timeout), message); }
    private static void WaitWorker(WaitHandle handle) { if (!handle.WaitOne(Timeout)) throw new TimeoutException("Speech test synchronization timed out."); }
    private static void Assert(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); _checks++; }
    private static T Throws<T>(Action action, string message) where T : Exception
    {
        try { action(); }
        catch (T error) { _checks++; return error; }
        throw new InvalidOperationException(message);
    }

    private static void Respond(HttpListenerContext context, int status, string contentType, byte[] bytes)
    {
        context.Response.StatusCode = status; context.Response.ContentType = contentType; context.Response.ContentLength64 = bytes.Length;
        context.Response.OutputStream.Write(bytes, 0, bytes.Length); context.Response.Close();
    }

    [DataContract]
    private sealed class CapturedRequest
    {
        [DataMember(Name = "model", IsRequired = true)] public string Model { get; set; }
        [DataMember(Name = "input", IsRequired = true)] public string Input { get; set; }
        [DataMember(Name = "voice", IsRequired = true)] public string Voice { get; set; }
    }

    [DataContract]
    private sealed class CapturedOfficialRequest
    {
        [DataMember(Name = "req_params", IsRequired = true)] public CapturedOfficialParameters Parameters { get; set; }
    }

    [DataContract]
    private sealed class CapturedOfficialParameters
    {
        [DataMember(Name = "text", IsRequired = true)] public string Text { get; set; }
        [DataMember(Name = "speaker", IsRequired = true)] public string Speaker { get; set; }
        [DataMember(Name = "audio_params", IsRequired = true)] public CapturedOfficialAudio Audio { get; set; }
    }

    [DataContract]
    private sealed class CapturedOfficialAudio
    {
        [DataMember(Name = "format", IsRequired = true)] public string Format { get; set; }
    }

    private sealed class LocalOnlyRequests : IWebRequestCreate
    {
        private int _rejected;
        public int Rejected { get { return Interlocked.CompareExchange(ref _rejected, 0, 0); } }
        public WebRequest Create(Uri uri)
        {
            if (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback) return WebRequest.CreateDefault(uri);
            Interlocked.Increment(ref _rejected);
            throw new InvalidOperationException("Speech tests prohibit external network requests.");
        }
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

    private sealed class LoopbackServer : IDisposable
    {
        private readonly HttpListener _listener = new HttpListener();
        private readonly Thread _thread;
        private readonly Action<HttpListenerContext> _respond;
        private volatile bool _stopping;
        private Exception _error;
        private int _count;
        public readonly ManualResetEvent Arrived = new ManualResetEvent(false);
        public readonly string Endpoint;
        public string Method, Authorization, ApiKey, ResourceId, ContentType, Accept, Body;
        public int Count { get { return Interlocked.CompareExchange(ref _count, 0, 0); } }
        public LoopbackServer(Action<HttpListenerContext> respond)
        {
            var port = new TcpListener(IPAddress.Loopback, 0);
            int number;
            try { port.Start(); number = ((IPEndPoint)port.LocalEndpoint).Port; }
            finally { port.Stop(); }
            string prefix = "http://127.0.0.1:" + number + "/";
            Endpoint = prefix + "speech"; _respond = respond;
            _listener.Prefixes.Add(prefix); _listener.IgnoreWriteExceptions = true; _listener.Start();
            _thread = new Thread(Run); _thread.IsBackground = true; _thread.Start();
        }
        private void Run()
        {
            try
            {
                while (!_stopping)
                {
                    var context = _listener.GetContext();
                    int count = Interlocked.Increment(ref _count);
                    using (var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8))
                    {
                        string body = reader.ReadToEnd();
                        if (count == 1)
                        {
                            Method = context.Request.HttpMethod; Authorization = context.Request.Headers["Authorization"];
                            ApiKey = context.Request.Headers["X-Api-Key"]; ResourceId = context.Request.Headers["X-Api-Resource-Id"];
                            ContentType = context.Request.ContentType; Accept = context.Request.Headers["Accept"]; Body = body;
                        }
                    }
                    Arrived.Set(); _respond(context);
                }
            }
            catch (HttpListenerException ex) { if (!_stopping) _error = ex; }
            catch (ObjectDisposedException ex) { if (!_stopping) _error = ex; }
            catch (Exception ex) { _error = ex; }
        }
        public void Dispose()
        {
            _stopping = true; _listener.Close();
            Assert(_thread.Join(Timeout), "loopback server stops");
            Arrived.Dispose();
            if (_error != null) throw new InvalidOperationException("Loopback speech fixture failed.", _error);
        }
    }
}
