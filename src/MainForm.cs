using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Storage.Streams;

namespace DormBeacon;

internal sealed class MainForm : Form
{
    private readonly AppSettings _settings;
    private readonly bool _minimizedStart;
    private readonly float _scale;
    private EventWaitHandle _showEvent;
    private Thread _showListener;

    // header
    private Label _lblTitle, _lblSub;
    private Panel _badge;
    private Label _lblBadge;
    private Label _lblStatus, _lblConfig;

    // parameter inputs
    private TextBox _txtUuid, _txtMajor, _txtMinor, _txtTxPower, _txtCompany;
    private Label _lblUuidPreview;

    // control buttons
    private Button _btnStart, _btnStop, _btnRead;
    private Button _btnSave;
    private Button _btnEnvCheck;

    // schedule
    private CheckBox _chkSchedule, _chkAutoStart;
    private ComboBox _cmbOnH, _cmbOnM, _cmbOffH, _cmbOffM;
    private Button _btnApplySchedule;

    // log
    private TextBox _txtLog;
    private NotifyIcon _tray;
    private ContextMenuStrip _trayMenu;
    private System.Windows.Forms.Timer _timer;
    private Label _lblPlaceholder;

    private bool _applying;
    private bool _reading;
    private bool _reallyExit;
    private string _lastLoggedStatus = "";
    private readonly System.Collections.Generic.HashSet<string> _doneToday = new();
    private string _todayKey = "";

    private static readonly Color Accent = Color.FromArgb(37, 99, 235);
    private static readonly Color Bg = Color.FromArgb(243, 246, 251);
    private static readonly Color Card = Color.White;
    private static readonly Color Stroke = Color.FromArgb(222, 229, 240);
    private static readonly Color TextMain = Color.FromArgb(15, 23, 42);
    private static readonly Color TextSub = Color.FromArgb(100, 116, 139);
    private static readonly Color Success = Color.FromArgb(15, 160, 90);
    private static readonly Color Danger = Color.FromArgb(220, 50, 50);
    private static readonly Color Idle = Color.FromArgb(148, 163, 184);

    public MainForm(bool minimized)
    {
        _minimizedStart = minimized;
        _scale = DeviceDpi / 96f;
        if (_scale <= 0) _scale = 1f;
        _settings = AppSettings.Load();

        Text = "宿舍签到信标";
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Bg;
        Font = new Font("Microsoft YaHei UI", 9.5f);
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(S(860), S(980));
        MinimumSize = new Size(S(860) + 16, S(700) + 40);
        AutoScroll = true;

        BuildUi();
        LoadSettingsToUi();
        SetupTray();
        SetupShowListener();
        SetupTimer();
        Log("就绪。当前参数: UUID=" + _settings.Uuid + "  Major=" + _settings.Major + "  Minor=" + _settings.Minor);
    }

