using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using PracticeControls;

/// <summary>固定 sherpa-onnx 1.12.9 x64 C API；与主程序隔离，取消时可以终止本地推理。</summary>
internal static class KokoroWorker
{
    private const string Library = "sherpa-onnx-c-api.dll";
    [StructLayout(LayoutKind.Sequential)] private struct Vits { public IntPtr Model, Lexicon, Tokens, DataDir; public float NoiseScale, NoiseScaleW, LengthScale; public IntPtr DictDir; }
    [StructLayout(LayoutKind.Sequential)] private struct Matcha { public IntPtr AcousticModel, Vocoder, Lexicon, Tokens, DataDir; public float NoiseScale, LengthScale; public IntPtr DictDir; }
    [StructLayout(LayoutKind.Sequential)] private struct Kokoro { public IntPtr Model, Voices, Tokens, DataDir; public float LengthScale; public IntPtr DictDir, Lexicon, Lang; }
    [StructLayout(LayoutKind.Sequential)] private struct Kitten { public IntPtr Model, Voices, Tokens, DataDir; public float LengthScale; }
    [StructLayout(LayoutKind.Sequential)] private struct Model { public Vits Vits; public int Threads, Debug; public IntPtr Provider; public Matcha Matcha; public Kokoro Kokoro; public Kitten Kitten; }
    [StructLayout(LayoutKind.Sequential)] private struct Config { public Model Model; public IntPtr RuleFsts; public int MaxSentences; public IntPtr RuleFars; public float SilenceScale; }
    [StructLayout(LayoutKind.Sequential)] private struct Audio { public IntPtr Samples; public int Count, SampleRate; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
    [DllImport("kernel32.dll")] private static extern bool FreeLibrary(IntPtr module);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "SherpaOnnxCreateOfflineTts")] private static extern IntPtr Create(ref Config config);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "SherpaOnnxDestroyOfflineTts")] private static extern void Destroy(IntPtr engine);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "SherpaOnnxOfflineTtsNumSpeakers")] private static extern int NumSpeakers(IntPtr engine);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "SherpaOnnxOfflineTtsGenerate")] private static extern IntPtr Generate(IntPtr engine, IntPtr text, int speaker, float speed);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "SherpaOnnxDestroyOfflineTtsGeneratedAudio")] private static extern void DestroyAudio(IntPtr audio);

    private sealed class Utf8Strings : IDisposable
    {
        private readonly List<IntPtr> _items = new List<IntPtr>();
        public IntPtr Add(string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text + "\0");
            IntPtr pointer = Marshal.AllocHGlobal(bytes.Length);
            _items.Add(pointer); Marshal.Copy(bytes, 0, pointer, bytes.Length); return pointer;
        }
        public void Dispose() { foreach (IntPtr pointer in _items) Marshal.FreeHGlobal(pointer); }
    }

    private static int Main(string[] args)
    {
        if (args.Length != 1 || args[0] != "--stdio") return 2;
        IntPtr engine = IntPtr.Zero, module = IntPtr.Zero;
        try
        {
            // 这是固定版本的 ABI，避免 SDK 升级后结构错位导致本机内存损坏。
            if (IntPtr.Size != 8 || Marshal.SizeOf(typeof(Config)) != 264 || Marshal.SizeOf(typeof(Model)) != 232 || Marshal.OffsetOf(typeof(Model), "Kokoro").ToInt32() != 128)
                throw new InvalidOperationException("Unsupported native ABI.");
            string root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "voices", "kokoro");
            Directory.SetCurrentDirectory(root);
            module = LoadLibraryEx(Path.Combine(root, "runtime", Library), IntPtr.Zero, 8);
            if (module == IntPtr.Zero) throw new InvalidOperationException("Native runtime unavailable.");
            using (var strings = new Utf8Strings())
            {
                var config = new Config
                {
                    Model = new Model
                    {
                        Threads = Math.Max(1, Math.Min(2, Environment.ProcessorCount)), Provider = strings.Add("cpu"),
                        Kokoro = new Kokoro
                        {
                            // 相对 ASCII 路径支持程序安装在含中文的目录中。
                            Model = strings.Add("model/model.onnx"), Voices = strings.Add("model/voices.bin"),
                            Tokens = strings.Add("model/tokens.txt"), DataDir = strings.Add("model/espeak-ng-data"),
                            DictDir = strings.Add("model/dict"), Lexicon = strings.Add("model/lexicon-us-en.txt,model/lexicon-zh.txt"), LengthScale = 1
                        }
                    },
                    MaxSentences = 1, SilenceScale = 1
                };
                var rules = new List<string>();
                foreach (string name in new[] { "date-zh.fst", "phone-zh.fst", "number-zh.fst" })
                    if (File.Exists(Path.Combine("model", name))) rules.Add("model/" + name);
                if (rules.Count > 0) config.RuleFsts = strings.Add(string.Join(",", rules.ToArray()));
                engine = Create(ref config);
            }
            if (engine == IntPtr.Zero) throw new InvalidOperationException("Model unavailable.");
            if (NumSpeakers(engine) < 53) throw new InvalidOperationException("Incorrect multilingual voice model.");
            Reply("READY");
            string line;
            while ((line = Console.ReadLine()) != null)
            {
                int separator = line.IndexOf('\t');
                if (separator < 1 || line.Length > 24000) throw new InvalidOperationException("Invalid request.");
                int speaker;
                if (!int.TryParse(line.Substring(0, separator), out speaker) || speaker != KokoroVoices.All[0].SpeakerId)
                    throw new InvalidOperationException("Unsupported voice.");
                string text = new UTF8Encoding(false, true).GetString(Convert.FromBase64String(line.Substring(separator + 1)));
                if (string.IsNullOrWhiteSpace(text) || text.Length > 4096) throw new InvalidOperationException("Invalid text.");
                byte[] wave;
                using (var strings = new Utf8Strings())
                {
                    IntPtr audioPointer = Generate(engine, strings.Add(text), speaker, 1);
                    if (audioPointer == IntPtr.Zero) throw new InvalidOperationException("No audio.");
                    try { wave = Wave((Audio)Marshal.PtrToStructure(audioPointer, typeof(Audio))); }
                    finally { DestroyAudio(audioPointer); }
                }
                Reply("AUDIO\t" + Convert.ToBase64String(wave));
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.GetType().Name + ": " + ex.Message);
            try { Reply("ERROR"); } catch (IOException) { }
            return 1;
        }
        finally
        {
            if (engine != IntPtr.Zero) Destroy(engine);
            if (module != IntPtr.Zero) FreeLibrary(module);
        }
    }

    private static void Reply(string text) { Console.WriteLine("KOKORO1 " + text); Console.Out.Flush(); }

    private static byte[] Wave(Audio audio)
    {
        if (audio.Samples == IntPtr.Zero || audio.Count <= 0 || audio.Count > (8 * 1024 * 1024 - 44) / 2 || audio.SampleRate < 8000 || audio.SampleRate > 192000)
            throw new InvalidOperationException("Invalid audio samples.");
        var samples = new float[audio.Count]; Marshal.Copy(audio.Samples, samples, 0, samples.Length);
        using (var memory = new MemoryStream())
        using (var writer = new BinaryWriter(memory))
        {
            writer.Write(Encoding.ASCII.GetBytes("RIFF")); writer.Write(36 + samples.Length * 2);
            writer.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); writer.Write(16); writer.Write((short)1); writer.Write((short)1);
            writer.Write(audio.SampleRate); writer.Write(audio.SampleRate * 2); writer.Write((short)2); writer.Write((short)16);
            writer.Write(Encoding.ASCII.GetBytes("data")); writer.Write(samples.Length * 2);
            foreach (float value in samples)
            {
                float sample = float.IsNaN(value) ? 0 : Math.Max(-1, Math.Min(1, value));
                writer.Write((short)(sample * 32767));
            }
            writer.Flush(); return memory.ToArray();
        }
    }
}
