using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Speech.Synthesis;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace PracticeControls
{
    internal enum SpeechProvider { System, Ai, Volcengine, Kokoro }

    /// <summary>整合包和三个练习共用；密钥只以当前 Windows 用户的 DPAPI 密文保存。</summary>
    internal sealed class SpeechOptions
    {
        public const string DefaultEndpoint = "https://openspeech.bytedance.com/api/v3/tts/unidirectional/sse";
        public const string BearVoice = "zh_male_xionger_uranus_bigtts";
        public const string RoaringVoice = "ICL_uranus_zh_male_paoxiaoxiaoge_tob";
        public SpeechProvider Provider = SpeechProvider.System;
        public string Voice = BearVoice;
        public string SystemVoice = string.Empty;
        public string Endpoint = DefaultEndpoint;
        public string Model = "seed-tts-2.0";
        public string ApiKey = string.Empty;

        public SpeechOptions Copy() { return (SpeechOptions)MemberwiseClone(); }

        public static SpeechOptions Load()
        {
            var settings = new PracticeSettings("speech");
            var options = new SpeechOptions
            {
                Provider = settings.GetEnum("provider", SpeechProvider.System),
                Voice = settings.GetString("voice", BearVoice),
                SystemVoice = settings.GetString("systemVoice", string.Empty),
                Endpoint = settings.GetString("endpoint", DefaultEndpoint),
                Model = settings.GetString("model", "seed-tts-2.0")
            };
            string encrypted = settings.GetString("protectedApiKey", string.Empty);
            if (encrypted.Length > 0)
            {
                try { options.ApiKey = Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(encrypted), null, DataProtectionScope.CurrentUser)); }
                catch (FormatException) { }
                catch (CryptographicException) { }
            }
            return options;
        }

        public string Validate()
        {
            if (!SingleLine(ApiKey) || !SingleLine(Model) || !SingleLine(Voice) || !SingleLine(SystemVoice) || !SingleLine(Endpoint))
                return "密钥、接口地址、模型和音色必须是单行内容。";
            if (Provider == SpeechProvider.System) return null;
            if (Provider == SpeechProvider.Kokoro)
                return KokoroVoices.Find(Voice) == null ? "请选择已支持的 Kokoro 离线音色 xiaoxiao。" : null;
            Uri endpoint;
            if (!Uri.TryCreate(Endpoint, UriKind.Absolute, out endpoint) ||
                (endpoint.Scheme != Uri.UriSchemeHttps && !(endpoint.Scheme == Uri.UriSchemeHttp && endpoint.IsLoopback)) ||
                endpoint.UserInfo.Length != 0 || endpoint.Fragment.Length != 0)
                return "请填写完整的 HTTPS 语音接口地址；本机服务也可使用 HTTP。";
            if (string.IsNullOrWhiteSpace(ApiKey)) return "请填写所选配音服务的 API Key。";

            if (string.IsNullOrWhiteSpace(Model) || string.IsNullOrWhiteSpace(Voice)) return "请填写模型和配音音色。";
            return null;
        }

        private static bool SingleLine(string value)
        {
            if (value == null) return false;
            foreach (char character in value) if (char.IsControl(character)) return false;
            return true;
        }

        public bool Save(out string error)
        {
            error = Validate();
            if (error != null) return false;
            string encrypted = string.Empty;
            try
            {
                if (ApiKey.Length > 0)
                    encrypted = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(ApiKey), null, DataProtectionScope.CurrentUser));
            }
            catch (CryptographicException) { error = "无法加密保存 API Key，设置尚未保存。"; return false; }
            var settings = new PracticeSettings("speech");
            settings.Set("provider", Provider);
            settings.Set("voice", Voice);
            settings.Set("systemVoice", SystemVoice);
            settings.Set("endpoint", Endpoint);
            settings.Set("model", Model);
            settings.Set("protectedApiKey", encrypted);
            if (settings.Save()) return true;
            error = settings.Error;
            return false;
        }
    }

    /// <summary>一条播放队列：反馈和下一题顺序播放，重听、换题和关闭会取消旧任务。</summary>
    internal sealed class SpeechPlaybackQueue : IDisposable
    {
        private readonly object _gate = new object();
        private readonly Queue<Action<CancellationToken>> _items = new Queue<Action<CancellationToken>>();
        private readonly Action<Exception> _onError;
        private readonly Action _onDispose;
        private CancellationTokenSource _current;
        private bool _running;
        private bool _disposed;

        public SpeechPlaybackQueue(Action<Exception> onError, Action onDispose) { _onError = onError; _onDispose = onDispose; }

        public void Enqueue(Action<CancellationToken> play, bool flush)
        {
            CancellationTokenSource cancel = null;
            lock (_gate)
            {
                if (_disposed) return;
                if (flush) { _items.Clear(); cancel = _current; }
                _items.Enqueue(play);
                if (!_running) { _running = true; ThreadPool.QueueUserWorkItem(Run); }
            }
            Cancel(cancel);
        }

        public void Stop()
        {
            CancellationTokenSource cancel;
            lock (_gate) { _items.Clear(); cancel = _current; }
            Cancel(cancel);
        }

        private static void Cancel(CancellationTokenSource source)
        {
            if (source == null) return;
            try { source.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        private void Run(object ignored)
        {
            while (true)
            {
                Action<CancellationToken> play;
                CancellationTokenSource cancellation;
                bool finish, disposeResources;
                lock (_gate)
                {
                    finish = _disposed || _items.Count == 0;
                    disposeResources = _disposed;
                    if (finish) { _running = false; play = null; cancellation = null; }
                    else { play = _items.Dequeue(); cancellation = _current = new CancellationTokenSource(); }
                }
                if (finish)
                {
                    if (disposeResources && _onDispose != null) _onDispose();
                    return;
                }
                try { play(cancellation.Token); }
                catch (OperationCanceledException) { }
                catch (Exception ex) { if (_onError != null) _onError(ex); }
                finally
                {
                    lock (_gate) { if (_current == cancellation) _current = null; }
                    cancellation.Dispose();
                }
            }
        }

        public void Dispose()
        {
            CancellationTokenSource cancel;
            bool disposeNow;
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true; _items.Clear(); cancel = _current; disposeNow = !_running;
            }
            Cancel(cancel);
            if (disposeNow && _onDispose != null) _onDispose();
        }
    }

    [DataContract]
    internal sealed class AiSpeechRequest
    {
        [DataMember(Name = "model")] public string Model;
        [DataMember(Name = "input")] public string Input;
        [DataMember(Name = "voice")] public string Voice;
    }

    [DataContract]
    internal sealed class VolcSpeechRequest
    {
        [DataMember(Name = "user")] public VolcSpeechUser User = new VolcSpeechUser();
        [DataMember(Name = "req_params")] public VolcSpeechParameters Parameters;
    }
    [DataContract]
    internal sealed class VolcSpeechUser
    {
        [DataMember(Name = "uid")] public string Id = "practice-toolkit";
    }
    [DataContract]
    internal sealed class VolcSpeechParameters
    {
        [DataMember(Name = "text")] public string Text;
        [DataMember(Name = "speaker")] public string Speaker;
        [DataMember(Name = "audio_params")] public VolcAudioParameters Audio = new VolcAudioParameters();
    }
    [DataContract]
    internal sealed class VolcAudioParameters
    {
        [DataMember(Name = "format")] public string Format = "mp3";
        [DataMember(Name = "sample_rate")] public int SampleRate = 24000;
    }
    [DataContract]
    internal sealed class VolcSpeechResponse
    {
        [DataMember(Name = "code")] public int? Code { get; set; }
        [DataMember(Name = "data")] public string Data { get; set; }
    }

    /// <summary>官方火山引擎 SSE 和兼容 audio/speech 的二进制接口；不跟随重定向。</summary>
    internal static class AiSpeechClient
    {
        public const int MaximumAudioBytes = 8 * 1024 * 1024;

        public static byte[] Synthesize(SpeechOptions options, string text, CancellationToken cancellation)
        {
            string error = options.Validate();
            if (error != null) throw new InvalidOperationException(error);
            cancellation.ThrowIfCancellationRequested();
            ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
            var request = (HttpWebRequest)WebRequest.Create(options.Endpoint);
            request.Method = "POST";
            request.ContentType = "application/json; charset=utf-8";
            request.Accept = options.Provider == SpeechProvider.Volcengine ? "text/event-stream" : "audio/mpeg, audio/wav, application/octet-stream";
            if (options.Provider == SpeechProvider.Volcengine)
            {
                request.Headers["X-Api-Key"] = options.ApiKey;
                request.Headers["X-Api-Resource-Id"] = options.Model;
                request.Headers["X-Api-Request-Id"] = Guid.NewGuid().ToString();
            }
            else request.Headers[HttpRequestHeader.Authorization] = "Bearer " + options.ApiKey;
            request.AllowAutoRedirect = false;
            request.Timeout = 20000;
            request.ReadWriteTimeout = 20000;
            byte[] payload;
            using (var memory = new MemoryStream())
            {
                if (options.Provider == SpeechProvider.Volcengine)
                    new DataContractJsonSerializer(typeof(VolcSpeechRequest)).WriteObject(memory, new VolcSpeechRequest
                    {
                        Parameters = new VolcSpeechParameters { Text = text, Speaker = options.Voice }
                    });
                else new DataContractJsonSerializer(typeof(AiSpeechRequest)).WriteObject(memory,
                    new AiSpeechRequest { Model = options.Model, Input = text, Voice = options.Voice });
                payload = memory.ToArray();
            }
            request.ContentLength = payload.Length;
            using (cancellation.Register(request.Abort))
            {
                try
                {
                    using (var output = request.GetRequestStream()) output.Write(payload, 0, payload.Length);
                    using (var response = (HttpWebResponse)request.GetResponse())
                    {
                        if ((int)response.StatusCode != 200) throw new InvalidOperationException("配音服务返回 HTTP " + (int)response.StatusCode + "。请检查接口地址。");
                        if (options.Provider == SpeechProvider.Volcengine) return ReadVolcAudio(response.GetResponseStream(), cancellation);
                        if (response.ContentLength > MaximumAudioBytes) throw new InvalidOperationException("配音音频过大，请缩短朗读文本。");
                        using (var input = response.GetResponseStream())
                        using (var audio = new MemoryStream())
                        {
                            var buffer = new byte[8192];
                            int count;
                            while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                cancellation.ThrowIfCancellationRequested();
                                if (audio.Length + count > MaximumAudioBytes) throw new InvalidOperationException("配音音频超过大小限制。");
                                audio.Write(buffer, 0, count);
                            }
                            byte[] bytes = audio.ToArray();
                            AudioExtension(bytes);
                            return bytes;
                        }
                    }
                }
                catch (WebException ex)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var response = ex.Response as HttpWebResponse;
                    if (response != null)
                    {
                        int status = (int)response.StatusCode;
                        response.Close();
                        if (status == 401 || status == 403) throw new InvalidOperationException("配音服务拒绝访问，请检查该服务的 API Key 和音色权限。");
                        if (status == 429) throw new InvalidOperationException("配音服务额度不足或请求过于频繁，请稍后重试。");
                        throw new InvalidOperationException("配音服务返回 HTTP " + status + "，请检查模型、音色和服务状态。");
                    }
                    throw new InvalidOperationException(ex.Status == WebExceptionStatus.Timeout ? "连接配音服务超时。" : "无法连接配音服务，请检查网络和接口地址。");
                }
            }
        }

        private static byte[] ReadVolcAudio(Stream stream, CancellationToken cancellation)
        {
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            using (var audio = new MemoryStream())
            {
                bool finished = false;
                int totalCharacters = 0;
                var line = new StringBuilder();
                while (true)
                {
                    cancellation.ThrowIfCancellationRequested();
                    int character = reader.Read();
                    if (character >= 0 && ++totalCharacters > MaximumAudioBytes * 2)
                        throw new InvalidOperationException("配音响应超过大小限制。");
                    if (character >= 0 && character != '\n') { line.Append((char)character); continue; }
                    string value = line.ToString().TrimEnd('\r');
                    line.Length = 0;
                    if (value.StartsWith("data:", StringComparison.Ordinal))
                    {
                        VolcSpeechResponse message;
                        try
                        {
                            using (var json = new MemoryStream(Encoding.UTF8.GetBytes(value.Substring(5).Trim())))
                                message = (VolcSpeechResponse)new DataContractJsonSerializer(typeof(VolcSpeechResponse)).ReadObject(json);
                        }
                        catch (SerializationException) { throw new InvalidOperationException("火山引擎返回了无法识别的配音响应。"); }
                        if (message == null || !message.Code.HasValue) throw new InvalidOperationException("火山引擎响应缺少状态码。");
                        if (message.Code.Value != 0 && message.Code.Value != 20000000)
                            throw new InvalidOperationException("火山引擎配音错误 " + message.Code.Value + "，请检查额度、资源 ID 和音色权限。");
                        if (!string.IsNullOrEmpty(message.Data))
                        {
                            byte[] chunk;
                            try { chunk = Convert.FromBase64String(message.Data); }
                            catch (FormatException) { throw new InvalidOperationException("火山引擎音频编码无效。"); }
                            if (audio.Length + chunk.Length > MaximumAudioBytes) throw new InvalidOperationException("配音音频超过大小限制。");
                            audio.Write(chunk, 0, chunk.Length);
                        }
                        if (message.Code.Value == 20000000) { finished = true; break; }
                    }
                    if (character < 0) break;
                }
                if (!finished) throw new InvalidOperationException("配音连接提前结束，未收到完整音频。");
                byte[] bytes = audio.ToArray();
                AudioExtension(bytes);
                return bytes;
            }
        }

        public static string AudioExtension(byte[] bytes)
        {
            if (bytes != null && bytes.Length >= 12 && Encoding.ASCII.GetString(bytes, 0, 4) == "RIFF" && Encoding.ASCII.GetString(bytes, 8, 4) == "WAVE") return ".wav";
            if (bytes != null && bytes.Length >= 4 && ((bytes[0] == 'I' && bytes[1] == 'D' && bytes[2] == '3') ||
                (bytes[0] == 255 && (bytes[1] & 224) == 224 && (bytes[1] & 6) != 0))) return ".mp3";
            throw new InvalidOperationException("配音接口未返回 MP3 或 WAV 音频，请检查接口是否兼容。 ");
        }

        /// <summary>长情景题按标点分为短段，控制请求大小，取消时不必等待整题生成。</summary>
        public static IEnumerable<string> SplitText(string text)
        {
            int start = 0;
            while (start < text.Length)
            {
                int end = Math.Min(start + 40, text.Length);
                if (end < text.Length)
                {
                    int split = end;
                    for (int i = end - 1; i >= start + 12; i--)
                        if ("。！？；，、.!?;,\n".IndexOf(text[i]) >= 0) { split = i + 1; break; }
                    end = split;
                    if (char.IsHighSurrogate(text[end - 1])) end--;
                }
                yield return text.Substring(start, end - start);
                start = end;
            }
        }
    }

    /// <summary>使用 Windows 自带 MCI 播放云端音频；取消或退出时关闭设备并删除临时文件。</summary>
    internal static class SpeechAudioPlayer
    {
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
        private static extern int mciSendString(string command, StringBuilder result, int resultLength, IntPtr window);

        public static void Play(byte[] bytes, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            string extension = AiSpeechClient.AudioExtension(bytes);
            string path = Path.Combine(Path.GetTempPath(), "practice-speech-" + Guid.NewGuid().ToString("N") + extension);
            string alias = "practice" + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllBytes(path, bytes);
                Send("open \"" + path + "\" type " + (extension == ".wav" ? "waveaudio" : "mpegvideo") + " alias " + alias);
                cancellation.ThrowIfCancellationRequested();
                Send("play " + alias);
                var watch = System.Diagnostics.Stopwatch.StartNew();
                while (true)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var mode = new StringBuilder(64);
                    if (mciSendString("status " + alias + " mode", mode, mode.Capacity, IntPtr.Zero) != 0)
                        throw new InvalidOperationException("无法读取音频播放状态。");
                    if (mode.ToString().Trim().Equals("stopped", StringComparison.OrdinalIgnoreCase)) break;
                    if (watch.Elapsed.TotalMinutes > 2) throw new InvalidOperationException("音频播放超时。");
                    cancellation.WaitHandle.WaitOne(25);
                }
            }
            finally
            {
                mciSendString("close " + alias, null, 0, IntPtr.Zero);
                try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        private static void Send(string command)
        {
            if (mciSendString(command, null, 0, IntPtr.Zero) != 0) throw new InvalidOperationException("无法播放配音音频，请检查音频设备和系统媒体组件。");
        }
    }

    /// <summary>共用的系统语音和 AI 配音入口；网络与播放均不阻塞界面线程。</summary>
    internal sealed class PracticeSpeech : IDisposable
    {
        private readonly Control _owner;
        private readonly Action<string> _status;
        private readonly SpeechPlaybackQueue _queue;
        private readonly KokoroSpeechClient _kokoro;
        private volatile SpeechSynthesizer _system;
        private readonly Dictionary<string, bool> _voices = new Dictionary<string, bool>(StringComparer.Ordinal);
        private string _defaultVoice = string.Empty;
        private volatile bool _disposed;
        public SpeechOptions Options { get; private set; }
        public string[] SystemVoices { get { var names = new List<string>(_voices.Keys); return names.ToArray(); } }
        public bool Available { get { return _system != null || Options.Provider != SpeechProvider.System; } }
        public bool HasChineseVoice
        {
            get
            {
                if (Options.Provider != SpeechProvider.System) return true;
                bool chinese;
                string voice = _voices.ContainsKey(Options.SystemVoice) ? Options.SystemVoice : _defaultVoice;
                return _voices.TryGetValue(voice, out chinese) && chinese;
            }
        }

        public PracticeSpeech(Control owner, Action<string> status)
        {
            _owner = owner; _status = status; Options = SpeechOptions.Load();
            _kokoro = new KokoroSpeechClient(AppDomain.CurrentDomain.BaseDirectory);
            try
            {
                _system = new SpeechSynthesizer();
                _system.SetOutputToDefaultAudioDevice();
                _system.Rate = 0; _system.Volume = 100;
                bool chineseDefault = false;
                foreach (var installed in _system.GetInstalledVoices())
                {
                    if (installed == null || !installed.Enabled || installed.VoiceInfo == null) continue;
                    var info = installed.VoiceInfo;
                    bool chinese = info.Culture != null && info.Culture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
                    _voices[info.Name] = chinese;
                    if (_defaultVoice.Length == 0 || (!chineseDefault && chinese)) { _defaultVoice = info.Name; chineseDefault = chinese; }
                }
                if (_voices.Count == 0) { _system.Dispose(); _system = null; }
            }
            catch { if (_system != null) { try { _system.Dispose(); } catch { } _system = null; } }
            _queue = new SpeechPlaybackQueue(delegate { Report("语音播放失败，请检查音频设备和语音设置。"); },
                delegate { _kokoro.Dispose(); if (_system != null) { try { _system.Dispose(); } catch { } } });
        }

        public void Reload() { Apply(SpeechOptions.Load()); }
        public void Apply(SpeechOptions options) { _queue.Stop(); Options = options.Copy(); }
        public void Stop() { _queue.Stop(); }

        public void Say(string text, bool flush)
        {
            if (_disposed || string.IsNullOrEmpty(text)) return;
            SpeechOptions options = Options.Copy();
            _queue.Enqueue(delegate(CancellationToken cancellation) { Play(options, text, cancellation); }, flush);
        }

        private void Play(SpeechOptions options, string text, CancellationToken cancellation)
        {
            if (options.Provider != SpeechProvider.System)
            {
                int playedCharacters = 0;
                try
                {
                    foreach (string part in AiSpeechClient.SplitText(text))
                    {
                        cancellation.ThrowIfCancellationRequested();
                        byte[] bytes = options.Provider == SpeechProvider.Kokoro
                            ? _kokoro.Synthesize(part, options.Voice, cancellation)
                            : AiSpeechClient.Synthesize(options, part, cancellation);
                        SpeechAudioPlayer.Play(bytes, cancellation);
                        playedCharacters += part.Length;
                    }
                    return;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    cancellation.ThrowIfCancellationRequested();
                    string reason = ex is InvalidOperationException ? ex.Message : "生成或播放音频失败。";
                    Report((options.Provider == SpeechProvider.Kokoro ? "Kokoro 离线语音失败：" : "AI 配音失败：") + reason + (_system != null ? "本次改用系统语音。" : "未检测到可用系统语音，仍可继续练习。"));
                    // 已经播完的段落不再重读；失败的当前段和后文由系统接续。
                    text = text.Substring(playedCharacters);
                }
            }
            PlaySystem(options, text, cancellation);
        }

        private void PlaySystem(SpeechOptions options, string text, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            var synth = _system;
            if (synth == null) return;
            string voice = _voices.ContainsKey(options.SystemVoice) ? options.SystemVoice : _defaultVoice;
            synth.SelectVoice(voice);
            using (var completed = new ManualResetEvent(false))
            {
                Exception failure = null;
                var prompt = new Prompt(text);
                bool reset = false;
                EventHandler<SpeakCompletedEventArgs> handler = delegate(object sender, SpeakCompletedEventArgs e)
                {
                    if (!object.ReferenceEquals(e.Prompt, prompt)) return;
                    failure = e.Error;
                    try { completed.Set(); } catch (ObjectDisposedException) { }
                };
                synth.SpeakCompleted += handler;
                try
                {
                    cancellation.ThrowIfCancellationRequested();
                    synth.SpeakAsync(prompt);
                    if (WaitHandle.WaitAny(new WaitHandle[] { completed, cancellation.WaitHandle }) == 1)
                    {
                        synth.SpeakAsyncCancelAll();
                        reset = !completed.WaitOne(2000);
                    }
                    cancellation.ThrowIfCancellationRequested();
                    if (failure != null) throw new InvalidOperationException("系统语音播放失败。");
                }
                finally
                {
                    synth.SpeakCompleted -= handler;
                    if (reset) ResetSystem(synth);
                }
            }
        }

        private void ResetSystem(SpeechSynthesizer previous)
        {
            // 取消超时的实例先退役，队列继续之前重新创建，避免旧朗读占用新任务。
            try { previous.Dispose(); } catch { }
            if (_disposed) { _system = null; return; }
            SpeechSynthesizer replacement = null;
            try
            {
                replacement = new SpeechSynthesizer();
                replacement.SetOutputToDefaultAudioDevice();
                replacement.Rate = 0; replacement.Volume = 100;
                _system = replacement;
            }
            catch
            {
                if (replacement != null) { try { replacement.Dispose(); } catch { } }
                _system = null;
                Report("系统语音未能恢复，请检查音频设备后重新启动程序，仍可继续键盘练习。");
            }
        }

        private void Report(string message)
        {
            if (_disposed || _status == null || _owner == null || !_owner.IsHandleCreated || _owner.IsDisposed) return;
            try { _owner.BeginInvoke(new Action(delegate { if (!_disposed && !_owner.IsDisposed) _status(message); })); }
            catch (InvalidOperationException) { }
        }

        public void Dispose() { if (_disposed) return; _disposed = true; _queue.Dispose(); }
    }
}
