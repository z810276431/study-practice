// GitHub/Gitee 正式版检查和有界下载。传输层可替换，测试不访问真实网络。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Threading;

namespace PracticeUpdates
{
    /// <summary>发布附件元数据，仅保留检查完整性所需字段。</summary>
    [DataContract]
    internal sealed class ReleaseAsset
    {
        [DataMember(Name = "name")] internal string Name { get; set; }
        [DataMember(Name = "browser_download_url")] internal string Url { get; set; }
        [DataMember(Name = "size")] internal long Size { get; set; }
    }

    /// <summary>GitHub API 或 Gitee 公开清单中的正式版响应，不在客户端保存发布凭据。</summary>
    [DataContract]
    internal sealed class ReleaseInfo
    {
        [DataMember(Name = "tag_name")] internal string Tag { get; set; }
        [DataMember(Name = "body")] internal string Notes { get; set; }
        [DataMember(Name = "draft")] internal bool Draft { get; set; }
        [DataMember(Name = "prerelease")] internal bool Prerelease { get; set; }
        [DataMember(Name = "assets")] internal List<ReleaseAsset> Assets { get; set; }
    }

    /// <summary>已经完成版本和清单检查的候选更新，保留原始清单字节用于安装。</summary>
    internal sealed class UpdateOffer
    {
        internal UpdateManifest Manifest;
        internal byte[] ManifestBytes;
        internal ReleaseInfo Release;
    }

    /// <summary>取消和大小上限属于传输契约，下载失败不得留下可安装的半份文件。</summary>
    internal interface IUpdateTransport
    {
        byte[] Read(string url, int limit, CancellationToken token);
        void Download(string url, string path, long size, Action<long> progress, CancellationToken token);
    }

