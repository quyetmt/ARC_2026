using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ARCMCP.Setup
{
    internal sealed class SetupForm : Form
    {
        private readonly CheckedListBox _versions = new CheckedListBox();
        private readonly CheckBox _register = new CheckBox();
        private readonly TextBox _log = new TextBox();
        private readonly Button _install = new Button();
        private readonly Button _uninstall = new Button();
        private readonly Button _close = new Button();
        private readonly List<int> _items = new List<int>();

        public SetupForm()
        {
            Text = $"ARC MCP Revit {MachineInstaller.Version} - Setup";
            Font = new Font("Segoe UI", 9F);
            ClientSize = new Size(620, 520);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;

            var title = new Label
            {
                Text = "ARC MCP Revit: kết nối Revit 2022–2027 với AI (Claude, ChatGPT, Grok...)",
                Font = new Font("Segoe UI", 11F, FontStyle.Bold),
                Location = new Point(16, 14), AutoSize = true,
            };
            var hint = new Label
            {
                Text = "Chọn các phiên bản Revit cần cài. Bản Revit đang mở sẽ được bỏ qua (không tắt Revit).",
                Location = new Point(16, 44), AutoSize = true, ForeColor = Color.DimGray,
            };

            _versions.Location = new Point(16, 70);
            _versions.Size = new Size(588, 130);
            _versions.CheckOnClick = true;

            _register.Text = "Tự cấu hình MCP cho các app AI trên máy (Claude Desktop/Code, ChatGPT Codex, Grok Build, Cursor...)";
            _register.Location = new Point(16, 208);
            _register.AutoSize = true;
            _register.Checked = true;

            _log.Location = new Point(16, 236);
            _log.Size = new Size(588, 230);
            _log.Multiline = true;
            _log.ScrollBars = ScrollBars.Vertical;
            _log.ReadOnly = true;
            _log.Font = new Font("Consolas", 8.5F);

            _install.Text = "Cài đặt";
            _install.Location = new Point(334, 478);
            _install.Size = new Size(86, 30);
            _install.Click += async (s, e) => await RunAsync(install: true);

            _uninstall.Text = "Gỡ cài đặt";
            _uninstall.Location = new Point(426, 478);
            _uninstall.Size = new Size(86, 30);
            _uninstall.Click += async (s, e) => await RunAsync(install: false);

            _close.Text = "Đóng";
            _close.Location = new Point(518, 478);
            _close.Size = new Size(86, 30);
            _close.Click += (s, e) => Close();

            Controls.AddRange(new Control[] { title, hint, _versions, _register, _log, _install, _uninstall, _close });
            AcceptButton = _install;
            Load += (s, e) => RefreshVersions();
        }

        private void RefreshVersions()
        {
            _versions.Items.Clear();
            _items.Clear();
            var running = MachineInstaller.RunningVersions();
            foreach (var v in MachineInstaller.SupportedVersions)
            {
                if (!MachineInstaller.IsRevitInstalled(v)) continue;
                var state = running.Contains(v) ? "  (đang mở: sẽ bỏ qua)" : "";
                _items.Add(v);
                _versions.Items.Add($"Revit {v}{state}", isChecked: !running.Contains(v));
            }
            if (_items.Count == 0)
                Append("Không tìm thấy Revit 2022–2027 trên máy này.");
            if (MachineInstaller.OpenPayload() == null)
            {
                Append("Bộ cài này không có payload (bản build thử). Hãy dùng file do Build-ARCMCPSetup.ps1 tạo ra.");
                _install.Enabled = false;
            }
        }

        private async Task RunAsync(bool install)
        {
            var selected = _versions.CheckedIndices.Cast<int>().Select(i => _items[i]).ToList();
            if (install && selected.Count == 0)
            {
                Append("Chưa chọn phiên bản Revit nào.");
                return;
            }

            bool register = _register.Checked;
            bool claudeLeftRunning = false;
            if (install && register)
            {
                // A running Claude Desktop writes its old settings back: the entry added now would be lost.
                while (ClaudeDesktopProcess.IsRunning())
                {
                    var answer = MessageBox.Show(this,
                        "Claude Desktop đang mở.\n\n" +
                        "Nếu không thoát hẳn, Claude Desktop sẽ ghi đè lại cấu hình và KHÔNG nhận ARC MCP Revit.\n\n" +
                        "Hãy thoát hẳn Claude Desktop: chuột phải biểu tượng Claude ở khay hệ thống " +
                        "(góc phải thanh taskbar) > Quit. Chỉ đóng cửa sổ là chưa đủ.\n\n" +
                        "- Retry (Thử lại): đã thoát Claude Desktop, cài tiếp.\n" +
                        "- Ignore (Bỏ qua): vẫn cài, sau đó tự chạy Dang-ky-lai-app-AI.cmd.\n" +
                        "- Abort (Hủy bỏ): dừng, chưa cài gì.",
                        Text, MessageBoxButtons.AbortRetryIgnore, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                    if (answer == DialogResult.Abort) { Append("Đã dừng: chưa cài gì."); return; }
                    if (answer == DialogResult.Ignore) { claudeLeftRunning = true; break; }
                }
            }

            _install.Enabled = _uninstall.Enabled = _close.Enabled = false;
            Append(install ? "Đang cài... (Windows sẽ hỏi quyền Administrator)" : "Đang gỡ...");
            // The window shows the lines; the log file keeps them (the guide points support to that file).
            var details = !install ? "Setup window."
                : "Setup window. Revit versions selected: " + string.Join(", ", selected)
                  + "; configure AI apps: " + (register ? "yes" : "no")
                  + (claudeLeftRunning ? "; Claude Desktop was left running (Ignore)" : "");
            Action<string> log = Program.WindowLog(install ? "install" : "uninstall", details,
                line => BeginInvoke(new Action(() => Append(line))));

            int code = await Task.Run(() => install
                ? Program.RunInstall(selected, register, log)
                : Program.RunUninstall(log));

            Append(code == 0 ? "Hoàn tất." : code == 1 ? "Xong, có cảnh báo (xem log ở trên)." : "Thất bại (xem log ở trên).");
            if (install && code != 2)
            {
                Append("Mở Revit: tab Add-Ins > panel ARC MCP Revit. Mỗi file Revit mở lên tự có port riêng (8100–8199). Khởi động lại app AI để nhận MCP arc-mcp-revit (tên cũ arc-mcp được thay tự động).");
                if (Program.ConfiguredClients == 0)
                    Append("CHƯA cấu hình được app AI nào cho tài khoản Windows này. Hãy mở app AI (ví dụ Claude Desktop) một lần, thoát hẳn, rồi chạy Dang-ky-lai-app-AI.cmd trong " + MachineInstaller.InstallRoot);
                else
                    Append("Kiểm tra kết nối bất cứ lúc nào: chạy Kiem-tra-ket-noi.cmd trong " + MachineInstaller.InstallRoot);
                if (Program.OldServerCopiesKept > 0)
                    Append("Còn " + Program.OldServerCopiesKept + " bản server cũ đang được app AI dùng nên chưa xóa (không ảnh hưởng gì). Muốn dọn ngay: đóng hết các app AI rồi chạy lại bộ cài; nếu không, lần cập nhật sau sẽ tự dọn.");
                if (Program.ReplacedOldName)
                    Append("Tên MCP đã đổi: arc-mcp -> arc-mcp-revit (mục cũ đã được thay, có backup). Tên tool trong app AI nay là mcp__arc-mcp-revit__...; quy tắc quyền hoặc prompt ghi tên cũ cần sửa theo.");
            }
            _install.Enabled = _uninstall.Enabled = _close.Enabled = true;
            RefreshVersions();
        }

        private void Append(string line)
        {
            _log.AppendText(line + Environment.NewLine);
        }
    }
}
