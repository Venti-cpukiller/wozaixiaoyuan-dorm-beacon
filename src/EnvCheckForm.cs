using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace DormBeacon;

/// <summary>Environment check dialog shown on first run on a new machine (and
/// re-openable from the main window).</summary>
internal sealed class EnvCheckForm : Form
{
    private readonly float _scale;
    private readonly ListView _lv;
    private readonly Label _lblSummary;
    private readonly Button _btnClose;
    private EnvCheckResult _last;

    public EnvCheckForm()
    {
        _scale = DeviceDpi / 96f;
        if (_scale <= 0) _scale = 1f;

        Text = "环境检测";
        AutoScaleMode = AutoScaleMode.None;
        Font = new Font("Microsoft YaHei UI", 9.5f);
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(S(760), S(470));
        MinimizeBox = false;
        MaximizeBox = false;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        ShowInTaskbar = false;

        var lbl = new Label
        {
            Text = "首次在一台电脑上使用时会自动检测。请确认下列项目后再去使用。",
            AutoSize = true,
            Location = new Point(S(16), S(12))
        };
        Controls.Add(lbl);

        _lv = new ListView
        {
            View = View.Details,
            FullRowSelect = true,
            GridLines = true,
            Location = new Point(S(16), S(42)),
            Size = new Size(S(728), S(310)),
            Font = new Font("Microsoft YaHei UI", 9.5f)
        };
        _lv.Columns.Add("检查项", S(210));
        _lv.Columns.Add("结果", S(390));
        _lv.Columns.Add("判定", S(100));
        Controls.Add(_lv);

        _lblSummary = new Label
        {
            AutoSize = false,
            Location = new Point(S(16), S(360)),
            Size = new Size(S(728), S(48)),
            Font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold),
            Text = "正在检测…"
        };
        Controls.Add(_lblSummary);

        _btnClose = new Button
        {
            Text = "关闭",
            Width = S(110),
            Height = S(34),
            Location = new Point(S(634), S(422)),
            DialogResult = DialogResult.OK
        };
        Controls.Add(_btnClose);

        Shown += async (s, e) => await RunCheckAsync();
    }

    private int S(int v) => (int)Math.Round(v * _scale);

    private async Task RunCheckAsync()
    {
        _btnClose.Enabled = false;
        _lblSummary.Text = "正在检测…";
        _lblSummary.ForeColor = Color.FromArgb(100, 116, 139);
        _lv.Items.Clear();
        Application.DoEvents();

        EnvCheckResult r = null;
        try { r = await EnvCheck.RunAsync(); }
        catch (Exception ex) { _lblSummary.Text = "检测失败: " + ex.Message; }

        _lv.Items.Clear();
        if (r != null)
        {
            _last = r;
            EnvCheck.SaveMarker(r);

            foreach (var it in r.Items)
            {
                string level = it.Level == "ok" ? "✔ 正常" : it.Level == "warn" ? "⚠ 注意" : it.Level == "fail" ? "✘ 不满足" : "· 信息";
                var li = new ListViewItem(it.Name);
                li.SubItems.Add(it.Value);
                li.SubItems.Add(level);
                li.ForeColor = it.Level == "ok" ? Color.FromArgb(16, 140, 80)
                             : it.Level == "warn" ? Color.FromArgb(190, 110, 20)
                             : it.Level == "fail" ? Color.FromArgb(200, 40, 40)
                             : Color.FromArgb(80, 90, 105);
                _lv.Items.Add(li);
            }

            _lblSummary.Text = r.Summary;
            _lblSummary.ForeColor = r.Passed ? Color.FromArgb(16, 140, 80) : Color.FromArgb(200, 40, 40);
        }
        _btnClose.Enabled = true;
        _btnClose.Focus();
    }
}
