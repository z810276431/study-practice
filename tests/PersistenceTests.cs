using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows.Forms;

/// <summary>仅在 test.cmd 的隔离目录验证配置往返与题库回退，不改使用者的个人设置或题库。</summary>
internal static class PersistenceTests
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly string Root = AppDomain.CurrentDomain.BaseDirectory;
    private static int _checks;

    /// <summary>与真实启动相同地构造窗口；切换工作目录，确保配置仍定位到程序目录。</summary>
    [STAThread]
    private static int Main()
    {
        string previousDirectory = Environment.CurrentDirectory;
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        try
        {
            if (!new DirectoryInfo(Root).Name.StartsWith("test-run-", StringComparison.Ordinal))
                throw new InvalidOperationException("请通过 test.cmd 在隔离目录运行此测试。");
            Environment.CurrentDirectory = Path.GetTempPath();
            TestArithmetic();
            TestScenario();
            TestPinyin();
            TestInvalidConfiguration();
            TestWriteFailure();
            TestBankFallback();
            Console.WriteLine("PERSISTENCE TESTS: PASS (" + _checks + " checks)");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("PERSISTENCE TESTS: FAIL\n" + ex);
            return 1;
        }
        finally { Environment.CurrentDirectory = previousDirectory; }
    }

    /// <summary>保存四个确认值，取消预览不落盘，重建窗口还原设置但不还原进度。</summary>
    private static void TestArithmetic()
    {
        File.Delete(Config("arithmetic"));
        using (var form = new ArithmeticPractice.ArithmeticForm())
        {
            Show(form);
            Assert(Index(form, "_operationBox") == 0 && Index(form, "_levelBox") == 0
                && Index(form, "_rangeBox") == 1, "missing arithmetic configuration uses defaults");
            Confirm(form, "_levelBox", 2);
            Confirm(form, "_operationBox", 4);
            Confirm(form, "_operandCountBox", 2);
            Confirm(form, "_rangeBox", 2);
            string saved = File.ReadAllText(Config("arithmetic"), Encoding.UTF8);
            Assert(saved.Contains("operation=Division") && saved.Contains("level=Advanced")
                && saved.Contains("operandCount=5") && saved.Contains("range=100"), "arithmetic settings saved as readable business values");
            var box = Field<ComboBox>(form, "_operationBox");
            box.Focus(); box.SelectedIndex = 1;
            Assert(File.ReadAllText(Config("arithmetic"), Encoding.UTF8) == saved, "unconfirmed preview does not persist");
            Field<TextBox>(form, "_answerBox").Focus();
            Assert(box.SelectedIndex == 4 && File.ReadAllText(Config("arithmetic"), Encoding.UTF8) == saved, "cancelled preview keeps saved settings");
            form.Close();
        }
        using (var form = new ArithmeticPractice.ArithmeticForm())
        {
            Show(form);
            Assert(Index(form, "_operationBox") == 4 && Index(form, "_levelBox") == 2
                && Index(form, "_operandCountBox") == 2 && Index(form, "_rangeBox") == 2, "arithmetic restart restores all four settings");
            Assert(Field<int>(form, "_questionNumber") == 1 && Field<int>(form, "_correctCount") == 0
                && Field<ArithmeticPractice.ArithmeticProblem>(form, "_current").Numbers.Length == 5, "first question uses restored settings with fresh progress");
            Confirm(form, "_levelBox", 0);
            form.Close();
        }
        using (var form = new ArithmeticPractice.ArithmeticForm())
        {
            Show(form);
            Assert(!Field<ComboBox>(form, "_rangeBox").Enabled && !Field<ComboBox>(form, "_operandCountBox").Enabled
                && Index(form, "_rangeBox") == 2 && Index(form, "_operandCountBox") == 2, "disabled controls retain saved values on restart");
            Confirm(form, "_levelBox", 2);
            Assert(Field<ComboBox>(form, "_rangeBox").Enabled && Field<ComboBox>(form, "_operandCountBox").Enabled, "restored dependent controls re-enable correctly");
            form.Close();
        }
    }

    /// <summary>情景设置使用独立文件，确认、重启后不改变算术配置。</summary>
    private static void TestScenario()
    {
        string arithmetic = File.ReadAllText(Config("arithmetic"), Encoding.UTF8);
        using (var form = new ScenarioMathPractice.ScenarioForm())
        {
            Show(form);
            Confirm(form, "_levelBox", 2);
            Confirm(form, "_categoryBox", 3);
            Confirm(form, "_rangeBox", 0);
            form.Close();
        }
        using (var form = new ScenarioMathPractice.ScenarioForm())
        {
            Show(form);
            Assert(Index(form, "_categoryBox") == 3 && Index(form, "_levelBox") == 2 && Index(form, "_rangeBox") == 0,
                "scenario restart restores category, level and range");
            Assert(Field<ScenarioMathPractice.ScenarioProblem>(form, "_current") != null
                && Field<int>(form, "_questionNumber") == 1, "scenario first question uses restored settings");
            Assert(Field<List<ScenarioMathPractice.ScenarioItem>>(form, "_items").Count == 100, "external bank loads 100 scenarios");
            Assert(File.ReadAllText(Config("arithmetic"), Encoding.UTF8) == arithmetic, "scenario configuration never overwrites arithmetic");
            form.Close();
        }
    }

    /// <summary>拼音随机开关的两个值都能在首题前恢复，配置不依赖启动工作目录。</summary>
    private static void TestPinyin()
    {
        using (var form = new PinyinPractice.MainForm())
        {
            Show(form);
            Field<CheckBox>(form, "_randomCheck").Checked = false;
            form.Close();
        }
        using (var form = new PinyinPractice.MainForm())
        {
            Show(form);
            Assert(!Field<CheckBox>(form, "_randomCheck").Checked && !Field<bool>(form, "_randomOrder"), "pinyin ordered mode survives restart");
            Field<CheckBox>(form, "_randomCheck").Checked = true;
            form.Close();
        }
        using (var form = new PinyinPractice.MainForm())
        {
            Show(form);
            Assert(Field<CheckBox>(form, "_randomCheck").Checked && Field<bool>(form, "_randomOrder"), "pinyin random mode survives restart");
            form.Close();
        }
        Assert(File.Exists(Config("pinyin")), "configuration is created beneath executable directory despite different working directory");
    }

    /// <summary>逐字段回退，合法值不受其他损坏字段影响；整份损坏也不会阻止启动。</summary>
    private static void TestInvalidConfiguration()
    {
        File.WriteAllText(Config("arithmetic"), "operation=99\r\nlevel=Advanced\r\noperandCount=6\r\nrange=-10\r\nbad line\r\n", Encoding.UTF8);
        using (var form = new ArithmeticPractice.ArithmeticForm())
        {
            Show(form);
            Assert(Index(form, "_operationBox") == 0 && Index(form, "_levelBox") == 2
                && Index(form, "_operandCountBox") == 0 && Index(form, "_rangeBox") == 1, "invalid arithmetic values fall back independently");
            form.Close();
        }
        File.WriteAllText(Config("scenario"), "category=unknown\r\nlevel=Intermediate\r\nrange=999\r\n", Encoding.UTF8);
        using (var form = new ScenarioMathPractice.ScenarioForm())
        {
            Show(form);
            Assert(Index(form, "_categoryBox") == 0 && Index(form, "_levelBox") == 1 && Index(form, "_rangeBox") == 1,
                "invalid scenario fields fall back while preserving valid level");
            form.Close();
        }
        File.WriteAllText(Config("pinyin"), "randomOrder=invalid", Encoding.UTF8);
        using (var form = new PinyinPractice.MainForm())
        {
            Show(form);
            Assert(Field<CheckBox>(form, "_randomCheck").Checked, "invalid boolean falls back to random mode");
            form.Close();
        }
        File.WriteAllText(Config("scenario"), "损坏的内容，没有键值对", Encoding.UTF8);
        using (var form = new ScenarioMathPractice.ScenarioForm())
        {
            Show(form);
            Assert(Index(form, "_categoryBox") == 0 && Index(form, "_levelBox") == 0 && Index(form, "_rangeBox") == 1, "malformed configuration uses complete defaults");
            form.Close();
        }
    }

    /// <summary>模拟目录不可用，失败不应中断练习，原有配置内容必须保持完整。</summary>
    private static void TestWriteFailure()
    {
        string path = Config("arithmetic");
        string saved = File.ReadAllText(path, Encoding.UTF8);
        File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);
        try
        {
            using (var form = new ArithmeticPractice.ArithmeticForm())
            {
                Show(form);
                Confirm(form, "_operationBox", 1);
                Assert(File.ReadAllText(path, Encoding.UTF8) == saved, "failed atomic save preserves existing file");
                Assert(Field<object>(form, "_current") != null && Field<Label>(form, "_statusLabel").Text.Contains("保存配置失败"),
                    "write failure shows a nonblocking status and leaves practice usable");
                form.Close();
            }
        }
        finally { File.SetAttributes(path, FileAttributes.Normal); }
        Assert(Directory.GetFiles(Path.Combine(Root, "conf"), "*.tmp").Length == 0, "failed writes clean their temporary files");
    }

    /// <summary>暂时移开测试目录里的外部题库，验证发布的程序自带同一批百题。</summary>
    private static void TestBankFallback()
    {
        string bank = Path.Combine(Root, "情景题库.txt"), backup = bank + ".test-backup";
        File.Move(bank, backup);
        try
        {
            using (var form = new ScenarioMathPractice.ScenarioForm())
            {
                Show(form);
                var items = Field<List<ScenarioMathPractice.ScenarioItem>>(form, "_items");
                Assert(items.Count == 100 && Field<object>(form, "_current") != null, "missing external bank falls back to 100 embedded scenarios");
                var expected = ScenarioMathPractice.ScenarioBank.Parse(File.ReadAllText(backup, Encoding.UTF8), new List<string>(), new List<string>());
                bool same = items.Count == expected.Count;
                for (int i = 0; same && i < items.Count; i++)
                    same = items[i].Text == expected[i].Text && items[i].Expression == expected[i].Expression && items[i].Category == expected[i].Category;
                Assert(same, "embedded and shipped external banks match exactly");
                form.Close();
            }
        }
        finally { File.Move(backup, bank); }
    }

    /// <summary>禁止测试发声，但保留真实控件句柄与启动事件。</summary>
    private static void Show(Form form)
    {
        form.GetType().GetField("_speechOk", PrivateInstance).SetValue(form, false);
        form.Show();
        Application.DoEvents();
    }

    /// <summary>通过正式确认入口保存设置，模拟回车、鼠标和快捷键共同的应用流程。</summary>
    private static void Confirm(object form, string field, int index)
    {
        object box = Field<object>(form, field);
        box.GetType().GetMethod("ConfirmSelection").Invoke(box, new object[] { index });
        Application.DoEvents();
    }

    /// <summary>索引检查仅用于已恢复或已确认的控件状态。</summary>
    private static int Index(object form, string field) { return Field<ComboBox>(form, field).SelectedIndex; }

    /// <summary>使用真实程序目录定位每个工具的独立配置文件。</summary>
    private static string Config(string tool) { return Path.Combine(Root, "conf", tool + ".ini"); }

    /// <summary>延续现有窗口测试的反射方式读取内部状态。</summary>
    private static T Field<T>(object owner, string name) { return (T)owner.GetType().GetField(name, PrivateInstance).GetValue(owner); }

    /// <summary>失败时报告具体的持久化约束。</summary>
    private static void Assert(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
        _checks++;
        Console.WriteLine("PASS: " + name);
    }
}