    private int S(int v) => (int)Math.Round(v * _scale);
    private Font F(float points, FontStyle style = FontStyle.Regular) => new Font("Microsoft YaHei UI", points, style);

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (_minimizedStart) HideToTray();
        if (EnvCheck.IsFirstRunOnThisMachine())
        {
            using var dlg = new EnvCheckForm();
            dlg.ShowDialog(this);
            Log("首次运行环境检测已完成（本机: " + Environment.MachineName + "）");
        }
    }

    // ---------------- UI ----------------
    private void BuildUi()
    {
        var root = new Panel { Dock = DockStyle.Fill, BackColor = Bg, AutoScroll = true };
        Controls.Add(root);

        const int cardX = 20;
        const int cardW = 820;

        int y = 14;

        // ---- header ----
        _lblTitle = new Label
        {
            Text = "宿舍签到信标",
            Font = F(17f, FontStyle.Bold),
            ForeColor = TextMain,
            AutoSize = true,
            Location = new Point(S(cardX), S(y))
        };
        root.Controls.Add(_lblTitle);

        _lblSub = new Label
        {
            Text = "BLE 广播工具 · 仅限本人宿舍使用",
            Font = F(9.5f),
            ForeColor = TextSub,
            AutoSize = true,
            Location = new Point(S(cardX + 2), S(y + 36))
        };
        root.Controls.Add(_lblSub);

        _badge = new Panel
        {
            Size = new Size(S(104), S(34)),
            Location = new Point(S(cardX + cardW - 104), S(y + 4)),
            BackColor = Idle
        };
        _lblBadge = new Label
        {
            Text = "已停止",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = Color.White,
            Font = F(10f, FontStyle.Bold)
        };
        _badge.Controls.Add(_lblBadge);
        root.Controls.Add(_badge);

        y += 74;

        // ---- status card ----
        var statusCard = CardPanel(cardX, y, cardW, 132);
        root.Controls.Add(statusCard);

        AddLabel(statusCard, "当前状态", TextSub, 18, 12);
        _lblStatus = new Label { Text = "● 已停止", Font = F(13f, FontStyle.Bold), ForeColor = TextSub, AutoSize = true, Location = new Point(S(18), S(34)) };
        statusCard.Controls.Add(_lblStatus);
        _lblConfig = new Label { Text = "", ForeColor = TextSub, Font = F(9.5f), AutoSize = true, Location = new Point(S(18), S(68)) };
        statusCard.Controls.Add(_lblConfig);
        _lblPlaceholder = new Label
        {
            Text = "⚠ 尚未填写真实信标参数：当前是占位值（全 0 UUID / Major 1）。请先填入或“读取真信标”。",
            ForeColor = Color.FromArgb(190, 90, 20),
            Font = F(9f, FontStyle.Bold),
            AutoSize = true,
            Location = new Point(S(18), S(94)),
            Visible = false
        };
        statusCard.Controls.Add(_lblPlaceholder);

        y += 140;

        // ---- control card ----
        var ctrlCard = CardPanel(cardX, y, cardW, 122);
        root.Controls.Add(ctrlCard);

        _btnStart = MakeButton("▶ 开始广播", Accent, Color.White, 136);
        _btnStart.Location = new Point(S(18), S(16));
        _btnStart.Click += (s, e) => StartFromUi();
        ctrlCard.Controls.Add(_btnStart);

        _btnStop = MakeButton("■ 停止广播", Color.White, TextMain, 116);
        _btnStop.Location = new Point(S(164), S(16));
        _btnStop.FlatAppearance.BorderColor = Stroke;
        _btnStop.FlatAppearance.BorderSize = 1;
        _btnStop.Enabled = false;
        _btnStop.Click += (s, e) => StopFromUi();
        ctrlCard.Controls.Add(_btnStop);

        _btnRead = MakeButton("读取真信标", Color.White, TextMain, 136);
        _btnRead.Location = new Point(S(290), S(16));
        _btnRead.FlatAppearance.BorderColor = Stroke;
        _btnRead.FlatAppearance.BorderSize = 1;
        _btnRead.Click += async (s, e) => await ReadBeaconAsync();
        ctrlCard.Controls.Add(_btnRead);

        _btnEnvCheck = MakeButton("环境检测", Color.White, TextMain, 110);
        _btnEnvCheck.Location = new Point(S(438), S(16));
        _btnEnvCheck.FlatAppearance.BorderColor = Stroke;
        _btnEnvCheck.FlatAppearance.BorderSize = 1;
        _btnEnvCheck.Click += (s, e) =>
        {
            using var dlg = new EnvCheckForm();
            dlg.ShowDialog(this);
            Log("环境检测完成（本机: " + Environment.MachineName + "）");
        };
        ctrlCard.Controls.Add(_btnEnvCheck);

        var lblHint = new Label
        {
            Text = "机器与手机在同一房间时，开始广播即可在宿舍内完成签到。\r\n参数变化时，可先到走廊设备下点“读取真信标”，再一键填入保存。",
            ForeColor = TextSub,
            Font = F(9f),
            AutoSize = false,
            Width = S(784),
            Height = S(42),
            Location = new Point(S(18), S(60))
        };
        ctrlCard.Controls.Add(lblHint);

        y += 126;

        // ---- params card ----
        var paramCard = CardPanel(cardX, y, cardW, 232);
        root.Controls.Add(paramCard);

        AddLabel(paramCard, "信标参数", TextMain, 18, 12, 10f, FontStyle.Bold);
        AddLabel(paramCard, "服务端实际下发的只有 UUID + Major；Minor 仅作参考，可任意设置。", TextSub, 118, 14, 9f);

        int py = 50;
        _txtUuid = AddField(paramCard, "UUID", 18, py, 392);
        _txtMajor = AddField(paramCard, "Major", 432, py, 110);
        _txtMinor = AddField(paramCard, "Minor", 562, py, 110);

        py += 58;
        _txtTxPower = AddField(paramCard, "TxPower (dBm)", 18, py, 130);
        _txtCompany = AddField(paramCard, "Company (hex)", 262, py, 130);

        _lblUuidPreview = new Label
        {
            Text = "",
            ForeColor = TextSub,
            Font = F(9f),
            AutoSize = true,
            Location = new Point(S(432), S(py + 26))
        };
        paramCard.Controls.Add(_lblUuidPreview);

        py += 68;
        _btnSave = MakeButton("应用并保存参数", Accent, Color.White, 168);
        _btnSave.Location = new Point(S(18), S(py));
        _btnSave.Click += (s, e) => ApplyParameters(false);
        paramCard.Controls.Add(_btnSave);

        y += 240;

        // ---- schedule card ----
        var schedCard = CardPanel(cardX, y, cardW, 190);
        root.Controls.Add(schedCard);

        AddLabel(schedCard, "定时与启动", TextMain, 18, 12, 10f, FontStyle.Bold);

        _chkSchedule = new CheckBox
        {
            Text = "每日定时自动开启 / 停止广播",
            AutoSize = true,
            Font = F(9.5f),
            ForeColor = TextMain,
            Location = new Point(S(18), S(46)),
            Checked = true
        };
        schedCard.Controls.Add(_chkSchedule);

        AddLabel(schedCard, "开始", TextSub, 18, 80, 9f);
        _cmbOnH = MakeCombo(64, 76); _cmbOnM = MakeCombo(144, 114);
        schedCard.Controls.Add(_cmbOnH); schedCard.Controls.Add(_cmbOnM);

        AddLabel(schedCard, "停止", TextSub, 224, 80, 9f);
        _cmbOffH = MakeCombo(270, 76); _cmbOffM = MakeCombo(350, 114);
        schedCard.Controls.Add(_cmbOffH); schedCard.Controls.Add(_cmbOffM);

        _btnApplySchedule = MakeButton("应用定时", Accent, Color.White, 112);
        _btnApplySchedule.Location = new Point(S(470), S(74));
        _btnApplySchedule.Click += (s, e) => ApplyScheduleFromUi();
        schedCard.Controls.Add(_btnApplySchedule);

        _chkAutoStart = new CheckBox
        {
            Text = "开机自动启动本程序（最小化到托盘）",
            AutoSize = true,
            Font = F(9.5f),
            ForeColor = TextMain,
            Location = new Point(S(18), S(120))
        };
        _chkAutoStart.CheckedChanged += (s, e) => OnAutoStartChanged();
        schedCard.Controls.Add(_chkAutoStart);

        AddLabel(schedCard, "应用定时会写入当前用户的 Windows 计划任务；若权限不足会提示以管理员身份重试。", TextSub, 18, 152, 8.8f);

        y += 196;

        // ---- log card ----
        var logCard = CardPanel(cardX, y, cardW, 216);
        root.Controls.Add(logCard);

        AddLabel(logCard, "运行日志", TextMain, 18, 12, 10f, FontStyle.Bold);

        _txtLog = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BackColor = Color.FromArgb(250, 251, 253),
            ForeColor = TextMain,
            BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Consolas", 9.5f),
            Location = new Point(S(18), S(40)),
            Size = new Size(S(784), S(164))
        };
        logCard.Controls.Add(_txtLog);

        y += 222;
        root.AutoScrollMinSize = new Size(0, S(y));
    }

    private Panel CardPanel(int x, int y, int w, int h)
    {
        return new Panel
        {
            Location = new Point(S(x), S(y)),
            Size = new Size(S(w), S(h)),
            BackColor = Card,
            BorderStyle = BorderStyle.FixedSingle
        };
    }

    private void AddLabel(Control parent, string text, Color color, int x, int y, float points = 9.5f, FontStyle style = FontStyle.Regular)
    {
        parent.Controls.Add(new Label
        {
            Text = text,
            ForeColor = color,
            Font = F(points, style),
            AutoSize = true,
            Location = new Point(S(x), S(y))
        });
    }

    private Button MakeButton(string text, Color back, Color fore, int width)
    {
        var b = new Button
        {
            Text = text,
            Width = S(width),
            Height = S(36),
            BackColor = back,
            ForeColor = fore,
            FlatStyle = FlatStyle.Flat,
            Font = F(10f, FontStyle.Bold),
            Cursor = Cursors.Hand,
            UseVisualStyleBackColor = false
        };
        b.FlatAppearance.BorderSize = 0;
        return b;
    }

    private TextBox AddField(Control parent, string label, int x, int y, int width)
    {
        parent.Controls.Add(new Label
        {
            Text = label,
            ForeColor = TextSub,
            Font = F(9f),
            AutoSize = true,
            Location = new Point(S(x), S(y))
        });
        var tb = new TextBox
        {
            Location = new Point(S(x), S(y + 22)),
            Width = S(width),
            BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Consolas", 10.5f)
        };
        parent.Controls.Add(tb);
        return tb;
    }

    private ComboBox MakeCombo(int x, int width)
    {
        var c = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Location = new Point(S(x), S(74)),
            Width = S(width)
        };
        for (int i = 0; i < 24; i++) c.Items.Add(i.ToString("00"));
        for (int i = 0; i < 60; i += 5) c.Items.Add(i.ToString("00"));
        return c;
    }

    // ---------------- tray / show listener ----------------
    private void SetupTray()
    {
        _trayMenu = new ContextMenuStrip();
        _trayMenu.Items.Add("显示主界面", null, (s, e) => ShowFromTray());
        _trayMenu.Items.Add("开始广播", null, (s, e) => StartFromUi());
        _trayMenu.Items.Add("停止广播", null, (s, e) => StopFromUi());
        _trayMenu.Items.Add(new ToolStripSeparator());
        _trayMenu.Items.Add("退出", null, (s, e) =>
        {
            _reallyExit = true;
            _tray.Visible = false;
            Close();
        });

        _tray = new NotifyIcon
        {
            Icon = SystemIcons.Application,
            Visible = true,
            Text = "宿舍签到信标",
            ContextMenuStrip = _trayMenu
        };
        _tray.DoubleClick += (s, e) => ShowFromTray();
    }

    private void SetupShowListener()
    {
        try
        {
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\DormBeacon_Show");
            _showListener = new Thread(() =>
            {
                while (true)
                {
                    try
                    {
                        if (!_showEvent.WaitOne(500)) continue;
                        if (IsDisposed) return;
                        BeginInvoke(new Action(ShowFromTray));
                    }
                    catch { return; }
                }
            }) { IsBackground = true };
            _showListener.Start();
        }
        catch { }
    }

    private void ShowFromTray()
    {
        if (IsDisposed) return;
        Show();
        ShowInTaskbar = true;
        WindowState = FormWindowState.Normal;
        Activate();
        BringToFront();
    }

    private void HideToTray()
    {
        ShowInTaskbar = false;
        Hide();
    }

    private void SetupTimer()
    {
        _timer = new System.Windows.Forms.Timer { Interval = 1000 };
        _timer.Tick += (s, e) => { RefreshStatus(); RunInternalSchedule(); };
        _timer.Start();
    }

    /// <summary>In-app daily schedule: starts/stops the broadcast at the configured
    /// time while the tray app is running. Works without creating Windows tasks.</summary>
    private void RunInternalSchedule()
    {
        var t = _settings.Trigger;
        if (!t.Enabled) return;

        var now = DateTime.Now;
        string day = now.ToString("yyyy-MM-dd");
        if (day != _todayKey) { _todayKey = day; _doneToday.Clear(); }

        string onKey = day + "|on";
        string offKey = day + "|off";

        if (!_doneToday.Contains(onKey) && now.Hour == t.OnHour && now.Minute == t.OnMinute)
        {
            _doneToday.Add(onKey);
            Log("定时: 自动开始广播");
            StartFromUi();
        }
        if (!_doneToday.Contains(offKey) && now.Hour == t.OffHour && now.Minute == t.OffMinute)
        {
            _doneToday.Add(offKey);
            Log("定时: 自动停止广播");
            StopFromUi();
        }
    }

    // ---------------- Load / save settings ----------------
    private void LoadSettingsToUi()
    {
        _applying = true;
        _txtUuid.Text = _settings.Uuid;
        _txtMajor.Text = _settings.Major.ToString();
        _txtMinor.Text = _settings.Minor.ToString();
        _txtTxPower.Text = _settings.TxPower.ToString();
        _txtCompany.Text = "0x" + _settings.Company.ToString("X4");
        _chkSchedule.Checked = _settings.Trigger.Enabled;
        _chkAutoStart.Checked = ScheduleManager.IsAutoStartEnabled();

        if (_cmbOnH.Items.Count > 0)
        {
            _cmbOnH.SelectedItem = _settings.Trigger.OnHour.ToString("00");
            _cmbOnM.SelectedItem = _settings.Trigger.OnMinute.ToString("00");
            _cmbOffH.SelectedItem = _settings.Trigger.OffHour.ToString("00");
            _cmbOffM.SelectedItem = _settings.Trigger.OffMinute.ToString("00");
        }
        _applying = false;
        UpdateUuidPreview();
    }

    private void UpdateUuidPreview()
    {
        var u = (_txtUuid.Text ?? "").Trim().ToUpperInvariant().Replace("-", "");
        _lblUuidPreview.Text = "格式: 8-4-4-4-12（当前 " + u.Length + " 位十六进制）";
        bool placeholder = IsPlaceholder(_txtUuid.Text, _txtMajor.Text);
        if (_lblPlaceholder != null) _lblPlaceholder.Visible = placeholder;
    }

    private static bool IsPlaceholder(string uuid, string major)
    {
        var clean = (uuid ?? "").Trim().ToUpperInvariant().Replace("-", "");
        var placeholder = AppSettings.PlaceholderUuid.Replace("-", "");
        return string.Equals(clean, placeholder, StringComparison.OrdinalIgnoreCase);
    }

    private bool ApplyParameters(bool quiet)
    {
        try
        {
            var uuid = (_txtUuid.Text ?? "").Trim().ToUpperInvariant();
            var uuidClean = uuid.Replace("-", "");
            if (uuidClean.Length != 32 || !Regex.IsMatch(uuidClean, "^[0-9A-F]{32}$"))
            {
                MessageBox.Show(this, "UUID 格式不正确，应为 8-4-4-4-12 的 32 位十六进制。", "参数错误", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            uuid = uuidClean.Substring(0, 8) + "-" + uuidClean.Substring(8, 4) + "-" +
                   uuidClean.Substring(12, 4) + "-" + uuidClean.Substring(16, 4) + "-" + uuidClean.Substring(20, 12);

            if (!int.TryParse(_txtMajor.Text.Trim(), out int major) || major < 0 || major > 65535)
            { MessageBox.Show(this, "Major 需为 0-65535 的整数。", "参数错误", MessageBoxButtons.OK, MessageBoxIcon.Warning); return false; }
            if (!int.TryParse(_txtMinor.Text.Trim(), out int minor) || minor < 0 || minor > 65535)
            { MessageBox.Show(this, "Minor 需为 0-65535 的整数。", "参数错误", MessageBoxButtons.OK, MessageBoxIcon.Warning); return false; }
            if (!int.TryParse(_txtTxPower.Text.Trim(), out int tx) || tx < -128 || tx > 127)
            { MessageBox.Show(this, "TxPower 需为 -128 到 127 的整数。", "参数错误", MessageBoxButtons.OK, MessageBoxIcon.Warning); return false; }

            var ctext = (_txtCompany.Text ?? "").Trim();
            if (ctext.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) ctext = ctext.Substring(2);
            if (!int.TryParse(ctext, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int comp) || comp <= 0 || comp > 0xFFFF)
            { MessageBox.Show(this, "Company 需为十六进制 0001-FFFF。", "参数错误", MessageBoxButtons.OK, MessageBoxIcon.Warning); return false; }

            _settings.Uuid = uuid;
            _settings.Major = major;
            _settings.Minor = minor;
            _settings.TxPower = tx;
            _settings.Company = comp;
            _settings.Trigger.Enabled = _chkSchedule.Checked;
            _settings.Trigger.OnHour = int.Parse((string)_cmbOnH.SelectedItem ?? "22");
            _settings.Trigger.OnMinute = int.Parse((string)_cmbOnM.SelectedItem ?? "00");
            _settings.Trigger.OffHour = int.Parse((string)_cmbOffH.SelectedItem ?? "23");
            _settings.Trigger.OffMinute = int.Parse((string)_cmbOffM.SelectedItem ?? "00");
            _settings.Save();

            _txtUuid.Text = uuid;
            UpdateUuidPreview();
            Log("参数已保存: UUID=" + uuid + "  Major=" + major + "  Minor=" + minor + "  TxPower=" + tx);

            if (Broadcaster.IsRunning)
            {
                Log("广播运行中，正在用新参数重启…");
                Broadcaster.RequestStop();
                Broadcaster.WaitForStop(3000);
                Broadcaster.Start(_settings, out _);
            }
            if (!quiet) Log("已应用。");
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "保存失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    private void ApplyScheduleFromUi()
    {
        if (!ApplyParameters(true)) return;
        if (_settings.Trigger.OffHour == _settings.Trigger.OnHour && _settings.Trigger.OffMinute <= _settings.Trigger.OnMinute)
        {
            MessageBox.Show(this, "停止时间应晚于开始时间。", "参数错误", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        string on = Fmt(_settings.Trigger.OnHour, _settings.Trigger.OnMinute);
        string off = Fmt(_settings.Trigger.OffHour, _settings.Trigger.OffMinute);

        if (_settings.Trigger.Enabled)
        {
            // 内置定时：只要本程序在托盘运行就生效，不依赖系统任务
            Log("内置定时已启用: 每天 " + on + " 开始广播，" + off + " 停止广播（程序保持运行即可生效）");
        }
        else
        {
            Log("内置定时已关闭");
        }

        // 同时尝试创建 Windows 计划任务（程序未运行时也能按时开关）。
        string msg = "";
        bool ok = ScheduleManager.ApplySchedule(_settings, out msg);
        if (ok)
        {
            Log("已创建 Windows 计划任务: Open " + on + " / Close " + off);
        }
        else
        {
            Log("未能创建 Windows 计划任务（不影响内置定时）: " + msg.Replace("\n", " "));
        }
    }

    private bool RunElevatedApplySchedule()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = ScheduleManager.ExePath,
                Arguments = "--apply-schedule",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var p = Process.Start(psi);
            if (p == null) return false;
            p.WaitForExit(60000);
            return p.HasExited && p.ExitCode == 0;
        }
        catch (Exception ex)
        {
            Log("需要管理员权限: " + ex.Message);
            return false;
        }
    }

    private static string Fmt(int h, int m) => h.ToString("00") + ":" + m.ToString("00");

    private void OnAutoStartChanged()
    {
        if (_applying) return;
        bool on = _chkAutoStart.Checked;
        string msg = "";
        if (!ScheduleManager.SetAutoStart(on, out msg)) { Log(msg); _applying = true; _chkAutoStart.Checked = !on; _applying = false; }
        else Log(on ? "已开启开机自启" : "已关闭开机自启");
    }

    // ---------------- broadcast ----------------
    private void StartFromUi()
    {
        if (!ApplyParameters(true)) return;
        if (IsPlaceholder(_settings.Uuid, _settings.Major.ToString()))
        {
            MessageBox.Show(this,
                "当前 UUID 还是占位值（00000000-0000-0000-0000-000000000000），广播出去没有学校能识别。\r\n\r\n" +
                "请到走廊设备下点「读取真信标」自动填入，或手动填写你所在学校真实信标的 UUID / Major 后再开始广播。",
                "尚未填写信标参数", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (Broadcaster.IsRunning) { Log("广播已在运行"); return; }
        if (Broadcaster.Start(_settings, out var err))
            Log("开始广播: UUID=" + _settings.Uuid + "  Major=" + _settings.Major + "  Minor=" + _settings.Minor);
        else
            Log("启动失败: " + err);
    }

    private void StopFromUi()
    {
        if (!Broadcaster.IsRunning && Broadcaster.ExternalBroadcastRunning())
        {
            Broadcaster.SendStopSignal();
            Log("已发送停止信号（外部广播）");
            return;
        }
        Broadcaster.RequestStop();
        Log("已请求停止广播");
    }

    private void RefreshStatus()
    {
        bool running = Broadcaster.IsRunning;
        bool external = !running && Broadcaster.ExternalBroadcastRunning();
        string state = Broadcaster.State;
        _btnStart.Enabled = !running && !external;
        _btnStop.Enabled = running || external;

        if (external)
        {
            SetBadge("外部运行", Success);
            _lblStatus.Text = "● 广播中（由定时任务启动）";
            _lblStatus.ForeColor = Success;
            _lblConfig.Text = "参数请查阅 settings.json";
        }
        else if (running)
        {
            if (state == "失败")
            {
                SetBadge("失败", Danger);
                _lblStatus.Text = "● 失败";
                _lblStatus.ForeColor = Danger;
            }
            else
            {
                string txt = state == "启动中" ? "启动中…" : "正在广播";
                SetBadge(txt, Success);
                _lblStatus.Text = "● " + txt;
                _lblStatus.ForeColor = Success;
            }
            _lblConfig.Text = Broadcaster.ActiveConfig;
        }
        else
        {
            SetBadge("已停止", Idle);
            _lblStatus.Text = "● 已停止";
            _lblStatus.ForeColor = TextSub;
            _lblConfig.Text = "";
        }

        string cur = state + "|" + Broadcaster.LastError + "|" + external;
        if (cur != _lastLoggedStatus)
        {
            if (Broadcaster.LastError.Length > 0) Log("状态: " + state + " - " + Broadcaster.LastError);
            _lastLoggedStatus = cur;
        }
    }

    private void SetBadge(string text, Color color)
    {
        _badge.BackColor = color;
        _lblBadge.Text = text;
    }

    // ---------------- beacon reading (requires being under the real device) ----------------
    private async Task ReadBeaconAsync()
    {
        if (_reading) return;
        _reading = true;
        _btnRead.Enabled = false;
        Log("开始扫描附近 iBeacon (6 秒)… 请靠近走廊设备");

        var results = new List<Beacon>();
        BluetoothLEAdvertisementWatcher watcher = null;
        try
        {
            var adapter = await BluetoothAdapter.GetDefaultAsync();
            if (adapter == null) { Log("未找到 BLE 适配器"); return; }

            bool wasRunning = Broadcaster.IsRunning;
            if (wasRunning) { Broadcaster.RequestStop(); Broadcaster.WaitForStop(3000); Log("已暂停广播以便扫描"); }

            watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
            watcher.Received += (s, e) =>
            {
                foreach (var md in e.Advertisement.ManufacturerData)
                {
                    if (md.CompanyId != 0x004C || md.Data == null || md.Data.Length < 23) continue;
                    var buf = new byte[md.Data.Length];
                    using (var dr = DataReader.FromBuffer(md.Data)) dr.ReadBytes(buf);
                    if (buf[0] != 0x02 || buf[1] != 0x15) continue;

                    var u = BitConverter.ToString(buf, 2, 16).Replace("-", "");
                    string uuid = u.Substring(0, 8) + "-" + u.Substring(8, 4) + "-" + u.Substring(12, 4) + "-" + u.Substring(16, 4) + "-" + u.Substring(20, 12);
                    ushort major = (ushort)((buf[18] << 8) | buf[19]);
                    ushort minor = (ushort)((buf[20] << 8) | buf[21]);
                    sbyte tx = (sbyte)buf[22];
                    lock (results)
                    {
                        var ex = results.FindIndex(r => r.Uuid == uuid && r.Major == major && r.Minor == minor);
                        if (ex < 0)
                            results.Add(new Beacon { Uuid = uuid, Major = major, Minor = minor, TxPower = tx, Rssi = e.RawSignalStrengthInDBm, Count = 1 });
                        else { results[ex].Rssi = e.RawSignalStrengthInDBm; results[ex].Count++; }
                    }
                }
            };
            watcher.Start();
            await Task.Delay(6000);
            watcher.Stop();

            if (results.Count == 0)
            {
                Log("未扫到任何 iBeacon。请站到走廊设备正下方再试（房间里收不到真信标）。");
            }
            else
            {
                results.Sort((a, b) => b.Rssi.CompareTo(a.Rssi));
                foreach (var b in results)
                    Log(string.Format("发现 iBeacon: UUID={0}  Major={1}  Minor={2}  TxPower={3}  RSSI={4}dBm  ×{5}", b.Uuid, b.Major, b.Minor, b.TxPower, b.Rssi, b.Count));

                using var dlg = new PickBeaconForm(results);
                if (dlg.ShowDialog(this) == DialogResult.OK && dlg.Selected != null)
                {
                    var b = dlg.Selected;
                    _txtUuid.Text = b.Uuid;
                    _txtMajor.Text = b.Major.ToString();
                    _txtMinor.Text = b.Minor.ToString();
                    _txtTxPower.Text = b.TxPower.ToString();
                    UpdateUuidPreview();
                    Log("已填入扫描到的参数，请点击“应用并保存参数”。");
                }
            }

            if (wasRunning) Broadcaster.Start(_settings, out _);
        }
        catch (Exception ex)
        {
            Log("扫描失败: " + ex.Message);
        }
        finally
        {
            try { watcher?.Stop(); } catch { }
            _reading = false;
            _btnRead.Enabled = true;
        }
    }

    internal sealed class Beacon
    {
        public string Uuid { get; set; }
        public int Major { get; set; }
        public int Minor { get; set; }
        public int TxPower { get; set; }
        public int Rssi { get; set; }
        public int Count { get; set; }
    }

    private void Log(string msg)
    {
        if (IsDisposed || _txtLog == null || _txtLog.IsDisposed) return;
        string line = "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + msg;
        if (_txtLog.InvokeRequired) _txtLog.BeginInvoke(new Action(() => AppendLine(line)));
        else AppendLine(line);
    }

    private void AppendLine(string line)
    {
        if (_txtLog.Lines.Length > 200)
            _txtLog.Text = string.Join(Environment.NewLine, _txtLog.Lines[^150..]);
        _txtLog.AppendText(line + Environment.NewLine);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_reallyExit && e.CloseReason == CloseReason.UserClosing && _tray != null)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }
        Broadcaster.RequestStop();
        Broadcaster.WaitForStop(1500);
        try { _tray.Visible = false; _tray.Dispose(); } catch { }
        try { _showEvent?.Dispose(); } catch { }
        base.OnFormClosing(e);
    }
}

internal sealed class PickBeaconForm : Form
{
    public MainForm.Beacon Selected { get; private set; }
    private readonly ListView _lv;
    private readonly float _scale;

    public PickBeaconForm(List<MainForm.Beacon> items)
    {
        _scale = DeviceDpi / 96f;
        if (_scale <= 0) _scale = 1f;

        Text = "选择要使用的信标";
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = new Size(S(820), S(340));
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font("Microsoft YaHei UI", 9.5f);
        MinimizeBox = false; MaximizeBox = false;

        _lv = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            GridLines = true,
            MultiSelect = false
        };
        _lv.Columns.Add("UUID", S(330));
        _lv.Columns.Add("Major", S(75));
        _lv.Columns.Add("Minor", S(75));
        _lv.Columns.Add("TxPower", S(80));
        _lv.Columns.Add("RSSI", S(90));
        _lv.Columns.Add("出现次数", S(80));

        foreach (var b in items)
        {
            var li = new ListViewItem(b.Uuid) { Tag = b };
            li.SubItems.Add(b.Major.ToString());
            li.SubItems.Add(b.Minor.ToString());
            li.SubItems.Add(b.TxPower.ToString());
            li.SubItems.Add(b.Rssi + " dBm");
            li.SubItems.Add(b.Count.ToString());
            _lv.Items.Add(li);
        }

        var bottom = new Panel { Dock = DockStyle.Bottom, Height = S(56) };
        var ok = new Button { Text = "使用选中项", Dock = DockStyle.Right, Width = S(120) };
        ok.Click += (s, e) => { if (_lv.SelectedItems.Count > 0) { Selected = _lv.SelectedItems[0].Tag as MainForm.Beacon; DialogResult = DialogResult.OK; Close(); } };
        var cancel = new Button { Text = "取消", Dock = DockStyle.Right, Width = S(84) };
        cancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
        var hint = new Label { Text = "提示：RSSI 越接近 0，离设备越近。", AutoSize = true, Location = new Point(S(12), S(18)) };
        bottom.Controls.Add(hint);
        bottom.Controls.Add(cancel);
        bottom.Controls.Add(ok);

        Controls.Add(_lv);
        Controls.Add(bottom);
        if (_lv.Items.Count > 0) _lv.Items[0].Selected = true;
    }

    private int S(int v) => (int)Math.Round(v * _scale);
}
