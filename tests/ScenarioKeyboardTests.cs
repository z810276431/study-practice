using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using ScenarioMathPractice;

internal static class ScenarioKeyboardTests
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static int _checks;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    [STAThread]
    private static int Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        try
        {
            using (var form = new ScenarioForm())
            {
                SetField(form, "_speechOk", false);
                form.Show();
                Application.DoEvents();

                var input = Field<TextBox>(form, "_answerBox");
                var replay = Field<Button>(form, "_replayButton");
                var statistics = Field<Button>(form, "_statisticsButton");
                var category = Field<ComboBox>(form, "_categoryBox");
                var level = Field<ComboBox>(form, "_levelBox");
                var range = Field<ComboBox>(form, "_rangeBox");
                var question = Field<Label>(form, "_questionLabel");
                var status = Field<Label>(form, "_statusLabel");

                Assert(category.Items.Count == 6 && category.SelectedIndex == 0, "category offers all, add, sub, mul, div and mixed");
                Assert(level.Items.Count == 3 && level.SelectedIndex == 0, "level offers beginner, intermediate and advanced");
                Assert(range.Items.Count == 3 && range.SelectedIndex == 1, "range defaults to within twenty");

                // 初级题目应为单步情景（内置题库保证存在）。
                Assert(question.Text != "（等待出题）" && question.Text.IndexOf('（') != 0, "first scenario problem is shown");
                Assert(question.Text.IndexOf('{') < 0, "scenario text has placeholders filled");

                // 统计按当前练习中首次有效提交过的不同题目计数，错误次数按每次有效错误提交累计。
                Assert(Field<int>(form, "_attemptedProblemCount") == 0, "scenario statistics start at zero");
                var trackedProblem = Field<ScenarioProblem>(form, "_current");
                input.Text = (trackedProblem.Answer == 0 ? 1 : trackedProblem.Answer + 1).ToString();
                Assert(KeyMessage(input, Keys.Enter), "first wrong scenario answer is consumed");
                Assert(Field<int>(form, "_attemptedProblemCount") == 1 && Field<int>(form, "_wrongCount") == 1,
                    "first valid wrong answer counts one problem and one error");
                input.Text = (trackedProblem.Answer == 0 ? 1 : trackedProblem.Answer + 1).ToString();
                Assert(KeyMessage(input, Keys.Enter), "repeated wrong scenario answer is consumed");
                Assert(Field<int>(form, "_attemptedProblemCount") == 1 && Field<int>(form, "_wrongCount") == 2,
                    "repeated wrong answer adds an error but not another problem");
                input.Text = trackedProblem.Answer.ToString();
                Assert(KeyMessage(input, Keys.Enter), "correct retry for scenario answer is consumed");
                Assert(Field<int>(form, "_attemptedProblemCount") == 1 && Field<int>(form, "_wrongCount") == 2,
                    "correct retry does not duplicate the problem count");

                var nextProblem = Field<ScenarioProblem>(form, "_current");
                input.Text = (nextProblem.Answer == 0 ? 1 : nextProblem.Answer + 1).ToString();
                Assert(KeyMessage(input, Keys.Enter), "next scenario wrong answer is consumed");
                Assert(Field<int>(form, "_attemptedProblemCount") == 2 && Field<int>(form, "_wrongCount") == 3,
                    "next problem increases total count");
                int attemptedBeforeInvalid = Field<int>(form, "_attemptedProblemCount");
                int wrongBeforeInvalid = Field<int>(form, "_wrongCount");
                foreach (string invalid in new[] { string.Empty, "not-an-integer" })
                {
                    input.Text = invalid;
                    Assert(KeyMessage(input, Keys.Enter), "invalid scenario answer is consumed");
                }
                Assert(Field<int>(form, "_attemptedProblemCount") == attemptedBeforeInvalid && Field<int>(form, "_wrongCount") == wrongBeforeInvalid,
                    "empty and invalid answers do not count");
                Call(form, "NewProblem", true);
                Assert(Field<int>(form, "_attemptedProblemCount") == attemptedBeforeInvalid,
                    "skipping a scenario problem does not count");

                // 统计按钮和纯 F1 不换题、不提交、不改输入，并让状态文本可访问。
                string questionBeforeStatistics = question.Text;
                input.Text = "1234";
                input.Select(2, 1);
                string expectedStatistics = "当前做题总数 " + attemptedBeforeInvalid + " 题，当前错误次数 " + wrongBeforeInvalid + " 次。";
                statistics.PerformClick();
                Assert(input.Focused && input.Text == "1234" && input.SelectionStart == 2 && input.SelectionLength == 1,
                    "scenario statistics button preserves answer selection");
                Assert(Field<ScenarioProblem>(form, "_current") != null && question.Text == questionBeforeStatistics,
                    "scenario statistics button keeps current problem");
                Assert(status.Text == expectedStatistics && status.AccessibleName == expectedStatistics,
                    "scenario statistics status is accessible without speech");
                input.Select(1, 2);
                Assert(KeyMessage(input, Keys.F1), "plain F1 is consumed by scenario form");
                Assert(input.Text == "1234" && input.SelectionStart == 1 && input.SelectionLength == 2 &&
                    status.Text == expectedStatistics && status.AccessibleName == expectedStatistics,
                    "scenario F1 preserves answer selection and accessible status");
                category.Focus();
                int categoryBeforeStatistics = category.SelectedIndex;
                Assert(KeyMessage(category, Keys.F1) && category.Focused && category.SelectedIndex == categoryBeforeStatistics,
                    "scenario F1 does not steal focus from settings");
                input.Focus(); input.Text = "1234"; input.Select(1, 2);
                var modifiedF1 = new KeyEventArgs(Keys.Control | Keys.F1);
                Call(form, "ScenarioForm_KeyDown", form, modifiedF1);
                Assert(!modifiedF1.SuppressKeyPress && input.Text == "1234" && input.SelectionStart == 1 && input.SelectionLength == 2,
                    "modified F1 does not trigger scenario statistics");

                // 普通重新加载保留已有计数；设置确认改变会同步清零。
                Call(form, "LoadBank", true);
                Call(form, "NewProblem", true);
                Assert(Field<int>(form, "_attemptedProblemCount") == attemptedBeforeInvalid && Field<int>(form, "_wrongCount") == wrongBeforeInvalid,
                    "ordinary scenario reload preserves statistics");
                DropdownKeyboardChecks.Confirm(category, 1);
                Application.DoEvents();
                Assert(Field<int>(form, "_attemptedProblemCount") == 0 && Field<int>(form, "_wrongCount") == 0,
                    "scenario setting change resets statistics");

                // 内置题库的混合初级没有模板，统计在无题状态也应可用。
                DropdownKeyboardChecks.Confirm(category, 5);
                DropdownKeyboardChecks.Confirm(level, 0);
                Application.DoEvents();
                Assert(Field<ScenarioProblem>(form, "_current") == null, "scenario can enter no-problem state");
                Call(form, "ShowStatistics", false);
                Assert(status.Text == "当前做题总数 0 题，当前错误次数 0 次。" && status.AccessibleName == status.Text,
                    "scenario statistics is safe with no available problem");
                DropdownKeyboardChecks.Confirm(category, 0);
                Application.DoEvents();

                // 切换级别与类别仍能出题。
                DropdownKeyboardChecks.Confirm(level, 1);
                Application.DoEvents();
                Assert(Field<ScenarioProblem>(form, "_current") != null, "intermediate produces problems");
                DropdownKeyboardChecks.Confirm(level, 2);
                Application.DoEvents();
                Assert(Field<ScenarioProblem>(form, "_current") != null, "advanced produces problems");
                DropdownKeyboardChecks.Confirm(level, 0);
                DropdownKeyboardChecks.Confirm(category, 3); // 乘法
                Application.DoEvents();
                Assert(Field<ScenarioProblem>(form, "_current") != null, "multiplication category produces problems");
                Assert(!range.Enabled, "beginner multiplication category disables range selector");
                DropdownKeyboardChecks.Confirm(category, 4); // 除法
                Application.DoEvents();
                Assert(Field<ScenarioProblem>(form, "_current") != null, "division category produces problems");
                Assert(!range.Enabled, "beginner division category disables range selector");
                DropdownKeyboardChecks.Confirm(category, 2); // 减法
                Application.DoEvents();
                Assert(range.Enabled, "subtraction category re-enables range selector");
                DropdownKeyboardChecks.Confirm(level, 1); // 中级
                DropdownKeyboardChecks.Confirm(category, 3); // 乘法
                Application.DoEvents();
                Assert(Field<ScenarioProblem>(form, "_current") != null, "intermediate multiplication produces problems");
                Assert(range.Enabled, "intermediate multiplication links range selector");
                DropdownKeyboardChecks.Confirm(level, 0);
                DropdownKeyboardChecks.Confirm(category, 0);

                // F5 保留输入与光标。
                var current = Field<ScenarioProblem>(form, "_current");
                input.Text = "12";
                input.Select(1, 0);
                Assert(KeyMessage(input, Keys.F5), "F5 is consumed by scenario form");
                Assert(input.Text == "12" && input.SelectionStart == 1 && input.SelectionLength == 0,
                    "F5 preserves scenario answer and caret");
                SendMessage(input.Handle, 0x0102, new IntPtr('3'), IntPtr.Zero);
                Assert(input.Text == "132", "typing after scenario F5 uses preserved caret");

                replay.Focus();
                replay.PerformClick();
                Assert(input.Focused && input.SelectionStart == 2 && input.SelectionLength == 0,
                    "scenario replay button preserves caret");

                // 提交正确答案进入下一题；错误答案留在原题并全选。
                foreach (Keys key in new[] { Keys.Enter, Keys.Space })
                {
                    current = Field<ScenarioProblem>(form, "_current");
                    int before = Field<int>(form, "_questionNumber");
                    input.Text = current.Answer.ToString();
                    input.Select(input.TextLength, 0);
                    Assert(KeyMessage(input, key), key + " is consumed for scenario answer");
                    Assert(Field<int>(form, "_questionNumber") == before + 1 && input.Text == string.Empty,
                        key + " correct answer opens one new scenario problem");
                    Assert(Field<int>(form, "_correctCount") > 0, key + " increments correct count");

                    current = Field<ScenarioProblem>(form, "_current");
                    before = Field<int>(form, "_questionNumber");
                    input.Text = (current.Answer == 0 ? 1 : current.Answer + 1).ToString();
                    Assert(KeyMessage(input, key), key + " wrong scenario answer is consumed");
                    Assert(Field<int>(form, "_questionNumber") == before && Field<int>(form, "_wrongCount") > 0,
                        key + " wrong answer stays on same scenario problem");
                    Assert(input.SelectionLength == input.Text.Length, key + " selects wrong answer for retry");

                    before = Field<int>(form, "_questionNumber");
                    input.Text = string.Empty;
                    Assert(KeyMessage(input, key), key + " empty scenario answer is consumed");
                    Assert(Field<int>(form, "_questionNumber") == before && input.Text.Length == 0,
                        key + " empty answer does not advance or insert whitespace");
                }

                // Ctrl/Alt/Shift + 空格不提交。
                foreach (Keys modifiers in new[] { Keys.Control, Keys.Alt, Keys.Shift })
                {
                    int before = Field<int>(form, "_questionNumber");
                    var args = new KeyEventArgs(modifiers | Keys.Space);
                    Call(form, "AnswerBox_KeyDown", input, args);
                    Assert(!args.SuppressKeyPress && Field<int>(form, "_questionNumber") == before,
                        modifiers + "+Space does not submit scenario answer");
                }

                // Alt+数字 循环切换设置选项，无需鼠标。
                Call(form, "ScenarioForm_KeyDown", form, new KeyEventArgs(Keys.Alt | Keys.D1));
                Assert(category.SelectedIndex == 1, "Alt+1 cycles category to addition");
                Call(form, "ScenarioForm_KeyDown", form, new KeyEventArgs(Keys.Alt | Keys.D1));
                Call(form, "ScenarioForm_KeyDown", form, new KeyEventArgs(Keys.Alt | Keys.D1));
                Call(form, "ScenarioForm_KeyDown", form, new KeyEventArgs(Keys.Alt | Keys.D1));
                Call(form, "ScenarioForm_KeyDown", form, new KeyEventArgs(Keys.Alt | Keys.D1));
                Call(form, "ScenarioForm_KeyDown", form, new KeyEventArgs(Keys.Alt | Keys.D1));
                Assert(category.SelectedIndex == 0, "Alt+1 wraps category back to all");
                Call(form, "ScenarioForm_KeyDown", form, new KeyEventArgs(Keys.Alt | Keys.D2));
                Assert(level.SelectedIndex == 1, "Alt+2 cycles practice level");
                Call(form, "ScenarioForm_KeyDown", form, new KeyEventArgs(Keys.Alt | Keys.D3));
                Assert(range.SelectedIndex == 2, "Alt+3 cycles number range");
                DropdownKeyboardChecks.Confirm(level, 0);
                DropdownKeyboardChecks.Confirm(category, 0);
                DropdownKeyboardChecks.Confirm(range, 1);
                Application.DoEvents();

                // 换一题增加题号。
                int beforeNext = Field<int>(form, "_questionNumber");
                Call(form, "NewProblem", true);
                Application.DoEvents();
                Assert(Field<int>(form, "_questionNumber") == beforeNext + 1, "new problem advances question number");

                // 与算术窗口共用相同交互检查，防止两个工具的确认规则发生分歧。
                _checks += DropdownKeyboardChecks.Run(form, input,
                    new[] { category, level, range },
                    delegate { DropdownKeyboardChecks.Confirm(category, 0); DropdownKeyboardChecks.Confirm(level, 0);
                        DropdownKeyboardChecks.Confirm(range, 1); }, "ScenarioForm_KeyDown");

                form.Close();
            }

            // 整合包应包含第三个工具按钮。
            using (var toolkit = new PracticeToolkit.ToolkitForm())
            {
                SetField(toolkit, "_speechOk", false);
                SetField(toolkit, "_checkOnShown", false);
                toolkit.Show();
                Application.DoEvents();
                var scenarioButton = Field<Button>(toolkit, "_scenarioButton");
                Assert(scenarioButton != null && scenarioButton.Tag != null &&
                    Convert.ToString(scenarioButton.Tag) == "ScenarioMathPractice.exe",
                    "toolkit launcher offers scenario practice button");
                toolkit.Close();
            }

            Console.WriteLine("SCENARIO KEYBOARD TESTS: PASS (" + _checks + " checks)");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("SCENARIO KEYBOARD TESTS: FAIL\n" + ex);
            return 1;
        }
    }

    private static bool KeyMessage(Control control, Keys key)
    {
        var message = Message.Create(control.Handle, 0x0100, new IntPtr((int)key), IntPtr.Zero);
        return (bool)typeof(Control).GetMethod("ProcessKeyMessage", PrivateInstance)
            .Invoke(control, new object[] { message });
    }

    private static T Field<T>(object owner, string name)
    {
        var field = owner.GetType().GetField(name, PrivateInstance);
        if (field == null) throw new MissingFieldException(owner.GetType().Name, name);
        return (T)field.GetValue(owner);
    }

    private static void SetField(object owner, string name, object value)
    {
        owner.GetType().GetField(name, PrivateInstance).SetValue(owner, value);
    }

    private static object Call(object owner, string name, params object[] args)
    {
        return owner.GetType().GetMethod(name, PrivateInstance).Invoke(owner, args);
    }

    private static void Assert(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
        _checks++;
        Console.WriteLine("PASS: " + name);
    }
}
