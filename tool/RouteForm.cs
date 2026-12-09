using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

class RouteForm : Form
{
    const string MarkBegin = "# route-accel begin";
    const string MarkEnd = "# route-accel end";
    const string RegPath = @"Software\GitHubToolbox";

    static readonly string[] DnsName = { "阿里 DNS", "腾讯 DNS", "114 DNS", "百度 DNS" };
    static readonly string[] DnsIp = { "223.5.5.5", "119.29.29.29", "114.114.114.114", "180.76.76.76" };

    TextBox txtDomain, txtOut;
    CheckBox[] chk;
    FlatButton btnRun, btnRestore, btnClose;
    bool busy;
    bool dragging;
    Point dragStart, winStart;

    public RouteForm()
    {
        Text = "网络选路";
        ClientSize = new Size(640, 512);
        BackColor = Ui.Bg;
        FormBorderStyle = FormBorderStyle.None;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        Font = Ui.Font(9f, FontStyle.Regular);
        DoubleBuffered = true;
        AutoScaleMode = AutoScaleMode.None;
        try { BuildUi(); }
        catch (Exception ex)
        {
            Program.WriteCrash("route-init", ex);
            MessageBox.Show("界面初始化失败：" + ex.Message, "网络选路", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    void BuildUi()
    {
        Panel head = new Panel();
        head.Bounds = new Rectangle(0, 0, 640, 66);
        head.Paint += delegate(object s, PaintEventArgs e)
        {
            Rectangle r = head.ClientRectangle;
            using (LinearGradientBrush b = new LinearGradientBrush(r, Ui.Primary, Ui.Primary2, 0f))
                e.Graphics.FillRectangle(b, r);
            using (Font f1 = Ui.Font(15f, FontStyle.Bold))
                e.Graphics.DrawString("网络选路", f1, Brushes.White, 22, 12);
            using (Font f2 = Ui.Font(8.6f, FontStyle.Regular))
                e.Graphics.DrawString("DNS 择优  ·  IP 择优  ·  写入 hosts", f2,
                    new SolidBrush(Color.FromArgb(222, 228, 255)), 24, 40);
        };
        head.MouseDown += delegate(object s, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                dragging = true; dragStart = Cursor.Position; winStart = Location; head.Capture = true;
            }
        };
        head.MouseMove += delegate(object s, MouseEventArgs e)
        {
            if (dragging)
            {
                Point now = Cursor.Position;
                Location = new Point(winStart.X + (now.X - dragStart.X), winStart.Y + (now.Y - dragStart.Y));
            }
        };
        head.MouseUp += delegate(object s, MouseEventArgs e) { dragging = false; head.Capture = false; };
        Controls.Add(head);

        CaptionBtn btnX = new CaptionBtn(true);
        btnX.Bounds = new Rectangle(592, 8, 38, 28);
        btnX.Click += delegate { Close(); };
        head.Controls.Add(btnX);

        Label tip = new Label();
        tip.Text = "只给能正常打开的站点提速：测出最快的 DNS 和最快的 IP，不动代理、不绕网络。";
        tip.Bounds = new Rectangle(20, 76, 600, 20);
        tip.ForeColor = Ui.Muted;
        tip.Font = Ui.Font(8.6f, FontStyle.Regular);
        tip.BackColor = Ui.Bg;
        Controls.Add(tip);

        Label lbl = new Label();
        lbl.Text = "站点域名";
        lbl.Bounds = new Rectangle(20, 104, 64, 24);
        lbl.ForeColor = Ui.Text;
        lbl.BackColor = Ui.Bg;
        Controls.Add(lbl);

        txtDomain = new TextBox();
        txtDomain.Name = "txtDomain";
        txtDomain.Text = "github.com";
        txtDomain.Bounds = new Rectangle(90, 101, 250, 26);
        txtDomain.BorderStyle = BorderStyle.FixedSingle;
        txtDomain.Font = Ui.Font(10f, FontStyle.Regular);
        Controls.Add(txtDomain);

        btnRun = new FlatButton(true, false);
        btnRun.Text = "开始选路";
        btnRun.Bounds = new Rectangle(356, 99, 120, 30);
        btnRun.Click += delegate { StartWork(); };
        Controls.Add(btnRun);

        btnRestore = new FlatButton(false, false);
        btnRestore.Text = "还原";
        btnRestore.Bounds = new Rectangle(486, 99, 120, 30);
        btnRestore.Click += delegate { RestoreAll(); };
        Controls.Add(btnRestore);

        chk = new CheckBox[DnsIp.Length];
        for (int i = 0; i < DnsIp.Length; i++)
        {
            CheckBox c = new CheckBox();
            c.Text = DnsName[i] + " " + DnsIp[i];
            c.Bounds = new Rectangle(20 + (i % 2) * 300, 136 + (i / 2) * 26, 290, 24);
            c.Checked = true;
            c.ForeColor = Ui.Text;
            c.BackColor = Ui.Bg;
            c.Font = Ui.Font(8.4f, FontStyle.Regular);
            chk[i] = c;
            Controls.Add(c);
        }

        Panel wrap = new Panel();
        wrap.Bounds = new Rectangle(20, 192, 600, 266);
        wrap.BackColor = Color.White;
        wrap.Paint += delegate(object s, PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath p = Ui.Round(new Rectangle(1, 1, wrap.Width - 3, wrap.Height - 3), 12))
                using (Pen pen = new Pen(Ui.Border)) e.Graphics.DrawPath(pen, p);
        };
        Controls.Add(wrap);

        txtOut = new TextBox();
        txtOut.Name = "txtOut";
        txtOut.Multiline = true;
        txtOut.ReadOnly = true;
        txtOut.ScrollBars = ScrollBars.Vertical;
        txtOut.BorderStyle = BorderStyle.None;
        txtOut.BackColor = Color.White;
        txtOut.ForeColor = Color.FromArgb(58, 64, 82);
        txtOut.Font = Ui.Font(9f, FontStyle.Regular);
        txtOut.Bounds = new Rectangle(16, 14, 568, 236);
        wrap.Controls.Add(txtOut);
        Controls.Add(wrap);

        Label foot = new Label();
        foot.Text = "全程可还原：hosts 只写带标记的一段，DNS 用原来的设置恢复。";
        foot.Bounds = new Rectangle(20, 470, 430, 22);
        foot.ForeColor = Ui.Muted;
        foot.Font = Ui.Font(8.5f, FontStyle.Regular);
        foot.BackColor = Ui.Bg;
        Controls.Add(foot);

        btnClose = new FlatButton(false, true);
        btnClose.Text = "关闭";
        btnClose.Bounds = new Rectangle(528, 466, 92, 28);
        btnClose.Click += delegate { Close(); };
        Controls.Add(btnClose);

        Log("就绪。默认勾了 4 个公共 DNS，先点「开始选路」。");
    }

    void ApplyRound()
    {
        try
        {
            using (GraphicsPath p = Ui.Round(new Rectangle(0, 0, Width, Height), 12))
            {
                Region old = Region;
                Region = new Region(p);
                if (old != null) old.Dispose();
            }
        }
        catch { }
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); ApplyRound(); }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        try
        {
            Opacity = 0;
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
            t.Interval = 22;
            t.Tick += delegate
            {
                try { Opacity = Math.Min(1, Opacity + 0.18); } catch { }
                if (Opacity >= 1) { t.Stop(); t.Dispose(); }
            };
            t.Start();
        }
        catch { }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        try
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath p = Ui.Round(new Rectangle(0, 0, Width - 1, Height - 1), 12))
                using (Pen pen = new Pen(Color.FromArgb(196, 201, 220))) e.Graphics.DrawPath(pen, p);
        }
        catch { }
    }

    void Log(string s)
    {
        if (InvokeRequired)
        {
            BeginInvoke(new MethodInvoker(delegate { Log(s); }));
            return;
        }
        txtOut.AppendText("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + s + "\r\n");
    }

    void StartWork()
    {
        if (busy) return;
        string domain = txtDomain.Text.Trim();
        if (domain.Length == 0 || domain.IndexOf("/") >= 0 || domain.IndexOf(" ") >= 0)
        {
            Log("域名不对，只填像 github.com 这样的主机名。");
            return;
        }
        if (!Program.IsAdmin())
        {
            Log("需要管理员权限：改 DNS 和 hosts 都要。用管理员重新打开本程序。");
            return;
        }
        bool any = false;
        for (int i = 0; i < chk.Length; i++) if (chk[i].Checked) any = true;
        if (!any)
        {
            Log("至少勾一个 DNS 再测。");
            return;
        }

        busy = true;
        btnRun.Enabled = false;
        btnRestore.Enabled = false;
        Thread t = new Thread(delegate() { DoWork(domain); });
        t.IsBackground = true;
        t.Start();
    }

    void DoWork(string domain)
    {
        try
        {
            Log("开始：" + domain);

            // 1) 测 DNS：谁解析得最快
            int bestMs = int.MaxValue;
            string bestIp = null;
            List<string> bestAddrs = null;
            for (int i = 0; i < DnsIp.Length; i++)
            {
                if (!chk[i].Checked) continue;
                int ms = 0;
                string err = null;
                List<string> ips = QueryA(DnsIp[i], domain, 1800, out ms, out err);
                if (ips == null || ips.Count == 0)
                {
                    Log("  " + DnsName[i] + " " + DnsIp[i] + " · 失败（" + (err == null ? "无响应" : err) + "）");
                    continue;
                }
                Log("  " + DnsName[i] + " " + DnsIp[i] + " · " + ms + " ms · " + Join(ips));
                if (ms < bestMs)
                {
                    bestMs = ms; bestIp = DnsIp[i]; bestAddrs = ips;
                }
            }

            if (bestIp == null)
            {
                Log("四个 DNS 都没解析出来，换个域名试试，或检查网络。");
                return;
            }
            Log("最快的 DNS：" + bestIp + "（" + bestMs + " ms）");

            // 2) 记住旧 DNS，再换成最快的
            string idx, prev;
            string r = RunPs(DnsReadScript(), out idx, out prev);
            if (idx == null || !IsNumber(idx))
            {
                Log("读不到当前网卡：" + r);
                return;
            }
            string oldIdx, oldPrev;
            LoadPrev(out oldIdx, out oldPrev);
            if (oldIdx == null || oldIdx != idx) SavePrev(idx, prev);
            Log("当前网卡 #" + idx + "，原 DNS：" + (prev.Length == 0 ? "自动获取" : prev));

            string setMsg = SetDns(idx, bestIp);
            if (setMsg.Length > 0)
            {
                Log("换 DNS 失败：" + setMsg);
                return;
            }
            Log("已把网卡 #" + idx + " 的 DNS 换成 " + bestIp);
            FlushDns();

            // 3) IP 择优：对解析结果逐个连 443
            Thread.Sleep(250);
            int bestTcp = int.MaxValue;
            string bestAddr = null;
            foreach (string a in bestAddrs)
            {
                int ms = TcpMs(a, 443, 1200);
                if (ms < 0)
                {
                    Log("  IP " + a + " · 连不上 443");
                    continue;
                }
                Log("  IP " + a + " · " + ms + " ms");
                if (ms < bestTcp) { bestTcp = ms; bestAddr = a; }
            }

            if (bestAddr == null)
            {
                Log("这些 IP 都连不上 443，hosts 先不动。DNS 已经换成最快的了，可以直接用。");
                return;
            }
            Log("最快的 IP：" + bestAddr + "（" + bestTcp + " ms）");

            string hostsPath = HostsPath();
            string old = File.ReadAllText(hostsPath, Encoding.UTF8);
            string neu = MergeBlock(old, domain, bestAddr);
            if (neu != old)
            {
                BackupOnce(hostsPath, old);
                WriteHosts(hostsPath, neu);
                FlushDns();
                Log("已写入 hosts：" + bestAddr + " " + domain + "（标记段 " + MarkBegin + "）");
            }
            else Log("hosts 里已经是最快的那条，不用改。");
            Log("完成。点「还原」可同时恢复 DNS 和 hosts。");
        }
        catch (Exception ex)
        {
            Program.WriteCrash("route-work", ex);
            Log("出错：" + ex.Message);
        }
        finally
        {
            try
            {
                BeginInvoke(new MethodInvoker(delegate
                {
                    busy = false;
                    btnRun.Enabled = true;
                    btnRestore.Enabled = true;
                }));
            }
            catch { }
        }
    }

    void RestoreAll()
    {
        if (busy) return;
        if (!Program.IsAdmin())
        {
            Log("需要管理员权限才能恢复 DNS 和 hosts。");
            return;
        }
        busy = true;
        btnRun.Enabled = false;
        btnRestore.Enabled = false;
        Thread t = new Thread(delegate()
        {
            try
            {
                string hostsPath = HostsPath();
                if (File.Exists(hostsPath))
                {
                    string old = File.ReadAllText(hostsPath, Encoding.UTF8);
                    string neu = RemoveBlock(old);
                    if (neu != old)
                    {
                        WriteHosts(hostsPath, neu);
                        FlushDns();
                        Log("hosts 标记段已删掉。");
                    }
                    else Log("hosts 里没有选路条目。");
                }

                string idx, prev;
                LoadPrev(out idx, out prev);
                if (idx == null || idx.Length == 0)
                {
                    Log("没有保存过 DNS 设置，不用还原。");
                }
                else
                {
                    string msg = RestoreDns(idx, prev);
                    if (msg.Length == 0) Log("DNS 已恢复：" + (prev.Length == 0 ? "自动获取" : prev));
                    else Log("恢复 DNS 失败：" + msg);
                    ClearPrev();
                }
                Log("还原完成。");
            }
            catch (Exception ex)
            {
                Program.WriteCrash("route-restore", ex);
                Log("还原出错：" + ex.Message);
            }
            finally
            {
                try
                {
                    BeginInvoke(new MethodInvoker(delegate
                    {
                        busy = false; btnRun.Enabled = true; btnRestore.Enabled = true;
                    }));
                }
                catch { }
            }
        });
        t.IsBackground = true;
        t.Start();
    }

    // ---------- 网络部分 ----------

    static bool IsNumber(string s)
    {
        if (s == null || s.Length == 0) return false;
        for (int i = 0; i < s.Length; i++)
            if (s[i] < '0' || s[i] > '9') return false;
        return true;
    }

    static string Join(List<string> l)
    {
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < l.Count; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append(l[i]);
        }
        return sb.ToString();
    }

    static List<string> QueryA(string server, string domain, int timeoutMs, out int ms, out string err)
    {
        ms = -1;
        err = null;
        List<string> result = new List<string>();
        try
        {
            int id;
            byte[] pkt = BuildQuery(domain, out id);
            UdpClient udp = new UdpClient();
            udp.Client.ReceiveTimeout = timeoutMs;
            IPEndPoint ep = new IPEndPoint(IPAddress.Parse(server), 53);
            Stopwatch sw = Stopwatch.StartNew();
            udp.Send(pkt, pkt.Length, ep);
            byte[] buf = udp.Receive(ref ep);
            ms = (int)sw.ElapsedMilliseconds;
            udp.Close();
            if (buf.Length < 12) { err = "返回太短"; return null; }
            int flags = ((buf[2] & 0xFF) << 8) | (buf[3] & 0xFF);
            if ((flags & 0x000F) != 0) { err = "RCODE " + (flags & 0x000F); return null; }
            int qd = ((buf[4] & 0xFF) << 8) | (buf[5] & 0xFF);
            int an = ((buf[6] & 0xFF) << 8) | (buf[7] & 0xFF);
            int off = 12;
            for (int i = 0; i < qd; i++)
            {
                while (off < buf.Length && buf[off] != 0)
                {
                    if ((buf[off] & 0xC0) == 0xC0) { off += 2; goto qdone; }
                    off += buf[off] + 1;
                }
                off++;
            qdone:
                off += 4;
            }
            for (int i = 0; i < an && off + 10 <= buf.Length; i++)
            {
                // 跳过名字
                while (off < buf.Length && buf[off] != 0)
                {
                    if ((buf[off] & 0xC0) == 0xC0) { off += 2; goto nameDone; }
                    off += buf[off] + 1;
                }
                off++;
            nameDone:
                if (off + 10 > buf.Length) break;
                int type = ((buf[off] & 0xFF) << 8) | (buf[off + 1] & 0xFF);
                int rdlen = ((buf[off + 8] & 0xFF) << 8) | (buf[off + 9] & 0xFF);
                off += 10;
                if (type == 1 && rdlen == 4 && off + 4 <= buf.Length)
                {
                    string ip = ((buf[off] & 0xFF) + "." + (buf[off + 1] & 0xFF) + "." +
                                 (buf[off + 2] & 0xFF) + "." + (buf[off + 3] & 0xFF));
                    if (!result.Contains(ip)) result.Add(ip);
                }
                off += rdlen;
            }
            if (result.Count == 0) { err = "没有 A 记录"; return null; }
            return result;
        }
        catch (Exception ex)
        {
            err = ex.Message;
            return null;
        }
    }

    static byte[] BuildQuery(string domain, out int id)
    {
        Random rnd = new Random();
        id = rnd.Next(1, 60000);
        MemoryStream ms = new MemoryStream();
        ms.Write(new byte[] { (byte)(id >> 8), (byte)id, 0x01, 0x00, 0x00, 0x01, 0, 0, 0, 0, 0, 0 }, 0, 12);
        string[] parts = domain.Split(new char[] { '.' });
        foreach (string p in parts)
        {
            byte[] b = Encoding.ASCII.GetBytes(p);
            ms.WriteByte((byte)b.Length);
            ms.Write(b, 0, b.Length);
        }
        ms.WriteByte(0);
        ms.Write(new byte[] { 0, 1, 0, 1 }, 0, 4);
        return ms.ToArray();
    }

    static int TcpMs(string ip, int port, int timeoutMs)
    {
        Socket s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            s.NoDelay = true;
            Stopwatch sw = Stopwatch.StartNew();
            IAsyncResult ar = s.BeginConnect(new IPEndPoint(IPAddress.Parse(ip), port), null, null);
            if (!ar.AsyncWaitHandle.WaitOne(timeoutMs, false)) return -1;
            s.EndConnect(ar);
            return (int)sw.ElapsedMilliseconds;
        }
        catch
        {
            return -1;
        }
        finally { try { s.Close(); } catch { } }
    }

    static string HostsPath()
    {
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (win.Length == 0) win = Environment.GetEnvironmentVariable("SystemRoot");
        if (win == null || win.Length == 0) win = @"C:\Windows";
        return Path.Combine(win, @"System32\drivers\etc\hosts");
    }

    static string MergeBlock(string content, string domain, string ip)
    {
        string[] lines = content.Replace("\r\n", "\n").Split(new char[] { '\n' });
        Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int b = -1, e = -1;
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].Trim() == MarkBegin) b = i;
            else if (lines[i].Trim() == MarkEnd) e = i;
        }
        if (b >= 0 && e > b)
        {
            for (int i = b + 1; i < e; i++)
            {
                string t = lines[i].Trim();
                if (t.Length == 0 || t.StartsWith("#")) continue;
                string[] sp = t.Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (sp.Length >= 2) map[sp[1]] = sp[0];
            }
        }
        map[domain] = ip;
        StringBuilder block = new StringBuilder();
        block.Append(MarkBegin).Append("\n");
        foreach (KeyValuePair<string, string> kv in map)
            block.Append(kv.Value).Append(" ").Append(kv.Key).Append("\n");
        block.Append(MarkEnd).Append("\n");

        if (b >= 0 && e > b)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < b; i++) sb.Append(lines[i]).Append("\n");
            sb.Append(block.ToString().TrimEnd('\n'));
            int start = e + 1;
            if (start < lines.Length)
            {
                sb.Append("\n");
                for (int i = start; i < lines.Length; i++)
                {
                    sb.Append(lines[i]);
                    if (i < lines.Length - 1) sb.Append("\n");
                }
            }
            else sb.Append("\n");
            return sb.ToString();
        }

        string trimmed = content.TrimEnd('\r', '\n');
        return trimmed + (trimmed.Length == 0 ? "" : "\n\n") + block.ToString();
    }

    static string RemoveBlock(string content)
    {
        string[] lines = content.Replace("\r\n", "\n").Split(new char[] { '\n' });
        int b = -1, e = -1;
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].Trim() == MarkBegin) b = i;
            else if (lines[i].Trim() == MarkEnd) e = i;
        }
        if (b < 0 || e <= b) return content;
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < lines.Length; i++)
        {
            if (i >= b && i <= e) continue;
            sb.Append(lines[i]);
            if (i < lines.Length - 1) sb.Append("\n");
        }
        string r = sb.ToString();
        while (r.EndsWith("\n\n")) r = r.Substring(0, r.Length - 1);
        return r;
    }

    static void WriteHosts(string path, string content)
    {
        string crlf = content.Replace("\r\n", "\n").Replace("\n", "\r\n");
        File.WriteAllText(path, crlf, new UTF8Encoding(false));
    }

    static void BackupOnce(string hostsPath, string content)
    {
        try
        {
            string bak = hostsPath + ".gh-route.bak";
            if (!File.Exists(bak)) WriteHosts(bak, content);
        }
        catch { }
    }

    static void FlushDns()
    {
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo("ipconfig", "/flushdns");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            Process p = Process.Start(psi);
            if (p != null) p.WaitForExit(3000);
        }
        catch { }
    }

    // ---------- PowerShell 部分 ----------

    static string PsExe()
    {
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (win.Length == 0) win = Environment.GetEnvironmentVariable("SystemRoot");
        if (win == null || win.Length == 0) win = @"C:\Windows";
        return Path.Combine(win, @"WindowsPowerShell\v1.0\powershell.exe");
    }

    static string DnsReadScript()
    {
        return "$ErrorActionPreference='Stop';" +
               "$a=$null;" +
               "try{$a=(Get-NetIPConfiguration | Where-Object {$_.IPv4DefaultGateway -ne $null} | Select-Object -First 1).InterfaceIndex}catch{};" +
               "if(-not $a){try{$a=(Get-NetAdapter | Where-Object {$_.Status -eq 'Up'} | Select-Object -First 1).ifIndex}catch{}};" +
               "if(-not $a){Write-Output 'NOADAPTER'; exit 2};" +
               "$s='';" +
               "try{$s=((Get-DnsClientServerAddress -InterfaceIndex $a -AddressFamily IPv4).ServerAddresses) -join ','}catch{};" +
               "Write-Output (\"$a|$s\")";
    }

    static string SetDnsScript(string index, string ip)
    {
        return "Set-DnsClientServerAddress -InterfaceIndex " + index + " -ServerAddresses @('" + ip + "') -ErrorAction Stop;" +
               "Write-Output 'OK'";
    }

    static string RestoreDnsScript(string index, string prev)
    {
        if (prev.Length == 0)
            return "Set-DnsClientServerAddress -InterfaceIndex " + index + " -ResetServerAddresses -ErrorAction Stop; Write-Output 'OK'";
        string[] parts = prev.Split(new char[] { ',' });
        StringBuilder list = new StringBuilder();
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].Trim().Length == 0) continue;
            if (list.Length > 0) list.Append(",");
            list.Append("'").Append(parts[i].Trim()).Append("'");
        }
        if (list.Length == 0)
            return "Set-DnsClientServerAddress -InterfaceIndex " + index + " -ResetServerAddresses -ErrorAction Stop; Write-Output 'OK'";
        return "Set-DnsClientServerAddress -InterfaceIndex " + index + " -ServerAddresses @(" + list + ") -ErrorAction Stop; Write-Output 'OK'";
    }

    static string RunPs(string script, out string idx, out string prev)
    {
        idx = null; prev = null;
        try
        {
            string b64 = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            ProcessStartInfo psi = new ProcessStartInfo(PsExe(),
                "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + b64);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;
            Process p = Process.Start(psi);
            string o = p.StandardOutput.ReadToEnd();
            string er = p.StandardError.ReadToEnd();
            p.WaitForExit(8000);
            o = o.Trim();
            if (o.Length > 300) o = o.Substring(0, 300) + "…";
            if (o.Length == 0) return er.Trim();
            string[] sp = o.Split(new char[] { '|' });
            if (sp.Length >= 1) idx = sp[0].Trim();
            if (sp.Length >= 2) prev = sp[1].Trim();
            return o;
        }
        catch (Exception ex)
        {
            string m = ex.Message;
            if (m.Length > 180) m = m.Substring(0, 180) + "…";
            return "PowerShell 启动失败：" + m;
        }
    }

    static string SetDns(string index, string ip)
    {
        string a, b;
        string o = RunPs(SetDnsScript(index, ip), out a, out b);
        if (o == "OK") return "";
        return o;
    }

    static string RestoreDns(string index, string prev)
    {
        string a, b;
        string o = RunPs(RestoreDnsScript(index, prev), out a, out b);
        if (o == "OK") return "";
        return o;
    }

    static void SavePrev(string idx, string prev)
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RegPath))
            {
                k.SetValue("RouteDnsIndex", idx, RegistryValueKind.String);
                k.SetValue("RouteDnsPrev", prev, RegistryValueKind.String);
            }
        }
        catch { }
    }

    static void LoadPrev(out string idx, out string prev)
    {
        idx = null; prev = null;
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RegPath))
            {
                if (k == null) return;
                object a = k.GetValue("RouteDnsIndex");
                object b = k.GetValue("RouteDnsPrev");
                if (a != null) idx = a.ToString();
                if (b != null) prev = b.ToString();
            }
        }
        catch { }
    }

    static void ClearPrev()
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RegPath, true))
            {
                if (k == null) return;
                k.DeleteValue("RouteDnsIndex", false);
                k.DeleteValue("RouteDnsPrev", false);
            }
        }
        catch { }
    }
}
