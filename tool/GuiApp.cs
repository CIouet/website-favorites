using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Security.Principal;
using System.Windows.Forms;
using Microsoft.Win32;

static class Program
{
    public static string CrashLogPath()
    {
        return Path.Combine(Path.GetTempPath(), "GitHubToolbox-crash.log");
    }

    public static void WriteCrash(string where, Exception ex)
    {
        try
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("[").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append("] ").Append(where).Append("\r\n");
            if (ex != null) sb.Append(ex.ToString()).Append("\r\n");
            sb.Append("\r\n");
            File.AppendAllText(CrashLogPath(), sb.ToString(), Encoding.UTF8);
        }
        catch
        {
        }
    }

    public static bool autoAccel;
    public static bool autoRestore;

    public static bool IsAdmin()
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) return true;
        try
        {
            WindowsPrincipal p = new WindowsPrincipal(WindowsIdentity.GetCurrent());
            return p.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    static bool RelaunchElevated()
    {
        return RelaunchElevated("");
    }

    public static bool RelaunchElevated(string extra)
    {
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo(Application.ExecutablePath, "--elevated" + extra);
            psi.UseShellExecute = true;
            psi.Verb = "runas";
            Process.Start(psi);
            return true;
        }
        catch
        {
            return false;
        }
    }

    [STAThread]
    static void Main(string[] args)
    {
        bool elevated = false;
        autoAccel = false;
        foreach (string a in args)
        {
            if (a == "--elevated") elevated = true;
            if (a == "--accel") Program.autoAccel = true;
            if (a == "--restore") Program.autoRestore = true;
        }

        // 用管理员身份跑：加速 hosts 需要；用户拒绝时继续以普通权限启动
        if (!IsAdmin() && !elevated)
        {
            if (RelaunchElevated()) return;
        }

        bool created = false;
        new Mutex(true, "GitHubToolboxGui", out created);
        if (!created)
        {
            MessageBox.Show("GitHub 工具箱已经开着了。", "GitHub 工具箱", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e)
        {
            WriteCrash("UI线程异常", e.Exception);
            MessageBox.Show("程序出错：" + e.Exception.Message + "\r\n\r\n详细信息写到了：" + CrashLogPath(),
                "GitHub 工具箱", MessageBoxButtons.OK, MessageBoxIcon.Error);
        };
        AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
        {
            WriteCrash("未处理异常", e.ExceptionObject as Exception);
        };

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MainForm(args));
    }
}

static class Payload
{
    static string CacheDir()
    {
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GitHubToolbox");
        Directory.CreateDirectory(dir);
        return dir;
    }

    // v12.5：第二次启动直接命中缓存，不再每次解 5.6 MB
    public static string ScriptPath()
    {
        string dir = CacheDir();
        string script = Path.Combine(dir, "github-toolbox.ps1");
        string stamp = Path.Combine(dir, "github-toolbox.ver");
        Assembly asm = Assembly.GetExecutingAssembly();
        using (Stream res = asm.GetManifestResourceStream("GitHubToolbox.data"))
        {
            if (res == null) throw new Exception("内置脚本缺失");
            long len = res.Length;
            string sig = Signature(res, len);
            try
            {
                if (File.Exists(script) && File.Exists(stamp) &&
                    new FileInfo(script).Length == len &&
                    File.ReadAllText(stamp).Trim() == sig)
                    return script;
            }
            catch { }
            string tmp = script + "." + System.Diagnostics.Process.GetCurrentProcess().Id + ".tmp";
            res.Position = 0;
            using (FileStream fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                res.CopyTo(fs);
            try { if (File.Exists(script)) File.Delete(script); } catch { }
            File.Move(tmp, script);
            try { File.WriteAllText(stamp, sig); } catch { }
        }
        return script;
    }

    static string Signature(Stream s, long len)
    {
        s.Position = 0;
        byte[] hash;
        using (var sha = System.Security.Cryptography.SHA1.Create()) hash = sha.ComputeHash(s);
        s.Position = 0;
        return len.ToString() + "-" + BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
    }
}

static class Ui
{
    public static readonly Color Bg = Color.FromArgb(244, 245, 250);
    public static readonly Color Card = Color.White;
    public static readonly Color Border = Color.FromArgb(228, 231, 240);
    public static readonly Color Text = Color.FromArgb(26, 28, 34);
    public static readonly Color Muted = Color.FromArgb(122, 128, 144);
    public static readonly Color Primary = Color.FromArgb(79, 99, 232);
    public static readonly Color PrimaryHi = Color.FromArgb(99, 116, 240);
    public static readonly Color Primary2 = Color.FromArgb(124, 92, 245);
    public static readonly Color Ok = Color.FromArgb(22, 163, 74);
    public static readonly Color Off = Color.FromArgb(160, 166, 180);
    public static readonly Color Warn = Color.FromArgb(217, 119, 6);

    static readonly string[] FontNames = new string[] {
        "Microsoft YaHei UI", "Microsoft YaHei", "微软雅黑",
        "PingFang SC", "Noto Sans CJK SC", "Source Han Sans SC",
        "WenQuanYi Zen Hei", "WenQuanYi Micro Hei", "SimHei", "SimSun"
    };

    public static Font Font(float size, FontStyle style)
    {
        foreach (string name in FontNames)
        {
            try
            {
                Font f = new Font(name, size, style, GraphicsUnit.Point);
                if (string.Equals(f.FontFamily.Name, name, StringComparison.OrdinalIgnoreCase))
                    return f;
                f.Dispose();
            }
            catch
            {
            }
        }
        return new Font(FontFamily.GenericSansSerif, size, style);
    }

    public static GraphicsPath Round(Rectangle r, int rad)
    {
        GraphicsPath p = new GraphicsPath();
        int d = rad * 2;
        if (d > r.Width) d = r.Width;
        if (d > r.Height) d = r.Height;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static void FillRound(Graphics g, Rectangle r, int rad, Color c)
    {
        using (GraphicsPath p = Round(r, rad))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush b = new SolidBrush(c)) g.FillPath(b, p);
        }
    }
}

class Card : Panel
{
    public Card()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Ui.Bg;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Ui.Bg);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        Rectangle r = new Rectangle(1, 1, Width - 3, Height - 3);
        using (GraphicsPath p = Ui.Round(r, 12))
        {
            using (SolidBrush b = new SolidBrush(Ui.Card)) e.Graphics.FillPath(b, p);
            using (Pen pen = new Pen(Ui.Border)) e.Graphics.DrawPath(pen, p);
        }
    }
}

class FlatButton : Button
{
    bool hover, press;
    bool primary;
    bool small;

