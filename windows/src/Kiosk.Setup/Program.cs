using System.Diagnostics;
using System.IO;
using System.Reflection;

namespace Kiosk.Setup;

/// <summary>
/// TIM Kiosk o'rnatuvchisi: bitta oyna. Server manzili, kalit va kiosk hisobi paroli shu oynada kiritiladi.
/// Qiymatlarni oldindan to'ldirish mumkin:  /server=http://...  /key=KALIT  /pubkey=release-public.pem  /user=kiosk
/// Olib tashlash:  /uninstall [/keepdata]
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var options = new Installer.Options(args);
        using var form = new SetupForm(options);
        Application.Run(form);
        return form.Succeeded ? 0 : 1;
    }
}

internal sealed class SetupForm : Form
{
    private readonly bool _uninstall;
    private readonly bool _keepData;
    private readonly TextBox _server = new();
    private readonly TextBox _key = new();
    private readonly TextBox _user = new() { Text = "kiosk" };
    private readonly TextBox _password = new() { UseSystemPasswordChar = true };
    private readonly TextBox _publicKey = new();
    private readonly CheckBox _autoLogon = new() { Text = "Kompyuter yonganda kiosk hisobiga avtomatik kirilsin", Checked = true, AutoSize = true };
    private readonly TextBox _log = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = new Font("Consolas", 9f) };
    private readonly Label _status = new() { AutoSize = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Button _run = new() { AutoSize = true, Padding = new Padding(14, 4, 14, 4) };
    private readonly Button _close = new() { Text = "Yopish", AutoSize = true, Padding = new Padding(14, 4, 14, 4) };
    private bool _busy;

    public bool Succeeded { get; private set; }

    public SetupForm(Installer.Options options)
    {
        _uninstall = options.Has("uninstall");
        _keepData = options.Has("keepdata");
        var version = (typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "").Split('+')[0];

        Text = _uninstall ? "TIM Kiosk: olib tashlash" : $"TIM Kiosk o'rnatuvchisi {version}";
        Font = new Font("Segoe UI", 10f);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        ClientSize = new Size(640, _uninstall ? 380 : 620);
        Padding = new Padding(16);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoSize = false };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Controls.Add(layout);

        void Wide(Control control, int height = 0)
        {
            var row = layout.RowCount++;
            layout.RowStyles.Add(height > 0 ? new RowStyle(SizeType.Absolute, height) : new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(control, 0, row);
            layout.SetColumnSpan(control, 2);
        }
        void Field(string label, Control control, string hint = "")
        {
            var row = layout.RowCount++;
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 8, 12, 0) }, 0, row);
            control.Dock = DockStyle.Fill;
            control.Margin = new Padding(0, 4, 0, 0);
            layout.Controls.Add(control, 1, row);
            if (hint.Length == 0) return;
            var hintRow = layout.RowCount++;
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(new Label { Text = hint, AutoSize = true, ForeColor = SystemColors.GrayText, Font = new Font("Segoe UI", 8.5f), Margin = new Padding(0, 2, 0, 6), MaximumSize = new Size(440, 0) }, 1, hintRow);
        }

        if (_uninstall)
        {
            Wide(new Label
            {
                Text = "TIM Kiosk bu kompyuterdan olib tashlanadi: xizmat to'xtatiladi, kiosk hisobidagi cheklovlar va avtomatik kirish bekor qilinadi.",
                AutoSize = true, MaximumSize = new Size(600, 0), Margin = new Padding(0, 0, 0, 12),
            });
            _run.Text = "Olib Tashlash";
        }
        else
        {
            Wide(new Label
            {
                Text = "Server manzili va kalitni admin paneldagi «Kompyuter Qo'shish» oynasidan oling. Cheklovlar faqat kiosk hisobiga qo'llanadi; administrator hisobi o'zgarmaydi.",
                AutoSize = true, MaximumSize = new Size(600, 0), Margin = new Padding(0, 0, 0, 8),
            });
            _server.Text = options.Get("server");
            _key.Text = options.Get("key");
            if (options.Get("user").Length > 0) _user.Text = options.Get("user");
            var beside = Path.Combine(Path.GetDirectoryName(Environment.ProcessPath) ?? "", "release-public.pem");
            _publicKey.Text = options.Get("pubkey").Length > 0 ? Path.GetFullPath(options.Get("pubkey")) : File.Exists(beside) ? beside : "";

            Field("Server manzili", _server, "Masalan: http://192.168.10.138:5050");
            Field("O'rnatish kaliti", _key, "Qayta o'rnatishda bo'sh qoldirsa bo'ladi.");
            Field("Kiosk hisobi", _user);
            Field("Hisob paroli", _password, "Windows dagi kiosk hisobi uchun. Hisob bo'lmasa yaratiladi, bo'lsa paroli shunga o'zgartiriladi.");

            var keyRow = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0) };
            keyRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            keyRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _publicKey.Dock = DockStyle.Fill;
            var browse = new Button { Text = "Tanlash...", AutoSize = true, Margin = new Padding(6, 0, 0, 0) };
            browse.Click += (_, _) =>
            {
                using var dialog = new OpenFileDialog { Title = "release-public.pem faylini tanlang", Filter = "Ochiq kalit (*.pem)|*.pem|Barcha fayllar|*.*" };
                if (dialog.ShowDialog(this) == DialogResult.OK) _publicKey.Text = dialog.FileName;
            };
            keyRow.Controls.Add(_publicKey, 0, 0);
            keyRow.Controls.Add(browse, 1, 0);
            Field("Imzo kaliti", keyRow, "Ixtiyoriy (release-public.pem). Berilmasa, avtomatik yangilanish ishlamaydi.");

            _autoLogon.Margin = new Padding(0, 6, 0, 6);
            Wide(_autoLogon);
            _run.Text = "O'rnatish";
        }

        Wide(_log, _uninstall ? 200 : 190);

        var buttons = new TableLayoutPanel { ColumnCount = 3, Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 10, 0, 0) };
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        buttons.Controls.Add(_status, 0, 0);
        buttons.Controls.Add(_close, 1, 0);
        buttons.Controls.Add(_run, 2, 0);
        Wide(buttons);

        AcceptButton = _run;
        _close.Click += (_, _) => Close();
        _run.Click += async (_, _) => await RunAsync();
        FormClosing += (_, e) =>
        {
            if (_busy) e.Cancel = true; // O'rnatish yarim yo'lda uzilmasligi kerak.
        };
        if (!Installer.HasPayload)
        {
            _run.Enabled = false;
            _status.Text = "Bu faylda o'rnatish paketi yo'q. O'rnatuvchini build.cmd orqali yig'ing.";
        }
    }

    private void Log(string line)
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            BeginInvoke(new Action<string>(Log), line);
            return;
        }
        _log.AppendText(line + Environment.NewLine);
    }

    private async Task RunAsync()
    {
        if (_busy) return;
        var request = new InstallRequest
        {
            ServerUrl = _server.Text.Trim(),
            EnrollmentKey = _key.Text.Trim(),
            KioskUser = _user.Text.Trim(),
            Password = _password.Text,
            PublicKeyFile = _publicKey.Text.Trim().Trim('"'),
            AutoLogon = _autoLogon.Checked,
        };
        if (!_uninstall)
        {
            var problem = request.Validate();
            if (problem is not null)
            {
                MessageBox.Show(this, problem, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
        }
        else if (MessageBox.Show(this, "TIM Kiosk olib tashlansinmi?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
        {
            return;
        }

        _busy = true;
        _run.Enabled = false;
        _close.Enabled = false;
        _log.Clear();
        _status.Text = _uninstall ? "Olib tashlanmoqda..." : "O'rnatilmoqda...";
        var code = 1;
        try
        {
            code = _uninstall ? await Installer.UninstallAsync(_keepData, Log) : await Installer.InstallAsync(request, Log);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.ComponentModel.Win32Exception)
        {
            Log("[XATO] " + ex.Message);
        }
        _busy = false;
        _close.Enabled = true;
        _run.Enabled = true;
        Succeeded = code == 0;
        if (!Succeeded)
        {
            _status.Text = "Xato chiqdi. Yuqoridagi matnni o'qing.";
            return;
        }
        _status.Text = _uninstall ? "Olib tashlandi." : "O'rnatildi.";
        _run.Enabled = false;
        if (_uninstall) return;

        var restart = request.AutoLogon
            ? MessageBox.Show(this, "O'rnatildi. Kompyuter hozir qayta yuklansinmi?\n\nQayta yuklangach, kiosk hisobiga o'zi kiradi va kiosk oynasi ochiladi. Ochiq ishlaringizni avval saqlang.", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question)
            : DialogResult.No;
        if (restart == DialogResult.Yes)
        {
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/r /t 5") { UseShellExecute = false, CreateNoWindow = true });
            Close();
        }
    }
}
