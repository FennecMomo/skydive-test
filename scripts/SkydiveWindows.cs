using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

abstract class TestWindow : Form
{
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint option);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
    protected static readonly Color Ink = Color.FromArgb(21, 38, 62);
    protected static readonly Color Blue = Color.FromArgb(24, 82, 182);
    protected readonly Rectangle Area;
    readonly double scale;
    protected int Px(double value) { return (int)Math.Round(value * scale); }
    protected TestWindow(int width, int height, bool borderless)
    {
        var target = GetForegroundWindow();
        Area = Screen.FromHandle(target).WorkingArea;
        uint dpi, other;
        if (GetDpiForMonitor(MonitorFromWindow(target, 1), 0, out dpi, out other) != 0) dpi = 96;
        scale = Math.Min(dpi / 96.0, Math.Min((Area.Width - 24.0) / width, (Area.Height - 60.0) / height));
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        FormBorderStyle = borderless ? FormBorderStyle.None : FormBorderStyle.FixedSingle;
        StartPosition = FormStartPosition.Manual;
        MaximizeBox = false;
        BackColor = Color.White;
        ForeColor = Ink;
        ClientSize = new Size(Px(width), Px(height));
        Location = new Point(Area.Left + (Area.Width - Width) / 2, Area.Top + (Area.Height - Height) / 2);
    }
    protected T Add<T>(T control, string text, int x, int y, int w, int h, int size, bool bold) where T : Control
    {
        control.Font = new Font("Microsoft YaHei UI", Px(size), bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        control.SetBounds(Px(x), Px(y), Px(w), Px(h));
        control.Text = text;
        control.ForeColor = ForeColor;
        if (control is Label) control.BackColor = Color.Transparent;
        Controls.Add(control);
        return control;
    }
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
        var bottom = BackColor == Color.White ? Color.FromArgb(235, 241, 249) : Color.FromArgb(15, 30, 52);
        using (var brush = new LinearGradientBrush(ClientRectangle, BackColor, bottom, 80f))
            e.Graphics.FillRectangle(brush, ClientRectangle);
    }
    protected Button ActionButton(string label, int x, int y, int w, Color bg, Color fg, EventHandler click)
    {
        var button = Add(new Button(), label, x, y, w, 46, 17, true);
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 0;
        button.Cursor = Cursors.Hand;
        button.BackColor = bg;
        button.ForeColor = fg;
        button.FlatAppearance.MouseOverBackColor = bg.GetBrightness() > .75f ?
            Color.FromArgb(196, 217, 247) : Color.FromArgb(bg.R + 18, bg.G + 24, bg.B + 22);
        button.FlatAppearance.MouseDownBackColor = bg.GetBrightness() > .75f ?
            Color.FromArgb(167, 198, 239) : ControlPaint.Dark(bg, .15f);
        button.MouseEnter += delegate { if (button.Enabled) button.BackColor = button.FlatAppearance.MouseOverBackColor; };
        button.MouseLeave += delegate { button.BackColor = bg; };
        button.EnabledChanged += delegate { if (!button.Enabled) button.BackColor = bg; };
        button.Paint += delegate(object sender, PaintEventArgs e)
        {
            if (!button.Enabled)
            {
                e.Graphics.Clear(Color.FromArgb(213, 222, 233));
                TextRenderer.DrawText(e.Graphics, button.Text, button.Font, button.ClientRectangle, Color.FromArgb(80, 96, 116),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            }
            using (var brush = new LinearGradientBrush(button.ClientRectangle,
                Color.FromArgb(18, Color.White), Color.FromArgb(13, Color.Black), 90f))
                e.Graphics.FillRectangle(brush, button.ClientRectangle);
        };
        button.Click += click;
        return button;
    }
}