    /// <summary>有超时、取消和响应大小限制的官方 HTTPS 传输实现。</summary>
    internal sealed class HttpUpdateTransport : IUpdateTransport
    {
        /// <summary>只允许官方 HTTPS 更新源；重定向后的地址也需满足相同约束。</summary>
        private static void ValidateUrl(string url)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || uri.Scheme != "https" || !uri.IsDefaultPort ||
                !AllowedHost(uri.Host))
                throw new InvalidDataException("更新下载地址不合法。");
        }

        private static bool AllowedHost(string host)
        {
            return host == "api.github.com" || host == "github.com" ||
                host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
                host == "gitee.com" || host == "raw.giteeusercontent.com" || host == "foruda.gitee.com";
        }

        /// <summary>请求在后台线程执行，连接和读取均设置超时，取消时中断底层连接。</summary>
        private static void Transfer(string url, Stream output, long limit, Action<long> progress, CancellationToken token)
        {
            ValidateUrl(url);
            token.ThrowIfCancellationRequested();
            // 旧框架不支持 TLS 1.2 时只让后台检查失败，不影响启动器和离线练习。
            if (ServicePointManager.SecurityProtocol != (SecurityProtocolType)0)
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = "PracticeToolkit-Updater/1";
            request.Accept = "application/json, application/octet-stream";
            request.Timeout = 15000;
            request.ReadWriteTimeout = 15000;
            request.AllowAutoRedirect = true;
            request.MaximumAutomaticRedirections = 5;
            using (token.Register(delegate { request.Abort(); }))
            {
                try
                {
                    using (var response = (HttpWebResponse)request.GetResponse())
                    {
                        ValidateUrl(response.ResponseUri.AbsoluteUri);
                        if (response.ContentLength > limit) throw new InvalidDataException("下载文件大于预期。");
                        using (var input = response.GetResponseStream())
                        {
                            var buffer = new byte[32768];
                            long total = 0;
                            int count;
                            while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                token.ThrowIfCancellationRequested();
                                total += count;
                                if (total > limit) throw new InvalidDataException("下载文件大于预期。");
                                output.Write(buffer, 0, count);
                                if (progress != null) progress(total);
                            }
                            token.ThrowIfCancellationRequested();
                        }
                    }
                }
                catch (WebException) { token.ThrowIfCancellationRequested(); throw; }
                catch (IOException) { token.ThrowIfCancellationRequested(); throw; }
            }
        }

        /// <summary>元数据受大小限制，错误响应不会被作为安装清单。</summary>
        public byte[] Read(string url, int limit, CancellationToken token)
        {
            using (var stream = new MemoryStream()) { Transfer(url, stream, limit, null, token); return stream.ToArray(); }
        }

        /// <summary>写入新建暂存文件并刷盘；完整性校验由清单层再次执行。</summary>
        public void Download(string url, string path, long size, Action<long> progress, CancellationToken token)
        {
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { Transfer(url, stream, size, progress, token); stream.Flush(true); }
        }
    }

    /// <summary>只由启动器使用；独立练习程序仅共用安装保护，不检查网络。</summary>
    internal sealed class UpdateClient
    {
        /// <summary>Gitee 主更新清单，公开读取且不受 Release API 频率限制。</summary>
        internal const string GiteeLatestUrl = "https://gitee.com/zhao-yuhai/study-practice/raw/main/updates/latest.json";
        /// <summary>GitHub 兼容回退源，保留旧版和 Gitee 暂时不可用时的更新能力。</summary>
        internal const string LatestUrl = "https://api.github.com/repos/z810276431/study-practice/releases/latest";
        private readonly IUpdateTransport _transport;

        /// <summary>传输层注入用于离线测试和明确控制请求边界。</summary>
        internal UpdateClient(IUpdateTransport transport) { _transport = transport; }

        /// <summary>同时检查 Gitee 主源和 GitHub 回退源，选择最高的正式版本。</summary>
        internal UpdateOffer Check(string currentVersion, CancellationToken token)
        {
            UpdateOffer best = null;
            Version bestVersion = null;
            Exception lastError = null;
            bool sourceSucceeded = false;
            foreach (string source in new[] { GiteeLatestUrl, LatestUrl })
            {
                try
                {
                    UpdateOffer candidate = CheckSource(source, currentVersion, token);
                    sourceSucceeded = true;
                    if (candidate != null)
                    {
                        Version version = UpdateVersion.Parse(candidate.Manifest.Version);
                        if (best == null || version > bestVersion) { best = candidate; bestVersion = version; }
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { lastError = ex; }
            }
            if (best != null) return best;
            if (!sourceSucceeded && lastError != null) throw lastError;
            return null;
        }

        private UpdateOffer CheckSource(string source, string currentVersion, CancellationToken token)
        {
            ReleaseInfo release;
            using (var stream = new MemoryStream(_transport.Read(source, 1024 * 1024, token)))
                release = (ReleaseInfo)new DataContractJsonSerializer(typeof(ReleaseInfo)).ReadObject(stream);
            if (release == null || release.Draft || release.Prerelease) return null;
            Version version = UpdateVersion.Parse(release.Tag);
            if (version <= UpdateVersion.Parse(currentVersion)) return null;
            var asset = Asset(release, "update.json");
            byte[] bytes = _transport.Read(asset.Url, 512 * 1024, token);
            UpdateManifest manifest;
            using (var stream = new MemoryStream(bytes))
                manifest = (UpdateManifest)new DataContractJsonSerializer(typeof(UpdateManifest)).ReadObject(stream);
            UpdateStorage.Validate(manifest);
            if (UpdateVersion.Parse(manifest.Version) != version) throw new InvalidDataException("版本标签与更新清单不一致。");
            foreach (var file in manifest.Files)
                if (Asset(release, file.Asset).Size != file.Size) throw new InvalidDataException("发布附件大小与清单不一致：" + file.Path);
            return new UpdateOffer { Manifest = manifest, ManifestBytes = bytes, Release = release };
        }

        /// <summary>附件必须唯一且已完整上传；旧 Release 缺少清单时明确回退到手动更新。</summary>
        private static ReleaseAsset Asset(ReleaseInfo release, string name)
        {
            ReleaseAsset result = null;
            if (release.Assets != null) foreach (var asset in release.Assets)
                if (asset != null && asset.Name == name)
                {
                    if (result != null) throw new InvalidDataException("发布附件重复：" + name);
                    result = asset;
                }
            if (result == null || string.IsNullOrEmpty(result.Url))
                throw new InvalidDataException("此版本缺少完整更新附件，请手动下载整合包：" + name);
            return result;
        }

        /// <summary>排他下载，全部校验后才返回安装会话；失败时删除自己的暂存文件。</summary>
        internal PreparedUpdate Download(string root, UpdateOffer offer, Action<int> progress, CancellationToken token)
        {
            UpdateStorage.Validate(offer.Manifest);
            var session = new PreparedUpdate(root);
            try
            {
                using (UpdateStorage.Lock(root, "install"))
                    if (File.Exists(UpdatePaths.Within(root, ".update/transaction.json"))) throw new IOException("上一次更新需要先恢复，请重启启动器。");
                long total = 0;
                foreach (var file in offer.Manifest.Files) total += file.Size;
                long done = 0;
                string files = UpdatePaths.Within(root, ".update/" + session.Stage + "/files");
                Directory.CreateDirectory(files);
                for (int i = 0; i < offer.Manifest.Files.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var file = offer.Manifest.Files[i];
                    string target = System.IO.Path.Combine(files, i.ToString());
                    _transport.Download(Asset(offer.Release, file.Asset).Url, target, file.Size,
                        delegate(long count) { if (progress != null) progress((int)((done + count) * 100 / total)); }, token);
                    UpdateStorage.Verify(target, file);
                    done += file.Size;
                }
                token.ThrowIfCancellationRequested();
                File.WriteAllBytes(UpdatePaths.Within(root, ".update/" + session.Stage + "/manifest.json"), offer.ManifestBytes);
                // 暂存一份现有更新器，恢复时即使根目录更新器损坏也仍可启动。
                File.Copy(UpdatePaths.Within(root, "PracticeUpdater.exe"), UpdatePaths.Within(root, ".update/" + session.Stage + "/runner.exe"));
                if (progress != null) progress(100);
                return session;
            }
            catch { session.Dispose(); throw; }
        }
    }

    /// <summary>下载锁的所有权持续到交给更新器或取消；关闭窗口不会留下被锁住的目录。</summary>
    internal sealed class PreparedUpdate : IDisposable
    {
        internal readonly string Root;
        internal readonly string Stage = "work-" + Guid.NewGuid().ToString("N");
        private FileStream _lease;
        private bool _handedOff;

        /// <summary>同目录只允许一个启动器下载，其他实例可继续练习。</summary>
        internal PreparedUpdate(string root) { Root = root; _lease = UpdateStorage.Lock(root, "download"); }

        /// <summary>更新器就绪后才允许关闭启动器；更新器未启动成功时保留当前程序。</summary>
        internal void StartInstaller()
        {
            string stageRoot = UpdatePaths.Within(Root, ".update/" + Stage);
            var process = UpdateBootstrap.StartRunner(System.IO.Path.Combine(stageRoot, "runner.exe"), "--install", Root, Stage);
            _handedOff = true;
            using (process)
            {
                for (int i = 0; i < 150; i++)
                {
                    if (File.Exists(System.IO.Path.Combine(stageRoot, "ready"))) return;
                    if (process.HasExited) throw new IOException("更新器未能就绪。当前版本仍可使用，请稍后重试。");
                    Thread.Sleep(100);
                }
            }
            throw new IOException("更新器仍在准备中。请查看更新器窗口，当前启动器暂不关闭。");
        }

        /// <summary>只清理未交出的暂存目录；已启动的更新器负责事务和后续清理。</summary>
        public void Dispose()
        {
            if (_lease != null) { _lease.Dispose(); _lease = null; }
            if (!_handedOff)
                try { UpdatePaths.DeleteStage(Root, Stage); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
