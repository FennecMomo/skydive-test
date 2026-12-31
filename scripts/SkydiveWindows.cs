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
    protected static readonly Color Ink = Color.FromArgb(41, 43, 50);
    protected static readonly Color Accent = Color.FromArgb(190, 73, 34);
    protected readonly Rectangle Area;
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int size);
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int round = 2;
        DwmSetWindowAttribute(Handle,33,ref round,4);
    }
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
        var g=e.Graphics;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using(var brush=new LinearGradientBrush(ClientRectangle, Color.FromArgb(206,215,234), Color.FromArgb(250,222,203),18f))
        {
            brush.InterpolationColors=new ColorBlend {
                Positions=new float[]{0,.5f,1},Colors=new[]{Color.FromArgb(206,215,234),Color.FromArgb(232,227,235),Color.FromArgb(250,222,203)}};
            g.FillRectangle(brush,ClientRectangle);
        }
        int top=Px(54), edge=Px(6);
        if(ClientSize.Height<=top+edge)return;
        var inner=new Rectangle(edge,top,ClientSize.Width-2*edge,ClientSize.Height-top-edge);
        using(var mask=Round(inner,Px(10)))
        using(var brush=new LinearGradientBrush(inner,Color.FromArgb(255,254,254),Color.FromArgb(246,246,249),80f))
            g.FillPath(brush,mask);
        var state=g.Save();
        g.TranslateTransform(Px(19),Px(13));g.ScaleTransform((float)scale/4.5f,(float)scale/4.5f);
        using(var wing=new LinearGradientBrush(new Rectangle(0,0,128,128),Color.FromArgb(255,171,97),Color.FromArgb(222,77,37),70f))
        using(var fold=new SolidBrush(Color.FromArgb(159,54,25)))
        {
            g.FillPolygon(fold,new[]{new Point(4,39),new Point(123,12),new Point(59,116),new Point(45,72)});
            g.FillPolygon(wing,new[]{new Point(4,39),new Point(123,12),new Point(45,72)});
            g.FillPolygon(Brushes.Bisque,new[]{new Point(45,72),new Point(123,12),new Point(60,69),new Point(59,116)});
            g.FillPolygon(wing,new[]{new Point(60,69),new Point(123,12),new Point(104,103)});
        }
        g.Restore(state);
    }
    static GraphicsPath Round(Rectangle b,int radius)
    {
        int d=Math.Max(1,Math.Min(radius*2,Math.Min(b.Width,b.Height)));
        var path=new GraphicsPath();
        path.AddArc(b.Left,b.Top,d,d,180,90);
        path.AddArc(b.Right-d,b.Top,d,d,270,90);
        path.AddArc(b.Right-d,b.Bottom-d,d,d,0,90);
        path.AddArc(b.Left,b.Bottom-d,d,d,90,90);
        path.CloseFigure();return path;
    }
    sealed class ActionControl : Button
    {
        bool over,down;
        internal Color BaseFill;
        internal int Radius;
        protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);over=true;Invalidate();}
        protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);over=false;Invalidate();}
        protected override void OnMouseDown(MouseEventArgs e){base.OnMouseDown(e);down=e.Button==MouseButtons.Left;Invalidate();}
        protected override void OnMouseUp(MouseEventArgs e){down=false;Invalidate();base.OnMouseUp(e);}
        protected override void OnMouseCaptureChanged(EventArgs e){base.OnMouseCaptureChanged(e);down=false;Invalidate();}
        protected override void OnKeyDown(KeyEventArgs e){base.OnKeyDown(e);if(e.KeyCode==Keys.Space)down=true;Invalidate();}
        protected override void OnKeyUp(KeyEventArgs e){down=false;Invalidate();base.OnKeyUp(e);}
        protected override void OnLostFocus(EventArgs e){base.OnLostFocus(e);down=false;Invalidate();}
        protected override void OnEnabledChanged(EventArgs e){base.OnEnabledChanged(e);over=down=false;Invalidate();}
        protected override void OnPaint(PaintEventArgs e)
        {
            var g=e.Graphics;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            Color bg=Enabled?BaseFill:Color.FromArgb(234,235,239);
            bool primary=bg==Accent;
            if(Enabled && down && (over || Focused))bg=primary?Color.FromArgb(151,51,21):Color.FromArgb(205,209,219);
            else if(Enabled && over)bg=primary?Color.FromArgb(207,83,38):Color.FromArgb(226,226,235);
            using(var shape=Round(ClientRectangle,Radius))
            using(var brush=new LinearGradientBrush(ClientRectangle,ControlPaint.Light(bg,.06f),bg,80f))
            {
                g.FillPath(brush,shape);
                if(Focused && ShowFocusCues)g.DrawPath(Pens.SlateGray,shape);
            }
            TextRenderer.DrawText(g,Text,Font,ClientRectangle,Enabled?ForeColor:Color.FromArgb(131,135,148),
                TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix);
        }
    }
    protected Button ActionButton(string label,int x,int y,int w,Color bg,Color fg,EventHandler click)
    {
        var b=Add(new ActionControl{BaseFill=bg,Radius=Px(8),FlatStyle=FlatStyle.Flat},label,x,y,w,38,15,false);
        b.FlatAppearance.BorderSize=0;
        b.BackColor=Color.Transparent;b.ForeColor=fg;
        b.Cursor=Cursors.Hand;b.Click+=click;
        return b;
    }
    protected Label Header(string text)
    {
        return Add(new Label{TextAlign=ContentAlignment.MiddleLeft},text,55,5,420,44,18,true);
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
    readonly Bar progress;
    sealed class Bar : Control
    {
        internal double Fraction=1;
        internal Bar(){ DoubleBuffered=true; }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Color.FromArgb(227,226,231));
            using (var brush=new LinearGradientBrush(ClientRectangle,Color.FromArgb(242,156,95),Accent,0f))
                e.Graphics.FillRectangle(brush,0,0,(int)(Width*Fraction),Height);
        }
    }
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
    internal static bool IsIdle(int seconds,out uint input)
    {
        input=LastInput();
        uint ms=unchecked((uint)Environment.TickCount-input);
        return seconds>=1 && seconds<=600 && ms>=(uint)seconds*1000 && ms<0x80000000 &&
            GetAsyncKeyState(1)>=0 && GetAsyncKeyState(2)>=0 && GetAsyncKeyState(16)>=0 &&
            GetAsyncKeyState(17)>=0 && GetAsyncKeyState(18)>=0 && GetAsyncKeyState(91)>=0 &&
            GetAsyncKeyState(92)>=0 && GetForegroundWindow()!=IntPtr.Zero;
    }
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    internal CountdownWindow(int seconds) : base(530, 231, true)
    {
        this.seconds = seconds;
        Text = "Skydive 操作提醒";
        TopMost = true;
        ShowInTaskbar = false;
        Header("Skydive");
        Add(new Label {TextAlign=ContentAlignment.MiddleLeft},"即将发送测试指令",26,72,350,37,23,true);
        Add(new Label {TextAlign=ContentAlignment.MiddleLeft},"请暂时不要切换窗口，操作键鼠将重新计时。",27,113,460,28,15,false).ForeColor=Color.FromArgb(91,94,105);
        counter=Add(new Label{TextAlign=ContentAlignment.MiddleRight},seconds+" 秒",358,70,143,65,34,true);
        counter.ForeColor=Accent;
        progress=Add(new Bar(),"",30,147,470,5,12,false);
        ActionButton("取消本次测试",368,169,132,Color.FromArgb(232,232,239),Ink,delegate {Close();});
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
        counter.Text = Math.Ceiling(left) + " 秒";
        progress.Fraction = left / seconds; progress.Invalidate();
    }
}

sealed class ReportWindow : TestWindow, IReportChannel
{
    internal readonly TextBox Notes;
    public string Verdict { get; private set; }
    public string Report { get; private set; }
    public string Source { get { return "window"; } }
    bool armed;
    public bool Armed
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
    internal ReportWindow(string token) : base(520, 304, false)
    {
        Text = "测试回传 " + token; ShowIcon=false;
        Location = new Point(Area.Right - Width - Px(18), Area.Bottom - Height - Px(18));
        label = Header(Text);
        Notes = Add(new TextBox {
            Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical,
            AccessibleName = "实际测试结果和未测项", MaxLength = 24000, BorderStyle = BorderStyle.Fixed3D
        }, "",24,74,472,156,16,false);
        ActionButton("通过并回传",24,245,148,Accent,Color.White,delegate { Submit("passed"); });
        ActionButton("失败并回传",186,245,148,Color.FromArgb(248,231,226),Color.FromArgb(157,52,38),delegate { Submit("failed"); });
        ActionButton("受阻并回传",348,245,148,Color.FromArgb(231,232,238),Ink,delegate { Submit("blocked"); });
        Armed = false;
    }
    public void WaitForReconnect()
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
