using System;
using System.Collections.Generic;
using System.Globalization;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace PracticeControls
{
    /// <summary>只保存本机 Windows 音色；旧版配音设置不再读取，并在迁移时移除。</summary>
    internal sealed class SpeechOptions
    {
        public string SystemVoice = string.Empty;
        public SpeechOptions Copy() { return (SpeechOptions)MemberwiseClone(); }

        public static SpeechOptions Load()
        {
            var settings = new PracticeSettings("speech");
            var options = new SpeechOptions { SystemVoice = settings.GetString("systemVoice", string.Empty) };
            if (options.Validate() != null) options.SystemVoice = string.Empty;
            if (RemoveObsolete(settings)) settings.Save();
            return options;
        }

        private static bool RemoveObsolete(PracticeSettings settings)
        {
            bool changed = false;
            foreach (string key in new[] { "provider", "voice", "endpoint", "model", "protectedApiKey", "apiKey" })
                changed = settings.Remove(key) || changed;
            return changed;
        }

        public string Validate()
        {
            if (SystemVoice == null) return "请选择 Windows 离线音色。";
            foreach (char character in SystemVoice)
                if (char.IsControl(character)) return "系统音色必须是单行内容。";
            return null;
        }

        public bool Save(out string error)
        {
            error = Validate();
            if (error != null) return false;
            var settings = new PracticeSettings("speech");
            RemoveObsolete(settings);
            settings.Set("systemVoice", SystemVoice);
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

    /// <summary>音色 ID 用于精确选择；中文显示名与旧版短名称分别处理。</summary>
    internal sealed class SystemVoiceChoice
    {
        public readonly string Id, Name, Language, Gender;
        public readonly bool IsWindowsRuntime;
        public SystemVoiceChoice(string id, string name, string language, string gender)
            : this(id, name, language, gender, false) { }
        public SystemVoiceChoice(string id, string name, string language, string gender, bool isWindowsRuntime)
        { Id = id; Name = name; Language = language; Gender = gender; IsWindowsRuntime = isWindowsRuntime; }
        public bool IsChinese { get { return (Language ?? "").StartsWith("zh", StringComparison.OrdinalIgnoreCase); } }
        public bool Matches(string saved)
        {
            if (string.IsNullOrEmpty(saved)) return false;
            if (string.Equals(Id, saved, StringComparison.OrdinalIgnoreCase) || string.Equals(Name, saved, StringComparison.OrdinalIgnoreCase)) return true;
            int separator = (Name ?? "").IndexOf(" - ", StringComparison.Ordinal);
            return separator > 0 && string.Equals(Name.Substring(0, separator), saved, StringComparison.OrdinalIgnoreCase);
        }
        public string DisplayName
        {
            get
            {
                string name = Name ?? string.Empty;
                if (name.IndexOf("Huihui", StringComparison.OrdinalIgnoreCase) >= 0) name = "微软慧慧";
                else if (name.IndexOf("Kangkang", StringComparison.OrdinalIgnoreCase) >= 0) name = "微软康康";
                else if (name.IndexOf("Yaoyao", StringComparison.OrdinalIgnoreCase) >= 0) name = "微软瑶瑶";
                else if (name.IndexOf("Zira", StringComparison.OrdinalIgnoreCase) >= 0) name = "微软 Zira";
                if ((Name ?? "").IndexOf("Desktop", StringComparison.OrdinalIgnoreCase) >= 0) name += "（桌面版）";
                string language = Language ?? string.Empty;
                if (language.Equals("zh-CN", StringComparison.OrdinalIgnoreCase)) language = "普通话";
                else if (language.Equals("en-US", StringComparison.OrdinalIgnoreCase)) language = "美式英语";
                string gender = Gender ?? string.Empty;
                if (gender.Equals("Female", StringComparison.OrdinalIgnoreCase)) gender = "女声";
                else if (gender.Equals("Male", StringComparison.OrdinalIgnoreCase)) gender = "男声";
                else if (gender.Equals("Neutral", StringComparison.OrdinalIgnoreCase)) gender = "中性";
                return name + (language.Length > 0 ? "，" + language : "") + (gender.Length > 0 ? "，" + gender : "");
            }
        }
        public override string ToString() { return DisplayName; }
    }

    /// <summary>桌面音色使用 Windows SAPI，系统音色使用其原生接口；不修改系统注册信息。</summary>
    internal static class WindowsSpeechEngine
    {
        internal static void Release(object instance)
        {
            if (instance != null && Marshal.IsComObject(instance)) Marshal.FinalReleaseComObject(instance);
        }

        public static SystemVoiceChoice[] GetVoices()
        {
            var result = new List<SystemVoiceChoice>();
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string categoryId in new[] {
                @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Speech\Voices", @"HKEY_CURRENT_USER\SOFTWARE\Microsoft\Speech\Voices" })
            {
                object categoryObject = null, tokensObject = null;
                try
                {
                    Type type = Type.GetTypeFromProgID("SAPI.SpObjectTokenCategory");
                    if (type == null) continue;
                    categoryObject = Activator.CreateInstance(type);
                    dynamic category = categoryObject;
                    category.SetId(categoryId, false);
                    tokensObject = category.EnumerateTokens("", "");
                    dynamic tokens = tokensObject;
                    int count = tokens.Count;
                    for (int i = 0; i < count; i++)
                    {
                        object tokenObject = null;
                        try
                        {
                            tokenObject = tokens.Item(i);
                            dynamic token = tokenObject;
                            string id = token.Id;
                            if (!ids.Add(id)) continue;
                            string name = Attribute(tokenObject, "Name");
                            if (name.Length == 0) name = token.GetDescription(0);
                            int languageCode;
                            string language = Attribute(tokenObject, "Language").Split(';')[0];
                            if (int.TryParse(language, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out languageCode))
                                try { language = CultureInfo.GetCultureInfo(languageCode).Name; } catch (CultureNotFoundException) { }
                            result.Add(new SystemVoiceChoice(id, name, language, Attribute(tokenObject, "Gender")));
                        }
                        catch (COMException) { }
                        finally { Release(tokenObject); }
                    }
                }
                catch (COMException) { }
                catch (System.Security.SecurityException) { }
                finally { Release(tokensObject); Release(categoryObject); }
            }
            // OneCore 注册信息可能把不同名称映射到同一桌面音色；必须通过原生接口读取和合成。
            foreach (var voice in WindowsRuntimeSpeech.GetVoices())
                if (ids.Add(voice.Id)) result.Add(voice);
            result.Sort(delegate(SystemVoiceChoice a, SystemVoiceChoice b)
            {
                int language = b.IsChinese.CompareTo(a.IsChinese);
                if (language != 0) return language;
                int name = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                return name != 0 ? name : string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase);
            });
            return result.ToArray();
        }

        private static string Attribute(object token, string name)
        {
            try { return Convert.ToString(((dynamic)token).GetAttribute(name), CultureInfo.InvariantCulture); }
            catch (COMException) { return string.Empty; }
        }

        public static SystemVoiceChoice ChooseVoice(SystemVoiceChoice[] voices, string saved)
        {
            if (voices == null || voices.Length == 0) return null;
            foreach (var voice in voices) if (voice.Matches(saved)) return voice;
            foreach (var voice in voices) if (voice.IsChinese) return voice;
            return voices[0];
        }

        internal static object CreateVoice(SystemVoiceChoice selected)
        {
            object voiceObject = null, tokenObject = null;
            try
            {
                voiceObject = Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpVoice", true));
                tokenObject = Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpObjectToken", true));
                dynamic token = tokenObject;
                token.SetId(selected.Id, "", false);
                dynamic voice = voiceObject;
                voice.Voice = token;
                voice.Rate = 0;
                voice.Volume = 100;
                return voiceObject;
            }
            catch { Release(voiceObject); throw; }
            finally { Release(tokenObject); }
        }

        public static void Speak(SystemVoiceChoice selected, string text, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (selected == null) return;
            if (selected.IsWindowsRuntime)
            {
                WindowsWavePlayer.Play(WindowsRuntimeSpeech.Synthesize(text, selected.Id, cancellation), cancellation);
                return;
            }
            object voiceObject = null;
            bool completed = false;
            try
            {
                voiceObject = CreateVoice(selected);
                dynamic voice = voiceObject;
                cancellation.ThrowIfCancellationRequested();
                voice.Speak(text, 17); // 异步、按纯文本解释，数学符号不作为 XML。
                while (!(bool)voice.WaitUntilDone(50)) cancellation.ThrowIfCancellationRequested();
                completed = true;
                cancellation.ThrowIfCancellationRequested();
            }
            finally
            {
                if (voiceObject != null)
                {
                    if (!completed) try { ((dynamic)voiceObject).Speak("", 3); ((dynamic)voiceObject).WaitUntilDone(2000); } catch (COMException) { }
                    Release(voiceObject);
                }
            }
        }
    }

    /// <summary>播放 Windows 原生接口生成的 WAV；每次播放独立命名，停止后关闭并清理。</summary>
    internal static class WindowsWavePlayer
    {
        [DllImport("winmm.dll", EntryPoint = "mciSendStringW", CharSet = CharSet.Unicode)]
        private static extern int Send(string command, StringBuilder result, int length, IntPtr callback);

        private static void Check(string command)
        {
            if (Send(command, null, 0, IntPtr.Zero) != 0) throw new InvalidOperationException("Windows 语音音频无法播放。");
        }

        public static void Play(byte[] audio, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (audio == null || audio.Length < 44 || audio.Length > 8 * 1024 * 1024 ||
                Encoding.ASCII.GetString(audio, 0, 4) != "RIFF" || Encoding.ASCII.GetString(audio, 8, 4) != "WAVE")
                throw new InvalidOperationException("Windows 未生成有效的语音音频。");
            string name = "PracticeSpeech-" + Guid.NewGuid().ToString("N");
            string path = Path.Combine(Path.GetTempPath(), name + ".wav");
            bool created = false, opened = false;
            try
            {
                using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    file.Write(audio, 0, audio.Length);
                }
                cancellation.ThrowIfCancellationRequested();
                Check("open \"" + path + "\" type waveaudio alias " + name);
                opened = true;
                Check("set " + name + " time format milliseconds");
                var length = new StringBuilder(32);
                if (Send("status " + name + " length", length, length.Capacity, IntPtr.Zero) != 0)
                    throw new InvalidOperationException("无法读取 Windows 语音时长。");
                long duration;
                if (!long.TryParse(length.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out duration) || duration < 0)
                    throw new InvalidOperationException("Windows 语音时长无效。");
                cancellation.ThrowIfCancellationRequested();
                Check("play " + name);
                var timer = Stopwatch.StartNew();
                while (true)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var mode = new StringBuilder(32);
                    if (Send("status " + name + " mode", mode, mode.Capacity, IntPtr.Zero) != 0)
                        throw new InvalidOperationException("无法读取 Windows 语音播放状态。");
                    if (mode.ToString() == "stopped") break;
                    if (timer.ElapsedMilliseconds > Math.Max(5000L, duration + 5000L))
                        throw new InvalidOperationException("Windows 语音播放超时。");
                    if (cancellation.WaitHandle.WaitOne(25)) cancellation.ThrowIfCancellationRequested();
                }
            }
            finally
            {
                if (opened)
                {
                    Send("stop " + name, null, 0, IntPtr.Zero);
                    Send("close " + name, null, 0, IntPtr.Zero);
                }
                if (created) try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
    }

    /// <summary>整合包及练习共用 Windows 离线音色和可取消的顺序播放队列。</summary>
    internal sealed class PracticeSpeech : IDisposable
    {
        private readonly Control _owner;
        private readonly Action<string> _status;
        private readonly SpeechPlaybackQueue _queue;
        private readonly SystemVoiceChoice[] _voices;
        private volatile bool _disposed;
        public SpeechOptions Options { get; private set; }
        public SystemVoiceChoice[] SystemVoices { get { return (SystemVoiceChoice[])_voices.Clone(); } }
        public bool Available { get { return _voices.Length > 0; } }
        public bool HasChineseVoice
        {
            get { var voice = WindowsSpeechEngine.ChooseVoice(_voices, Options.SystemVoice); return voice != null && voice.IsChinese; }
        }

        public PracticeSpeech(Control owner, Action<string> status)
        {
            _owner = owner; _status = status; Options = SpeechOptions.Load();
            try { _voices = WindowsSpeechEngine.GetVoices(); }
            catch { _voices = new SystemVoiceChoice[0]; }
            _queue = new SpeechPlaybackQueue(delegate { Report("系统语音播放失败，请检查音频设备和所选音色，仍可继续键盘练习。"); }, null);
        }
        public void Reload() { Apply(SpeechOptions.Load()); }
        public void Apply(SpeechOptions options) { _queue.Stop(); Options = options.Copy(); }
        public void Stop() { _queue.Stop(); }
        public void Say(string text, bool flush)
        {
            if (_disposed || string.IsNullOrEmpty(text)) return;
            var voice = WindowsSpeechEngine.ChooseVoice(_voices, Options.SystemVoice);
            _queue.Enqueue(delegate(CancellationToken token) { WindowsSpeechEngine.Speak(voice, text, token); }, flush);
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
