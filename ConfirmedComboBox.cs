using System;
using System.Windows.Forms;

namespace PracticeControls
{
    /// <summary>设置确认的结果；重复确认相同选项时无需清空练习进度。</summary>
    internal sealed class SelectionConfirmedEventArgs : EventArgs
    {
        public bool Changed { get; private set; }

        /// <summary>记录本次确认是否改变了已生效的选项。</summary>
        public SelectionConfirmedEventArgs(bool changed) { Changed = changed; }
    }

    /// <summary>供两个数学工具共用：键盘选择只预览，回车或鼠标选中后才应用。</summary>
    internal sealed class ConfirmedComboBox : ComboBox
    {
        private const int WmKeyDown = 0x0100;
        private const int WmKeyUp = 0x0101;
        private const int WmChar = 0x0102;
        private const int WmSysKeyDown = 0x0104;
        private const int WmSysKeyUp = 0x0105;
        private const int WmSysChar = 0x0106;
        private const int WmMouseWheel = 0x020A;

        // 原生下拉框用同一个通知报告鼠标确认与方向键选择，需保留键盘消息的处理上下文。
        private int _keyboardDepth;
        private bool _finishingSelection;
        private int _confirmedIndex = -1;

        public int ConfirmedIndex { get { return _confirmedIndex; } }
        public object ConfirmedItem { get { return _confirmedIndex >= 0 && _confirmedIndex < Items.Count ? Items[_confirmedIndex] : null; } }
        public event EventHandler<SelectionConfirmedEventArgs> SelectionConfirmed;

        /// <summary>启动恢复配置时静默设置生效值，包含暂时停用的数量和范围选项。</summary>
        public void RestoreSelection(int index)
        {
            if (index < 0 || index >= Items.Count) return;
            _confirmedIndex = index;
            SelectedIndex = index;
        }

        /// <summary>初始化、回车和快捷键共用的确认入口；先保存生效值，再通知窗体更新练习。</summary>
        public void ConfirmSelection(int index)
        {
            if (!Enabled || _finishingSelection || index < 0 || index >= Items.Count) return;
            bool changed = _confirmedIndex != index;
            _finishingSelection = true;
            try
            {
                SelectedIndex = index;
                _confirmedIndex = index;
                if (IsHandleCreated && DroppedDown) DroppedDown = false;
            }
            finally { _finishingSelection = false; }
            var handler = SelectionConfirmed;
            if (handler != null) handler(this, new SelectionConfirmedEventArgs(changed));
        }

        /// <summary>恢复已生效的选项；取消预览和关闭列表均不触发设置确认。</summary>
        public void CancelPreview()
        {
            if (_finishingSelection) return;
            _finishingSelection = true;
            try
            {
                if (IsHandleCreated && DroppedDown) DroppedDown = false;
                SelectedIndex = _confirmedIndex;
            }
            finally { _finishingSelection = false; }
        }

        /// <summary>在消息翻译前处理确认与取消，避免回车字符继续传入答案框。</summary>
        public override bool PreProcessMessage(ref Message msg)
        {
            if (Enabled && msg.Msg == WmKeyDown)
            {
                Keys key = (Keys)msg.WParam.ToInt32();
                if (ModifierKeys == Keys.None && key == Keys.Enter)
                {
                    ConfirmSelection(SelectedIndex);
                    return true;
                }
                if (ModifierKeys == Keys.None && key == Keys.Escape)
                {
                    CancelPreview();
                    return true;
                }
                if (key == Keys.Tab) CancelPreview();
            }
            _keyboardDepth++;
            try { return base.PreProcessMessage(ref msg); }
            finally { _keyboardDepth--; }
        }

        /// <summary>兼容直接分发的按键消息；SuppressKeyPress 同时阻止后续字符与默认提示音。</summary>
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (Enabled && e.Modifiers == Keys.None && (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Escape))
            {
                e.SuppressKeyPress = true;
                if (e.KeyCode == Keys.Enter) ConfirmSelection(SelectedIndex);
                else CancelPreview();
                return;
            }
            base.OnKeyDown(e);
        }

        /// <summary>浏览消息产生的原生确认通知只用于预览，鼠标点击产生的通知才立即应用。</summary>
        protected override void WndProc(ref Message m)
        {
            bool keyboard = (m.Msg >= WmKeyDown && m.Msg <= WmChar) ||
                (m.Msg >= WmSysKeyDown && m.Msg <= WmSysChar) || m.Msg == WmMouseWheel;
            if (keyboard) _keyboardDepth++;
            try { base.WndProc(ref m); }
            finally { if (keyboard) _keyboardDepth--; }
        }

        /// <summary>原生鼠标确认发生在列表关闭前，先保存选项，避免失焦恢复掉刚选中的值。</summary>
        protected override void OnSelectionChangeCommitted(EventArgs e)
        {
            base.OnSelectionChangeCommitted(e);
            if (_keyboardDepth == 0 && !_finishingSelection) ConfirmSelection(SelectedIndex);
        }

        /// <summary>点击别处或再次收起列表时，取消尚未确认的浏览结果。</summary>
        protected override void OnDropDownClosed(EventArgs e)
        {
            CancelPreview();
            base.OnDropDownClosed(e);
        }

        /// <summary>Tab、Shift+Tab 和鼠标离开均恢复旧值，焦点由正常导航决定。</summary>
        protected override void OnLeave(EventArgs e)
        {
            CancelPreview();
            base.OnLeave(e);
        }
    }
}
