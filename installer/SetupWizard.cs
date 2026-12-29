using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace AR_DL.Setup
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new SetupForm());
        }
    }

    internal sealed class SetupForm : Form
    {
        private readonly TextBox _pathBox;
        private readonly CheckBox _chkDesktop;
        private readonly CheckBox _chkStartMenu;
        private readonly CheckBox _chkProtocol;
        private readonly CheckBox _chkLaunch;
        private readonly ProgressBar _progress;
        private readonly Label _statusLabel;
        private readonly Button _installBtn;
        private readonly Button _browseBtn;

        public SetupForm()
        {
            Text = "AR_DL v1.1.0 — Windows Setup";
            Size = new Size(576, 430);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(11, 15, 23);
            ForeColor = Color.FromArgb(241, 245, 249);
            Font = new Font("Segoe UI", 9.5f);
            try { Icon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location); } catch { }

            var headerPanel = new Panel
            {
                Dock = DockStyle.Top,
                Height = 88,
                BackColor = Color.FromArgb(17, 24, 39),
                Padding = new Padding(20, 14, 20, 12)
            };

            try
            {
                using (var logoStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("AR_DL.logo.png"))
                {
                    if (logoStream != null)
                    {
                        var logoBox = new PictureBox
                        {
                            Image = Image.FromStream(logoStream),
                            SizeMode = PictureBoxSizeMode.Zoom,
                            Size = new Size(54, 54),
                            Location = new Point(18, 17),
                            BackColor = Color.Transparent
                        };
                        headerPanel.Controls.Add(logoBox);
                    }
                }
            }
            catch { }

            var titleLbl = new Label
            {
                Text = "AR_DL — Modern Multi-Network Download Engine",
                Font = new Font("Segoe UI", 13f, FontStyle.Bold),
                ForeColor = Color.FromArgb(56, 189, 248),
                AutoSize = true,
                Location = new Point(82, 18)
            };

            var subLbl = new Label
            {
                Text = "Version 1.1.0 (8 Languages • Multi-NIC • Built-in Browser • Extensions)",
                Font = new Font("Segoe UI", 9f),
                ForeColor = Color.FromArgb(148, 163, 184),
                AutoSize = true,
                Location = new Point(84, 48)
            };
            headerPanel.Controls.Add(titleLbl);
            headerPanel.Controls.Add(subLbl);

            var dirLabel = new Label
            {
                Text = "Install Location:",
                ForeColor = Color.FromArgb(203, 213, 225),
                AutoSize = true,
                Location = new Point(24, 102)
            };

            string defaultDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs",
                "AR_DL");

            _pathBox = new TextBox
            {
                Text = defaultDir,
                Location = new Point(24, 126),
                Width = 410,
                BackColor = Color.FromArgb(15, 23, 42),
                ForeColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle
            };

            _browseBtn = new Button
            {
                Text = "Browse...",
                Location = new Point(442, 124),
                Width = 86,
                Height = 26,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(30, 41, 59),
                ForeColor = Color.White
            };
            _browseBtn.FlatAppearance.BorderColor = Color.FromArgb(51, 65, 85);
            _browseBtn.Click += (s, e) =>
            {
                using (var dlg = new FolderBrowserDialog { SelectedPath = _pathBox.Text })
                {
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                        _pathBox.Text = dlg.SelectedPath;
                }
            };

            _chkDesktop = new CheckBox
            {
                Text = "Create Desktop Shortcut",
                Checked = true,
                AutoSize = true,
                Location = new Point(24, 168),
                ForeColor = Color.FromArgb(226, 232, 240)
            };

            _chkStartMenu = new CheckBox
            {
                Text = "Create Start Menu Shortcut & Windows Uninstaller",
                Checked = true,
                AutoSize = true,
                Location = new Point(24, 194),
                ForeColor = Color.FromArgb(226, 232, 240)
            };

            _chkProtocol = new CheckBox
            {
                Text = "Register ardl:// protocol for Chrome / Edge / Firefox Extensions",
                Checked = true,
                AutoSize = true,
                Location = new Point(24, 220),
                ForeColor = Color.FromArgb(226, 232, 240)
            };

            _chkLaunch = new CheckBox
            {
                Text = "Launch AR_DL immediately after installation",
                Checked = true,
                AutoSize = true,
                Location = new Point(24, 246),
                ForeColor = Color.FromArgb(110, 231, 183)
            };

            _statusLabel = new Label
            {
                Text = "Ready to install AR_DL on your PC.",
                ForeColor = Color.FromArgb(148, 163, 184),
                Location = new Point(24, 286),
                Width = 504,
                Height = 20
            };

            _progress = new ProgressBar
            {
                Location = new Point(24, 310),
                Width = 504,
                Height = 14,
                Minimum = 0,
                Maximum = 100
            };

            _installBtn = new Button
            {
                Text = "Install AR_DL",
                Location = new Point(388, 336),
                Width = 140,
                Height = 36,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(14, 165, 233),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 10f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            _installBtn.FlatAppearance.BorderSize = 0;
            _installBtn.Click += async (s, e) => await RunInstallAsync();

            var cancelBtn = new Button
            {
                Text = "Cancel",
                Location = new Point(288, 336),
                Width = 90,
                Height = 36,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(30, 41, 59),
                ForeColor = Color.FromArgb(203, 213, 225)
            };
            cancelBtn.FlatAppearance.BorderColor = Color.FromArgb(51, 65, 85);
            cancelBtn.Click += (s, e) => Close();

            Controls.AddRange(new Control[]
            {
                headerPanel, dirLabel, _pathBox, _browseBtn,
                _chkDesktop, _chkStartMenu, _chkProtocol, _chkLaunch,
                _statusLabel, _progress, _installBtn, cancelBtn
            });
        }

        private async Task RunInstallAsync()
        {
            string targetDir = _pathBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(targetDir))
            {
                MessageBox.Show(this, "Please select a valid installation directory.", "AR_DL Setup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            _installBtn.Enabled = false;
            _browseBtn.Enabled = false;
            _pathBox.Enabled = false;

            try
            {
                // Close running AR_DL instances cleanly before overwriting binaries
                foreach (var proc in Process.GetProcessesByName("AR_DL"))
                {
                    try { proc.CloseMainWindow(); proc.WaitForExit(1500); if (!proc.HasExited) proc.Kill(); } catch { }
                }

                Directory.CreateDirectory(targetDir);

                await Task.Run(() => ExtractEmbeddedPayload(targetDir));

                string exePath = Path.Combine(targetDir, "AR_DL.exe");

                if (_chkProtocol.Checked)
                {
                    UpdateStatus("Registering ardl:// browser protocol...", 92);
                    RegisterProtocol(exePath);
                }

                if (_chkDesktop.Checked)
                {
                    UpdateStatus("Creating Desktop shortcut...", 94);
                    string desktopLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "AR_DL.lnk");
                    CreateShortcut(desktopLnk, exePath, targetDir, "AR_DL — Modern Multi-Network Download Engine");
                }

                if (_chkStartMenu.Checked)
                {
                    UpdateStatus("Creating Start Menu shortcut & uninstaller...", 97);
                    string startDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs", "AR_DL");
                    Directory.CreateDirectory(startDir);
                    CreateShortcut(Path.Combine(startDir, "AR_DL.lnk"), exePath, targetDir, "AR_DL Download Manager");
                    WriteUninstaller(targetDir, startDir);
                }

                UpdateStatus("Installation completed successfully!", 100);

                if (_chkLaunch.Checked && File.Exists(exePath))
                {
                    Process.Start(new ProcessStartInfo(exePath) { WorkingDirectory = targetDir, UseShellExecute = true });
                }

                MessageBox.Show(
                    this,
                    "AR_DL v1.1.0 has been installed successfully!\n\n" +
                    "Installed to: " + targetDir + "\n" +
                    "Browser Extensions (Chrome/Edge & Firefox) are included inside:\n" +
                    Path.Combine(targetDir, "BrowserExtensions"),
                    "AR_DL Setup Complete",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);

                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Installation failed:\n" + ex.Message, "AR_DL Setup Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                _installBtn.Enabled = true;
                _browseBtn.Enabled = true;
                _pathBox.Enabled = true;
            }
        }

        private void ExtractEmbeddedPayload(string targetDir)
        {
            var asm = Assembly.GetExecutingAssembly();
            using (var resStream = asm.GetManifestResourceStream("AR_DL.payload.zip"))
            {
                if (resStream == null)
                    throw new InvalidOperationException("Embedded payload archive not found inside installer.");

                using (var archive = new ZipArchive(resStream, ZipArchiveMode.Read))
                {
                    int total = Math.Max(1, archive.Entries.Count);
                    int done = 0;

                    foreach (var entry in archive.Entries)
                    {
                        string destPath = Path.GetFullPath(Path.Combine(targetDir, entry.FullName));
                        if (!destPath.StartsWith(Path.GetFullPath(targetDir), StringComparison.OrdinalIgnoreCase))
                            continue;

                        if (string.IsNullOrEmpty(entry.Name))
                        {
                            Directory.CreateDirectory(destPath);
                        }
                        else
                        {
                            string dir = Path.GetDirectoryName(destPath);
                            if (!string.IsNullOrEmpty(dir))
                                Directory.CreateDirectory(dir);
                            entry.ExtractToFile(destPath, overwrite: true);
                        }

                        done++;
                        int pct = Math.Min(90, (int)(done * 90.0 / total));
                        if (done % 4 == 0 || done == total)
                        {
                            UpdateStatus("Extracting " + entry.Name + " (" + done + "/" + total + ")...", pct);
                        }
                    }
                }
            }
        }

        private void UpdateStatus(string text, int percent)
        {
            if (InvokeRequired)
            {
                BeginInvoke((Action)(() =>
                {
                    _statusLabel.Text = text;
                    _progress.Value = Math.Max(0, Math.Min(100, percent));
                }));
            }
            else
            {
                _statusLabel.Text = text;
                _progress.Value = Math.Max(0, Math.Min(100, percent));
            }
        }

        private static void RegisterProtocol(string exePath)
        {
            using (var root = Registry.CurrentUser.CreateSubKey(@"Software\Classes\ardl"))
            {
                root.SetValue("", "URL:AR_DL Download Manager Protocol");
                root.SetValue("URL Protocol", "");
                using (var icon = root.CreateSubKey("DefaultIcon"))
                    icon.SetValue("", "\"" + exePath + "\",0");
                using (var cmd = root.CreateSubKey(@"shell\open\command"))
                    cmd.SetValue("", "\"" + exePath + "\" \"%1\"");
            }
        }

        private static void CreateShortcut(string shortcutPath, string targetPath, string workingDir, string description)
        {
            try
            {
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return;
                dynamic shell = Activator.CreateInstance(shellType);
                dynamic sc = shell.CreateShortcut(shortcutPath);
                sc.TargetPath = targetPath;
                sc.WorkingDirectory = workingDir;
                sc.Description = description;
                sc.IconLocation = targetPath + ",0";
                sc.Save();
            }
            catch { }
        }

        private static void WriteUninstaller(string targetDir, string startDir)
        {
            string uninstallBat = Path.Combine(targetDir, "Uninstall.cmd");
            string desktopLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "AR_DL.lnk");
            string script =
                "@echo off\r\n" +
                "taskkill /F /IM AR_DL.exe >nul 2>&1\r\n" +
                "del /F /Q \"" + desktopLnk + "\" >nul 2>&1\r\n" +
                "rmdir /S /Q \"" + startDir + "\" >nul 2>&1\r\n" +
                "reg delete \"HKCU\\Software\\Classes\\ardl\" /f >nul 2>&1\r\n" +
                "reg delete \"HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\AR_DL\" /f >nul 2>&1\r\n" +
                "start /b \"\" cmd /c \"timeout /t 2 >nul & rmdir /S /Q \\\"" + targetDir + "\\\"\"\r\n";
            File.WriteAllText(uninstallBat, script);

            using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\AR_DL"))
            {
                key.SetValue("DisplayName", "AR_DL — Modern Multi-Network Download Engine");
                key.SetValue("DisplayVersion", "1.1.0");
                key.SetValue("Publisher", "Arman (armannnj)");
                key.SetValue("InstallLocation", targetDir);
                key.SetValue("DisplayIcon", Path.Combine(targetDir, "AR_DL.exe"));
                key.SetValue("UninstallString", "\"" + uninstallBat + "\"");
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
        }
    }
}
