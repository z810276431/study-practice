// 更新协议、文件保护与可恢复安装事务。仅依赖 .NET Framework，不在练习窗口中联网。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace PracticeUpdates
{
    /// <summary>统一使用三段数字版本；禁止预发行字符串参与正式版比较。</summary>
    internal static class UpdateVersion
    {
        internal static string Current { get { return Assembly.GetExecutingAssembly().GetName().Version.ToString(3); } }

        /// <summary>兼容 Git 标签的 v 前缀，拒绝不受支持的版本格式。</summary>
        internal static Version Parse(string text)
        {
            if (text == null || !Regex.IsMatch(text, @"^v?\d+\.\d+\.\d+$"))
                throw new InvalidDataException("版本号应为三段数字。");
            Version value;
            if (!Version.TryParse(text.TrimStart('v'), out value) || value.Major > 65534 || value.Minor > 65534 || value.Build > 65534)
                throw new InvalidDataException("版本号超出支持范围。");
            return value;
        }
    }

    /// <summary>单个发布附件的目标路径、大小和原始内容哈希。</summary>
    [DataContract]
    internal sealed class UpdateFile
    {
        [DataMember(Name = "path", IsRequired = true)] internal string Path { get; set; }
        [DataMember(Name = "asset", IsRequired = true)] internal string Asset { get; set; }
        [DataMember(Name = "size", IsRequired = true)] internal long Size { get; set; }
        [DataMember(Name = "sha256", IsRequired = true)] internal string Sha256 { get; set; }
    }

    /// <summary>随整合包分发的原始内容清单，既用于下载校验也用于下一版数据保护。</summary>
    [DataContract]
    internal sealed class UpdateManifest
    {
        [DataMember(Name = "schema", IsRequired = true)] internal int Schema { get; set; }
        [DataMember(Name = "version", IsRequired = true)] internal string Version { get; set; }
        [DataMember(Name = "files", IsRequired = true)] internal List<UpdateFile> Files { get; set; }
    }

    /// <summary>固定安装白名单，更新清单不能借相对路径覆盖个人配置或任意文件。</summary>
    internal static class UpdatePaths
    {
        internal static readonly string[] Required = { "PracticeToolkit.exe", "PinyinPractice.exe", "ArithmeticPractice.exe",
            "ScenarioMathPractice.exe", "PracticeUpdater.exe", "words.txt", "情景题库.txt", "README.txt", "题库来源.txt", "conf/README.txt" };

        /// <summary>仅这两个可编辑的数据文件需要按上一版哈希判断是否允许升级。</summary>
        internal static bool IsData(string path) { return path == "words.txt" || path == "情景题库.txt"; }

        /// <summary>路径、附件名和类型由程序约束，不接受远端声明新的覆盖规则。</summary>
        internal static bool IsPayload(string path)
        {
            return Array.IndexOf(Required, path) >= 0 || path == "词库模板.txt" || path == "PracticeKokoro.exe" ||
                path == "install-kokoro.cmd" || path == "install-kokoro.ps1" || path == "Kokoro-NOTICES.txt";
        }

        /// <summary>附件使用稳定 ASCII 名称，包内仍保留中文文件名。</summary>
        internal static string AssetName(string path)
        {
            if (path == "情景题库.txt") return "scenario-bank.txt";
            if (path == "题库来源.txt") return "bank-sources.txt";
            if (path == "词库模板.txt") return "word-template.txt";
            return path.Replace("/", "-");
        }

        /// <summary>拒绝目录穿越和重解析点；所有写入都限制在明确的安装目录内。</summary>
        internal static string Within(string root, string relative)
        {
            if (string.IsNullOrEmpty(relative) || relative.Contains("\\") || relative.Contains(":") || relative.StartsWith("/"))
                throw new InvalidDataException("更新路径不合法。");
            foreach (string part in relative.Split('/'))
                if (part.Length == 0 || part == "." || part == ".." || part.TrimEnd(' ', '.') != part)
                    throw new InvalidDataException("更新路径不合法。");
            string basePath = System.IO.Path.GetFullPath(root).TrimEnd('\\', '/') + System.IO.Path.DirectorySeparatorChar;
            string full = System.IO.Path.GetFullPath(System.IO.Path.Combine(basePath, relative.Replace('/', System.IO.Path.DirectorySeparatorChar)));
            if (!full.StartsWith(basePath, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("更新路径越界。");
            string current = basePath;
            foreach (string part in relative.Split('/'))
            {
                current = System.IO.Path.Combine(current, part);
                if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("更新路径包含链接，请先移除链接：" + relative);
            }
            return full;
        }

        /// <summary>只清理本程序创建的单个暂存目录，不枚举或删除用户目录。</summary>
        internal static void DeleteStage(string root, string stage)
        {
            if (!Regex.IsMatch(stage ?? "", "^work-[a-f0-9]{32}$")) throw new InvalidDataException("暂存目录不合法。");
            string path = Within(root, ".update/" + stage);
            if (!Directory.Exists(path)) return;
            DeleteOwnedTree(path);
        }

        /// <summary>先检查子项属性再进入子目录，避免递归枚举跟随目录链接。</summary>
        private static void DeleteOwnedTree(string path)
        {
            foreach (string child in Directory.GetFileSystemEntries(path))
            {
                var attributes = File.GetAttributes(child);
                if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("暂存目录包含链接，已保留供检查。");
                if ((attributes & FileAttributes.Directory) != 0) DeleteOwnedTree(child);
                else File.Delete(child);
            }
            Directory.Delete(path);
        }
    }

    /// <summary>小型 JSON 和日志使用同目录原子替换；崩溃时不会留下半份事务记录。</summary>
    internal static class UpdateStorage
    {
        /// <summary>限制反序列化输入大小，避免异常服务响应占用过多内存。</summary>
        internal static T Read<T>(string path)
        {
            using (var stream = File.OpenRead(path))
            {
                if (stream.Length > 1024 * 1024) throw new InvalidDataException("更新记录过大。");
                return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(stream);
            }
        }

        /// <summary>先刷盘临时文件，再原子移动或替换正式文件。</summary>
        internal static void Write<T>(string path, T value)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    new DataContractJsonSerializer(typeof(T)).WriteObject(stream, value);
                    stream.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        /// <summary>流式计算哈希，备份与下载文件使用相同校验规则。</summary>
        internal static string Hash(string path)
        {
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }

        /// <summary>排他文件锁可跨线程交接句柄，进程退出后由系统释放。</summary>
        internal static FileStream Lock(string root, string name)
        {
            string path = UpdatePaths.Within(root, ".update/" + name + ".lock");
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }

        /// <summary>缺少旧清单或清单损坏时保守处理，不把本地词库误认成默认文件。</summary>
        internal static UpdateManifest Baseline(string root)
        {
            try
            {
                var value = Read<UpdateManifest>(UpdatePaths.Within(root, "update.json"));
                Validate(value);
                return value;
            }
            catch { return null; }
        }

        /// <summary>完整整合包才可更新，拒绝重复路径、超大文件和缺少必要组件的清单。</summary>
        internal static void Validate(UpdateManifest manifest)
        {
            if (manifest == null || manifest.Schema != 1 || manifest.Files == null) throw new InvalidDataException("不支持的更新清单。");
            UpdateVersion.Parse(manifest.Version);
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var assets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            foreach (var file in manifest.Files)
            {
                if (file == null || !UpdatePaths.IsPayload(file.Path) || !paths.Add(file.Path) ||
                    string.IsNullOrEmpty(file.Asset) || file.Asset != UpdatePaths.AssetName(file.Path) || !assets.Add(file.Asset) ||
                    file.Size <= 0 || file.Size > 64L * 1024 * 1024 || !Regex.IsMatch(file.Sha256 ?? "", "^[a-fA-F0-9]{64}$"))
                    throw new InvalidDataException("更新清单包含不合法的文件。");
                total += file.Size;
            }
            foreach (string path in UpdatePaths.Required)
                if (!paths.Contains(path)) throw new InvalidDataException("更新清单缺少：" + path);
            if (total > 256L * 1024 * 1024) throw new InvalidDataException("更新文件总量超出限制。");
        }

        /// <summary>下载和安装前各校验一次，暂存文件被修改时不会覆盖正式程序。</summary>
        internal static void Verify(string path, UpdateFile file)
        {
            if (new FileInfo(path).Length != file.Size || !string.Equals(Hash(path), file.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("文件校验失败：" + file.Path);
        }
    }

    /// <summary>单次替换的原始指纹和持久化准备标记。</summary>
    [DataContract]
    internal sealed class UpdateOperation
    {
        [DataMember] internal string Path;
        [DataMember] internal string Source;
        [DataMember] internal string Hash;
        [DataMember] internal bool HadOriginal;
        [DataMember] internal string OriginalHash;
        // Prepared 在替换前落盘，因此断电后即使不知道替换是否完成也能回滚。
        [DataMember] internal bool Prepared;
    }

    /// <summary>安装状态只在全部文件就绪后提交，非终态记录供下次启动恢复。</summary>
    [DataContract]
    internal sealed class UpdateJournal
    {
        [DataMember] internal string Stage;
        [DataMember] internal string Version;
        [DataMember] internal string State;
        [DataMember] internal List<UpdateOperation> Operations = new List<UpdateOperation>();
        [DataMember] internal List<string> Preserved = new List<string>();
    }

    /// <summary>逐文件事务：备份后才写入，全部成功后提交清单，失败按相反顺序恢复。</summary>
    internal sealed class UpdateTransaction
    {
        private readonly string _root;
        private readonly string _journalPath;
        internal UpdateJournal Journal;

        /// <summary>安装根目录固定由调用者提供，事务文件不能更改安装目标。</summary>
        internal UpdateTransaction(string root)
        {
            _root = System.IO.Path.GetFullPath(root);
            _journalPath = UpdatePaths.Within(_root, ".update/transaction.json");
        }

        /// <summary>加载并约束恢复记录；即使记录损坏也不向任意路径恢复文件。</summary>
        internal void Load()
        {
            Journal = UpdateStorage.Read<UpdateJournal>(_journalPath);
            if (Journal == null || !Regex.IsMatch(Journal.Stage ?? "", "^work-[a-f0-9]{32}$") ||
                Journal.Operations == null || Journal.Operations.Count > 32 || Journal.Preserved == null ||
                Array.IndexOf(new[] { "Waiting", "Applying", "Committed", "RolledBack" }, Journal.State) < 0)
                throw new InvalidDataException("更新恢复记录不合法，请保留 .update 目录。");
            string version = UpdateVersion.Parse(Journal.Version).ToString(3);
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var op in Journal.Operations)
            {
                bool dataCopy = op != null && (op.Path == "defaults/" + version + "/words.txt" || op.Path == "defaults/" + version + "/情景题库.txt");
                if (op == null || (!UpdatePaths.IsPayload(op.Path) && op.Path != "update.json" && !dataCopy) || !paths.Add(op.Path) ||
                    !Regex.IsMatch(op.Source ?? "", @"^(files/\d+|manifest\.json)$") || !Regex.IsMatch(op.Hash ?? "", "^[a-fA-F0-9]{64}$") ||
                    (op.HadOriginal && !Regex.IsMatch(op.OriginalHash ?? "", "^[a-fA-F0-9]{64}$")))
                    throw new InvalidDataException("更新恢复路径不合法。");
                UpdatePaths.Within(_root, op.Path);
            }
        }

        /// <summary>就绪记录先于关闭启动器写入；此时尚未替换任何正式文件。</summary>
        internal void Begin(string stage, string version)
        {
            if (File.Exists(_journalPath)) throw new IOException("上一次更新尚未恢复。");
            if (!Regex.IsMatch(stage ?? "", "^work-[a-f0-9]{32}$")) throw new InvalidDataException("暂存目录不合法。");
            Journal = new UpdateJournal { Stage = stage, Version = UpdateVersion.Parse(version).ToString(3), State = "Waiting" };
            Save();
        }

        /// <summary>按旧默认内容决定是否升级数据；无法识别的本地内容一律保留。</summary>
        private void BuildOperations(UpdateManifest manifest)
        {
            var baseline = UpdateStorage.Baseline(_root);
            var oldHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (baseline != null) foreach (var file in baseline.Files) oldHashes[file.Path] = file.Sha256;
            for (int i = 0; i < manifest.Files.Count; i++)
            {
                var file = manifest.Files[i];
                UpdateStorage.Verify(StagePath("files/" + i), file);
                string path = file.Path;
                string target = UpdatePaths.Within(_root, path);
                string oldHash;
                if (UpdatePaths.IsData(path) && File.Exists(target) &&
                    (!oldHashes.TryGetValue(path, out oldHash) || !string.Equals(UpdateStorage.Hash(target), oldHash, StringComparison.OrdinalIgnoreCase)))
                {
                    Journal.Preserved.Add(path);
                    path = "defaults/" + Journal.Version + "/" + path;
                    target = UpdatePaths.Within(_root, path);
                    // 重试时不覆盖用户已编辑的新版副本，留给用户自行处理。
                    if (File.Exists(target))
                    {
                        if (!string.Equals(UpdateStorage.Hash(target), file.Sha256, StringComparison.OrdinalIgnoreCase))
                            throw new IOException("新版默认文件已存在且被修改，请先另存：" + path);
                        continue;
                    }
                }
                AddOperation(path, "files/" + i, file.Sha256);
            }
            AddOperation("update.json", "manifest.json", UpdateStorage.Hash(StagePath("manifest.json")));
        }

        /// <summary>保存原始内容指纹，替换前检测外部编辑，避免覆盖新产生的用户修改。</summary>
        private void AddOperation(string path, string source, string hash)
        {
            string target = UpdatePaths.Within(_root, path);
            bool exists = File.Exists(target);
            Journal.Operations.Add(new UpdateOperation { Path = path, Source = source, Hash = hash,
                HadOriginal = exists, OriginalHash = exists ? UpdateStorage.Hash(target) : null });
        }

        /// <summary>只能在持有安装锁且练习进程均已退出后调用；故障注入仅供隔离测试使用。</summary>
        internal void Apply(Action<int> afterWrite)
        {
            var manifest = UpdateStorage.Read<UpdateManifest>(StagePath("manifest.json"));
            UpdateStorage.Validate(manifest);
            if (UpdateVersion.Parse(manifest.Version).ToString(3) != Journal.Version) throw new InvalidDataException("更新版本不一致。");
            BuildOperations(manifest);
            Journal.State = "Applying";
            Save();
            for (int i = 0; i < Journal.Operations.Count; i++)
            {
                var op = Journal.Operations[i];
                string target = UpdatePaths.Within(_root, op.Path);
                bool exists = File.Exists(target);
                if (exists != op.HadOriginal || (exists && !string.Equals(UpdateStorage.Hash(target), op.OriginalHash, StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("安装前文件发生变化，已停止更新：" + op.Path);
                if (exists)
                {
                    CopyFlushed(target, StagePath("backup/" + i));
                    if (UpdateStorage.Hash(StagePath("backup/" + i)) != op.OriginalHash) throw new IOException("备份校验失败：" + op.Path);
                }
                op.Prepared = true;
                Save();
                ReplaceFrom(StagePath(op.Source), target, op.Hash);
                if (afterWrite != null) afterWrite(i);
            }
            Journal.State = "Committed";
            try { Save(); }
            catch { Journal.State = "Applying"; throw; }
        }

        /// <summary>恢复可重复执行；若发现未知的新内容则保留记录，绝不覆盖用户的新文件。</summary>
        internal void Rollback()
        {
            if (Journal.State == "Committed" || Journal.State == "RolledBack") return;
            for (int i = Journal.Operations.Count - 1; i >= 0; i--)
            {
                var op = Journal.Operations[i];
                if (!op.Prepared) continue;
                string target = UpdatePaths.Within(_root, op.Path);
                string currentHash = File.Exists(target) ? UpdateStorage.Hash(target) : null;
                if (op.HadOriginal && currentHash == op.OriginalHash) continue;
                if (currentHash != null && !string.Equals(currentHash, op.Hash, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("文件在更新后被修改，已保留备份并停止自动恢复：" + op.Path);
                if (op.HadOriginal) ReplaceFrom(StagePath("backup/" + i), target, op.OriginalHash);
                else if (File.Exists(target)) File.Delete(target);
            }
            Journal.State = "RolledBack";
            Save();
        }

        /// <summary>终态记录先清除，再清理备份；清理失败不影响已提交或已恢复的程序。</summary>
        internal void Finish()
        {
            if (Journal.State != "Committed" && Journal.State != "RolledBack") throw new InvalidOperationException("更新尚未结束。");
            File.Delete(_journalPath);
            try { UpdatePaths.DeleteStage(_root, Journal.Stage); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        /// <summary>所有临时资源都从已验证的事务目录寻址。</summary>
        private string StagePath(string relative) { return UpdatePaths.Within(_root, ".update/" + Journal.Stage + "/" + relative); }

        /// <summary>每个状态变更在对应文件操作之前持久化。</summary>
        private void Save() { UpdateStorage.Write(_journalPath, Journal); }

        /// <summary>备份、待替换副本必须刷盘后才允许推进事务。</summary>
        private static void CopyFlushed(string source, string target)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target));
            using (var input = File.OpenRead(source))
            using (var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
            { input.CopyTo(output); output.Flush(true); }
        }

        /// <summary>使用同卷临时文件和原子替换；覆盖失败时原文件仍然存在。</summary>
        private void ReplaceFrom(string source, string target, string hash)
        {
            string temp = StagePath("apply.tmp");
            CopyFlushed(source, temp);
            if (!string.Equals(UpdateStorage.Hash(temp), hash, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("待安装文件校验失败。");
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target));
            if (File.Exists(target)) File.Replace(temp, target, null);
            else File.Move(temp, target);
        }
    }

    /// <summary>只等待当前安装目录中的练习进程，不关闭其他目录的程序，也不强制杀进程。</summary>
    internal static class UpdateProcesses
    {
        /// <summary>路径读取失败的同名进程按仍在使用处理，宁可等待也不冒险覆盖。</summary>
        internal static List<string> Running(string root)
        {
            var result = new List<string>();
            foreach (string name in new[] { "PracticeToolkit", "PinyinPractice", "ArithmeticPractice", "ScenarioMathPractice", "PracticeKokoro" })
            {
                string expected = System.IO.Path.Combine(System.IO.Path.GetFullPath(root), name + ".exe");
                foreach (var process in Process.GetProcessesByName(name))
                    using (process)
                    {
                        try
                        {
                            if (!process.HasExited && string.Equals(process.MainModule.FileName, expected, StringComparison.OrdinalIgnoreCase))
                                result.Add(name);
                        }
                        catch (InvalidOperationException) { }
                        catch (System.ComponentModel.Win32Exception) { result.Add(name + "（无法确认路径）"); }
                    }
            }
            return result;
        }
    }
}