// This window never types, moves the pointer or grabs keyboard focus.
sealed class CountdownWindow : TestWindow
{
    [StructLayout(LayoutKind.Sequential)] struct InputInfo { public uint size, time; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref InputInfo state);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint kind);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    protected override bool ShowWithoutActivation { get { return true; } }
    readonly Label counter;
    readonly Panel progress;
    readonly int seconds;
    readonly Stopwatch total = new Stopwatch(), quiet = new Stopwatch();
    uint last;
    internal string Reason = "用户取消了倒计时，未发送任务。";
    internal bool Ready { get; private set; }
    internal static uint LastInput()
    {
        var state = new InputInfo { size = 8 };
        if (!GetLastInputInfo(ref state)) throw new InvalidOperationException("无法确认桌面输入状态。");
        return state.time;
    }
    internal CountdownWindow(int seconds) : base(680, 270, true)
    {
        this.seconds = seconds;
        Text = "Skydive 操作提醒";
        TopMost = true;
        ShowInTaskbar = false;
        BackColor = Ink;
        ForeColor = Color.White;
        var yellow = Color.FromArgb(255, 210, 91);
        Add(new Label { TextAlign = ContentAlignment.MiddleCenter }, "Skydive 即将操作鼠标和键盘", 14, 22, 652, 54, 34, true);
        Add(new Label { TextAlign = ContentAlignment.MiddleCenter }, "请暂停操作，等待测试结束。移动鼠标或按键将重新倒计时。", 16, 79, 648, 38, 20, false);
        counter = Add(new Label { TextAlign = ContentAlignment.MiddleCenter }, seconds + " 秒后开始", 10, 120, 660, 60, 37, true);
        counter.ForeColor = yellow;
        ActionButton("取消本次测试", 246, 194, 188, Color.White, Ink, delegate { Close(); });
        progress = Add(new Panel(), "", 0, 263, 680, 7, 14, false);
        progress.BackColor = yellow;
    }
    internal void Begin()
    {
        Show();
        Refresh();
        last = LastInput();
        total.Restart();
        quiet.Restart();
    }
    internal void Tick()
    {
        if (!Visible || IsDisposed) return;
        if (total.Elapsed.TotalSeconds > seconds + 60)
        {
            Reason = "桌面持续有输入或提醒被遮挡，未发送任务。";
            Close();
            return;
        }
        uint stamp = LastInput();
        var center = new Point(Left + Width / 2, Top + Height / 2);
        if (stamp != last || GetAncestor(WindowFromPoint(center), 2) != Handle ||
            GetAsyncKeyState(1) < 0 || GetAsyncKeyState(2) < 0 || GetAsyncKeyState(16) < 0 ||
            GetAsyncKeyState(17) < 0 || GetAsyncKeyState(18) < 0)
        {
            last = stamp;
            quiet.Restart();
        }
        double left = seconds - quiet.Elapsed.TotalSeconds;
        if (left <= 0)
        {
            Ready = true;
            Reason = null;
            Close();
            return;
        }
        counter.Text = Math.Ceiling(left) + " 秒后开始";
        progress.Width = (int)Math.Round(ClientSize.Width * left / seconds);
    }
}

sealed class ReportWindow : TestWindow
{
    internal readonly TextBox Notes;
    internal string Verdict, Report;
    bool armed;
    internal bool Armed
    {
        get { return armed; }
        set
        {
            armed = value;
            foreach (Control c in Controls) if (c is Button) c.Enabled = value;
        }
    }
    readonly Label label;
    protected override bool ShowWithoutActivation { get { return true; } }
    internal ReportWindow(string token) : base(464, 272, false)
    {
        Text = "测试回传 " + token;
        Location = new Point(Area.Right - Width - Px(18), Area.Bottom - Height - Px(18));
        label = Add(new Label { TextAlign = ContentAlignment.MiddleLeft }, "测试回传 " + token, 20, 10, 425, 41, 23, true);
        Notes = Add(new TextBox {
            Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical,
            AccessibleName = "实际测试结果和未测项", MaxLength = 24000, BorderStyle = BorderStyle.Fixed3D
        }, "", 22, 60, 420, 128, 17, false);
        ActionButton("通过并回传", 22, 206, 132, Blue, Color.White, delegate { Submit("passed"); });
        ActionButton("失败并回传", 166, 206, 132, Color.FromArgb(163, 46, 48), Color.White, delegate { Submit("failed"); });
        ActionButton("受阻并回传", 310, 206, 132, Color.FromArgb(224, 232, 242), Ink, delegate { Submit("blocked"); });
        Armed = false;
    }
    internal void WaitForReconnect()
    {
        if (Verdict != null) return;
        Armed = true;
        label.Text = Text + " · 等待重连回传";
    }
    internal void Submit(string status)
    {
        if (!Armed || Verdict != null) return;
        if (String.IsNullOrWhiteSpace(Notes.Text))
        {
            label.Text = "请填写实际结果再回传";
            Notes.Focus();
            return;
        }
        Report = Notes.Text.Trim();
        Verdict = status;
        Armed = false;
        Hide();
    }
}
