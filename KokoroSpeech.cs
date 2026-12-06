using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace PracticeControls
{
    internal sealed class KokoroVoice
    {
        public readonly string Id, Name;
        public readonly int SpeakerId;
        public KokoroVoice(string id, string name, int speakerId) { Id = id; Name = name; SpeakerId = speakerId; }
    }

    internal static class KokoroVoices
    {
        public const string DefaultVoice = "zf_xiaoxiao";
        public static readonly KokoroVoice[] All = { new KokoroVoice(DefaultVoice, "xiaoxiao（晓晓，中文女声）", 47) };
        public static KokoroVoice Find(string id)
        {
            foreach (var voice in All) if (string.Equals(voice.Id, id, StringComparison.Ordinal)) return voice;
            return null;
        }
    }

    /// <summary>只访问本地模型和独立的 x64 工作进程。ASCII/Base64 协议避免中文命令行及路径编码问题。</summary>
    internal sealed class KokoroSpeechClient : IDisposable
    {
        private const int MaximumAudioBytes = 8 * 1024 * 1024;
        private const string Prefix = "KOKORO1 ";
        private readonly string _baseDirectory;
        private readonly object _gate = new object();
        private readonly object _synthesisGate = new object();
        private Process _process;
        private bool _disposed;

        public KokoroSpeechClient(string baseDirectory) { _baseDirectory = Path.GetFullPath(baseDirectory); }

        public static string InstallationError(string baseDirectory)
        {
            if (!Environment.Is64BitOperatingSystem) return "Kokoro 离线语音需要 64 位 Windows；可以继续使用系统语音。";
            string root = Path.Combine(baseDirectory, "voices", "kokoro");
            string[] required = { "runtime/sherpa-onnx-c-api.dll", "runtime/onnxruntime.dll", "model/model.onnx", "model/voices.bin", "model/tokens.txt", "model/lexicon-us-en.txt", "model/lexicon-zh.txt", "model/dict/jieba.dict.utf8", "model/dict/hmm_model.utf8" };
            if (!File.Exists(Path.Combine(baseDirectory, "PracticeKokoro.exe"))) return "缺少 PracticeKokoro.exe，请重新完整编译或解压程序。";
            foreach (string relative in required)
                if (!File.Exists(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar))))
                    return "尚未准备好 Kokoro 离线资源。请运行程序目录中的 install-kokoro.cmd，完成后再试听；不需要 API Key。";
            if (!Directory.Exists(Path.Combine(root, "model", "espeak-ng-data")))
                return "缺少 Kokoro 发音资源，请重新准备离线资源。";
            return null;
        }

        public byte[] Synthesize(string text, string voiceId, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            lock (_synthesisGate)
            {
                lock (_gate) { if (_disposed) throw new ObjectDisposedException("KokoroSpeechClient"); }
                var voice = KokoroVoices.Find(voiceId);
                if (voice == null) throw new ArgumentException("尚未支持此 Kokoro 离线音色。", "voiceId");
                if (string.IsNullOrWhiteSpace(text) || text.Length > 4096) throw new ArgumentException("Kokoro 朗读文本为空或过长。", "text");
                string error = InstallationError(_baseDirectory);
                if (error != null) throw new InvalidOperationException(error);
                Process process = null;
                int timedOut = 0;
                object timeoutGate = new object();
                bool finished = false;
                try
                {
                    bool started;
                    process = EnsureWorker(out started);
                    using (var timeout = new Timer(delegate { lock (timeoutGate) { if (finished) return; Interlocked.Exchange(ref timedOut, 1); Kill(process); } }, null, 180000, Timeout.Infinite))
                    using (cancellation.Register(delegate { Kill(process); }))
                    {
                        if (started && ReadResponse(process, cancellation, ref timedOut) != "READY")
                            throw new InvalidOperationException("Kokoro 离线引擎启动响应无效。");
                        cancellation.ThrowIfCancellationRequested();
                        process.StandardInput.WriteLine(voice.SpeakerId + "\t" + Convert.ToBase64String(Encoding.UTF8.GetBytes(text)));
                        process.StandardInput.Flush();
                        string response = ReadResponse(process, cancellation, ref timedOut);
                        if (!response.StartsWith("AUDIO\t", StringComparison.Ordinal)) throw new InvalidOperationException("Kokoro 离线引擎未返回音频。");
                        string encoded = response.Substring(6);
                        if (encoded.Length > ((MaximumAudioBytes + 2) / 3) * 4) throw new InvalidOperationException("Kokoro 音频超过大小限制。");
                        byte[] audio;
                        try { audio = Convert.FromBase64String(encoded); }
                        catch (FormatException) { throw new InvalidOperationException("Kokoro 音频编码无效。"); }
                        if (audio.Length < 44 || audio.Length > MaximumAudioBytes || Encoding.ASCII.GetString(audio, 0, 4) != "RIFF" || Encoding.ASCII.GetString(audio, 8, 4) != "WAVE")
                            throw new InvalidOperationException("Kokoro 未生成有效的 WAV 音频。");
                        cancellation.ThrowIfCancellationRequested();
                        lock (timeoutGate)
                        {
                            if (Thread.VolatileRead(ref timedOut) != 0) throw new InvalidOperationException("Kokoro 离线合成超时。");
                            finished = true;
                        }
                        return audio;
                    }
                }
                catch
                {
                    if (process != null) StopWorker(process);
                    cancellation.ThrowIfCancellationRequested();
                    if (Thread.VolatileRead(ref timedOut) != 0) throw new InvalidOperationException("Kokoro 离线合成超时，请检查本地资源和电脑可用内存。");
                    throw;
                }
                finally { lock (timeoutGate) { finished = true; } }
            }
        }

        private Process EnsureWorker(out bool started)
        {
            lock (_gate)
            {
                if (_disposed) throw new ObjectDisposedException("KokoroSpeechClient");
                started = false;
                if (_process != null)
                {
                    if (!_process.HasExited) return _process;
                    _process.Dispose(); _process = null;
                }
                var process = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = Path.Combine(_baseDirectory, "PracticeKokoro.exe"), Arguments = "--stdio",
                        WorkingDirectory = Path.Combine(_baseDirectory, "voices", "kokoro"),
                        UseShellExecute = false, CreateNoWindow = true,
                        RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
                    }
                };
                try
                {
                    process.ErrorDataReceived += delegate { }; // 排空原生日志，避免 stderr 缓冲区阻塞合成。
                    process.Start(); process.BeginErrorReadLine();
                    _process = process; started = true;
                    return process;
                }
                catch { Kill(process); process.Dispose(); throw new InvalidOperationException("无法启动 Kokoro 离线引擎，请检查 64 位 Windows 和本地运行库。"); }
            }
        }

        private static string ReadResponse(Process process, CancellationToken cancellation, ref int timedOut)
        {
            for (int lines = 0; lines < 100; lines++)
            {
                string line = process.StandardOutput.ReadLine();
                cancellation.ThrowIfCancellationRequested();
                if (Thread.VolatileRead(ref timedOut) != 0) throw new InvalidOperationException("Kokoro 离线合成超时。");
                if (line == null) throw new InvalidOperationException("Kokoro 离线引擎已退出。请检查模型、运行库及 Visual C++ 2015–2022 x64 运行库。");
                if (!line.StartsWith(Prefix, StringComparison.Ordinal)) continue;
                string response = line.Substring(Prefix.Length);
                if (response.StartsWith("ERROR", StringComparison.Ordinal)) throw new InvalidOperationException("Kokoro 无法加载本地资源或完成合成，请检查离线资源是否完整。");
                return response;
            }
            throw new InvalidOperationException("Kokoro 离线引擎响应无效。");
        }

        private static void Kill(Process process)
        {
            if (process == null) return;
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }

        private void StopWorker(Process expected)
        {
            lock (_gate) { if (_process == expected) _process = null; }
            Kill(expected);
            try { expected.WaitForExit(2000); } catch (InvalidOperationException) { }
            expected.Dispose();
        }

        public void Dispose()
        {
            Process process;
            lock (_gate) { if (_disposed) return; _disposed = true; process = _process; _process = null; }
            if (process != null)
            {
                Kill(process);
                // 等当前读写退出后释放句柄，避免与 StandardOutput.ReadLine 并发 Dispose。
                ThreadPool.QueueUserWorkItem(delegate
                {
                    lock (_synthesisGate)
                    {
                        try { process.WaitForExit(2000); } catch (InvalidOperationException) { }
                        process.Dispose();
                    }
                });
            }
            // Dispose 不在 UI 线程等待原生合成。
        }
    }
}