    public FlatButton(bool isPrimary, bool isSmall)
    {
        primary = isPrimary;
        small = isSmall;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand;
        BackColor = Color.Transparent;
        Font = Ui.Font(small ? 9f : 10f, FontStyle.Regular);
        TabStop = false;
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; press = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { press = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { press = false; Invalidate(); base.OnMouseUp(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaintBackground(e);
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        Color fill, text, border;
        if (primary)
        {
            fill = press ? Ui.Primary : (hover ? Ui.PrimaryHi : Ui.Primary);
            text = Color.White;
            border = fill;
        }
        else
        {
            fill = press ? Color.FromArgb(238, 240, 250) : (hover ? Color.FromArgb(246, 247, 253) : Color.White);
            text = Ui.Primary;
            border = Color.FromArgb(203, 210, 240);
        }

        int dy = press ? 1 : (hover ? -1 : 0);
        Rectangle r = new Rectangle(0, dy, Width - 1, Height - 1);
        using (GraphicsPath p = Ui.Round(r, small ? 6 : 8))
        {
            using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, p);
            using (Pen pen = new Pen(border)) g.DrawPath(pen, p);
        }

        if (!Enabled)
        {
            text = Color.FromArgb(170, 175, 190);
            using (SolidBrush b = new SolidBrush(Color.FromArgb(240, 241, 246)))
                using (GraphicsPath p = Ui.Round(r, 8)) g.FillPath(b, p);
        }

        StringFormat sf = new StringFormat();
        sf.Alignment = StringAlignment.Center;
        sf.LineAlignment = StringAlignment.Center;
        using (SolidBrush b = new SolidBrush(text))
            g.DrawString(Text, Font, b, new RectangleF(0, dy, Width, Height), sf);
    }
}


class CaptionBtn : Control
{
    readonly bool close;
    bool hover, press;

    public CaptionBtn(bool isClose)
    {
        close = isClose;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; press = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { press = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { press = false; Invalidate(); base.OnMouseUp(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        if (hover)
        {
            Color c = close ? Color.FromArgb(232, 72, 77) : Color.FromArgb(46, 255, 255, 255);
            Ui.FillRound(g, new Rectangle(0, 0, Width - 1, Height - 1), 6, press ? (close ? Color.FromArgb(200, 58, 64) : Color.FromArgb(80, 255, 255, 255)) : c);
        }

        using (Pen pen = new Pen(Color.White, 1.2f))
        {
            if (close)
            {
                int cx = Width / 2, cy = Height / 2, d = 5;
                g.DrawLine(pen, cx - d, cy - d, cx + d, cy + d);
                g.DrawLine(pen, cx - d, cy + d, cx + d, cy - d);
            }
            else
            {
                int cx = Width / 2, cy = Height / 2, d = 7;
                g.DrawLine(pen, cx - d, cy, cx + d + 1, cy);
            }
        }
    }
}

class BufferedPanel : Panel
{
    public BufferedPanel()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }
}

class BrandBadge : Control
{
    public BrandBadge()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Color.White;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
        using (GraphicsPath p = Ui.Round(r, 10))
        using (SolidBrush b = new SolidBrush(Ui.Primary)) g.FillPath(b, p);
        StringFormat sf = new StringFormat();
        sf.Alignment = StringAlignment.Center;
        sf.LineAlignment = StringAlignment.Center;
        using (Font f = Ui.Font(12f, FontStyle.Bold))
            g.DrawString("GH", f, Brushes.White, new RectangleF(0, 0, Width, Height), sf);
    }
}

class MainForm : Form
{
    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ExStyle |= 0x02000000; // WS_EX_COMPOSITED，整窗合成，减少子控件重绘闪烁
            return cp;
        }
    }

    string script;
    Label lblGitDot, lblGitDetail;
    Label lblHint;
    Label lblStatState, lblStatCount, lblStatAuto, lblStatLast;
    TextBox txtLog;
    FlatButton btnAccel, btnRestore, btnRefresh;
    Card c1Card, logCard;
    Panel headPanel;
    System.Windows.Forms.Timer introTimer, headTimer, pulseTimer;
    int c1Target, logTarget, introTick;
    double headPhase;
    bool accelActive, pulseBright;
    bool busy;
    string lastActionKind;
    int logReadback = 0;
    bool dragging;
    Point dragStart, winStart;
    NotifyIcon tray;
    CheckBox chkTray;
    CheckBox chkAuto;
    System.Windows.Forms.Timer autoTimer;
    const int AutoMinutes = 60;
    const int DomainCount = 14;

    public MainForm(string[] args)
    {
        Text = "GitHub 工具箱 v13.1";
        ClientSize = new Size(780, 600);
        BackColor = Ui.Bg;
        FormBorderStyle = FormBorderStyle.None;
        // Win8.1 没有 DWM 圆角，Region 裁掉的像素一定渲染成黑色，
        // 所以窗口改成直角 + 1px 描边，圆角只留在内部卡片上。
        Region = null;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        Font = Ui.Font(9f, FontStyle.Regular);
        DoubleBuffered = true;

        try
        {
            // 解包放到窗口画出来之后再做：先让界面秒开，再准备脚本


            // 窗口和任务栏用 exe 内嵌的新图标（不依赖系统缓存）
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
            catch { }

            BuildUi();
            CreateTray();
            InitPoll();
            InitAuto();
            InitPulse();
            if (btnAccel != null) btnAccel.Enabled = false;
            RefreshStatus();
            LogReady();
        }
        catch (Exception ex)
        {
            Program.WriteCrash("init", ex);
            MessageBox.Show("界面初始化失败：" + ex.Message + "\r\n\r\n详细信息：" + Program.CrashLogPath(),
                "GitHub 工具箱", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    bool preparing;
    void PreparePayload()
    {
        if (preparing) return;
        preparing = true;
        Log("· 正在解包内置脚本（第一次启动会慢一两秒，之后就走缓存）……");
        Thread th = new Thread(delegate()
        {
            Exception fail = null;
            string path = null;
            try { path = Payload.ScriptPath(); }
            catch (Exception ex) { fail = ex; }
            try
            {
                BeginInvoke(new Action(delegate
                {
                    preparing = false;
                    if (fail != null)
                    {
                        Program.WriteCrash("unpack", fail);
                        Log("[失败] 解包出错：" + fail.Message);
                        if (btnAccel != null) btnAccel.Enabled = true;
                        return;
                    }
                    script = path;
                    if (btnAccel != null) btnAccel.Enabled = !busy;
                    Log("· 脚本就绪：" + path);
                    if (Program.autoAccel || Program.autoRestore)
                    {
                        bool accel = Program.autoAccel;
                        Program.autoAccel = false;
                        Program.autoRestore = false;
                        RunAction(accel ? "accel" : "restore", accel ? "加速 GitHub" : "还原 hosts");
                    }
                }));
            }
            catch { }
        });
        th.IsBackground = true;
        th.Start();
    }

    bool LoadTrayPref()
    {
        try
        {
            using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\GitHubToolbox"))
            {
                if (k != null)
                {
                    object v = k.GetValue("MinimizeToTray");
                    if (v != null) return Convert.ToInt32(v) == 1;
                }
            }
        }
        catch
        {
        }
        return false;
    }

    void SaveTrayPref(bool on)
    {
        try
        {
            Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\GitHubToolbox");
            if (k != null)
            {
                k.SetValue("MinimizeToTray", on ? 1 : 0, Microsoft.Win32.RegistryValueKind.DWord);
                k.Close();
            }
        }
        catch
        {
        }
    }

    void CreateTray()
    {
        try
        {
            Icon icon = null;
            try { icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
            catch { }
            if (icon == null) icon = SystemIcons.Application;

            tray = new NotifyIcon();
            tray.Icon = icon;
            tray.Text = "GitHub 工具箱";
            tray.Visible = true;

            ContextMenuStrip menu = new ContextMenuStrip();
            ToolStripMenuItem showItem = new ToolStripMenuItem("显示窗口");
            showItem.Click += delegate { RestoreFromTray(); };
            ToolStripMenuItem exitItem = new ToolStripMenuItem("退出");
            exitItem.Click += delegate { tray.Visible = false; Close(); };
            menu.Items.Add(showItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(exitItem);
            tray.ContextMenuStrip = menu;

            tray.DoubleClick += delegate { RestoreFromTray(); };
        }
        catch
        {
            tray = null;
        }
    }

    void HideToTray()
    {
        if (tray == null) CreateTray();
        Hide();
        ShowInTaskbar = false;
        try
        {
            if (tray != null) tray.ShowBalloonTip(1200, "GitHub 工具箱", "已最小化到托盘，双击图标可恢复。", ToolTipIcon.Info);
        }
        catch
        {
        }
    }

    void RestoreFromTray()
    {
        ShowInTaskbar = true;
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
        BringToFront();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
    }


    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        try { if (tray != null) { tray.Visible = false; tray.Dispose(); tray = null; } } catch { }
        base.OnFormClosing(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        try
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (Pen pen = new Pen(Color.FromArgb(196, 201, 220)))
                e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }
        catch
        {
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        StartIntro();
        PreparePayload();
    }

    void StartIntro()
    {
        c1Target = c1Card.Top;
        logTarget = logCard.Top;
        c1Card.Top = c1Target + 18;
        logCard.Top = logTarget + 26;
        introTick = 0;
        introTimer = new System.Windows.Forms.Timer();
        introTimer.Interval = 18;
        introTimer.Tick += delegate { TickIntro(); };
        introTimer.Start();

        headTimer = new System.Windows.Forms.Timer();
        headTimer.Interval = 110;
        headTimer.Tick += delegate
        {
            headPhase += 0.16;
            if (headPanel != null) headPanel.Invalidate();
        };
        headTimer.Start();
    }

    void TickIntro()
    {
        introTick++;
        int step = 4;
        if (c1Card.Top > c1Target) c1Card.Top = Math.Max(c1Target, c1Card.Top - step);
        if (logCard.Top > logTarget) logCard.Top = Math.Max(logTarget, logCard.Top - step);
        if (c1Card.Top <= c1Target && logCard.Top <= logTarget)
        {
            introTimer.Stop();
            introTimer.Dispose();
            introTimer = null;
        }
    }

    static Color Blend(Color a, Color b, float k)
    {
        if (k < 0) k = 0; if (k > 1) k = 1;
        return Color.FromArgb(
            (int)(a.R + (b.R - a.R) * k),
            (int)(a.G + (b.G - a.G) * k),
            (int)(a.B + (b.B - a.B) * k));
    }

    void BuildUi()
    {
        // ---- 顶部（自绘标题栏：拖动 + 最小化 + 关闭）
        BufferedPanel head = new BufferedPanel();
        head.Bounds = new Rectangle(0, 0, 780, 104);
        headPanel = head;
        head.Paint += delegate(object s2, PaintEventArgs e)
        {
            Rectangle r = head.ClientRectangle;
            float k = (float)(0.5 + 0.5 * Math.Sin(headPhase));
            Color c2 = Blend(Ui.Primary2, Color.FromArgb(96, 124, 242), k * 0.4f);
            using (LinearGradientBrush b = new LinearGradientBrush(r, Ui.Primary, c2, 0f))
                e.Graphics.FillRectangle(b, r);
            using (Font f1 = Ui.Font(17f, FontStyle.Bold))
                e.Graphics.DrawString("GitHub 工具箱", f1, Brushes.White, 24, 22);
            using (Font f2 = Ui.Font(9f, FontStyle.Regular))
            {
                string sub = "GitHub 加速  ·  TLS 校验  ·  hosts 一键写入";
                e.Graphics.DrawString(sub, f2, new SolidBrush(Color.FromArgb(220, 226, 255)), 26, 62);
                SizeF sz = e.Graphics.MeasureString(sub, f2);
                using (Font f3 = Ui.Font(8.5f, FontStyle.Regular))
                    e.Graphics.DrawString("v13.1", f3, new SolidBrush(Color.FromArgb(196, 204, 250)), 26 + (int)sz.Width + 8, 64);
            }

            // 右上角状态胶囊，开窗就能看到有没有加速
            Rectangle pill = new Rectangle(574, 28, 96, 30);
            using (GraphicsPath pp = Ui.Round(pill, 15))
            {
                using (SolidBrush b = new SolidBrush(Color.FromArgb(38, 255, 255, 255))) e.Graphics.FillPath(b, pp);
                using (Pen pen = new Pen(Color.FromArgb(90, 255, 255, 255))) e.Graphics.DrawPath(pen, pp);
            }
            using (SolidBrush b = new SolidBrush(accelActive ? Color.FromArgb(110, 231, 143) : Color.FromArgb(205, 210, 224)))
                e.Graphics.FillEllipse(b, pill.X + 13, pill.Y + 11, 8, 8);
            using (Font fp = Ui.Font(9f, FontStyle.Regular))
                e.Graphics.DrawString(accelActive ? "已加速" : "未加速", fp,
                    new SolidBrush(Color.FromArgb(232, 236, 255)), pill.X + 28, pill.Y + 7);
        };
        head.MouseDown += delegate(object s2, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                dragging = true;
                dragStart = Cursor.Position;
                winStart = Location;
                head.Capture = true;
            }
        };
        head.MouseMove += delegate(object s2, MouseEventArgs e)
        {
            if (dragging)
            {
                Point now = Cursor.Position;
                Location = new Point(winStart.X + (now.X - dragStart.X), winStart.Y + (now.Y - dragStart.Y));
            }
        };
        head.MouseUp += delegate(object s2, MouseEventArgs e)
        {
            dragging = false;
            head.Capture = false;
        };
        Controls.Add(head);

        CaptionBtn btnClose = new CaptionBtn(true);
        btnClose.Bounds = new Rectangle(722, 8, 40, 30);
        btnClose.Click += delegate { Close(); };
        head.Controls.Add(btnClose);

        CaptionBtn btnMin = new CaptionBtn(false);
        btnMin.Bounds = new Rectangle(682, 8, 40, 30);
        btnMin.Click += delegate
        {
            if (chkTray != null && chkTray.Checked) HideToTray();
            else WindowState = FormWindowState.Minimized;
        };
        head.Controls.Add(btnMin);

        // ---- 卡片一：GitHub 加速
        Card c1 = new Card();
        c1.Bounds = new Rectangle(22, 124, 738, 150);
        c1Card = c1;
        Controls.Add(c1);

        lblGitDot = Dot(c1, 18, 20);
        Title(c1, "GitHub 加速", 42, 16);
        lblGitDetail = Detail(c1, 24, 44, 430);

        Label c1Meta = new Label();
        c1Meta.Text = "只改 GitHub 的 14 个域名  ·  不动系统代理  ·  还原只删自己的条目";
        c1Meta.Bounds = new Rectangle(24, 70, 430, 18);
        c1Meta.Font = Ui.Font(8.2f, FontStyle.Regular);
        c1Meta.ForeColor = Color.FromArgb(150, 155, 170);
        c1Meta.BackColor = Color.White;
        c1.Controls.Add(c1Meta);

        Panel c1Div = new Panel();
        c1Div.Bounds = new Rectangle(488, 16, 1, 74);
        c1Div.BackColor = Color.FromArgb(232, 235, 244);
        c1.Controls.Add(c1Div);

        BrandBadge scopeBadge = new BrandBadge();
        scopeBadge.Bounds = new Rectangle(506, 20, 40, 40);
        c1.Controls.Add(scopeBadge);

        Label scopeTitle = new Label();
        scopeTitle.Text = "覆盖 14 个域名";
        scopeTitle.Bounds = new Rectangle(560, 14, 160, 20);
        scopeTitle.Font = Ui.Font(9.5f, FontStyle.Bold);
        scopeTitle.ForeColor = Ui.Text;
        scopeTitle.BackColor = Color.White;
        c1.Controls.Add(scopeTitle);

        Label scopeL1 = new Label();
        scopeL1.Text = "github.com · api · raw";
        scopeL1.Bounds = new Rectangle(560, 36, 172, 18);
        scopeL1.Font = Ui.Font(7.9f, FontStyle.Regular);
        scopeL1.ForeColor = Color.FromArgb(142, 148, 166);
        scopeL1.BackColor = Color.White;
        c1.Controls.Add(scopeL1);

        Label scopeL2 = new Label();
        scopeL2.Text = "assets · avatars · objects";
        scopeL2.Bounds = new Rectangle(560, 54, 172, 18);
        scopeL2.Font = Ui.Font(7.9f, FontStyle.Regular);
        scopeL2.ForeColor = Color.FromArgb(142, 148, 166);
        scopeL2.BackColor = Color.White;
        c1.Controls.Add(scopeL2);

        Label scopeL3 = new Label();
        scopeL3.Text = "codeload · gist";
        scopeL3.Bounds = new Rectangle(560, 72, 172, 18);
        scopeL3.Font = Ui.Font(7.9f, FontStyle.Regular);
        scopeL3.ForeColor = Color.FromArgb(142, 148, 166);
        scopeL3.BackColor = Color.White;
        c1.Controls.Add(scopeL3);


        btnAccel = new FlatButton(true, false);
        btnAccel.Text = "加速 GitHub";
        btnAccel.Bounds = new Rectangle(18, 100, 130, 36);
        btnAccel.Click += delegate { RunAction("accel", "加速 GitHub"); };
        c1.Controls.Add(btnAccel);

        btnRestore = new FlatButton(false, false);
        btnRestore.Text = "还原 hosts";
        btnRestore.Bounds = new Rectangle(156, 100, 130, 36);
        btnRestore.Click += delegate { RunAction("restore", "还原 hosts"); };
        c1.Controls.Add(btnRestore);

        FlatButton btnOpen = new FlatButton(false, false);
        btnOpen.Text = "打开 GitHub";
        btnOpen.Bounds = new Rectangle(294, 100, 130, 36);
        btnOpen.Click += delegate
        {
            try { Process.Start("https://github.com"); }
            catch (Exception ex) { Log("[失败] 打不开浏览器：" + ex.Message); }
        };
        c1.Controls.Add(btnOpen);

        FlatButton btnRoute = new FlatButton(false, false);
        btnRoute.Text = "网络选路";
        btnRoute.Bounds = new Rectangle(432, 100, 130, 36);
        btnRoute.Click += delegate
        {
            try { new RouteForm().ShowDialog(this); }
            catch (Exception ex) { Log("[失败] 打不开选路面板：" + ex.Message); }
        };
        c1.Controls.Add(btnRoute);

        FlatButton btnDl = new FlatButton(false, false);
        btnDl.Text = "下载文件";
        btnDl.Bounds = new Rectangle(570, 100, 130, 36);
        btnDl.Click += delegate
        {
            try { new DlForm().ShowDialog(this); }
            catch (Exception ex) { Log("[失败] 打不开下载面板：" + ex.Message); }
        };
        c1.Controls.Add(btnDl);

        // ---- 运行记录（独立卡片）
        logCard = new Card();
        logCard.Bounds = new Rectangle(22, 384, 738, 148);
        Controls.Add(logCard);

        Label logTitle = new Label();
        logTitle.Text = "运行记录";
        logTitle.Bounds = new Rectangle(18, 14, 200, 22);
        logTitle.Font = Ui.Font(9.5f, FontStyle.Bold);
        logTitle.ForeColor = Ui.Text;
        logTitle.BackColor = Color.White;
        logCard.Controls.Add(logTitle);

        chkAuto = new CheckBox();
        chkAuto.Name = "chkAuto";
        chkAuto.Text = "定时自检：每 " + AutoMinutes + " 分钟重测一次";
        chkAuto.Bounds = new Rectangle(232, 12, 330, 26);
        chkAuto.BackColor = Color.White;
        chkAuto.ForeColor = Ui.Muted;
        chkAuto.Font = Ui.Font(8.8f, FontStyle.Regular);
        chkAuto.Checked = LoadAutoPref();
        chkAuto.CheckedChanged += delegate
        {
            SaveAutoPref(chkAuto.Checked);
            if (autoTimer != null) autoTimer.Enabled = chkAuto.Checked;
            if (chkAuto.Checked)
            {
                Log("· 定时自检已开：每 " + AutoMinutes + " 分钟重测 GitHub 各 IP，慢的自动换掉。");
                AutoCheck(true);
            }
            else Log("· 定时自检已关。");
            UpdateAutoStat();
        };
        logCard.Controls.Add(chkAuto);

        btnRefresh = new FlatButton(false, true);
        btnRefresh.Text = "刷新状态";
        btnRefresh.Bounds = new Rectangle(596, 10, 112, 26);
        btnRefresh.Click += delegate { RefreshStatus(); };
        logCard.Controls.Add(btnRefresh);

        txtLog = new TextBox();
        txtLog.Name = "txtLog";
        txtLog.Multiline = true;
        txtLog.ReadOnly = true;
        txtLog.ScrollBars = ScrollBars.Vertical;
        txtLog.BorderStyle = BorderStyle.None;
        txtLog.BackColor = Color.White;
        txtLog.ForeColor = Color.FromArgb(58, 64, 82);
        txtLog.Font = Ui.Font(9.2f, FontStyle.Regular);
        txtLog.Bounds = new Rectangle(18, 46, 700, 88);
        logCard.Controls.Add(txtLog);

        // ---- 四个状态小卡，横排在日志上方
        lblStatState = StatTile(this, "加速状态", "未启用", 22);
        lblStatCount = StatTile(this, "hosts 条目", "0 / " + DomainCount, 209);
        lblStatAuto = StatTile(this, "定时自检", "关闭", 396);
        lblStatLast = StatTile(this, "最近动作", "—", 583);
        lblStatCount.ForeColor = Ui.Primary;
        lblStatLast.ForeColor = Ui.Primary2;

        lblHint = new Label();
        lblHint.Text = "提示：加速 GitHub 需要管理员权限（启动时已授权）；点「还原 hosts」可随时恢复原样。";
        lblHint.Bounds = new Rectangle(24, 552, 520, 22);
        lblHint.ForeColor = Ui.Muted;
        lblHint.Font = Ui.Font(8.5f, FontStyle.Regular);
        lblHint.BackColor = Ui.Bg;
        Controls.Add(lblHint);

        chkTray = new CheckBox();
        chkTray.Text = "最小化到托盘";
        chkTray.Bounds = new Rectangle(600, 548, 150, 26);
        chkTray.BackColor = Ui.Bg;
        chkTray.ForeColor = Ui.Text;
        chkTray.Font = Ui.Font(9f, FontStyle.Regular);
        chkTray.Checked = LoadTrayPref();
        chkTray.CheckedChanged += delegate { SaveTrayPref(chkTray.Checked); };
        Controls.Add(chkTray);
    }

    static Label StatTile(Control parent, string title, string value, int x)
    {
        Card c = new Card();
        c.Bounds = new Rectangle(x, 288, 175, 82);
        parent.Controls.Add(c);

        Label t = new Label();
        t.Text = title;
        t.Bounds = new Rectangle(14, 9, 146, 18);
        t.Font = Ui.Font(8.4f, FontStyle.Regular);
        t.ForeColor = Ui.Muted;
        t.BackColor = Color.White;
        c.Controls.Add(t);

        Label v = new Label();
        v.Text = value;
        v.Bounds = new Rectangle(14, 33, 146, 34);
        v.Font = Ui.Font(14f, FontStyle.Bold);
        v.ForeColor = Ui.Text;
        v.BackColor = Color.White;
        c.Controls.Add(v);
        return v;
    }

    static Label Dot(Control parent, int x, int y)
    {
        Label l = new Label();
        l.Text = "●";
        l.AutoSize = false;
        l.Bounds = new Rectangle(x, y, 16, 20);
        l.Font = Ui.Font(10f, FontStyle.Regular);
        l.ForeColor = Ui.Off;
        l.BackColor = Color.White;
        parent.Controls.Add(l);
        return l;
    }

    static Label Title(Control parent, string text, int x, int y)
    {
        Label l = new Label();
        l.Text = text;
        l.AutoSize = true;
        l.Location = new Point(x, y);
        l.Font = Ui.Font(11.5f, FontStyle.Bold);
        l.ForeColor = Ui.Text;
        l.BackColor = Color.White;
        parent.Controls.Add(l);
        return l;
    }

    static Label Detail(Control parent, int x, int y, int w)
    {
        Label l = new Label();
        l.Text = "读取中…";
        l.AutoSize = false;
        l.Bounds = new Rectangle(x, y, w, 22);
        l.Font = Ui.Font(9f, FontStyle.Regular);
        l.ForeColor = Ui.Muted;
        l.BackColor = Color.White;
        parent.Controls.Add(l);
        return l;
    }

    // ------------------------------------------------------------ 状态
    void RefreshStatus()
    {
        // hosts
        string hosts = HostsPath();
        int count = 0;
        string stamp = "";
        try
        {
            if (hosts != null && File.Exists(hosts))
            {
                foreach (string line in File.ReadAllLines(hosts))
                {
                    if (line.IndexOf("generated", StringComparison.OrdinalIgnoreCase) >= 0 && line.IndexOf("# gh-accel", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        int at = line.IndexOf("generated", StringComparison.OrdinalIgnoreCase);
                        stamp = line.Substring(at + 9).Trim();
                    }
                    else if (line.IndexOf("# gh-accel", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        count++;
                    }
                }
            }
        }
        catch
        {
        }

        if (count > 0)
        {
            lblGitDetail.Text = "已启用 · " + count + " 条域名" + (stamp.Length > 0 ? " · " + stamp : "");
            lblGitDetail.ForeColor = Ui.Text;
            accelActive = true;
            UpdateDot();
        }
        else
        {
            lblGitDetail.Text = "未启用，GitHub 走系统默认解析";
            lblGitDetail.ForeColor = Ui.Muted;
            accelActive = false;
            UpdateDot();
        }

        if (lblStatState != null)
        {
            lblStatState.Text = accelActive ? "已启用" : "未启用";
            lblStatState.ForeColor = accelActive ? Ui.Ok : Ui.Muted;
        }
        if (lblStatCount != null) lblStatCount.Text = count + " / " + DomainCount;
        UpdateAutoStat();
        if (headPanel != null) headPanel.Invalidate();
    }

    static string HostsPath()
    {
        string root = Environment.GetEnvironmentVariable("SystemRoot");
        if (root == null || root.Length == 0) return null;
        return Path.Combine(root, @"System32\drivers\etc\hosts");
    }

    static bool PortAlive(int port)
    {
        try
        {
            using (TcpClient c = new TcpClient())
            {
                IAsyncResult ar = c.BeginConnect("127.0.0.1", port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(300, false)) return false;
                c.EndConnect(ar);
                return true;
            }
        }
        catch
        {
            return false;
        }
    }

    // ------------------------------------------------------------ 执行
    Process running;
    System.Windows.Forms.Timer pollTimer;
    DateTime startedAt;
    string runLogPath;
    long runLogPos;

    bool LoadAutoPref()
    {
        try
        {
            using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\GitHubToolbox"))
            {
                if (k != null)
                {
                    object v = k.GetValue("AutoCheck");
                    if (v != null) return Convert.ToInt32(v) == 1;
                }
            }
        }
        catch { }
        return false;
    }

    void SaveAutoPref(bool on)
    {
        try
        {
            Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\GitHubToolbox");
            if (k != null)
            {
                k.SetValue("AutoCheck", on ? 1 : 0, Microsoft.Win32.RegistryValueKind.DWord);
                k.Close();
            }
        }
        catch { }
    }

    void InitAuto()
    {
        autoTimer = new System.Windows.Forms.Timer();
        autoTimer.Interval = AutoMinutes * 60 * 1000;
        autoTimer.Tick += delegate { AutoCheck(false); };
        autoTimer.Enabled = (chkAuto != null && chkAuto.Checked);
        UpdateAutoStat();
    }

    // 还没加速过就没什么可换的，跳过并留一条记录
    void AutoCheck(bool fromToggle)
    {
        if (busy) return;
        if (!HasAccel())
        {
            Log("· 自检跳过：hosts 里还没有加速条目。");
            return;
        }
        if (!Program.IsAdmin())
        {
            Log("· 自检跳过：当前不是管理员权限，改不了 hosts。用管理员重开一次即可。");
            return;
        }
        Log(fromToggle ? "▶ 自检一次：重新测速" : "▶ 定时自检：重新测速");
        RunAction("accel", "自动测速换 IP");
    }

    bool HasAccel()
    {
        try
        {
            string hosts = HostsPath();
            if (!File.Exists(hosts)) return false;
            foreach (string line in File.ReadAllLines(hosts))
                if (line.IndexOf("# gh-accel", StringComparison.OrdinalIgnoreCase) >= 0) return true;
        }
        catch { }
        return false;
    }

    void UpdateAutoStat()
    {
        if (lblStatAuto == null) return;
        bool on = (chkAuto != null && chkAuto.Checked);
        lblStatAuto.Text = on ? (AutoMinutes + " 分钟") : "关闭";
        lblStatAuto.ForeColor = on ? Ui.Primary : Ui.Muted;
    }

    void SetRecent(string label)
    {
        if (lblStatLast == null) return;
        lblStatLast.Text = DateTime.Now.ToString("HH:mm") + " · " + label.Replace(" GitHub", "").Replace(" hosts", "");
        lblStatLast.ForeColor = Ui.Primary2;
    }

    void InitPulse()
    {
        pulseTimer = new System.Windows.Forms.Timer();
        pulseTimer.Interval = 700;
        pulseTimer.Tick += delegate
        {
            pulseBright = !pulseBright;
            UpdateDot();
        };
        pulseTimer.Start();
    }

    void UpdateDot()
    {
        if (lblGitDot == null) return;
        if (!accelActive) { lblGitDot.ForeColor = Ui.Off; return; }
        lblGitDot.ForeColor = pulseBright ? Ui.Ok : Color.FromArgb(88, 196, 140);
    }

    void InitPoll()
    {
        pollTimer = new System.Windows.Forms.Timer();
        pollTimer.Interval = 400;
        pollTimer.Tick += OnPoll;
    }

    void RunAction(string action, string label)
    {
        if (busy) return;
        if (script == null) { Log("· 脚本还在解包，稍等一下再点。"); return; }
        if (!Program.IsAdmin() && (action == "accel" || action == "restore"))
        {
            DialogResult dr = MessageBox.Show("加速要改系统 hosts，需要管理员权限。\r\n\r\n现在以管理员身份重启（会自动重新开始加速）？",
                "GitHub 工具箱", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (dr == DialogResult.Yes)
            {
                if (Program.RelaunchElevated(action == "accel" ? " --accel" : " --restore"))
                {
                    Application.Exit();
                    return;
                }
                MessageBox.Show("提权被取消或失败，这次不会写 hosts。", "GitHub 工具箱", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            Log("· 没有管理员权限，hosts 改不了，这次点「加速」不会生效。");
            return;
        }

        lastActionKind = action;
        busy = true;
        SetBusy(true);
        Log("");
        Log("▶ " + label);
        SetRecent(label);

        // v13.0：加速 / 还原 全部在本进程内完成，不再调 PowerShell（那台机器上会崩）
        if (action == "accel" || action == "restore")
        {
            StartNative(action);
            return;
        }

        try
        {
            string exe = FindPowerShell();
            if (exe == null) throw new Exception("找不到 powershell.exe");

            string extra = (Environment.GetEnvironmentVariable("GHTOOLBOX_DRYRUN") == "1") ? " -DryRun" : "";
            runLogPath = Path.Combine(Path.GetDirectoryName(script), "run.log");
            try { if (File.Exists(runLogPath)) File.Delete(runLogPath); } catch { }
            runLogPos = 0;
            logReadback = 0;

            // v12.7：改用 cmd 包装 + -File，输出走 cmd 重定向
            // 旧写法 -Command "& 'xxx.ps1' ... *>&1 | Out-File" 在某些机器上会让 powershell.exe 直接崩掉（弹「已停止工作」）
            string workDir = Path.GetDirectoryName(script);
            string cmdPath = Path.Combine(workDir, "run-" + action + ".cmd");
            string body = "@echo off\r\nchcp 65001 >nul\r\n\"" + exe + "\" -NoProfile -ExecutionPolicy Bypass -File \"" +
                          script + "\" -Action " + action + extra + " -NoPause >> \"" + runLogPath + "\" 2>&1\r\n";
            File.WriteAllText(cmdPath, body, Encoding.Default);

            ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", "/c \"" + cmdPath + "\"");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.WorkingDirectory = workDir;

            running = new Process();
            running.StartInfo = psi;
            running.Start();

            startedAt = DateTime.Now;
            pollTimer.Stop();
            pollTimer.Start();
            Log("（处理中，请稍等……）");
        }
        catch (Exception ex)
        {
            EndAction("启动失败：" + ex.Message);
        }
    }

    void OnPoll(object sender, EventArgs e)
    {
        try
        {
            if (running == null) { pollTimer.Stop(); return; }
            TailRunLog();
            if (running.HasExited)
            {
                TailRunLog();
                EndAction(null);
                return;
            }
            if ((DateTime.Now - startedAt).TotalSeconds > 180)
            {
                try { running.Kill(); } catch { }
                TailRunLog();
                EndAction("超过 180 秒还没结束，已强制停止。");
            }
        }
        catch (Exception ex)
        {
            Program.WriteCrash("poll", ex);
            EndAction("出错：" + ex.Message);
        }
    }

    // v12.5：脚本每打一行就立刻显示，不再等 90 秒一次性倒出来
    void TailRunLog()
    {
        try
        {
            if (runLogPath == null || !File.Exists(runLogPath)) return;
            if (txtLog == null || txtLog.IsDisposed) return;
            using (FileStream fs = new FileStream(runLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                if (runLogPos > fs.Length) runLogPos = 0;
                fs.Position = runLogPos;
                byte[] buf = new byte[fs.Length - runLogPos];
                int n = buf.Length > 0 ? fs.Read(buf, 0, buf.Length) : 0;
                if (n <= 0) return;
                string chunk = Encoding.UTF8.GetString(buf, 0, n);
                int lastNl = chunk.LastIndexOf('\n');
                string ready = lastNl >= 0 ? chunk.Substring(0, lastNl + 1) : "";
                runLogPos += Encoding.UTF8.GetByteCount(chunk.Substring(0, (lastNl >= 0 ? lastNl + 1 : 0)));
                foreach (string line in ready.Split('\n'))
                {
                    string s2 = Clean(line);
                    if (s2.Length > 0)
                    {
                        if (s2.IndexOf("回读 hosts：") >= 0)
                        {
                            try
                            {
                                string tail = s2.Substring(s2.IndexOf("回读 hosts：") + 6).Trim();
                                int sp = tail.IndexOfAny(new char[] { ' ', '条' });
                                if (sp > 0) logReadback = int.Parse(tail.Substring(0, sp));
                            }
                            catch { }
                        }
                        Log(s2);
                    }
                }
            }
        }
        catch
        {
        }
    }

    void EndAction(string error)
    {
        try { pollTimer.Stop(); } catch { }
        try { if (running != null) { try { running.WaitForExit(); } catch { } running.Dispose(); running = null; } } catch { }
        if (error != null) Log("[失败] " + error);
        else Log("· 用时 " + ((int)(DateTime.Now - startedAt).TotalSeconds) + " 秒");
        SetBusy(false);
        RefreshStatus();
        if (!accelActive && lastActionKind == "accel" && logReadback > 0)
        {
            accelActive = true;
            if (lblStatState != null) { lblStatState.Text = "已启用"; lblStatState.ForeColor = Ui.Ok; }
            if (lblStatCount != null) lblStatCount.Text = logReadback + " / " + DomainCount;
            lblGitDetail.Text = "已启用 · " + logReadback + " 条域名（界面读 hosts 被拦，按脚本回读计）";
            lblGitDetail.ForeColor = Ui.Text;
            UpdateDot();
        }
        else if (!accelActive && lastActionKind == "accel")
        {
            lblGitDetail.Text = "未启用 · 这次没写进 hosts，原因看运行记录";
            lblGitDetail.ForeColor = Ui.Warn;
        }
        busy = false;
    }

    void StartNative(string kind)
    {
        lastActionKind = kind;
        Thread th = new Thread(delegate()
        {
            List<string> lines = new List<string>();
            string err = null;
            logReadback = 0;
            int rb = 0;
            try { rb = NativeAccel.Run(kind, lines); }
            catch (Exception ex) { Program.WriteCrash("native-" + kind, ex); err = ex.Message; }
            try
            {
                BeginInvoke(new Action(delegate()
                {
                    foreach (string l in lines) Log(l);
                    if (rb > 0) logReadback = rb;
                    EndAction(err);
                }));
            }
            catch { }
        });
        th.IsBackground = true;
        th.Start();
    }

    static string Clean(string line)
    {
        string s = line.TrimEnd('\r');
        s = Regex.Replace(s, "\x1b\\[[0-9;]*[A-Za-z]", "");
        return s.Trim();
    }

    static string FindPowerShell()
    {
        string sys = Environment.GetEnvironmentVariable("SystemRoot");
        if (sys != null && sys.Length > 0)
        {
            string full = Path.Combine(sys, @"System32\WindowsPowerShell\v1.0\powershell.exe");
            if (File.Exists(full)) return full;
        }
        // 调试/非 Windows 环境
        string[] candidates = new string[] { "powershell.exe", "/tmp/pwsh/pwsh", "pwsh" };
        foreach (string c in candidates)
        {
            if (c.IndexOf('/') >= 0 && File.Exists(c)) return c;
            if (c.IndexOf('/') < 0) return c;
        }
        return null;
    }

    void SetBusy(bool on)
    {
        btnAccel.Enabled = !on;
        btnRestore.Enabled = !on;
        btnRefresh.Enabled = !on;
        Cursor = on ? Cursors.WaitCursor : Cursors.Default;
    }

    void LogReady()
    {
        string hosts = HostsPath();
        if (hosts == null || hosts.Length == 0) hosts = @"C:\Windows\System32\drivers\etc\hosts";
        bool autoOn = (chkAuto != null && chkAuto.Checked);
        Log("准备就绪。加速只改 GitHub 的 14 个域名，随时可一键还原。");
        Log("· hosts：" + hosts);
        Log("· 只写 # gh-accel 段，不碰你自己加的行；定时自检" + (autoOn ? "已开（" + AutoMinutes + " 分钟）" : "未开") + "。");
        Log("· 点「加速 GitHub」开始，结束后这里会列出每个域名的测速结果。");
        Log("· 窗口先画出来、脚本后台解包：如果按钮先是灰的，等一两秒就会变亮。");
    }

    void Log(string line)
    {
        if (line.Length == 0)
        {
            AppendText("");
            return;
        }
        AppendText("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + line);
    }

    void AppendText(string line)
    {
        if (txtLog == null || txtLog.IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke((MethodInvoker)delegate { AppendText(line); }); }
            catch { }
            return;
        }
        txtLog.AppendText(line + "\r\n");
    }
}

class DlForm : Form
{
    const string ResAria = "Aria2.data";
    TextBox txt;
    Button btnStart, btnPaste, btnCancel;
    ProgressBar bar;
    Label lbl;
    TextBox log;
    Process proc;
    bool running;

    public DlForm()
    {
        Text = "下载 GitHub 文件（16 线程）";
        ClientSize = new Size(600, 330);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.White;
        Font = Ui.Font(9f, FontStyle.Regular);

        Label t = new Label();
        t.Text = "粘贴 GitHub 链接（release / archive / raw），先测两条镜像的速度，再用快的下";
        t.Bounds = new Rectangle(18, 14, 566, 22);
        t.ForeColor = Ui.Muted;
        Controls.Add(t);

        txt = new TextBox();
        txt.Bounds = new Rectangle(18, 40, 470, 26);
        txt.Font = Ui.Font(9f, FontStyle.Regular);
        Controls.Add(txt);

        btnPaste = MakeBtn("粘贴", 494, 40, 90);
        btnPaste.Click += delegate
        {
            try
            {
                string clip = Clipboard.ContainsText() ? Clipboard.GetText().Trim() : "";
                if (clip.Length > 0) txt.Text = clip;
            }
            catch { }
        };
        Controls.Add(btnPaste);

        btnStart = MakeBtn("开始下载", 18, 76, 120);
        btnStart.Click += delegate { StartDl(); };
        Controls.Add(btnStart);

        btnCancel = MakeBtn("取消", 146, 76, 90);
        btnCancel.Enabled = false;
        btnCancel.Click += delegate { StopDl(); };
        Controls.Add(btnCancel);

        bar = new ProgressBar();
        bar.Bounds = new Rectangle(246, 78, 336, 20);
        bar.Minimum = 0; bar.Maximum = 100;
        Controls.Add(bar);

        lbl = new Label();
        lbl.Text = "等待开始";
        lbl.Bounds = new Rectangle(18, 106, 564, 20);
        lbl.ForeColor = Ui.Muted;
        Controls.Add(lbl);

        log = new TextBox();
        log.Bounds = new Rectangle(18, 132, 564, 180);
        log.Multiline = true;
        log.ReadOnly = true;
        log.ScrollBars = ScrollBars.Vertical;
        log.BackColor = Color.FromArgb(248, 248, 250);
        log.BorderStyle = BorderStyle.FixedSingle;
        log.Font = Ui.Font(8.5f, FontStyle.Regular);
        Controls.Add(log);
    }

    Button MakeBtn(string text, int x, int y, int w)
    {
        Button b = new Button();
        b.Text = text;
        b.Bounds = new Rectangle(x, y, w, 26);
        b.FlatStyle = FlatStyle.System;
        return b;
    }

    static string AriaPath()
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GitHubToolbox");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "aria2c.exe");
        Assembly asm = Assembly.GetExecutingAssembly();
        using (Stream res = asm.GetManifestResourceStream(ResAria))
        {
            if (res == null) throw new Exception("内置下载器缺失（资源 " + ResAria + "）");
            if (File.Exists(path) && new FileInfo(path).Length == res.Length) return path;
            string tmp = path + ".tmp";
            using (FileStream fs = new FileStream(tmp, FileMode.Create, FileAccess.Write)) res.CopyTo(fs);
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }
        return path;
    }


    static string Kb(long b)
    {
        if (b >= 1048576) return (b / 1048576.0).ToString("0.00") + " MB";
        return (b / 1024.0).ToString("0") + " KB";
    }

    static long Probe(string url)
    {
        try
        {
            System.Net.HttpWebRequest req = (System.Net.HttpWebRequest)System.Net.WebRequest.Create(url);
            req.Timeout = 8000;
            req.ReadWriteTimeout = 8000;
            req.UserAgent = "aria2/1.37.0";
            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            using (System.Net.WebResponse resp = req.GetResponse())
            using (Stream s = resp.GetResponseStream())
            {
                byte[] buf = new byte[65536];
                long total = 0, t0 = -1;
                while (total < 1048576)
                {
                    int n = s.Read(buf, 0, buf.Length);
                    if (n <= 0) break;
                    if (t0 < 0) t0 = sw.ElapsedMilliseconds;
                    total += n;
                    if (sw.ElapsedMilliseconds - t0 > 4000) break;
                }
                sw.Stop();
                double secs = Math.Max(0.2, (sw.ElapsedMilliseconds - (t0 < 0 ? 0 : t0)) / 1000.0);
                return (long)(total / secs);
            }
        }
        catch { return 0; }
    }

    void StartDl()
    {
        if (running) return;
        string url = txt.Text.Trim();
        if (url.Length == 0) { MessageBox.Show("先粘贴一个链接。", Text); return; }
        string exe;
        try { exe = AriaPath(); }
        catch (Exception ex) { MessageBox.Show(ex.Message, Text); return; }

        log.Clear();
        bar.Value = 0;
        running = true;
        btnStart.Enabled = false;
        btnCancel.Enabled = true;

        bool gh = url.StartsWith("https://github.com/") || url.StartsWith("https://raw.githubusercontent.com/") || url.StartsWith("https://codeload.github.com/");
        string[] urls;
        if (gh)
        {
            string[] cand = new string[] { "https://gh-proxy.com/" + url, "https://ghfast.top/" + url };
            long[] sp = new long[cand.Length];
            Thread[] ts = new Thread[cand.Length];
            for (int i = 0; i < cand.Length; i++)
            {
                int idx2 = i;
                ts[i] = new Thread(delegate() { sp[idx2] = Probe(cand[idx2]); });
                ts[i].IsBackground = true;
                ts[i].Start();
            }
            for (int i = 0; i < ts.Length; i++) ts[i].Join(12000);
            for (int i = 0; i < cand.Length; i++)
            {
                string host = cand[i].Substring(8);
                host = host.Substring(0, host.IndexOf('/'));
                Say("测速 " + host + "：" + (sp[i] > 0 ? Kb(sp[i]) + "/s" : "不可用"));
            }
            int[] order = sp[0] >= sp[1] ? new int[] { 0, 1 } : new int[] { 1, 0 };
            urls = new string[] { cand[order[0]], cand[order[1]] };
        }
        else urls = new string[] { url };

        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        Thread th = new Thread(delegate()
        {
            int idx = 0;
            foreach (string u in urls)
            {
                idx++;
                Say("线路 " + idx + "：" + u);
                int code = RunOne(exe, dir, u);
                if (code == 0)
                {
                    Done("完成，文件在 " + dir);
                    return;
                }
                Say("线路 " + idx + " 失败（退出码 " + code + "），换下一条。");
            }
            Done("两条线路都失败了。把链接发给助手，从云端转存。");
        });
        th.IsBackground = true;
        th.Start();
    }

    int RunOne(string exe, string dir, string url)
    {
        ProcessStartInfo psi = new ProcessStartInfo(exe);
        psi.Arguments = "--dir=\"" + dir + "\" -x16 -s16 -k1M --continue --file-allocation=none "
            + "--auto-file-renaming=false --summary-interval=1 \"" + url + "\"";
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        proc = new Process();
        proc.StartInfo = psi;
        try { proc.Start(); }
        catch (Exception ex) { Say("启动下载器失败：" + ex.Message); proc = null; return -1; }
        Thread rd = new Thread(delegate() { Pump(proc.StandardOutput); });
        rd.IsBackground = true;
        rd.Start();
        Thread rd2 = new Thread(delegate() { Pump(proc.StandardError); });
        rd2.IsBackground = true;
        rd2.Start();
        proc.WaitForExit();
        int code = proc.ExitCode;
        proc = null;
        return code;
    }

    void Pump(StreamReader r)
    {
        char[] buf = new char[512];
        StringBuilder line = new StringBuilder();
        while (true)
        {
            int n;
            try { n = r.Read(buf, 0, buf.Length); }
            catch { return; }
            if (n <= 0) break;
            for (int i = 0; i < n; i++)
            {
                char c = buf[i];
                if (c == '\r' || c == '\n')
                {
                    if (line.Length > 0) { Handle(line.ToString()); line.Length = 0; }
                }
                else line.Append(c);
            }
        }
        if (line.Length > 0) Handle(line.ToString());
    }

    void Handle(string s)
    {
        if (s.Length == 0) return;
        int pct = -1;
        Match m = Regex.Match(s, @"\((\d+)%\)");
        if (m.Success) { int.TryParse(m.Groups[1].Value, out pct); }
        string dl = "";
        Match md = Regex.Match(s, @"DL:([0-9.]+[KMG]i?B)");
        if (md.Success) dl = md.Groups[1].Value;
        if (pct >= 0)
        {
            int v = pct;
            SetProgress(v, dl.Length > 0 ? (v + "%  " + dl + "/s") : (v + "%"));
            return;
        }
        if (s.StartsWith("[#") && s.IndexOf("SIZE:") < 0) return;
        Say(s);
    }

    void SetProgress(int v, string text)
    {
        try
        {
            BeginInvoke((MethodInvoker)delegate()
            {
                if (v < 0) v = 0; if (v > 100) v = 100;
                bar.Value = v;
                lbl.Text = "已下载 " + text;
            });
        }
        catch { }
    }

    void Say(string s)
    {
        try
        {
            BeginInvoke((MethodInvoker)delegate()
            {
                if (log.TextLength > 20000) log.Clear();
                log.AppendText(s + "\r\n");
            });
        }
        catch { }
    }

    void Done(string s)
    {
        try
        {
            BeginInvoke((MethodInvoker)delegate()
            {
                running = false;
                btnStart.Enabled = true;
                btnCancel.Enabled = false;
                lbl.Text = s;
                if (s.StartsWith("完成")) bar.Value = 100;
            });
        }
        catch { }
    }

    void StopDl()
    {
        try { if (proc != null) proc.Kill(); }
        catch { }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        StopDl();
        base.OnFormClosing(e);
    }
}


// =====================================================================================
// v13.0 原生加速：借鉴 Watt Toolkit(Steam++) 的两条核心做法
//  1) 每个域名用一份「人工核实过」的固定 IP 池，不盲信当场 DNS 解析结果；
//  2) 判定「能不能用」不看 TCP 通不通，而是真发一次 TLS ClientHello，等服务器回 ServerHello。
//     这个探测自己拼字节、走裸 socket，不经过 Schannel/.NET 的 TLS 栈，
//     所以那台机器上 SslStream 握手全挂的问题对它完全没影响。
// =====================================================================================
static class NativeAccel
{
    public static readonly string[] P_Github = new string[] { "20.205.243.166", "140.82.112.3", "140.82.113.4", "140.82.114.3", "4.237.22.38" };
    public static readonly string[] P_Api = new string[] { "20.205.243.168", "140.82.112.5", "140.82.113.5", "20.27.177.116", "20.200.245.245" };
    public static readonly string[] P_Assets = new string[] { "185.199.108.215", "185.199.109.215", "185.199.110.215", "185.199.111.215" };
    public static readonly string[] P_Raw = new string[] { "185.199.108.133", "185.199.109.133", "185.199.110.133", "185.199.111.133" };
    public static readonly string[] P_Code = new string[] { "20.205.243.165", "140.82.112.9", "140.82.113.9" };

    public const string Tag = "# gh-accel";
    public const string MarkerA = "# ==== GitHub Accel BEGIN ====";
    public const string MarkerB = "# ==== GitHub Accel END ====";

    public static List<KeyValuePair<string, string[]>> Map()
    {
        List<KeyValuePair<string, string[]>> m = new List<KeyValuePair<string, string[]>>();
        string[][] rawGroup = new string[][] { P_Assets, P_Raw, P_Code };
        m.Add(new KeyValuePair<string, string[]>("github.com", P_Github));
        m.Add(new KeyValuePair<string, string[]>("www.github.com", P_Github));
        m.Add(new KeyValuePair<string, string[]>("api.github.com", P_Api));
        m.Add(new KeyValuePair<string, string[]>("github.githubassets.com", P_Assets));
        m.Add(new KeyValuePair<string, string[]>("raw.githubusercontent.com", P_Raw));
        m.Add(new KeyValuePair<string, string[]>("avatars.githubusercontent.com", P_Raw));
        m.Add(new KeyValuePair<string, string[]>("objects.githubusercontent.com", P_Raw));
        m.Add(new KeyValuePair<string, string[]>("gist.githubusercontent.com", P_Raw));
        m.Add(new KeyValuePair<string, string[]>("gist.github.com", P_Code));
        m.Add(new KeyValuePair<string, string[]>("camo.githubusercontent.com", P_Raw));
        m.Add(new KeyValuePair<string, string[]>("user-images.githubusercontent.com", P_Raw));
        m.Add(new KeyValuePair<string, string[]>("media.githubusercontent.com", P_Raw));
        m.Add(new KeyValuePair<string, string[]>("private-user-images.githubusercontent.com", P_Raw));
        m.Add(new KeyValuePair<string, string[]>("codeload.github.com", P_Code));
        return m;
    }

    public static string HostsPathOut()
    {
        string root = Environment.GetEnvironmentVariable("SystemRoot");
        if (root == null || root.Length == 0) return null;
        return Path.Combine(root, @"System32\drivers\etc\hosts");
    }

    static void BE16(Stream s, int v)
    {
        s.WriteByte((byte)((v >> 8) & 0xFF));
        s.WriteByte((byte)(v & 0xFF));
    }

    static void BE24(Stream s, int v)
    {
        s.WriteByte((byte)((v >> 16) & 0xFF));
        s.WriteByte((byte)((v >> 8) & 0xFF));
        s.WriteByte((byte)(v & 0xFF));
    }

    static byte[] BuildHello(string host)
    {
        byte[] nameBytes = Encoding.ASCII.GetBytes(host);

        MemoryStream ext = new MemoryStream();
        // server_name
        MemoryStream sni = new MemoryStream();
        BE16(sni, nameBytes.Length + 3);
        sni.WriteByte(0);
        BE16(sni, nameBytes.Length);
        sni.Write(nameBytes, 0, nameBytes.Length);
        BE16(ext, 0);
        BE16(ext, (int)sni.Length);
        byte[] sniB = sni.ToArray();
        ext.Write(sniB, 0, sniB.Length);
        // supported_groups  x25519 + secp256r1
        BE16(ext, 10); BE16(ext, 6); BE16(ext, 4); BE16(ext, 0x001D); BE16(ext, 0x0017);
        // signature_algorithms
        BE16(ext, 13); BE16(ext, 6); BE16(ext, 4); BE16(ext, 0x0403); BE16(ext, 0x0503);
        // ec_point_formats
        BE16(ext, 11); BE16(ext, 2); ext.WriteByte(1); ext.WriteByte(0);
        byte[] extB = ext.ToArray();

        MemoryStream hs = new MemoryStream();
        hs.WriteByte(0x01);
        MemoryStream body = new MemoryStream();
        BE16(body, 0x0303);
        Random rnd = new Random(Environment.TickCount ^ host.Length);
        for (int i = 0; i < 32; i++) body.WriteByte((byte)rnd.Next(256));
        body.WriteByte(0);                 // session id len
        BE16(body, 12);                    // cipher suites len
        BE16(body, 0xC02F); BE16(body, 0xC030); BE16(body, 0x009E);
        BE16(body, 0x009C); BE16(body, 0x0035); BE16(body, 0x002F);
        body.WriteByte(1); body.WriteByte(0);  // compression
        BE16(body, extB.Length);
        body.Write(extB, 0, extB.Length);
        byte[] bodyB = body.ToArray();
        BE24(hs, bodyB.Length);
        hs.Write(bodyB, 0, bodyB.Length);
        byte[] hsB = hs.ToArray();

        MemoryStream rec = new MemoryStream();
        rec.WriteByte(0x16); rec.WriteByte(0x03); rec.WriteByte(0x01);
        BE16(rec, hsB.Length);
        rec.Write(hsB, 0, hsB.Length);
        return rec.ToArray();
    }

    public static int HelloProbe(string ip, string host, int waitMs)
    {
        Socket sk = null;
        try
        {
            byte[] hello = BuildHello(host);
            sk = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            IAsyncResult ar = sk.BeginConnect(IPAddress.Parse(ip), 443, null, null);
            if (!ar.AsyncWaitHandle.WaitOne(waitMs, false)) return -1;
            sk.EndConnect(ar);
            sk.SendTimeout = waitMs;
            sk.ReceiveTimeout = waitMs;
            Stopwatch sw = Stopwatch.StartNew();
            sk.Send(hello);
            byte[] buf = new byte[16];
            int n = 0;
            try { n = sk.Receive(buf); } catch { return -1; }
            sw.Stop();
            if (n < 4) return -1;
            if (buf[0] == 0x16) return (int)sw.ElapsedMilliseconds;   // 真 ServerHello
            if (buf[0] == 0x15) return -2;                            // TLS alert：端口确实在跑 TLS，只是拒了这段 hello
            return -1;
        }
        catch { return -1; }
        finally { try { if (sk != null) sk.Close(); } catch { } }
    }

    static void FlushDns()
    {
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo("ipconfig", "/flushdns");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            Process p = Process.Start(psi);
            p.WaitForExit(3000);
        }
        catch { }
    }

    static List<string> ReadAll(string path)
    {
        List<string> l = new List<string>();
        if (!File.Exists(path)) return l;
        string[] all = File.ReadAllLines(path);
        for (int i = 0; i < all.Length; i++) l.Add(all[i]);
        return l;
    }

    static void WriteAll(string path, List<string> lines)
    {
        Encoding enc = new UTF8Encoding(false);
        File.WriteAllLines(path, lines.ToArray(), enc);
    }

    public static int Run(string kind, List<string> log)
    {
        string hosts = HostsPathOut();
        log.Add("· hosts：" + hosts);
        Stopwatch total = Stopwatch.StartNew();

        List<string> old = ReadAll(hosts);
        List<string> clean = new List<string>();
        for (int i = 0; i < old.Count; i++)
        {
            string ln = old[i];
            if (ln.IndexOf(Tag) >= 0) continue;
            if (ln.Trim() == MarkerA || ln.Trim() == MarkerB) continue;
            clean.Add(ln);
        }

        if (kind == "restore")
        {
            WriteAll(hosts, clean);
            FlushDns();
            log.Add("· 已清掉 hosts 里的加速条目，GitHub 回到系统默认解析。");
            log.Add("· 用时 " + ((int)total.Elapsed.TotalSeconds) + " 秒。");
            return 0;
        }

        log.Add("① 按域名逐个发 TLS 握手（自己拼 ClientHello，不经系统 TLS 栈）……");
        List<KeyValuePair<string, string>> chosen = new List<KeyValuePair<string, string>>();
        List<string> failed = new List<string>();

        List<KeyValuePair<string, string[]>> map = Map();
        for (int i = 0; i < map.Count; i++)
        {
            string domain = map[i].Key;
            string[] ips = map[i].Value;
            string useIp = null;
            int useMs = -1;
            string softIp = null;
            for (int j = 0; j < ips.Length; j++)
            {
                int ms = HelloProbe(ips[j], domain, 900);
                if (ms >= 0) { useIp = ips[j]; useMs = ms; break; }
                if (ms == -2 && softIp == null) softIp = ips[j];
            }
            bool soft = false;
            if (useIp == null && softIp != null) { useIp = softIp; soft = true; }
            if (useIp != null)
            {
                chosen.Add(new KeyValuePair<string, string>(domain, useIp));
                if (soft) log.Add(string.Format("  {0,-40} -> {1,-16} 端口在跑 TLS（握手被拒，仍写入）", domain, useIp));
                else log.Add(string.Format("  {0,-40} -> {1,-16} {2} ms", domain, useIp, useMs));
            }
            else
            {
                failed.Add(domain);
                log.Add(string.Format("  {0,-40} -> 池里 {1} 个 IP 全部无响应", domain, ips.Length));
            }
        }

        if (chosen.Count == 0)
        {
            log.Add("");
            log.Add("  所有域名都没握手成功：这条线路对 GitHub 封锁较彻底，hosts 方案无效，建议改用代理。");
            log.Add("· 用时 " + ((int)total.Elapsed.TotalSeconds) + " 秒。");
            return 0;
        }

        List<string> block = new List<string>();
        block.Add(MarkerA);
        block.Add(Tag + " generated " + DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
        for (int i = 0; i < chosen.Count; i++)
            block.Add(chosen[i].Value + " " + chosen[i].Key + " " + Tag);
        block.Add(MarkerB);

        List<string> merged = new List<string>();
        for (int i = 0; i < clean.Count; i++) merged.Add(clean[i]);
        if (merged.Count > 0 && merged[merged.Count - 1].Trim().Length != 0) merged.Add("");
        for (int i = 0; i < block.Count; i++) merged.Add(block[i]);

        try { WriteAll(hosts, merged); }
        catch (Exception ex)
        {
            log.Add("");
            log.Add("  写 hosts 失败：" + ex.Message);
            log.Add("  检查：杀毒软件是否锁了 hosts / 文件是否只读。");
            return 0;
        }
        FlushDns();

        int readback = 0;
        List<string> back = ReadAll(hosts);
        for (int i = 0; i < back.Count; i++) if (back[i].IndexOf(Tag) >= 0) readback++;

        log.Add("");
        log.Add("· 回读 hosts：" + readback + " 条带标记的行");
        log.Add("· 已写入 " + chosen.Count + " 条 GitHub 域名，换 IP 已刷 DNS 缓存。");
        if (failed.Count > 0)
        {
            log.Add("· 没写进去：" + string.Join("、", failed.ToArray()));
            bool hasAssets = false;
            for (int i = 0; i < failed.Count; i++)
                if (failed[i].IndexOf("githubassets") >= 0 || failed[i].IndexOf("avatars") >= 0) hasAssets = true;
            if (hasAssets) log.Add("· 注意：githubassets 不通时页面会是白的（样式脚本取不到），需要再点一次换 IP。");
        }
        log.Add("· 总用时 " + ((int)total.Elapsed.TotalSeconds) + " 秒。");
        log.Add("· 关掉所有 Chrome 标签页重开（Chrome 自带 DNS 缓存），访问 github.com 试试。");
        return readback;
    }
}
