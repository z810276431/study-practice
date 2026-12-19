using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using PracticeControls;

namespace ArithmeticPractice
{
    internal static class Program
    {
        /// <summary>保留自测入口，练习窗口启动前统一检查本地安装状态。</summary>
        [STAThread]
        private static void Main(string[] args)
        {
            if (args != null && args.Length > 0 && string.Equals(args[0], "--selftest", StringComparison.OrdinalIgnoreCase))
            {
                Environment.Exit(ArithmeticSelfTest.Run());
                return;
            }
            if (!PracticeUpdates.UpdateBootstrap.AllowStart(AppDomain.CurrentDomain.BaseDirectory)) return;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new ArithmeticForm());
        }
    }

    internal static class ArithmeticSelfTest
    {
        public static int Run()
        {
            int failures = 0;
            var engine = new ArithmeticEngine(new Random(12345));
            var operations = new[] { OperationKind.Mixed, OperationKind.Addition, OperationKind.Subtraction, OperationKind.Multiplication, OperationKind.Division };
            var levels = new[] { PracticeLevel.Beginner, PracticeLevel.Intermediate, PracticeLevel.Advanced };
            var ranges = new[] { 10, 20, 100 };

            foreach (var operation in operations)
            foreach (var level in levels)
            foreach (int range in ranges)
            foreach (int count in new[] { 3, 4, 5 })
            {
                bool sawLeftUnknown = false;
                bool sawRightUnknown = false;
                bool sawResultUnknown = false;
                for (int i = 0; i < 400; i++)
                {
                    var problem = engine.Next(operation, range, level, count);
                    string why;
                    if (!Validate(problem, operation, level, range, count, out why))
                    {
                        Console.WriteLine("FAIL generation: " + problem.DisplayText + " answer=" + problem.Answer + " mode=" + operation + " level=" + level + " range=" + range + " count=" + count + " reason=" + why);
                        failures++;
                        break;
                    }
                    if (problem.MissingIndex == 0) sawLeftUnknown = true;
                    else if (problem.MissingIndex == 1) sawRightUnknown = true;
                    else if (problem.MissingIndex < 0) sawResultUnknown = true;
                }
                if (level == PracticeLevel.Intermediate && !(sawLeftUnknown && sawRightUnknown && sawResultUnknown))
                {
                    Console.WriteLine("FAIL intermediate coverage: " + operation + " range=" + range);
                    failures++;
                }
            }

            failures += ParseCheck("12", true, 12);
            failures += ParseCheck("-3", true, -3);
            failures += ParseCheck("−3", true, -3);
            failures += ParseCheck(" 8 ", true, 8);
            failures += ParseCheck("", false, 0);
            failures += ParseCheck("1.5", false, 0);
            failures += ParseCheck("abc", false, 0);
            failures += ExceptionCheck(delegate { engine.Next(OperationKind.Addition, 20, PracticeLevel.Advanced, 2); });
            failures += ExceptionCheck(delegate { engine.Next(OperationKind.Addition, 20, PracticeLevel.Advanced, 6); });

            Console.WriteLine(failures == 0 ? "ARITHMETIC SELFTEST: PASS" : "ARITHMETIC SELFTEST: FAIL (" + failures + ")");
            return failures == 0 ? 0 : 1;
        }

        private static bool Validate(ArithmeticProblem problem, OperationKind requested, PracticeLevel level, int range, int requestedCount, out string why)
        {
            why = string.Empty;
            if (problem == null) { why = "null"; return false; }
            int expectedCount = level == PracticeLevel.Advanced ? requestedCount : 2;
            if (problem.Numbers.Length != expectedCount || problem.Operators.Length != expectedCount - 1) { why = "count"; return false; }
            if (level == PracticeLevel.Beginner || level == PracticeLevel.Advanced)
            {
                if (problem.MissingIndex != -1) { why = "wrong missing position"; return false; }
            }
            else if (problem.MissingIndex < -1 || problem.MissingIndex >= 2) { why = "intermediate missing position"; return false; }

            // 乘除法：初级固定 9×9 乘法表以内；中级和高级与所选范围联动。
            // 乘法的范围约束因数（连乘积不超过范围数的平方），除法的范围约束被除数和除数。
            int operandCap;
            int resultCap;
            if (requested == OperationKind.Multiplication)
            {
                operandCap = level == PracticeLevel.Beginner ? 9 : range;
                resultCap = level == PracticeLevel.Beginner ? 81 : range * range;
            }
            else if (requested == OperationKind.Division)
            {
                operandCap = level == PracticeLevel.Beginner ? 9 : range;
                resultCap = level == PracticeLevel.Beginner ? 81 : range;
            }
            else
            {
                operandCap = range;
                resultCap = range;
            }

            int firstCap = requested == OperationKind.Division ? resultCap : operandCap;
            if (problem.Numbers[0] < 0 || problem.Numbers[0] > firstCap) { why = "first operand outside range"; return false; }
            if (requested == OperationKind.Multiplication && level == PracticeLevel.Beginner && problem.Numbers[0] < 1) { why = "beginner factor outside 9x9 table"; return false; }
            int calculated = problem.Numbers[0];
            bool hasPlus = false, hasMinus = false;
            for (int i = 0; i < problem.Operators.Length; i++)
            {
                var op = problem.Operators[i];
                if (requested == OperationKind.Mixed)
                {
                    if (op != OperationKind.Addition && op != OperationKind.Subtraction) { why = "mixed contains non +/-"; return false; }
                }
                else if (op != requested) { why = "wrong operator"; return false; }

                int number = problem.Numbers[i + 1];
                if (op == OperationKind.Addition) { hasPlus = true; calculated += number; }
                else if (op == OperationKind.Subtraction) { hasMinus = true; calculated -= number; }
                else if (op == OperationKind.Multiplication)
                {
                    if (number < 0 || number > operandCap) { why = "factor outside range"; return false; }
                    if (level == PracticeLevel.Beginner && number < 1) { why = "beginner factor outside 9x9 table"; return false; }
                    calculated *= number;
                }
                else
                {
                    if (number == 0 || calculated % number != 0) { why = "non-exact division"; return false; }
                    if (number > operandCap) { why = "divisor outside range"; return false; }
                    calculated /= number;
                }
                if (calculated < 0 || calculated > resultCap) { why = "intermediate outside range"; return false; }
            }
            if (calculated != problem.Result) { why = "result"; return false; }
            if (problem.Answer < 0 || problem.Answer > resultCap) { why = "answer outside range"; return false; }
            if (requested == OperationKind.Mixed && level == PracticeLevel.Advanced && (!hasPlus || !hasMinus)) { why = "advanced mixed must contain + and -"; return false; }
            if (problem.DisplayText.IndexOf('?') < 0 || problem.SpeechText.IndexOf("未知数", StringComparison.Ordinal) < 0) { why = "question rendering"; return false; }
            return true;
        }

        private static int ParseCheck(string input, bool expectedResult, int expectedAnswer)
        {
            int answer;
            bool result = ArithmeticEngine.TryParseAnswer(input, out answer);
            bool ok = result == expectedResult && (!result || answer == expectedAnswer);
            if (!ok) Console.WriteLine("FAIL parse: '" + input + "' result=" + result + " answer=" + answer);
            return ok ? 0 : 1;
        }

        private static int ExceptionCheck(Action action)
        {
            try { action(); Console.WriteLine("FAIL expected argument exception"); return 1; }
            catch (ArgumentOutOfRangeException) { return 0; }
        }
    }

    public sealed class ArithmeticForm : Form
    {
        private PracticeSpeech _speech;
        private readonly ArithmeticEngine _engine = new ArithmeticEngine(new Random());
        private readonly PracticeSettings _settings = new PracticeSettings("arithmetic");
        private bool _speechOk;
        private ArithmeticProblem _current;
        private int _questionNumber;
        private int _correctCount;
        private int _wrongCount;
        private int _attemptedProblemCount;
        private bool _currentProblemCounted;

        private ConfirmedComboBox _operationBox;
        private ConfirmedComboBox _levelBox;
        private ConfirmedComboBox _operandCountBox;
        private ConfirmedComboBox _rangeBox;
        private Label _operandCountLabel;
        private Label _rangeLabel;
        private Label _questionLabel;
        private Label _progressLabel;
        private Label _statusLabel;
        private TextBox _answerBox;
        private TextBox _historyBox;
        private Button _replayButton;
        private Button _statisticsButton;
        private Button _submitButton;
        private Button _nextButton;

        public ArithmeticForm()
        {
            Text = "数学加减乘除算术练习";
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(760, 570);
            Size = new Size(920, 680);
            Font = new Font("Microsoft YaHei UI", 11F, FontStyle.Regular, GraphicsUnit.Point);
            AutoScaleMode = AutoScaleMode.Dpi;
            KeyPreview = true;
            AccessibleName = "数学加减乘除算术练习";
            AccessibleDescription = "选择运算、级别和难度，听题后输入整数答案，按回车或空格确认。Tab 定位设置，方向键浏览，Enter 确认并进入答案框；离开或 Esc 取消预选，鼠标点击立即生效。设置选项可用 Alt+1 到 Alt+4 键盘切换。";
            BuildUi();
            RestoreSettings();
            InitSpeech();
            KeyDown += ArithmeticForm_KeyDown;
            Shown += delegate { NewProblem(true); try { _answerBox.Focus(); } catch { } };
            FormClosed += delegate { if (_speech != null) _speech.Dispose(); };
        }

        private void BuildUi()
        {
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 9, Padding = new Padding(18) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            for (int i = 0; i < 8; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

            var title = new Label { AutoSize = true, Text = "数学加减乘除算术练习", Font = new Font(Font.FontFamily, 18F, FontStyle.Bold), AccessibleName = "标题：数学加减乘除算术练习", Margin = new Padding(0, 0, 0, 10) };
            var settings = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = true, Margin = new Padding(0, 0, 0, 8) };
            settings.Controls.Add(SettingsLabel("运算类型：", 0));
            _operationBox = SettingsBox("运算类型", "选择复合运算、加法、减法、乘法或除法。", 130, new[] { "复合运算", "加法", "减法", "乘法", "除法" }, 0);
            settings.Controls.Add(_operationBox);
            settings.Controls.Add(SettingsLabel("级别：", 14));
            _levelBox = SettingsBox("练习级别", "初级是两个数求结果；中级的未知数可在等式任意位置；高级可选择三个、四个或五个数。", 110, new[] { "初级", "中级", "高级" }, 0);
            settings.Controls.Add(_levelBox);
            _operandCountLabel = SettingsLabel("数量：", 14);
            settings.Controls.Add(_operandCountLabel);
            _operandCountBox = SettingsBox("高级数字数量", "高级练习使用的数字数量，可选择三、四或五，默认三个。", 90, new[] { "3个数", "4个数", "5个数" }, 0);
            settings.Controls.Add(_operandCountBox);
            settings.Controls.Add(SettingsLabel("范围：", 14));
            _rangeLabel = settings.Controls[settings.Controls.Count - 1] as Label;
            _rangeBox = SettingsBox("数字范围", "选择十以内、二十以内或一百以内，题目计算过程不会超过所选范围。", 110, new[] { "10以内", "20以内", "100以内" }, 1);
            settings.Controls.Add(_rangeBox);

            _progressLabel = new Label { AutoSize = true, Text = "准备开始", AccessibleName = "练习进度", Margin = new Padding(0, 2, 0, 8) };
            _questionLabel = new Label { AutoSize = true, Text = "（等待出题）", Font = new Font(Font.FontFamily, 24F, FontStyle.Bold), ForeColor = Color.FromArgb(0, 90, 170), AccessibleName = "当前算术题", AccessibleDescription = "问号所在位置是需要回答的未知数。", Margin = new Padding(0, 0, 0, 10) };
            var answerPrompt = new Label { AutoSize = true, Text = "输入问号代表的整数，然后按 Enter 或空格确认：", AccessibleName = "答案输入提示：输入问号代表的整数。", Margin = new Padding(0, 4, 0, 4) };
            _answerBox = new TextBox { Dock = DockStyle.Top, Font = new Font("Microsoft YaHei UI", 16F), ImeMode = ImeMode.Off, AccessibleName = "算术答案输入框", AccessibleDescription = "输入问号代表的整数，按回车或空格确认。按 F5 重听，按 F1 播报统计，输入和光标不会改变。", Margin = new Padding(0, 0, 0, 8) };
            _answerBox.KeyDown += AnswerBox_KeyDown;

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = true, Margin = new Padding(0, 0, 0, 8) };
            _replayButton = new Button { Text = "重听题目 (F5)", AutoSize = true, AccessibleName = "重听题目按钮" };
            _replayButton.Click += delegate { ReplayProblem(); };
            _statisticsButton = new Button { Text = "统计 (F1)", AutoSize = true, AccessibleName = "统计按钮，快捷键 F1", AccessibleDescription = "播报当前已作答的题目总数和错误次数。" };
            _statisticsButton.Click += delegate { ShowStatistics(true); };
            _submitButton = new Button { Text = "确认 (Enter / 空格)", AutoSize = true, AccessibleName = "确认答案按钮" };
            _submitButton.Click += delegate { SubmitAnswer(); };
            _nextButton = new Button { Text = "换一题 (Ctrl+N)", AutoSize = true, AccessibleName = "换一题按钮" };
            _nextButton.Click += delegate { NewProblem(true); };
            buttons.Controls.Add(_replayButton); buttons.Controls.Add(_statisticsButton); buttons.Controls.Add(_submitButton); buttons.Controls.Add(_nextButton);
            var speechButton = new Button { Text = "语音设置 (&V)", AutoSize = true, AccessibleName = "语音设置，快捷键 Alt 加 V" };
            speechButton.Click += delegate { SpeechSettingsForm.ShowSettings(this, _speech); _speechOk = _speech.Available; };
            buttons.Controls.Add(speechButton);

            _statusLabel = new Label { AutoSize = true, Text = "状态：准备开始。", AccessibleName = "状态：准备开始。", Margin = new Padding(0, 2, 0, 8) };
            var help = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(860, 0),
                Text = "初级：2个数求结果；中级：问号可在等式任意位置；高级：3至5个数。复合运算高级同时包含加法和减法。乘除法：初级固定9×9乘法表以内；中级和高级与范围联动，乘法因数、除法被除数不超过所选范围。Tab 定位设置，方向键浏览，Enter 确认并进入答案框；离开或 Esc 取消预选，鼠标点击立即生效。设置选项也可用键盘切换：Alt+1 运算类型、Alt+2 级别、Alt+3 范围、Alt+4 数量，每按一次切到下一项，无需鼠标。",
                AccessibleName = "级别说明。初级两个数求结果；中级问号可在任意位置；高级三至五个数；复合高级同时有加法和减法。乘除法初级固定9×9乘法表以内，中级和高级与范围联动。Tab 定位设置，方向键浏览，Enter 确认并进入答案框；离开或 Esc 取消预选，鼠标点击立即生效。设置选项可用 Alt+1、Alt+2、Alt+3、Alt+4 键盘切换，每按一次切到下一项。",
                Margin = new Padding(0, 0, 0, 8)
            };
            _historyBox = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = Color.White, AccessibleName = "答题记录", AccessibleDescription = "最近的题目、答案和对错记录。", TabStop = true };

            layout.Controls.Add(title, 0, 0); layout.Controls.Add(settings, 0, 1); layout.Controls.Add(_progressLabel, 0, 2); layout.Controls.Add(_questionLabel, 0, 3); layout.Controls.Add(answerPrompt, 0, 4); layout.Controls.Add(_answerBox, 0, 5); layout.Controls.Add(buttons, 0, 6); layout.Controls.Add(_statusLabel, 0, 7); layout.Controls.Add(_historyBox, 0, 8);
            Controls.Add(layout);

            _operationBox.SelectionConfirmed += SettingsChanged;
            _levelBox.SelectionConfirmed += SettingsChanged;
            _operandCountBox.SelectionConfirmed += SettingsChanged;
            _rangeBox.SelectionConfirmed += SettingsChanged;
            UpdateOperandCountState();
            UpdateRangeState();
        }

        private static Label SettingsLabel(string text, int left) { return new Label { Text = text, AutoSize = true, Margin = new Padding(left, 7, 2, 0) }; }
        private static ConfirmedComboBox SettingsBox(string name, string description, int width, string[] items, int selected)
        {
            var box = new ConfirmedComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = width, AccessibleName = name, AccessibleDescription = description + "方向键浏览，回车确认并进入答案框；离开或按 Esc 取消预选，鼠标点击立即生效。" };
            box.Items.AddRange(items); box.ConfirmSelection(selected); return box;
        }

        private void InitSpeech()
        {
            _speech = new PracticeSpeech(this, delegate(string message) { UpdateStatus("状态：" + message, true); });
            _speechOk = _speech.Available;
        }

        // 出题与选项联动只读取已确认值，避免方向键预览改变当前练习。
        private OperationKind SelectedOperation { get { int i = _operationBox == null ? 0 : _operationBox.ConfirmedIndex; return i < 0 || i > 4 ? OperationKind.Mixed : (OperationKind)i; } }
        private PracticeLevel SelectedLevel { get { int i = _levelBox == null ? 0 : _levelBox.ConfirmedIndex; return i < 0 || i > 2 ? PracticeLevel.Beginner : (PracticeLevel)i; } }
        private int SelectedOperandCount { get { return _operandCountBox == null || _operandCountBox.ConfirmedIndex < 0 ? 3 : _operandCountBox.ConfirmedIndex + 3; } }
        private int SelectedRange { get { if (_rangeBox == null) return 20; return _rangeBox.ConfirmedIndex == 0 ? 10 : (_rangeBox.ConfirmedIndex == 2 ? 100 : 20); } }

        private void UpdateOperandCountState()
        {
            bool advanced = SelectedLevel == PracticeLevel.Advanced;
            _operandCountBox.Enabled = advanced;
            _operandCountLabel.Enabled = advanced;
            _operandCountBox.AccessibleDescription = advanced ? "高级练习使用的数字数量，可选择三、四或五。方向键浏览，回车确认，离开或 Esc 取消。" : "只有高级练习可以设置数字数量。当前不可用。";
        }

        /// <summary>初级乘除法固定 9×9 乘法表以内，此时停用范围下拉框；中级和高级与范围联动。</summary>
        private void UpdateRangeState()
        {
            if (_rangeBox == null || _rangeLabel == null) return;
            bool multDiv = SelectedOperation == OperationKind.Multiplication || SelectedOperation == OperationKind.Division;
            bool fixedByLevel = multDiv && SelectedLevel == PracticeLevel.Beginner;
            _rangeBox.Enabled = !fixedByLevel;
            _rangeLabel.Enabled = !fixedByLevel;
            _rangeBox.AccessibleDescription = fixedByLevel
                ? "初级乘法和除法固定在9×9乘法表以内。当前不可用。"
                : "选择十以内、二十以内或一百以内。加减法的结果、乘法的因数、除法的被除数都不会超过所选范围；初级乘除法固定在9×9乘法表以内。方向键浏览，回车确认，离开或 Esc 取消。";
        }

        /// <summary>确认后才应用设置；相同选项只返回答案框，不清空已有练习。</summary>
        private void SettingsChanged(object sender, SelectionConfirmedEventArgs e)
        {
            if (!IsHandleCreated || _questionLabel == null) return;
            if (!e.Changed) { _answerBox.Focus(); return; }
            UpdateOperandCountState();
            UpdateRangeState();
            _questionNumber = 0; _correctCount = 0; _wrongCount = 0; _attemptedProblemCount = 0; _currentProblemCounted = false; _historyBox.Clear(); NewProblem(true);
            SaveSettings();
        }

        /// <summary>首题出现前恢复确认值，再统一更新数量和范围启停，避免启动时多次出题。</summary>
        private void RestoreSettings()
        {
            _operationBox.RestoreSelection((int)_settings.GetEnum("operation", OperationKind.Mixed));
            _levelBox.RestoreSelection((int)_settings.GetEnum("level", PracticeLevel.Beginner));
            _operandCountBox.RestoreSelection(_settings.GetChoice("operandCount", 3, 3, 4, 5) - 3);
            _rangeBox.RestoreSelection(Array.IndexOf(new[] { 10, 20, 100 }, _settings.GetChoice("range", 20, 10, 20, 100)));
            UpdateOperandCountState();
            UpdateRangeState();
            SaveSettings();
        }

        /// <summary>只保存已确认设置；预览或取消不会覆盖上次配置，写入失败时保留练习功能。</summary>
        private void SaveSettings()
        {
            _settings.Set("operation", SelectedOperation);
            _settings.Set("level", SelectedLevel);
            _settings.Set("operandCount", SelectedOperandCount);
            _settings.Set("range", SelectedRange);
            if (!_settings.Save()) UpdateStatus("状态：" + _settings.Error, true);
        }

        private void NewProblem(bool speak)
        {
            _current = _engine.Next(SelectedOperation, SelectedRange, SelectedLevel, SelectedOperandCount);
            _currentProblemCounted = false;
            _questionNumber++; _answerBox.Text = string.Empty;
            _questionLabel.Text = _current.DisplayText;
            _questionLabel.AccessibleName = "当前算术题：" + _current.SpeechText;
            UpdateProgress(); UpdateStatus("状态：请输入问号代表的整数，按 Enter 或空格确认。", false);
            if (speak) Say("请听题。" + _current.SpeechText, true);
            try { _answerBox.Focus(); } catch { }
        }

        private void UpdateProgress()
        {
            _progressLabel.Text = LevelText() + "；第 " + _questionNumber + " 题；答对 " + _correctCount + " 题；答错 " + _wrongCount + " 次";
            _progressLabel.AccessibleName = _progressLabel.Text;
        }

        private string LevelText()
        {
            string text = _levelBox == null || _levelBox.ConfirmedItem == null ? "初级" : _levelBox.ConfirmedItem.ToString();
            if (SelectedLevel == PracticeLevel.Advanced) text += "，" + SelectedOperandCount + "个数";
            if (SelectedOperation == OperationKind.Multiplication || SelectedOperation == OperationKind.Division)
                text += "；乘除范围" + (SelectedLevel == PracticeLevel.Beginner ? "9×9乘法表以内" : SelectedRange + "以内");
            return text;
        }

        private void ReplayProblem()
        {
            if (_current == null) return;
            int start = _answerBox.SelectionStart, length = _answerBox.SelectionLength;
            Say("请听题。" + _current.SpeechText, true); UpdateStatus("状态：重新播报当前算术题。", false);
            _answerBox.Focus(); _answerBox.Select(start, length);
        }

        private void ShowStatistics(bool returnFocusToInput)
        {
            int start = _answerBox.SelectionStart, length = _answerBox.SelectionLength;
            string message = "当前做题总数 " + _attemptedProblemCount + " 题，当前错误次数 " + _wrongCount + " 次。";
            Say(message, true); UpdateStatus(message, false);
            if (returnFocusToInput)
                try { _answerBox.Focus(); _answerBox.Select(start, length); } catch { }
        }

        private void SubmitAnswer()
        {
            if (_current == null) return;
            int answer;
            if (!ArithmeticEngine.TryParseAnswer(_answerBox.Text, out answer))
            {
                Say("请输入整数答案。", true); UpdateStatus("状态：请输入问号代表的整数，再按 Enter 或空格确认。", true);
                try { _answerBox.Focus(); _answerBox.SelectAll(); } catch { } return;
            }
            if (!_currentProblemCounted) { _attemptedProblemCount++; _currentProblemCounted = true; }
            string record = _current.DisplayText + "，回答 " + answer;
            if (answer == _current.Answer)
            {
                _correctCount++; UpdateProgress(); AppendHistory(record + "，正确"); UpdateStatus("状态：正确。", false); Say("正确。", true);
                NewProblem(false); Say("下一题。" + _current.SpeechText, false); return;
            }
            _wrongCount++; UpdateProgress(); AppendHistory(record + "，错误"); UpdateStatus("状态：错误，请重新计算。按 F5 可以重听题目。", false); Say("错误，请重新计算。", true);
            try { _answerBox.Focus(); _answerBox.SelectAll(); } catch { }
        }

        private void AppendHistory(string text) { _historyBox.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + text + "\r\n"); }
        private void UpdateStatus(string text, bool log) { _statusLabel.Text = text; _statusLabel.AccessibleName = text; if (log) AppendHistory(text.Replace("状态：", string.Empty)); }
        private void Say(string text, bool flush) { if (_speechOk && _speech != null) _speech.Say(text, flush); }

        private void AnswerBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter || (e.KeyCode == Keys.Space && e.Modifiers == Keys.None)) { e.SuppressKeyPress = true; SubmitAnswer(); }
            else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; _answerBox.Text = string.Empty; }
        }

        private void ArithmeticForm_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.F5 || (e.Control && e.KeyCode == Keys.R)) { e.SuppressKeyPress = true; ReplayProblem(); }
            else if (e.KeyCode == Keys.F1 && e.Modifiers == Keys.None) { e.SuppressKeyPress = true; ShowStatistics(false); }
            else if (e.Control && e.KeyCode == Keys.N) { e.SuppressKeyPress = true; NewProblem(true); }
            else if (e.Alt && e.KeyCode == Keys.D1) { e.SuppressKeyPress = true; CycleBox(_operationBox, "运算类型"); }
            else if (e.Alt && e.KeyCode == Keys.D2) { e.SuppressKeyPress = true; CycleBox(_levelBox, "级别"); }
            else if (e.Alt && e.KeyCode == Keys.D3) { e.SuppressKeyPress = true; CycleBox(_rangeBox, "范围"); }
            else if (e.Alt && e.KeyCode == Keys.D4) { e.SuppressKeyPress = true; CycleBox(_operandCountBox, "数量"); }
        }

        /// <summary>用键盘循环切换设置下拉框：每按一次切到下一项，切完自动换一题并播报。</summary>
        private void CycleBox(ConfirmedComboBox box, string name)
        {
            if (box == null) return;
            _operationBox.CancelPreview(); _levelBox.CancelPreview();
            _operandCountBox.CancelPreview(); _rangeBox.CancelPreview();
            if (!box.Enabled)
            {
                UpdateStatus("状态：" + name + "选项当前不可用。", false);
                Say(name + "选项当前不可用。", true);
                return;
            }
            int next = box.ConfirmedIndex < 0 ? 0 : (box.ConfirmedIndex + 1) % box.Items.Count;
            box.ConfirmSelection(next);
            Say(name + "：" + box.ConfirmedItem + "。", false);
        }
    }
}
