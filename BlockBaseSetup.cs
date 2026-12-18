using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class SetupProgram
{
    private const string InstallMarkerName = ".blockbase-install";
    [STAThread]
    private static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if (args.Length > 0 && args[0] == "--uninstall") { Uninstall(); return; }
        if (args.Length > 2 && args[0] == "--cleanup") { Cleanup(args[1], args[2]); return; }
        if (args.Length > 2 && args[0] == "--update") { ApplyUpdate(args[1], args[2]); return; }
        Application.Run(new SetupForm());
    }

    private static string AppRoot { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "BlockBase"); } }
    private static string MenuFolder { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "BlockBase"); } }
    private static string DesktopLink { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "BlockBase.lnk"); } }
    private static string UninstallKey { get { return @"Software\Microsoft\Windows\CurrentVersion\Uninstall\BlockBase"; } }

    internal static void Install(string folder, bool desktop)
    {
        folder = Path.GetFullPath(folder);
        string pathRoot = Path.GetPathRoot(folder);
        if (String.Equals(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), (pathRoot ?? "").TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Wähle einen eigenen Installationsordner statt eines Laufwerks.");
        if (Directory.Exists(folder) && (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("Der Installationsordner darf kein Verknüpfungsziel sein.");
        bool existingInstall = IsRegisteredInstallFolder(folder);
        if (Directory.Exists(folder) && Directory.GetFileSystemEntries(folder).Length > 0 && !existingInstall)
            throw new InvalidOperationException("Der ausgewählte Ordner ist nicht leer. Wähle einen leeren Ordner oder den bereits installierten BlockBase-Ordner.");
        Directory.CreateDirectory(folder);
        string installToken = GetRegisteredInstallToken(folder);
        if (String.IsNullOrWhiteSpace(installToken)) installToken = Guid.NewGuid().ToString("N");
        using (Stream input = Assembly.GetExecutingAssembly().GetManifestResourceStream("BlockBasePayload"))
        {
            if (input == null) throw new InvalidOperationException("Die BlockBase-Datei fehlt im Setup.");
            using (FileStream output = File.Create(Path.Combine(folder, "BlockBase.exe"))) input.CopyTo(output);
        }
        File.WriteAllText(Path.Combine(folder, InstallMarkerName), installToken, new UTF8Encoding(false));
        File.Copy(Application.ExecutablePath, Path.Combine(folder, "Uninstall.exe"), true);
        Directory.CreateDirectory(MenuFolder);
        CreateShortcut(Path.Combine(MenuFolder, "BlockBase.lnk"), Path.Combine(folder, "BlockBase.exe"), "Minecraft mit BlockBase öffnen");
        if (desktop) CreateShortcut(DesktopLink, Path.Combine(folder, "BlockBase.exe"), "Minecraft mit BlockBase öffnen");
        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            key.SetValue("DisplayName", "BlockBase");
            Version version = Assembly.GetExecutingAssembly().GetName().Version;
            key.SetValue("DisplayVersion", version == null ? "1.1.0" : version.ToString(3));
            key.SetValue("Publisher", "BlockBase");
            key.SetValue("InstallLocation", folder);
            key.SetValue("InstallToken", installToken);
            key.SetValue("UninstallString", "\"" + Path.Combine(folder, "Uninstall.exe") + "\" --uninstall");
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
    }

    private static void CreateShortcut(string shortcutPath, string target, string description)
    {
        Type shellType = Type.GetTypeFromProgID("WScript.Shell");
        dynamic shell = Activator.CreateInstance(shellType);
        dynamic link = shell.CreateShortcut(shortcutPath);
        link.TargetPath = target;
        link.WorkingDirectory = Path.GetDirectoryName(target);
        link.Description = description;
        link.Save();
        Marshal.FinalReleaseComObject(link);
        Marshal.FinalReleaseComObject(shell);
    }

    private static void Uninstall()
    {
        DialogResult answer = MessageBox.Show("BlockBase und seine Verknüpfungen entfernen?", "BlockBase deinstallieren", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (answer != DialogResult.Yes) return;
        string folder = AppRoot;
        string installToken = null;
        try
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(UninstallKey))
            {
                if (key != null && key.GetValue("InstallLocation") != null) folder = (string)key.GetValue("InstallLocation");
                installToken = key == null ? null : key.GetValue("InstallToken") as string;
            }
            if (!IsRegisteredInstallFolder(folder))
            {
                MessageBox.Show("Der Installationsordner konnte nicht sicher bestätigt werden. Es wurden keine Dateien gelöscht.", "BlockBase deinstallieren", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (String.IsNullOrWhiteSpace(installToken))
            {
                installToken = Guid.NewGuid().ToString("N");
                File.WriteAllText(Path.Combine(folder, InstallMarkerName), installToken, new UTF8Encoding(false));
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(UninstallKey, true))
                    if (key != null) key.SetValue("InstallToken", installToken);
            }
            if (File.Exists(DesktopLink)) File.Delete(DesktopLink);
            string menuLink = Path.Combine(MenuFolder, "BlockBase.lnk");
            if (File.Exists(menuLink)) File.Delete(menuLink);
            if (Directory.Exists(MenuFolder) && Directory.GetFileSystemEntries(MenuFolder).Length == 0) Directory.Delete(MenuFolder, false);
            string cleaner = Path.Combine(Path.GetTempPath(), "BlockBaseCleanup-" + Guid.NewGuid().ToString("N") + ".exe");
            File.Copy(Application.ExecutablePath, cleaner);
            string encodedPath = Convert.ToBase64String(Encoding.UTF8.GetBytes(Path.GetFullPath(folder)));
            Process.Start(new ProcessStartInfo { FileName = cleaner, Arguments = "--cleanup \"" + encodedPath + "\" " + installToken, UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden });
        }
        catch (Exception ex) { MessageBox.Show("BlockBase konnte nicht vollständig entfernt werden.\n\n" + ex.Message, "BlockBase", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    private static void Cleanup(string encodedPath, string installToken)
    {
        try
        {
            System.Threading.Thread.Sleep(1800);
            Guid parsedToken;
            if (!Guid.TryParseExact(installToken, "N", out parsedToken)) return;
            string folder = Path.GetFullPath(Encoding.UTF8.GetString(Convert.FromBase64String(encodedPath)));
            if (!IsRegisteredInstallFolder(folder)) return;
            if (!String.Equals(GetRegisteredInstallToken(folder), installToken, StringComparison.Ordinal) ||
                !File.Exists(Path.Combine(folder, InstallMarkerName)) ||
                !String.Equals(File.ReadAllText(Path.Combine(folder, InstallMarkerName)).Trim(), installToken, StringComparison.Ordinal)) return;
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) return;
            string[] knownFiles = { "BlockBase.exe", "Uninstall.exe", InstallMarkerName };
            foreach (string name in knownFiles)
            {
                string file = Path.Combine(folder, name);
                if (File.Exists(file)) File.Delete(file);
            }
            if (Directory.Exists(folder) && Directory.GetFileSystemEntries(folder).Length == 0) Directory.Delete(folder, false);
            Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
            MoveFileEx(Application.ExecutablePath, null, 4);
        }
        catch { }
    }

    private static void ApplyUpdate(string requestedFolder, string requestedToken)
    {
        string folder = null;
        string payloadTemporary = null, uninstallerTemporary = null;
        string oldLauncher = null, oldUninstaller = null;
        bool launcherMoved = false, launcherInstalled = false, uninstallerMoved = false, uninstallerInstalled = false;
        try
        {
            folder = Path.GetFullPath(requestedFolder);
            Guid parsedToken;
            if (!Guid.TryParseExact(requestedToken, "N", out parsedToken) || !IsRegisteredInstallFolder(folder) ||
                !String.Equals(GetRegisteredInstallToken(folder), requestedToken, StringComparison.Ordinal))
                throw new UnauthorizedAccessException("Die vorhandene BlockBase-Installation konnte nicht sicher bestätigt werden. Es wurden keine Dateien geändert.");

            DateTime deadline = DateTime.UtcNow.AddSeconds(60);
            while (Process.GetProcessesByName("BlockBase").Length > 0)
            {
                if (DateTime.UtcNow >= deadline) throw new TimeoutException("BlockBase läuft noch. Schließe das Programm und versuche das Update erneut.");
                System.Threading.Thread.Sleep(300);
            }

            string updateId = Guid.NewGuid().ToString("N");
            string launcherPath = Path.Combine(folder, "BlockBase.exe");
            string uninstallerPath = Path.Combine(folder, "Uninstall.exe");
            payloadTemporary = launcherPath + ".update-" + updateId + ".tmp";
            uninstallerTemporary = uninstallerPath + ".update-" + updateId + ".tmp";
            oldLauncher = launcherPath + ".previous-" + updateId;
            oldUninstaller = uninstallerPath + ".previous-" + updateId;

            using (Stream input = Assembly.GetExecutingAssembly().GetManifestResourceStream("BlockBasePayload"))
            {
                if (input == null) throw new InvalidDataException("Die neue BlockBase-Datei fehlt im Update.");
                using (FileStream output = new FileStream(payloadTemporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) input.CopyTo(output);
            }
            File.Copy(Application.ExecutablePath, uninstallerTemporary, false);

            File.Move(launcherPath, oldLauncher);
            launcherMoved = true;
            File.Move(payloadTemporary, launcherPath);
            payloadTemporary = null;
            launcherInstalled = true;
            File.Move(uninstallerPath, oldUninstaller);
            uninstallerMoved = true;
            File.Move(uninstallerTemporary, uninstallerPath);
            uninstallerTemporary = null;
            uninstallerInstalled = true;

            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(UninstallKey, true))
            {
                if (key == null) throw new InvalidOperationException("Die BlockBase-Installation konnte in Windows nicht aktualisiert werden.");
                Version version = Assembly.GetExecutingAssembly().GetName().Version;
                key.SetValue("DisplayVersion", version == null ? "1.1.0" : version.ToString(3));
            }

            try { if (File.Exists(oldLauncher)) File.Delete(oldLauncher); } catch { }
            try { if (File.Exists(oldUninstaller)) File.Delete(oldUninstaller); } catch { }
            launcherMoved = false; uninstallerMoved = false;
            try { Process.Start(new ProcessStartInfo { FileName = launcherPath, WorkingDirectory = folder, UseShellExecute = true }); }
            catch (Exception startError) { MessageBox.Show("Das Update wurde installiert. Starte BlockBase über das Startmenü oder den Desktop, falls es nicht automatisch geöffnet wurde.\n\n" + startError.Message, "BlockBase aktualisiert", MessageBoxButtons.OK, MessageBoxIcon.Information); }
        }
        catch (Exception ex)
        {
            if (uninstallerInstalled) try { File.Delete(Path.Combine(folder, "Uninstall.exe")); } catch { }
            if (uninstallerMoved && File.Exists(oldUninstaller)) try { File.Move(oldUninstaller, Path.Combine(folder, "Uninstall.exe")); uninstallerMoved = false; } catch { }
            if (launcherInstalled) try { File.Delete(Path.Combine(folder, "BlockBase.exe")); } catch { }
            if (launcherMoved && File.Exists(oldLauncher)) try { File.Move(oldLauncher, Path.Combine(folder, "BlockBase.exe")); launcherMoved = false; } catch { }
            MessageBox.Show("BlockBase konnte nicht aktualisiert werden. Die vorherige Version wurde wiederhergestellt, sofern Windows die Dateien freigegeben hat.\n\n" + ex.Message, "BlockBase-Update", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            if (payloadTemporary != null) try { if (File.Exists(payloadTemporary)) File.Delete(payloadTemporary); } catch { }
            if (uninstallerTemporary != null) try { if (File.Exists(uninstallerTemporary)) File.Delete(uninstallerTemporary); } catch { }
            MoveFileEx(Application.ExecutablePath, null, 4);
        }
    }

    private static string GetRegisteredInstallToken(string folder)
    {
        try
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(UninstallKey))
            {
                if (key == null || key.GetValue("InstallLocation") == null) return null;
                string registeredFolder = Path.GetFullPath(key.GetValue("InstallLocation").ToString());
                if (!String.Equals(registeredFolder.TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)) return null;
                string token = key.GetValue("InstallToken") as string;
                Guid parsedToken;
                if (String.IsNullOrWhiteSpace(token) || !Guid.TryParseExact(token, "N", out parsedToken)) return null;
                string marker = Path.Combine(registeredFolder, InstallMarkerName);
                return File.Exists(marker) && String.Equals(File.ReadAllText(marker).Trim(), token, StringComparison.Ordinal) ? token : null;
            }
        }
        catch { return null; }
    }

    private static bool IsRegisteredInstallFolder(string folder)
    {
        try
        {
            string full = Path.GetFullPath(folder);
            if (Directory.Exists(full) && (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0) return false;
            if (!File.Exists(Path.Combine(full, "BlockBase.exe")) || !File.Exists(Path.Combine(full, "Uninstall.exe"))) return false;
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(UninstallKey))
            {
                if (key == null || key.GetValue("InstallLocation") == null) return false;
                string registered = Path.GetFullPath(key.GetValue("InstallLocation").ToString());
                if (!String.Equals(registered.TrimEnd(Path.DirectorySeparatorChar), full.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)) return false;
                string token = key.GetValue("InstallToken") as string;
                if (String.IsNullOrWhiteSpace(token)) return true;
                Guid parsedToken;
                if (!Guid.TryParseExact(token, "N", out parsedToken)) return false;
                string marker = Path.Combine(full, InstallMarkerName);
                return File.Exists(marker) && String.Equals(File.ReadAllText(marker).Trim(), token, StringComparison.Ordinal);
            }
        }
        catch { return false; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool MoveFileEx(string existingFileName, string newFileName, int flags);
}

internal sealed class SetupForm : Form
{
    private readonly Color green = Color.FromArgb(111, 213, 133);
    private readonly Color dark = Color.FromArgb(18, 22, 27);
    private TextBox folderBox;
    private CheckBox desktopBox;

    internal SetupForm()
    {
        Text = "BlockBase installieren";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(560, 340);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        BackColor = dark;
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 10F);
        Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;

        Panel top = new Panel { Location = new Point(0, 0), Size = new Size(560, 124), BackColor = Color.FromArgb(23, 29, 34) };
        Controls.Add(top);
        top.Controls.Add(new PictureBox { Image = LoadBrandImage(), SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(54, 54), Location = new Point(29, 28), BackColor = Color.Transparent });
        top.Controls.Add(new Label { Text = "BLOCKBASE", Font = new Font("Segoe UI", 20F, FontStyle.Bold), AutoSize = true, Location = new Point(100, 29) });
        top.Controls.Add(new Label { Text = "Minecraft starten – direkt vom Desktop oder Startmenü.", Font = new Font("Segoe UI", 9.5F), ForeColor = Color.FromArgb(156, 169, 177), AutoSize = true, Location = new Point(102, 70) });

        Controls.Add(new Label { Text = "Installationsordner", Font = new Font("Segoe UI", 10F, FontStyle.Bold), AutoSize = true, Location = new Point(30, 151) });
        folderBox = new TextBox { Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "BlockBase"), Location = new Point(31, 180), Size = new Size(391, 28), BackColor = Color.FromArgb(29, 35, 42), ForeColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
        Controls.Add(folderBox);
        Button browse = new Button { Text = "Durchsuchen…", Location = new Point(432, 179), Size = new Size(99, 30), BackColor = Color.FromArgb(54, 65, 72), ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
        browse.Click += delegate
        {
            using (FolderBrowserDialog dialog = new FolderBrowserDialog())
            {
                dialog.Description = "Wähle einen Ordner aus. Darin wird ein Unterordner namens BlockBase angelegt.";
                dialog.SelectedPath = Directory.GetParent(folderBox.Text).FullName;
                if (dialog.ShowDialog(this) == DialogResult.OK) folderBox.Text = Path.Combine(dialog.SelectedPath, "BlockBase");
            }
        };
        Controls.Add(browse);
        desktopBox = new CheckBox { Text = "Verknüpfung auf dem Desktop anlegen", Checked = true, AutoSize = true, Location = new Point(32, 225), ForeColor = Color.FromArgb(210, 218, 222) };
        Controls.Add(desktopBox);
        Controls.Add(new Label { Text = "Die Installation gilt nur für dein Windows-Konto und braucht keine Adminrechte.", Font = new Font("Segoe UI", 8.5F), ForeColor = Color.FromArgb(156, 169, 177), AutoSize = true, Location = new Point(32, 263) });

        Button cancel = new Button { Text = "Abbrechen", Location = new Point(302, 295), Size = new Size(105, 32), BackColor = Color.FromArgb(40, 48, 55), ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
        cancel.Click += delegate { Close(); };
        Controls.Add(cancel);
        Button install = new Button { Text = "Installieren", Location = new Point(416, 295), Size = new Size(115, 32), BackColor = green, ForeColor = dark, FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 9F, FontStyle.Bold) };
        install.Click += InstallClick;
        Controls.Add(install);
        AcceptButton = install;
        CancelButton = cancel;
    }

    private void InstallClick(object sender, EventArgs e)
    {
        string folder = Environment.ExpandEnvironmentVariables(folderBox.Text.Trim());
        if (String.IsNullOrWhiteSpace(folder)) { MessageBox.Show("Bitte einen Installationsordner angeben.", "BlockBase", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        try
        {
            SetupProgram.Install(folder, desktopBox.Checked);
            DialogResult result = MessageBox.Show("BlockBase wurde installiert. Möchtest du es jetzt starten?", "Installation abgeschlossen", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
            if (result == DialogResult.Yes) Process.Start(Path.Combine(folder, "BlockBase.exe"));
            Close();
        }
        catch (Exception ex) { MessageBox.Show("Die Installation ist fehlgeschlagen.\n\n" + ex.Message, "BlockBase", MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }

    private static Image LoadBrandImage()
    {
        using (Stream stream = typeof(SetupForm).Assembly.GetManifestResourceStream("BlockBaseLogo"))
        using (Image source = Image.FromStream(stream)) return new Bitmap(source);
    }
}
