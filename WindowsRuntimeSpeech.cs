using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace PracticeControls
{
    /// <summary>动态加载 Windows 离线语音投影；旧版 .NET/Windows 无此能力时不提供音色。</summary>
    internal static class WindowsRuntimeSpeech
    {
        private const int MaximumWaveBytes = 8 * 1024 * 1024;
        private static readonly Lazy<RuntimeApi> Runtime = new Lazy<RuntimeApi>(LoadRuntime);

        private sealed class RuntimeApi
        {
            public Type SynthesizerType;
            public PropertyInfo AllVoices, Voice, VoiceId, VoiceName, VoiceLanguage, VoiceGender;
            public MethodInfo Synthesize, AsTask, AsStreamForRead;
        }

        private static RuntimeApi LoadRuntime()
        {
            try
            {
                Assembly assembly = Assembly.Load("System.Runtime.WindowsRuntime, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089");
                Type synthesizerType = Type.GetType("Windows.Media.SpeechSynthesis.SpeechSynthesizer, Windows.Media, ContentType=WindowsRuntime", true);
                Type streamType = Type.GetType("Windows.Media.SpeechSynthesis.SpeechSynthesisStream, Windows.Media, ContentType=WindowsRuntime", true);
                var api = new RuntimeApi();
                api.SynthesizerType = synthesizerType;
                api.AllVoices = synthesizerType.GetProperty("AllVoices", BindingFlags.Public | BindingFlags.Static);
                api.Voice = synthesizerType.GetProperty("Voice", BindingFlags.Public | BindingFlags.Instance);
                api.Synthesize = synthesizerType.GetMethod("SynthesizeTextToStreamAsync", new[] { typeof(string) });
                if (api.AllVoices == null || api.Voice == null || !api.Voice.CanWrite || api.Synthesize == null) return null;
                Type voiceType = api.Voice.PropertyType;
                api.VoiceId = voiceType.GetProperty("Id");
                api.VoiceName = voiceType.GetProperty("DisplayName");
                api.VoiceLanguage = voiceType.GetProperty("Language");
                api.VoiceGender = voiceType.GetProperty("Gender");
                if (api.VoiceId == null || api.VoiceName == null || api.VoiceLanguage == null || api.VoiceGender == null) return null;

                Type extensions = assembly.GetType("System.WindowsRuntimeSystemExtensions", true);
                foreach (MethodInfo method in extensions.GetMethods(BindingFlags.Public | BindingFlags.Static))
                {
                    if (method.Name != "AsTask" || !method.IsGenericMethodDefinition || method.GetGenericArguments().Length != 1) continue;
                    ParameterInfo[] parameters = method.GetParameters();
                    if (parameters.Length == 2 && parameters[0].ParameterType.IsGenericType
                        && parameters[0].ParameterType.GetGenericTypeDefinition().FullName == "Windows.Foundation.IAsyncOperation`1"
                        && parameters[1].ParameterType == typeof(CancellationToken))
                    {
                        api.AsTask = method.MakeGenericMethod(streamType);
                        break;
                    }
                }
                extensions = assembly.GetType("System.IO.WindowsRuntimeStreamExtensions", true);
                foreach (MethodInfo method in extensions.GetMethods(BindingFlags.Public | BindingFlags.Static))
                {
                    if (method.Name != "AsStreamForRead" || method.IsGenericMethod) continue;
                    ParameterInfo[] parameters = method.GetParameters();
                    if (parameters.Length == 1 && parameters[0].ParameterType.IsAssignableFrom(streamType)
                        && typeof(Stream).IsAssignableFrom(method.ReturnType))
                    {
                        api.AsStreamForRead = method;
                        break;
                    }
                }
                return api.AsTask != null && api.AsStreamForRead != null ? api : null;
            }
            catch (Exception) { return null; }
        }

        public static SystemVoiceChoice[] GetVoices()
        {
            var result = new List<SystemVoiceChoice>();
            try
            {
                RuntimeApi api = Runtime.Value;
                if (api == null) return result.ToArray();
                IEnumerable voices = api.AllVoices.GetValue(null, null) as IEnumerable;
                if (voices == null) return result.ToArray();
                var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (object voice in voices)
                {
                    try
                    {
                        string id = api.VoiceId.GetValue(voice, null) as string;
                        string name = api.VoiceName.GetValue(voice, null) as string;
                        string language = api.VoiceLanguage.GetValue(voice, null) as string;
                        object gender = api.VoiceGender.GetValue(voice, null);
                        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(name) || string.IsNullOrEmpty(language) || gender == null) continue;
                        if (ids.Add(id)) result.Add(new SystemVoiceChoice(id, name, language, gender.ToString(), true));
                    }
                    catch (Exception) { }
                }
            }
            catch (Exception) { return new SystemVoiceChoice[0]; }
            return result.ToArray();
        }

        public static byte[] Synthesize(string text, string voiceId, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (text == null) throw new ArgumentNullException("text");
            if (string.IsNullOrEmpty(voiceId)) throw new ArgumentException("A Windows Runtime voice ID is required.", "voiceId");
            object synthesizer = null, speechStream = null;
            Stream input = null;
            try
            {
                RuntimeApi api = Runtime.Value;
                if (api == null) throw new PlatformNotSupportedException("Windows Runtime speech synthesis is unavailable.");
                cancellation.ThrowIfCancellationRequested();
                object selected = null;
                IEnumerable voices = api.AllVoices.GetValue(null, null) as IEnumerable;
                if (voices != null)
                    foreach (object voice in voices)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (string.Equals(api.VoiceId.GetValue(voice, null) as string, voiceId, StringComparison.OrdinalIgnoreCase))
                        { selected = voice; break; }
                    }
                if (selected == null) throw new InvalidOperationException("The selected Windows Runtime voice is no longer installed.");
                synthesizer = Activator.CreateInstance(api.SynthesizerType);
                api.Voice.SetValue(synthesizer, selected, null);
                cancellation.ThrowIfCancellationRequested();
                object operation = api.Synthesize.Invoke(synthesizer, new object[] { text });
                // This overload registers cancellation with the native IAsyncOperation.
                Task task = (Task)api.AsTask.Invoke(null, new object[] { operation, cancellation });
                try { task.Wait(cancellation); }
                finally
                {
                    // A stream may complete concurrently with cancellation; retain it for cleanup.
                    if (task.Status == TaskStatus.RanToCompletion)
                        speechStream = task.GetType().GetProperty("Result").GetValue(task, null);
                    else
                        task.ContinueWith(DisposeCompletedStream, CancellationToken.None,
                            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                }
                cancellation.ThrowIfCancellationRequested();
                input = api.AsStreamForRead.Invoke(null, new[] { speechStream }) as Stream;
                if (input == null) throw new InvalidOperationException("Windows Runtime did not return a readable speech stream.");
                using (var output = new MemoryStream())
                {
                    byte[] buffer = new byte[16384];
                    while (true)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        int count = input.Read(buffer, 0, buffer.Length);
                        cancellation.ThrowIfCancellationRequested();
                        if (count == 0) break;
                        if (output.Length > MaximumWaveBytes - count) throw new InvalidDataException("Windows speech audio exceeds the 8 MiB limit.");
                        output.Write(buffer, 0, count);
                    }
                    cancellation.ThrowIfCancellationRequested();
                    return output.ToArray();
                }
            }
            catch (Exception error)
            {
                if (cancellation.IsCancellationRequested)
                    throw new OperationCanceledException("Windows speech synthesis was canceled.", error, cancellation);
                Exception cause = error;
                while (true)
                {
                    var invocation = cause as TargetInvocationException;
                    if (invocation != null && invocation.InnerException != null) { cause = invocation.InnerException; continue; }
                    var aggregate = cause as AggregateException;
                    if (aggregate != null && aggregate.InnerExceptions.Count == 1) { cause = aggregate.InnerExceptions[0]; continue; }
                    break;
                }
                if (cause == error) throw;
                throw cause;
            }
            finally
            {
                Dispose(input);
                Dispose(speechStream);
                Dispose(synthesizer);
            }
        }

        private static void DisposeCompletedStream(Task task)
        {
            try
            {
                if (task.Status == TaskStatus.RanToCompletion)
                    Dispose(task.GetType().GetProperty("Result").GetValue(task, null));
                else if (task.IsFaulted)
                    task.Exception.Handle(delegate(Exception ignored) { return true; });
            }
            catch (Exception) { }
        }

        private static void Dispose(object instance)
        {
            var disposable = instance as IDisposable;
            if (disposable == null) return;
            try { disposable.Dispose(); }
            catch (Exception) { } // Cleanup must not replace a synthesis error or cancellation.
        }
    }
}
