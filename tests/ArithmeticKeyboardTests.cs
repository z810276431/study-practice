using System;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using ArithmeticPractice;

internal static class ArithmeticKeyboardTests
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
            using (var form = new ArithmeticForm())
            {
                SetField(form, "_speechOk", false);
                form.Show();
                Application.DoEvents();
                Assert(Field<int>(form, "_attemptedProblemCount") == 0 && Field<int>(form, "_wrongCount") == 0,
                    "arithmetic statistics start at zero");

                var input = Field<TextBox>(form, "_answerBox");
                var replay = Field<Button>(form, "_replayButton");
                var statistics = Field<Button>(form, "_statisticsButton");
                var status = Field<Label>(form, "_statusLabel");
                var operation = Field<ComboBox>(form, "_operationBox");
                var level = Field<ComboBox>(form, "_levelBox");
                var operandCount = Field<ComboBox>(form, "_operandCountBox");
                var rangeBox = Field<ComboBox>(form, "_rangeBox");
                var problem = Field<ArithmeticProblem>(form, "_current");

                Assert(level.Items.Count == 3 && level.SelectedIndex == 0, "level group offers beginner, intermediate and advanced");
                Assert(!operandCount.Enabled && operandCount.Items.Count == 3 && operandCount.SelectedIndex == 0,
                    "operand count defaults to three and is disabled below advanced");
                DropdownKeyboardChecks.Confirm(level, 1);
                Application.DoEvents();
                problem = Field<ArithmeticProblem>(form, "_current");
                Assert(problem.Numbers.Length == 2 && !operandCount.Enabled, "intermediate uses two numbers and keeps count disabled");
                Assert(problem.DisplayText.IndexOf('?') >= 0, "intermediate renders an unknown equation position");
                DropdownKeyboardChecks.Confirm(level, 2);
                Application.DoEvents();
                Assert(operandCount.Enabled, "advanced enables operand count selector");
                foreach (int selected in new[] { 0, 1, 2 })
                {
                    DropdownKeyboardChecks.Confirm(operandCount, selected);
                    Application.DoEvents();
                    problem = Field<ArithmeticProblem>(form, "_current");
                    Assert(problem.Numbers.Length == selected + 3, "advanced generates selected operand count " + (selected + 3));
                }
                DropdownKeyboardChecks.Confirm(operation, 0);
                DropdownKeyboardChecks.Confirm(operandCount, 0);
                Application.DoEvents();
                problem = Field<ArithmeticProblem>(form, "_current");
                Assert(Array.IndexOf(problem.Operators, OperationKind.Addition) >= 0 && Array.IndexOf(problem.Operators, OperationKind.Subtraction) >= 0,
                    "advanced compound operation contains both addition and subtraction");

                // 乘除法：初级固定 9×9 乘法表以内（停用范围下拉框）；
                // 中级和高级与范围联动（范围下拉框可用）。
                DropdownKeyboardChecks.Confirm(operation, 3); // 乘法（当前级别：高级）
                Application.DoEvents();
                Assert(rangeBox.Enabled, "advanced multiplication links range selector");
                DropdownKeyboardChecks.Confirm(operation, 4); // 除法
                Application.DoEvents();
                Assert(rangeBox.Enabled, "advanced division links range selector");
                DropdownKeyboardChecks.Confirm(operation, 0);
                Application.DoEvents();
                Assert(rangeBox.Enabled, "mixed operation keeps range selector enabled");
                DropdownKeyboardChecks.Confirm(level, 0); // 初级
                Application.DoEvents();
                DropdownKeyboardChecks.Confirm(operation, 3); // 乘法
                Application.DoEvents();
                Assert(!rangeBox.Enabled, "beginner multiplication disables range selector");
                problem = Field<ArithmeticProblem>(form, "_current");
                Assert(problem.Numbers.All(n => n >= 1 && n <= 9) && problem.Answer <= 81,
                    "beginner multiplication stays within the 9x9 table");
                DropdownKeyboardChecks.Confirm(operation, 4); // 除法
                Application.DoEvents();
                Assert(!rangeBox.Enabled, "beginner division disables range selector");
                problem = Field<ArithmeticProblem>(form, "_current");
                Assert(problem.Numbers[0] <= 81 && problem.Numbers.Skip(1).All(n => n >= 1 && n <= 9),
                    "beginner division keeps dividend within 81 and divisors within 9");
                DropdownKeyboardChecks.Confirm(level, 1); // 中级
                Application.DoEvents();
                Assert(rangeBox.Enabled, "intermediate multiplication re-enables range selector");
                problem = Field<ArithmeticProblem>(form, "_current");
                Assert(problem.Numbers[0] <= 20, "intermediate division dividend within selected range");
                DropdownKeyboardChecks.Confirm(operation, 3); // 乘法
                Application.DoEvents();
                problem = Field<ArithmeticProblem>(form, "_current");
                Assert(problem.Numbers.All(n => n >= 1 && n <= 20) && problem.Answer <= 400,
                    "intermediate multiplication factors within selected range");
                DropdownKeyboardChecks.Confirm(operation, 0);
                DropdownKeyboardChecks.Confirm(level, 0);
                Application.DoEvents();

                // Alt+数字 循环切换设置选项，无需鼠标。
                Call(form, "ArithmeticForm_KeyDown", form, new KeyEventArgs(Keys.Alt | Keys.D2));
                Assert(level.SelectedIndex == 1, "Alt+2 cycles practice level to intermediate");
                Call(form, "ArithmeticForm_KeyDown", form, new KeyEventArgs(Keys.Alt | Keys.D2));
                Assert(level.SelectedIndex == 2, "Alt+2 cycles practice level to advanced");
                Call(form, "ArithmeticForm_KeyDown", form, new KeyEventArgs(Keys.Alt | Keys.D2));
                Assert(level.SelectedIndex == 0, "Alt+2 wraps practice level back to beginner");
                Call(form, "ArithmeticForm_KeyDown", form, new KeyEventArgs(Keys.Alt | Keys.D1));
                Assert(operation.SelectedIndex == 1, "Alt+1 cycles operation type to addition");
                Call(form, "ArithmeticForm_KeyDown", form, new KeyEventArgs(Keys.Alt | Keys.D3));
                Assert(rangeBox.SelectedIndex == 2, "Alt+3 cycles number range to within hundred");
                Call(form, "ArithmeticForm_KeyDown", form, new KeyEventArgs(Keys.Alt | Keys.D3));
                Assert(rangeBox.SelectedIndex == 0, "Alt+3 wraps number range to within ten");
                int operandBefore = operandCount.SelectedIndex;
                Call(form, "ArithmeticForm_KeyDown", form, new KeyEventArgs(Keys.Alt | Keys.D4));
                Assert(!operandCount.Enabled && operandCount.SelectedIndex == operandBefore,
                    "Alt+4 ignores disabled operand count");
                DropdownKeyboardChecks.Confirm(level, 2);
                Application.DoEvents();
                Call(form, "ArithmeticForm_KeyDown", form, new KeyEventArgs(Keys.Alt | Keys.D4));
                Assert(operandCount.SelectedIndex == (operandBefore + 1) % 3, "Alt+4 cycles operand count when advanced");
                DropdownKeyboardChecks.Confirm(operation, 0);
                DropdownKeyboardChecks.Confirm(level, 0);
                DropdownKeyboardChecks.Confirm(rangeBox, 1);
                DropdownKeyboardChecks.Confirm(operandCount, 0);
                Application.DoEvents();

                Assert(Field<int>(form, "_attemptedProblemCount") == 0 && Field<int>(form, "_wrongCount") == 0,
                    "confirmed settings start a fresh statistics session");

                input.Text = "12345";
                input.Select(1, 3);
                problem = Field<ArithmeticProblem>(form, "_current");
                int questionBeforeStatistics = Field<int>(form, "_questionNumber");
                string statisticsText = "当前做题总数 0 题，当前错误次数 0 次。";
                statistics.Focus();
                statistics.PerformClick();
                Application.DoEvents();
                Assert(input.Focused && input.Text == "12345" && input.SelectionStart == 1 && input.SelectionLength == 3,
                    "statistics button restores answer focus and selection");
                Assert(ReferenceEquals(problem, Field<ArithmeticProblem>(form, "_current")) &&
                    Field<int>(form, "_questionNumber") == questionBeforeStatistics,
                    "statistics button does not change the current problem");
                Assert(status.Text == statisticsText && status.AccessibleName == statisticsText,
                    "statistics status and accessible name match without speech");

                Assert(KeyMessage(input, Keys.F1), "plain F1 is consumed by arithmetic form");
                Assert(input.Focused && input.Text == "12345" && input.SelectionStart == 1 && input.SelectionLength == 3 &&
                    ReferenceEquals(problem, Field<ArithmeticProblem>(form, "_current")) &&
                    Field<int>(form, "_questionNumber") == questionBeforeStatistics,
                    "F1 preserves answer, selection and current problem");
                Assert(status.Text == statisticsText && status.AccessibleName == statisticsText,
                    "F1 status and accessible name match without speech");
                level.Focus();
                int selectedLevelBeforeStatistics = level.SelectedIndex;
                Assert(KeyMessage(level, Keys.F1) && level.Focused && level.SelectedIndex == selectedLevelBeforeStatistics,
                    "F1 does not steal focus from practice settings");
                input.Focus();
                foreach (Keys modifier in new[] { Keys.Control, Keys.Alt, Keys.Shift })
                {
                    var args = new KeyEventArgs(modifier | Keys.F1);
                    Call(form, "ArithmeticForm_KeyDown", form, args);
                    Assert(!args.SuppressKeyPress && status.Text == statisticsText &&
                        ReferenceEquals(problem, Field<ArithmeticProblem>(form, "_current")) &&
                        Field<int>(form, "_questionNumber") == questionBeforeStatistics,
                        modifier + "+F1 does not trigger statistics");
                }

                problem = Field<ArithmeticProblem>(form, "_current");
                input.Text = (problem.Answer + 1).ToString();
                Call(form, "SubmitAnswer");
                Assert(Field<int>(form, "_attemptedProblemCount") == 1 && Field<int>(form, "_wrongCount") == 1,
                    "first valid wrong answer counts one problem and one error");
                input.Text = (problem.Answer + 2).ToString();
                Call(form, "SubmitAnswer");
                Assert(Field<int>(form, "_attemptedProblemCount") == 1 && Field<int>(form, "_wrongCount") == 2,
                    "repeated wrong answer does not recount the problem");
                input.Text = problem.Answer.ToString();
                Call(form, "SubmitAnswer");
                Assert(Field<int>(form, "_attemptedProblemCount") == 1 && Field<int>(form, "_wrongCount") == 2,
                    "correcting the same problem does not recount it");

                problem = Field<ArithmeticProblem>(form, "_current");
                int questionBeforeInvalid = Field<int>(form, "_questionNumber");
                input.Text = string.Empty;
                Call(form, "SubmitAnswer");
                input.Text = "not-an-integer";
                Call(form, "SubmitAnswer");
                Assert(Field<int>(form, "_attemptedProblemCount") == 1 && Field<int>(form, "_wrongCount") == 2 &&
                    Field<int>(form, "_questionNumber") == questionBeforeInvalid &&
                    ReferenceEquals(problem, Field<ArithmeticProblem>(form, "_current")),
                    "empty and invalid answers do not count or advance");
                Call(form, "NewProblem", false);
                Assert(Field<int>(form, "_attemptedProblemCount") == 1 && Field<int>(form, "_wrongCount") == 2,
                    "skipping an unanswered problem does not count");

                problem = Field<ArithmeticProblem>(form, "_current");
                input.Text = (problem.Answer + 1).ToString();
                Call(form, "SubmitAnswer");
                Assert(Field<int>(form, "_attemptedProblemCount") == 2 && Field<int>(form, "_wrongCount") == 3,
                    "a valid answer on the next problem increments total once");
                DropdownKeyboardChecks.Confirm(rangeBox, 2);
                Application.DoEvents();
                Assert(Field<int>(form, "_attemptedProblemCount") == 0 && Field<int>(form, "_wrongCount") == 0,
                    "changing confirmed settings resets statistics");
                problem = Field<ArithmeticProblem>(form, "_current");
                input.Text = problem.Answer.ToString();
                Call(form, "SubmitAnswer");
                Assert(Field<int>(form, "_attemptedProblemCount") == 1 && Field<int>(form, "_wrongCount") == 0,
                    "first valid correct answer counts its problem");

                input.Text = "123";
                input.Select(1, 0);
                Assert(KeyMessage(input, Keys.F5), "F5 is consumed by arithmetic form");
                Assert(input.Text == "123" && input.SelectionStart == 1 && input.SelectionLength == 0,
                    "F5 preserves arithmetic answer and caret");
                SendMessage(input.Handle, 0x0102, new IntPtr('4'), IntPtr.Zero);
                Assert(input.Text == "1423", "typing after arithmetic F5 uses preserved caret");
                input.Select(2, 0);
                replay.Focus();
                replay.PerformClick();
                Assert(input.Focused && input.SelectionStart == 2 && input.SelectionLength == 0,
                    "arithmetic replay button preserves caret");

                foreach (Keys key in new[] { Keys.Enter, Keys.Space })
                {
                    problem = Field<ArithmeticProblem>(form, "_current");
                    int before = Field<int>(form, "_questionNumber");
                    input.Text = problem.Answer.ToString();
                    input.Select(input.TextLength, 0);
                    Assert(KeyMessage(input, key), key + " is consumed for arithmetic answer");
                    Assert(Field<int>(form, "_questionNumber") == before + 1 && input.Text == string.Empty,
                        key + " correct answer opens one new problem");
                    Assert(Field<int>(form, "_correctCount") > 0, key + " increments correct count");

                    problem = Field<ArithmeticProblem>(form, "_current");
                    before = Field<int>(form, "_questionNumber");
                    input.Text = (problem.Answer + 1).ToString();
                    Assert(KeyMessage(input, key), key + " wrong arithmetic answer is consumed");
                    Assert(Field<int>(form, "_questionNumber") == before && Field<int>(form, "_wrongCount") > 0,
                        key + " wrong answer stays on same problem");
                    Assert(input.SelectionLength == input.Text.Length, key + " selects wrong answer for retry");

                    before = Field<int>(form, "_questionNumber");
                    input.Text = string.Empty;
                    Assert(KeyMessage(input, key), key + " empty arithmetic answer is consumed");
                    Assert(Field<int>(form, "_questionNumber") == before && input.Text.Length == 0,
                        key + " empty answer does not advance or insert whitespace");
                }

                foreach (Keys modifiers in new[] { Keys.Control, Keys.Alt, Keys.Shift })
                {
                    int before = Field<int>(form, "_questionNumber");
                    var args = new KeyEventArgs(modifiers | Keys.Space);
                    Call(form, "AnswerBox_KeyDown", input, args);
                    Assert(!args.SuppressKeyPress && Field<int>(form, "_questionNumber") == before,
                        modifiers + "+Space does not submit arithmetic answer");
                }

                // 共用检查覆盖原生方向键消息、确认、取消、鼠标通知及快捷键。
                _checks += DropdownKeyboardChecks.Run(form, input,
                    new[] { operation, level, operandCount, rangeBox },
                    delegate { DropdownKeyboardChecks.Confirm(operation, 0); DropdownKeyboardChecks.Confirm(level, 2);
                        DropdownKeyboardChecks.Confirm(operandCount, 0); DropdownKeyboardChecks.Confirm(rangeBox, 1); },
                    "ArithmeticForm_KeyDown");

                form.Close();
            }

            Console.WriteLine("ARITHMETIC KEYBOARD TESTS: PASS (" + _checks + " checks)");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("ARITHMETIC KEYBOARD TESTS: FAIL\n" + ex);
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
