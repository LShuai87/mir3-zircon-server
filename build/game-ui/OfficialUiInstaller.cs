using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: AssemblyTitle("Zircon OfficialV1 UI Installer")]

internal static class UiInstaller
{
    private const string InstallScript = "Install-OfficialUi.ps1";
    private static readonly string[] Resources =
    {
        InstallScript, "GameUiReleaseTools.ps1", "Read-GameUiReleaseContract.ps1", "OfficialV1.Zl"
    };

    [DllImport("kernel32.dll")]
    private static extern uint GetOEMCP();

    [STAThread]
    private static int Main(string[] args)
    {
        // Both the GUI and the smoke-test entry points execute the same installer.
        if (args.Length == 2 && (args[0] == "--check" || args[0] == "--install"))
        {
            try { Install(Path.GetFullPath(args[1]), args[0] == "--check"); return 0; }
            catch { return 1; }
        }
        if (args.Length != 0) return 2;
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new InstallerWindow());
        return 0;
    }

    internal static void Install(string clientDirectory, bool validateOnly)
    {
        var temp = Path.Combine(Path.GetTempPath(), "ZirconUiInstaller-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            foreach (var name in Resources)
            {
                using (var input = typeof(UiInstaller).Assembly.GetManifestResourceStream(name))
                {
                    if (input == null) throw new InvalidOperationException("安装程序缺少文件：" + name);
                    using (var output = new FileStream(Path.Combine(temp, name), FileMode.CreateNew)) input.CopyTo(output);
                }
            }

            var start = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                Arguments = "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "
                    + Quote(Path.Combine(temp, InstallScript)) + " -ClientDirectory " + Quote(clientDirectory)
                    + (validateOnly ? " -ValidateOnly" : ""),
                WorkingDirectory = temp,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardErrorEncoding = Encoding.GetEncoding((int)GetOEMCP())
            };
            // Windows PowerShell must discover its own modules, not inherit PowerShell 7's module paths.
            start.EnvironmentVariables.Remove("PSModulePath");
            using (var process = Process.Start(start))
            {
                var output = process.StandardOutput.ReadToEndAsync();
                var error = process.StandardError.ReadToEndAsync();
                process.WaitForExit();
                Task.WaitAll(output, error);
                if (process.ExitCode != 0) throw new InvalidOperationException(error.Result.Trim());
            }
        }
        finally
        {
            // Only remove the known files we extracted; never recurse through a directory.
            try
            {
                foreach (var name in Resources) File.Delete(Path.Combine(temp, name));
                Directory.Delete(temp);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static string Quote(string path)
    {
        // Full Windows paths cannot contain quotes; double trailing backslashes before the closing quote.
        return "\"" + path + new string('\\', path.Length - path.TrimEnd('\\').Length) + "\"";
    }
}

internal sealed class InstallerWindow : Form
{
    private static readonly Color Ink = Color.FromArgb(32, 44, 40);
    private static readonly Color Accent = Color.FromArgb(22, 104, 81);
    private static readonly Color Canvas = Color.FromArgb(245, 246, 243);
    private readonly TextBox pathBox = new TextBox { Dock = DockStyle.Fill, AccessibleName = "客户端目录" };
    private readonly TextBox statusBox = new TextBox
    {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
        BackColor = Color.White, ForeColor = Ink, AccessibleName = "安装状态", TabStop = true
    };
    private readonly Button browse = ActionButton("浏览…", 94);
    private readonly Button check = ActionButton("检查兼容性", 126);
    private readonly Button install = ActionButton("安装新 UI", 126);
    private readonly Button open = ActionButton("打开客户端目录", 146);
    private readonly Label statusLabel = new Label { AutoSize = true, Text = "安装状态", ForeColor = Ink };
    private bool busy;
    private bool installed;

    internal InstallerWindow()
    {
        Text = "Zircon 新 UI 安装器";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        ClientSize = new Size(660, 356);
        MinimumSize = new Size(580, 370);
        Font = new Font("Microsoft YaHei UI", 10F);
        BackColor = Canvas;
        ForeColor = Ink;

        var header = new TableLayoutPanel { Dock = DockStyle.Top, Height = 66, BackColor = Ink, ColumnCount = 3, RowCount = 1 };
        header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 6));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.Controls.Add(new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Color.FromArgb(112, 193, 160) }, 0, 0);
        header.Controls.Add(new Label
        {
            Text = "Zircon 新 UI 安装器", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(18, 0, 0, 0), Font = new Font(Font.FontFamily, 14F, FontStyle.Bold), ForeColor = Color.White
        }, 1, 0);
        header.Controls.Add(new Label
        {
            Text = "OfficialV1", AutoSize = true, Anchor = AnchorStyles.None,
            Margin = new Padding(0, 0, 22, 0), ForeColor = Color.FromArgb(185, 220, 206)
        }, 2, 0);

        var body = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(22, 16, 22, 14), ColumnCount = 1, RowCount = 6 };
        for (int i = 0; i < 4; i++) body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var directoryRow = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Dock = DockStyle.Top, AutoSize = true, Margin = new Padding(0, 3, 0, 8) };
        directoryRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        directoryRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        pathBox.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        pathBox.Margin = new Padding(3, 0, 6, 0);
        directoryRow.Controls.Add(pathBox, 0, 0);
        directoryRow.Controls.Add(browse, 1, 0);
        var commands = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 9) };
        install.ForeColor = Color.White;
        commands.Controls.Add(check);
        commands.Controls.Add(install);
        var footer = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Margin = new Padding(0, 8, 0, 0) };
        footer.Controls.Add(open);
        body.Controls.Add(new Label { AutoSize = true, Text = "客户端目录", Font = new Font(Font, FontStyle.Bold) }, 0, 0);
        body.Controls.Add(directoryRow, 0, 1);
        body.Controls.Add(commands, 0, 2);
        body.Controls.Add(statusLabel, 0, 3);
        body.Controls.Add(statusBox, 0, 4);
        body.Controls.Add(footer, 0, 5);
        Controls.Add(body);
        Controls.Add(header);

        pathBox.TextChanged += (sender, args) => { installed = false; SetStatus("等待安装。", Ink); RefreshButtons(); };
        browse.Click += (sender, args) => Browse();
        check.Click += async (sender, args) => await RunInstall(true);
        install.Click += async (sender, args) => await RunInstall(false);
        open.Click += (sender, args) =>
        {
            try { Process.Start(new ProcessStartInfo(SelectedDirectory()) { UseShellExecute = true }); }
            catch (Exception ex) { SetStatus(ex.Message, Ink); }
        };
        FormClosing += (sender, args) => { if (busy) args.Cancel = true; };
        if (File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Zircon.exe")))
            pathBox.Text = AppDomain.CurrentDomain.BaseDirectory;
        else SetStatus("尚未选择客户端目录。", Ink);
        RefreshButtons();
    }

    private static Button ActionButton(string text, int width)
    {
        var button = new Button { Text = text, Width = width, Height = 34, FlatStyle = FlatStyle.Flat, BackColor = Color.White };
        button.FlatAppearance.BorderColor = Color.FromArgb(171, 182, 174);
        return button;
    }

    private string SelectedDirectory() { return Path.GetFullPath(pathBox.Text.Trim()); }

    private void Browse()
    {
        using (var dialog = new FolderBrowserDialog { Description = "选择包含 Zircon.exe 的客户端目录", ShowNewFolderButton = false })
        {
            if (Directory.Exists(pathBox.Text)) dialog.SelectedPath = pathBox.Text;
            if (dialog.ShowDialog(this) == DialogResult.OK) pathBox.Text = dialog.SelectedPath;
        }
    }

    private void SetStatus(string value, Color color)
    {
        statusLabel.ForeColor = color;
        statusBox.Text = value;
    }

    private void RefreshButtons()
    {
        pathBox.ReadOnly = busy;
        browse.Enabled = !busy;
        check.Enabled = install.Enabled = !busy && !string.IsNullOrWhiteSpace(pathBox.Text);
        install.BackColor = install.Enabled ? Accent : SystemColors.Control;
        install.FlatAppearance.BorderSize = install.Enabled ? 0 : 1;
        open.Enabled = !busy && installed;
    }

    private async Task RunInstall(bool validateOnly)
    {
        busy = true;
        RefreshButtons();
        SetStatus(validateOnly ? "正在检查客户端…" : "正在校验并安装新 UI…", Ink);
        try
        {
            var directory = SelectedDirectory();
            await Task.Run(() => UiInstaller.Install(directory, validateOnly));
            installed = installed || !validateOnly;
            SetStatus(validateOnly ? "兼容性检查通过。未写入任何客户端文件。"
                : "新 UI 已安装。请在原客户端目录运行 Start-OfficialUiPreview.cmd。", Accent);
        }
        catch (Exception ex)
        {
            installed = false;
            var detail = ex.Message;
            string summary = "操作未完成。请检查目录权限并查看下方详情。";
            if (detail.Contains("Missing client runtime")) summary = "请选择包含 Zircon.exe、Library.dll 和 SlimDX.dll 的客户端目录。";
            else if (detail.Contains("inspection failed")) summary = "校验未通过。请确认客户端程序和 DLL 支持此版本的 OfficialV1。";
            else if (detail.Contains("different package already exists")) summary = "已存在不同的 UI 包，未覆盖。请备份并移走同名 UI 包后重试。";
            else if (detail.Contains("different launcher already exists")) summary = "启动脚本同名但内容不同，未覆盖。请先备份并移走冲突脚本。";
            SetStatus(summary + Environment.NewLine + Environment.NewLine + detail, Color.FromArgb(147, 50, 44));
        }
        finally
        {
            busy = false;
            RefreshButtons();
        }
    }
}
