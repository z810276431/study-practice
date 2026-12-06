using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace PracticeControls
{
    /// <summary>三个练习工具共用的便携配置：只读写程序目录 conf 中各自的 UTF-8 INI 文件。</summary>
    internal sealed class PracticeSettings
    {
        private readonly string _path;
        private readonly SortedDictionary<string, string> _values = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string Error { get; private set; }

        /// <summary>读取独立工具的配置；文件缺失、内容损坏或读取失败时由各字段回退到默认值。</summary>
        public PracticeSettings(string tool)
        {
            _path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "conf", tool + ".ini");
            try
            {
                if (!File.Exists(_path)) return;
                foreach (string line in File.ReadAllLines(_path, Encoding.UTF8))
                {
                    string trimmed = line.Trim();
                    if (trimmed.Length == 0 || trimmed.StartsWith("#") || trimmed.StartsWith(";")) continue;
                    int split = trimmed.IndexOf('=');
                    if (split <= 0) continue;
                    _values[trimmed.Substring(0, split).Trim()] = trimmed.Substring(split + 1).Trim();
                }
            }
            catch (IOException ex) { Error = "读取配置失败：" + ex.Message; }
            catch (UnauthorizedAccessException ex) { Error = "读取配置失败：" + ex.Message; }
        }

        /// <summary>枚举只接受已定义的值，未知或越界配置不会传到出题逻辑。</summary>
        public T GetEnum<T>(string key, T fallback) where T : struct
        {
            string value;
            T result;
            return _values.TryGetValue(key, out value) && Enum.TryParse<T>(value, true, out result)
                && Enum.IsDefined(typeof(T), result) ? result : fallback;
        }

        /// <summary>整数必须属于界面允许的选项，防止手工编辑配置引入不支持的范围或数量。</summary>
        public int GetChoice(string key, int fallback, params int[] choices)
        {
            string value;
            int result;
            return _values.TryGetValue(key, out value) && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out result)
                && Array.IndexOf(choices, result) >= 0 ? result : fallback;
        }

        /// <summary>布尔配置使用 true/false，无法识别时保留默认开关状态。</summary>
        public bool GetBoolean(string key, bool fallback)
        {
            string value;
            bool result;
            return _values.TryGetValue(key, out value) && bool.TryParse(value, out result) ? result : fallback;
        }

        /// <summary>文本字段保持原值；缺失时使用调用方提供的默认值。</summary>
        public string GetString(string key, string fallback)
        {
            string value;
            return _values.TryGetValue(key, out value) ? value : fallback;
        }

        /// <summary>写入已经确认的业务值；枚举保存名称，便于用户查看和手工修改。</summary>
        public void Set(string key, object value)
        {
            _values[key] = Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        /// <summary>仅移除调用方明确废弃的设置，不影响同文件内其他字段。</summary>
        public bool Remove(string key) { return _values.Remove(key); }

        /// <summary>同目录临时文件完成后原子替换，避免中途退出留下半份配置；失败仅返回提示。</summary>
        public bool Save()
        {
            string temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path));
                var text = new StringBuilder("# 已确认的练习设置；启动时自动读取。\r\n");
                foreach (var pair in _values) text.Append(pair.Key).Append('=').Append(pair.Value).Append("\r\n");
                File.WriteAllText(temporary, text.ToString(), new UTF8Encoding(true));
                if (File.Exists(_path)) File.Replace(temporary, _path, null);
                else File.Move(temporary, _path);
                Error = null;
                return true;
            }
            catch (IOException ex) { Error = "保存配置失败：" + ex.Message; return false; }
            catch (UnauthorizedAccessException ex) { Error = "保存配置失败：" + ex.Message; return false; }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
