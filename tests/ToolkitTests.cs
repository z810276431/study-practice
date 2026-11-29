using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using PracticeToolkit;

internal static class ToolkitTests
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static int _checks;

    [STAThread]
    private static int Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        try
        {
            using (var form = new ToolkitForm())
            {
                SetField(form, "_speechOk", false);
                SetField(form, "_checkOnShown", false);
                form.Show();
                Application.DoEvents();
                var pinyin = Field<Button>(form, "_pinyinButton");
                var arithmetic = Field<Button>(form, "_arithmeticButton");
                Assert(pinyin.Text.Contains("拼音打字练习"), "launcher exposes pinyin practice option");
                Assert(arithmetic.Text.Contains("数学加减乘除算术练习"), "launcher exposes arithmetic practice option");
                Assert(string.Equals(Convert.ToString(pinyin.Tag), "PinyinPractice.exe", StringComparison.Ordinal),
                    "pinyin option targets independent executable");
                Assert(string.Equals(Convert.ToString(arithmetic.Tag), "ArithmeticPractice.exe", StringComparison.Ordinal),
                    "arithmetic option targets independent executable");
                Assert(File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, Convert.ToString(pinyin.Tag))),
                    "pinyin executable is beside launcher");
                Assert(File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, Convert.ToString(arithmetic.Tag))),
                    "arithmetic executable is beside launcher");
                Assert(form.AcceptButton == null && form.CancelButton != null, "launcher uses normal button Space/Enter behavior and supports Escape");
                var updates = Field<Control>(form, "_updates");
                Assert(updates.AccessibleName.Contains("更新"), "launcher exposes accessible update area");
                Assert(Field<Button>(updates, "_check").Text.Contains("检查更新"), "launcher exposes manual update check");

                int pinyinBefore = RunningProcessCount("PinyinPractice");
                pinyin.Focus();
                Assert(pinyin.Focused, "pinyin option receives keyboard focus");
                pinyin.PerformClick();
                Assert(WaitForProcessCount("PinyinPractice", pinyinBefore + 1), "pinyin launcher option starts independent pinyin process");
                StopNewProcesses("PinyinPractice", pinyinBefore);

                int arithmeticBefore = RunningProcessCount("ArithmeticPractice");
                arithmetic.Focus();
                Assert(arithmetic.Focused, "arithmetic option receives keyboard focus");
                arithmetic.PerformClick();
                Assert(WaitForProcessCount("ArithmeticPractice", arithmeticBefore + 1), "arithmetic launcher option starts independent arithmetic process");
                StopNewProcesses("ArithmeticPractice", arithmeticBefore);
                using (var bitmap = new System.Drawing.Bitmap(form.Width, form.Height))
                { form.DrawToBitmap(bitmap, new System.Drawing.Rectangle(0, 0, form.Width, form.Height)); bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "toolkit-layout-test.png")); }
                Field<Button>(updates, "_install").Visible = true;
                Field<Button>(updates, "_later").Visible = true;
                var notes = Field<TextBox>(updates, "_notes");
                notes.Text = "新版本更新说明。\r\n词库、题库及键盘操作改进。"; notes.Visible = true;
                Field<Label>(updates, "_status").Text = "发现新版本 9.9.9，可选择立即更新或稍后。";
                Application.DoEvents();
                using (var bitmap = new System.Drawing.Bitmap(form.Width, form.Height))
                { form.DrawToBitmap(bitmap, new System.Drawing.Rectangle(0, 0, form.Width, form.Height)); bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "toolkit-offer-layout-test.png")); }
                Assert(Field<Button>(form, "_scenarioButton").Height >= 80, "release notes do not clip scenario button description");
                Assert(pinyin.Bottom <= arithmetic.Top && arithmetic.Bottom <= Field<Button>(form, "_scenarioButton").Top, "expanded updates do not overlap practice buttons");
                var scenario = Field<Button>(form, "_scenarioButton");
                Assert(scenario.Height >= scenario.GetPreferredSize(new System.Drawing.Size(scenario.Width, 0)).Height, "scenario description fits expanded update layout");
                form.Size = form.MinimumSize;
                Application.DoEvents();
                Assert(pinyin.Bottom <= arithmetic.Top && arithmetic.Bottom <= Field<Button>(form, "_scenarioButton").Top, "minimum window keeps tools in separate rows");
                Assert(scenario.Height >= scenario.GetPreferredSize(new System.Drawing.Size(scenario.Width, 0)).Height, "scenario description fits minimum window");
                Field<Button>(updates, "_check").Focus(); Application.DoEvents();
                Assert(Field<Button>(updates, "_check").Focused, "minimum window scrolls keyboard focus to update actions");
                form.Close();
            }
            Console.WriteLine("TOOLKIT TESTS: PASS (" + _checks + " checks)");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("TOOLKIT TESTS: FAIL\n" + ex);
            return 1;
        }
    }

    private static int RunningProcessCount(string processName)
    {
        return Process.GetProcessesByName(processName).Length;
    }

    private static bool WaitForProcessCount(string processName, int target)
    {
        for (int i = 0; i < 30; i++)
        {
            Application.DoEvents();
            if (RunningProcessCount(processName) >= target) return true;
            Thread.Sleep(100);
        }
        return false;
    }

    private static void StopNewProcesses(string processName, int keepCount)
    {
        var processes = Process.GetProcessesByName(processName);
        Array.Sort(processes, delegate(Process a, Process b) { return b.StartTime.CompareTo(a.StartTime); });
        int toStop = Math.Max(0, processes.Length - keepCount);
        for (int i = 0; i < toStop; i++)
        {
            try
            {
                if (!processes[i].CloseMainWindow()) processes[i].Kill();
                if (!processes[i].WaitForExit(2000)) processes[i].Kill();
            }
            catch { }
        }
    }

    private static T Field<T>(object owner, string name)
    {
        return (T)owner.GetType().GetField(name, PrivateInstance).GetValue(owner);
    }

    private static void SetField(object owner, string name, object value)
    {
        owner.GetType().GetField(name, PrivateInstance).SetValue(owner, value);
    }

    private static void Assert(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
        _checks++;
        Console.WriteLine("PASS: " + name);
    }
}
