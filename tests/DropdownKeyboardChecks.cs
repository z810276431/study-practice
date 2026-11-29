using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

/// <summary>在真实 Windows Forms 控件上检查两个数学窗口共用的设置确认约定。</summary>
internal static class DropdownKeyboardChecks
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static int _checks;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    /// <summary>测试准备也通过显式确认入口设置生效值，避免把预选误当成已应用设置。</summary>
    internal static void Confirm(ComboBox box, int index)
    {
        box.GetType().GetMethod("ConfirmSelection").Invoke(box, new object[] { index });
        Application.DoEvents();
    }

    /// <summary>逐个覆盖所有设置框，并验证联动、快捷键与正常答题不会读取预选值。</summary>
    internal static int Run(Form form, TextBox input, ComboBox[] boxes, Action reset, string keyHandler)
    {
        _checks = 0;
        foreach (ComboBox box in boxes)
        {
            foreach (bool expanded in new[] { false, true })
            {
                reset();
                CheckBrowseAndConfirm(form, input, box, expanded);
                reset();
                CheckCancel(form, input, box, expanded);
            }
            reset();
            CheckLeave(form, input, box);
            reset();
            CheckMouse(form, input, box);
        }

        reset();
        ComboBox primary = boxes[0], level = boxes[1], range = boxes[boxes.Length - 1];
        Confirm(level, 0);
        primary.Focus();
        primary.SelectedIndex = 3; // 预选乘法不能提前停用范围。
        Assert(range.Enabled, "preview multiplication leaves range enabled");
        Key(primary, Keys.Enter);
        Assert(!range.Enabled, "confirm beginner multiplication disables range");
        level.Focus();
        level.SelectedIndex = 2;
        Assert(!range.Enabled && (boxes.Length != 4 || !boxes[2].Enabled),
            "preview advanced leaves dependent options disabled");
        Key(level, Keys.Enter);
        Assert(range.Enabled && (boxes.Length != 4 || boxes[2].Enabled),
            "confirm advanced enables dependent options");

        reset();
        primary.Focus();
        primary.SelectedIndex = 3;
        Call(form, keyHandler, form, new KeyEventArgs(Keys.Alt | Keys.D1));
        Assert(primary.SelectedIndex == 1 && ConfirmedIndex(primary) == 1 && input.Focused,
            "Alt+1 cancels preview and cycles from confirmed option");
        reset();
        primary.Focus();
        primary.SelectedIndex = 3;
        int levelBefore = ConfirmedIndex(level);
        Call(form, keyHandler, form, new KeyEventArgs(Keys.Alt | Keys.D2));
        Assert(primary.SelectedIndex == 0 && ConfirmedIndex(level) == (levelBefore + 1) % 3 && input.Focused,
            "shortcut to another selector discards current preview");
        Confirm(level, 0);
        Confirm(primary, 3);
        primary.Focus();
        primary.SelectedIndex = 4;
        int rangeBefore = ConfirmedIndex(range);
        Call(form, keyHandler, form, new KeyEventArgs(Keys.Alt | Keys.D3));
        Assert(!range.Enabled && ConfirmedIndex(range) == rangeBefore && primary.SelectedIndex == 3,
            "disabled shortcut ignores target and still cancels pending preview");

        reset();
        primary.Focus();
        primary.SelectedIndex = 3;
        object current = Field<object>(form, "_current");
        int number = Field<int>(form, "_questionNumber");
        Call(form, keyHandler, form, new KeyEventArgs(Keys.F5));
        Assert(primary.SelectedIndex == ConfirmedIndex(primary) && ReferenceEquals(current, Field<object>(form, "_current"))
            && Field<int>(form, "_questionNumber") == number, "replay cancels preview and preserves current question");
        if (boxes.Length == 3)
        {
            reset();
            Confirm(level, 2);
            object engine = Field<object>(form, "_engine");
            engine.GetType().GetMethod("Load").Invoke(engine, new object[] { null });
            primary.Focus();
            input.Text = "旧答案";
            primary.SelectedIndex = 1; // 显式模拟空题库，避免依赖默认题库恰好缺少某类题。
            Key(primary, Keys.Enter);
            Assert(Field<object>(form, "_current") == null && input.Focused && input.Text == string.Empty
                && Field<int>(form, "_questionNumber") == 0, "empty category still completes confirmation and clears old answer");
        }
        return _checks;
    }

    /// <summary>通过原生消息浏览，确保展开与收起时都不会误走鼠标确认路径。</summary>
    private static void CheckBrowseAndConfirm(Form form, TextBox input, ComboBox box, bool expanded)
    {
        box.Focus();
        if (expanded) box.DroppedDown = true;
        input.Text = "123";
        var history = Field<TextBox>(form, "_historyBox");
        history.Text = "保留答题记录";
        object problem = Field<object>(form, "_current");
        int number = Field<int>(form, "_questionNumber");
        int correct = Field<int>(form, "_correctCount"), wrong = Field<int>(form, "_wrongCount");
        int original = ConfirmedIndex(box);
        Keys direction = original == 0 ? Keys.Down : Keys.Up;
        NativeKey(box, direction);
        int preview = box.SelectedIndex;
        Assert(preview != original && ConfirmedIndex(box) == original && box.Focused,
            box.AccessibleName + " native arrow previews and retains focus (expanded=" + expanded + ")");
        NativeKey(box, original == 0 ? Keys.Up : Keys.Down);
        NativeKey(box, direction);
        Assert(box.SelectedIndex == preview && box.Focused && input.Text == "123" && history.Text == "保留答题记录"
            && ReferenceEquals(problem, Field<object>(form, "_current")) && Field<int>(form, "_questionNumber") == number
            && Field<int>(form, "_correctCount") == correct && Field<int>(form, "_wrongCount") == wrong,
            "repeated arrows preserve question, answer, counters and history");
        Key(box, Keys.Enter);
        Assert(ConfirmedIndex(box) == preview && input.Focused && !box.DroppedDown,
            "Enter commits preview, closes list and focuses answer");
        Assert(Field<int>(form, "_questionNumber") == 1 && Field<int>(form, "_correctCount") == 0
            && Field<int>(form, "_wrongCount") == 0 && input.Text == string.Empty && history.Text == string.Empty,
            "Enter resets once without submitting answer");

        input.Text = "456";
        history.Text = "确认同一选项保留记录";
        problem = Field<object>(form, "_current");
        box.Focus();
        Key(box, Keys.Enter);
        Assert(input.Focused && input.Text == "456" && history.Text == "确认同一选项保留记录"
            && ReferenceEquals(problem, Field<object>(form, "_current")), "unchanged confirmation only moves focus");
    }

    /// <summary>取消只恢复显示选项，不更新当前练习，也不把焦点送往答案框。</summary>
    private static void CheckCancel(Form form, TextBox input, ComboBox box, bool expanded)
    {
        box.Focus();
        if (expanded) box.DroppedDown = true;
        input.Text = "789";
        object problem = Field<object>(form, "_current");
        int original = ConfirmedIndex(box);
        NativeKey(box, original == 0 ? Keys.Down : Keys.Up);
        Key(box, Keys.Escape);
        Assert(box.SelectedIndex == original && box.Focused && !box.DroppedDown && input.Text == "789"
            && ReferenceEquals(problem, Field<object>(form, "_current")), "Escape restores confirmed selection without changing practice");
    }

    /// <summary>失焦取消预选；Tab 与反向导航都必须由正常控件顺序决定焦点。</summary>
    private static void CheckLeave(Form form, TextBox input, ComboBox box)
    {
        box.Focus();
        int original = ConfirmedIndex(box);
        NativeKey(box, original == 0 ? Keys.Down : Keys.Up);
        input.Text = "保留答案";
        object problem = Field<object>(form, "_current");
        Key(box, Keys.Tab);
        Assert(!box.Focused && box.SelectedIndex == original && input.Text == "保留答案"
            && ReferenceEquals(problem, Field<object>(form, "_current")), "Tab cancels preview and navigates normally");
        box.Focus();
        box.SelectedIndex = (original + 1) % box.Items.Count;
        Call(box, "ProcessDialogKey", Keys.Shift | Keys.Tab);
        Assert(!box.Focused && box.SelectedIndex == original, "Shift+Tab cancels preview and navigates backwards");
        box.Focus();
        box.DroppedDown = true;
        box.SelectedIndex = (original + 1) % box.Items.Count;
        input.Focus();
        Assert(input.Focused && box.SelectedIndex == original && !box.DroppedDown
            && input.Text == "保留答案", "leaving an expanded list discards preview");
    }

    /// <summary>投递原生鼠标选择通知，验证确认顺序与列表关闭、失焦恢复不会冲突。</summary>
    private static void CheckMouse(Form form, TextBox input, ComboBox box)
    {
        box.Focus();
        box.DroppedDown = true;
        int index = (ConfirmedIndex(box) + 1) % box.Items.Count;
        box.SelectedIndex = index;
        SendMessage(box.Parent.Handle, 0x0111, new IntPtr(9 << 16), box.Handle); // CBN_SELENDOK
        Application.DoEvents();
        Assert(ConfirmedIndex(box) == index && input.Focused && !box.DroppedDown
            && Field<int>(form, "_questionNumber") == 1, "mouse confirmation applies immediately and once");
    }

    /// <summary>原生分发使方向键实际到达 Windows 下拉框，而非只手动调用事件处理器。</summary>
    private static void NativeKey(Control control, Keys key)
    {
        SendMessage(control.Handle, 0x0100, new IntPtr((int)key), IntPtr.Zero);
        SendMessage(control.Handle, 0x0101, new IntPtr((int)key), IntPtr.Zero);
        Application.DoEvents();
    }

    /// <summary>使用应用消息循环的预处理入口，覆盖 Enter、Esc 和 Tab 的路由。</summary>
    private static void Key(Control control, Keys key)
    {
        var message = Message.Create(control.Handle, 0x0100, new IntPtr((int)key), IntPtr.Zero);
        if (!control.PreProcessMessage(ref message)) NativeKey(control, key);
        Application.DoEvents();
    }

    /// <summary>读取内部控件的生效值，不把显示中的预选索引当作确认结果。</summary>
    private static int ConfirmedIndex(ComboBox box)
    {
        return (int)box.GetType().GetProperty("ConfirmedIndex").GetValue(box, null);
    }

    /// <summary>沿用现有回归测试的反射方式读取窗体状态。</summary>
    private static T Field<T>(object owner, string name)
    {
        return (T)owner.GetType().GetField(name, PrivateInstance).GetValue(owner);
    }

    /// <summary>调用实际处理入口，复用窗体对快捷键和反向导航的实现。</summary>
    private static object Call(object owner, string name, params object[] args)
    {
        return owner.GetType().GetMethod(name, PrivateInstance).Invoke(owner, args);
    }

    /// <summary>首个交互偏差即终止测试，保留可定位的检查名称。</summary>
    private static void Assert(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
        _checks++;
        Console.WriteLine("PASS: " + name);
    }
}
