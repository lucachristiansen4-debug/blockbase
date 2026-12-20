using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using System.Web.Script.Serialization;
using Microsoft.Win32;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        AppLog.Initialize();
        if (args != null && args.Length == 3 && String.Equals(args[0], "--cleanup-profile", StringComparison.Ordinal))
        {
            LauncherProfileCleaner.Run(args[1], args[2]);
            return;
        }
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += delegate(object sender, System.Threading.ThreadExceptionEventArgs e)
        {
            AppLog.Error("Unerwarteter Fehler in der Benutzeroberfläche", e.Exception);
        };
        AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e)
        {
            AppLog.Error("Nicht behandelter Programmfehler", e.ExceptionObject as Exception);
        };
        AppLog.Info("BlockBase gestartet.");
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        try { Application.Run(new LauncherForm()); }
        catch (Exception ex) { AppLog.Error("Launcher konnte nicht gestartet werden", ex); throw; }
        finally { AppLog.Info("BlockBase beendet."); }
    }
}

internal static class LauncherProfileCleaner
{
    private static readonly string minecraftFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft");

    public static void Run(string profileId, string instanceFolder)
    {
        Guid parsedId;
        if (!Guid.TryParseExact(profileId, "N", out parsedId))
        {
            AppLog.Warning("Temporäres Minecraft-Profil hatte eine ungültige Kennung.");
            return;
        }
        string expectedFolder;
        try
        {
            expectedFolder = Path.GetFullPath(instanceFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string blockBaseInstances = Path.Combine(appData, "BlockBase", "instances");
            string legacyInstances = Path.Combine(appData, "BlockStart", "instances");
            if (!IsInside(expectedFolder, blockBaseInstances) && !IsInside(expectedFolder, legacyInstances))
            {
                AppLog.Warning("Temporäres Minecraft-Profil lag außerhalb des BlockBase-Instanzordners.");
                return;
            }
        }
        catch (Exception ex)
        {
            AppLog.Warning("Temporäres Minecraft-Profil hatte einen ungültigen Instanzordner: " + ex.GetType().Name);
            return;
        }

        DateTime launchDeadline = DateTime.UtcNow.AddMinutes(2);
        bool launcherSeen = false;
        DateTime exitDeadline = DateTime.UtcNow.AddHours(8);
        while (DateTime.UtcNow < exitDeadline)
        {
            bool running = IsMinecraftLauncherRunning();
            if (running) launcherSeen = true;
            else if (launcherSeen) break;
            else if (DateTime.UtcNow >= launchDeadline)
            {
                AppLog.Warning("Minecraft Launcher wurde nach dem Start nicht erkannt; das Profil bleibt bis zum nächsten BlockBase-Start bestehen.");
                return;
            }
            System.Threading.Thread.Sleep(1000);
        }
        if (IsMinecraftLauncherRunning())
        {
            AppLog.Warning("Minecraft Launcher blieb geöffnet; das Profil wird beim nächsten BlockBase-Start bereinigt.");
            return;
        }
        if (!launcherSeen)
        {
            AppLog.Warning("Minecraft Launcher blieb geöffnet; das Profil wird beim nächsten BlockBase-Start bereinigt.");
            return;
        }
        System.Threading.Thread.Sleep(1500);

        string[] paths = {
            Path.Combine(minecraftFolder, "launcher_profiles.json"),
            Path.Combine(minecraftFolder, "launcher_profiles_microsoft_store.json")
        };
        foreach (string path in paths)
        {
            if (!File.Exists(path)) continue;
            try
            {
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                Dictionary<string, object> rootData = serializer.Deserialize<Dictionary<string, object>>(File.ReadAllText(path, Encoding.UTF8));
                Dictionary<string, object> profiles = rootData != null && rootData.ContainsKey("profiles") ? rootData["profiles"] as Dictionary<string, object> : null;
                object rawProfile;
                if (profiles == null || !profiles.TryGetValue(profileId, out rawProfile)) continue;
                Dictionary<string, object> profile = rawProfile as Dictionary<string, object>;
                string profileFolder = profile == null ? null : GetValue(profile, "gameDir", "");
                string profileName = profile == null ? null : GetValue(profile, "name", "");
                if (!SamePath(profileFolder, expectedFolder) || String.IsNullOrWhiteSpace(profileName) || !profileName.StartsWith("BlockBase - ", StringComparison.Ordinal))
                {
                    AppLog.Warning("Minecraft-Profil wurde wegen abweichender Angaben nicht automatisch entfernt.");
                    return;
                }
                profiles.Remove(profileId);
                WriteProfiles(path, serializer.Serialize(rootData));
                AppLog.Info("Temporäres Minecraft-Profil wurde nach dem Schließen des Launchers entfernt.");
                return;
            }
            catch (Exception ex)
            {
                AppLog.Warning("Temporäres Minecraft-Profil konnte nicht entfernt werden: " + ex.GetType().Name);
            }
        }
        AppLog.Warning("Temporäres Minecraft-Profil wurde nicht in der Launcher-Datei gefunden.");
    }

    private static bool IsMinecraftLauncherRunning()
    {
        string[] names = { "MinecraftLauncher", "Minecraft.Windows" };
        foreach (string name in names)
        {
            Process[] processes = new Process[0];
            try
            {
                processes = Process.GetProcessesByName(name);
                if (processes.Length > 0) return true;
            }
            catch { }
            finally { foreach (Process process in processes) process.Dispose(); }
        }
        return false;
    }

    private static bool IsInside(string path, string folder)
    {
        string root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return path.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    private static bool SamePath(string first, string second)
    {
        if (String.IsNullOrWhiteSpace(first) || String.IsNullOrWhiteSpace(second)) return false;
        try { return String.Equals(Path.GetFullPath(first).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), Path.GetFullPath(second).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    private static string GetValue(Dictionary<string, object> data, string key, string fallback)
    {
        object value;
        return data != null && data.TryGetValue(key, out value) && value != null ? value.ToString() : fallback;
    }

    private static void WriteProfiles(string path, string json)
    {
        string temporary = path + ".blockbase.tmp";
        try
        {
            File.WriteAllText(temporary, json, new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }
        finally { if (File.Exists(temporary)) try { File.Delete(temporary); } catch { } }
    }
}

internal static class AppLog
{
    private static readonly object sync = new object();
    private static readonly string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BlockBase", "logs");
    private static readonly string logFile = Path.Combine(folder, "blockbase.log");
    private const long MaxFileSize = 1024 * 1024;
    private const int MaxArchives = 3;

    public static string Folder { get { return folder; } }

    public static void Initialize()
    {
        try { Directory.CreateDirectory(folder); }
        catch { }
    }

    public static void Info(string message) { Write("INFO", message, null); }
    public static void Warning(string message) { Write("WARN", message, null); }
    public static void Error(string context, Exception ex)
    {
        Write("ERROR", context, ex == null ? null : ex.GetType().Name + ": " + ex);
    }

    public static void OpenFolder()
    {
        try
        {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Error("Log-Ordner konnte nicht geöffnet werden", ex);
            MessageBox.Show("Der Log-Ordner konnte nicht geöffnet werden.\n\n" + folder, "BlockBase-Logs", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    public static string GetRecentExcerpt(int maximumCharacters)
    {
        try
        {
            if (!File.Exists(logFile)) return "(Noch kein Launcher-Log vorhanden.)";
            string value = File.ReadAllText(logFile, Encoding.UTF8);
            if (value.Length > maximumCharacters) value = "…\r\n" + value.Substring(value.Length - maximumCharacters);
            return value;
        }
        catch { return "(Der Launcher-Logauszug konnte nicht gelesen werden.)"; }
    }

    private static void Write(string level, string message, string detail)
    {
        lock (sync)
        {
            try
            {
                Directory.CreateDirectory(folder);
                RotateIfNeeded();
                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + " [" + level + "] " + Sanitize(message);
                if (!String.IsNullOrWhiteSpace(detail)) line += " | " + Sanitize(detail);
                File.AppendAllText(logFile, line + Environment.NewLine, new UTF8Encoding(false));
            }
            catch { }
        }
    }

    private static void RotateIfNeeded()
    {
        if (!File.Exists(logFile) || new FileInfo(logFile).Length < MaxFileSize) return;
        for (int i = MaxArchives; i >= 1; i--)
        {
            string source = i == 1 ? logFile : Path.Combine(folder, "blockbase." + (i - 1) + ".log");
            string destination = Path.Combine(folder, "blockbase." + i + ".log");
            if (File.Exists(destination)) File.Delete(destination);
            if (File.Exists(source)) File.Move(source, destination);
        }
    }

    private static string Sanitize(string value)
    {
        if (String.IsNullOrEmpty(value)) return "";
        string result = value.Replace(Environment.NewLine, " | ").Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!String.IsNullOrWhiteSpace(userProfile)) result = result.Replace(userProfile, "%USERPROFILE%");
        if (!String.IsNullOrWhiteSpace(appData)) result = result.Replace(appData, "%APPDATA%");
        result = Regex.Replace(result, "(?i)(access[_ -]?token|refresh[_ -]?token|client[_ -]?secret|authorization)\\s*[:=]\\s*[^\\s,;&]+", "$1=[REDACTED]");
        result = Regex.Replace(result, "(?i)([?&](?:access_token|refresh_token|token|client_secret|api_key|key|signature|credential|security-token|x-amz-signature|x-amz-credential|x-amz-security-token)=)[^&\\s]+", "$1[REDACTED]");
        result = Regex.Replace(result, "(?i)\\bBearer\\s+[^\\s,;&]+", "Bearer [REDACTED]");
        if (result.Length > 6000) result = result.Substring(0, 6000) + "…";
        return result;
    }
}

internal sealed class GameInstance
{
    public string Name;
    public string Folder;
    public string Version;
    public string ProfileId;
    public int MemoryGb;
    public override string ToString() { return Name; }
}

internal sealed class LauncherForm : Form
{
    internal const string CurrentVersion = BuildVersion.Version;
    private const string DefaultUpdateRepository = "lucachristiansen4-debug/blockbase";
    private const string BugReportEmail = "lucachristiansen4@gmail.com";
    private const string UpdateRegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\BlockBase";
    private const int MaxInstanceRecords = 1000;
    private const int MaxPackEntries = 20000;
    private const long MaxPackArchiveBytes = 2L * 1024 * 1024 * 1024;
    private const long MaxZipCentralDirectoryBytes = 32L * 1024 * 1024;
    private const long MaxPackExpandedBytes = 4L * 1024 * 1024 * 1024;
    private const long MaxPackEntryBytes = 1024L * 1024 * 1024;
    internal const long MaxPackDownloadBytes = 2L * 1024 * 1024 * 1024;
    internal const long MaxSingleDownloadBytes = 1024L * 1024 * 1024;
    private const long MaxPackFilesDownloadBytes = 4L * 1024 * 1024 * 1024;
    private const int MaxManifestBytes = 4 * 1024 * 1024;
    private const string BackupManifestEntry = "__blockbase_backup_manifest__.json";
    private readonly Color bg = Color.FromArgb(18, 22, 27);
    private readonly Color panel = Color.FromArgb(29, 35, 42);
    private readonly Color muted = Color.FromArgb(156, 169, 177);
    private readonly Color green = Color.FromArgb(111, 213, 133);
    private readonly string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BlockBase");
    private readonly string dataFile;
    private readonly string minecraftFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft");
    private ListBox instanceList;
    private Label detailName, detailVersion, detailPath, detailMods, status;
    private Button addMods, modrinthMods, removeInstance, launchButton, openFolder;
    private List<GameInstance> instances = new List<GameInstance>();
    private GameInstance Selected { get { return instanceList.SelectedItem as GameInstance; } }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr ShellExecute(IntPtr hwnd, string verb, string file, string parameters, string directory, int showCmd);

    public LauncherForm()
    {
        dataFile = Path.Combine(root, "instances.db");
        Text = "BlockBase – Minecraft Java Launcher";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(900, 620);
        MinimumSize = new Size(800, 580);
        BackColor = bg;
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 10F);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;

        Panel header = new Panel { Dock = DockStyle.Top, Height = 112, BackColor = Color.FromArgb(23, 29, 34) };
        Controls.Add(header);
        header.Controls.Add(new PictureBox { Image = LoadBrandImage(), SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(52, 52), Location = new Point(31, 27), BackColor = Color.Transparent });
        header.Controls.Add(new Label { Text = "BLOCKBASE", Font = new Font("Segoe UI", 20F, FontStyle.Bold), AutoSize = true, Location = new Point(99, 23) });
        header.Controls.Add(new Label { Text = "BlockBase " + CurrentVersion + "  ·  Minecraft Java Edition  ·  Instanzen & Mods", Font = new Font("Segoe UI", 10F), ForeColor = muted, AutoSize = true, Location = new Point(101, 63) });
        header.Controls.Add(new Label { Text = "Zum Spielen brauchst du ein Microsoft-Konto mit Zugriff auf Java Edition.", Font = new Font("Segoe UI", 8.5F), ForeColor = Color.FromArgb(204, 213, 216), AutoSize = true, Location = new Point(101, 84) });
        Button updates = MakeButton("UPDATE", green, bg, 92, 32);
        updates.Location = new Point(520, 40);
        updates.Click += delegate { CheckForUpdates(); };
        header.Controls.Add(updates);
        Button instanceTools = MakeButton("INSTANZ", Color.FromArgb(54, 65, 72), Color.White, 100, 32);
        instanceTools.Location = new Point(622, 40);
        header.Controls.Add(instanceTools);
        ContextMenuStrip instanceMenu = new ContextMenuStrip();
        instanceMenu.Items.Add("Instanz sichern …", null, delegate { BackupSelectedInstance(); });
        instanceMenu.Items.Add("Sicherung wiederherstellen …", null, delegate { RestoreInstanceBackup(); });
        instanceMenu.Items.Add(new ToolStripSeparator());
        instanceMenu.Items.Add("RAM einstellen …", null, delegate { ConfigureSelectedInstance(); });
        instanceMenu.Items.Add("Mods verwalten …", null, delegate { ManageSelectedMods(); });
        instanceTools.Click += delegate { instanceMenu.Show(instanceTools, new Point(0, instanceTools.Height)); };
        Button help = MakeButton("HILFE", Color.FromArgb(54, 65, 72), Color.White, 70, 32);
        help.Location = new Point(732, 40);
        ContextMenuStrip helpMenu = new ContextMenuStrip();
        helpMenu.Items.Add("Fehler melden …", null, delegate { ReportBug(); });
        helpMenu.Items.Add("Log-Ordner öffnen", null, delegate { AppLog.OpenFolder(); });
        help.Click += delegate { helpMenu.Show(help, new Point(0, help.Height)); };
        header.Controls.Add(help);
        Button reportBug = MakeButton("MELDEN", Color.FromArgb(54, 65, 72), Color.White, 70, 32);
        reportBug.Location = new Point(812, 40);
        reportBug.Click += delegate { ReportBug(); };
        header.Controls.Add(reportBug);

        Controls.Add(new Label { Text = "DEINE INSTANZEN", Font = new Font("Segoe UI", 8.5F, FontStyle.Bold), ForeColor = green, AutoSize = true, Location = new Point(29, 133) });
        instanceList = new ListBox { Location = new Point(29, 160), Size = new Size(260, 359), BackColor = panel, ForeColor = Color.White, BorderStyle = BorderStyle.None, Font = new Font("Segoe UI", 11F), IntegralHeight = false };
        instanceList.SelectedIndexChanged += delegate { UpdateDetails(); };
        Controls.Add(instanceList);

        Button create = MakeButton("＋  NEU", green, bg, 124, 47);
        create.Location = new Point(29, 532);
        create.Click += delegate { CreateInstance(); };
        Controls.Add(create);
        Button importPack = MakeButton("MODRINTH SUCHE", Color.FromArgb(54, 65, 72), Color.White, 130, 47);
        importPack.Location = new Point(159, 532);
        importPack.Click += delegate { OpenModrinthBrowser(); };
        Controls.Add(importPack);

        Panel details = new Panel { Location = new Point(316, 160), Size = new Size(555, 359), BackColor = panel };
        Controls.Add(details);
        details.Controls.Add(new Label { Text = "AUSGEWÄHLTE INSTANZ", Font = new Font("Segoe UI", 8.5F, FontStyle.Bold), ForeColor = green, AutoSize = true, Location = new Point(25, 23) });
        detailName = new Label { Text = "Wähle eine Instanz", Font = new Font("Segoe UI", 20F, FontStyle.Bold), AutoSize = true, Location = new Point(24, 57) };
        details.Controls.Add(detailName);
        detailVersion = DetailLabel(details, "Minecraft-Version", 103);
        detailPath = DetailLabel(details, "WELTEN & SPIELSTÄNDE", 168);
        detailMods = DetailLabel(details, "Mods", 233);

        launchButton = MakeButton("▶  STARTEN  ·  JAVA EDITION", green, bg, 507, 49);
        launchButton.Location = new Point(24, 300);
        launchButton.Font = new Font("Segoe UI", 11F, FontStyle.Bold);
        launchButton.Click += delegate { LaunchSelected(); };
        details.Controls.Add(launchButton);
        modrinthMods = MakeButton("MODRINTH-MODS", green, bg, 165, 38);
        modrinthMods.Location = new Point(316, 532);
        modrinthMods.Click += delegate { SearchModrinthMods(); };
        Controls.Add(modrinthMods);
        addMods = MakeButton("LOKALE JAR", Color.FromArgb(54, 65, 72), Color.White, 125, 38);
        addMods.Location = new Point(489, 532);
        addMods.Click += delegate { AddMods(); };
        Controls.Add(addMods);
        openFolder = MakeButton("WELTEN ÖFFNEN", Color.FromArgb(54, 65, 72), Color.White, 140, 38);
        openFolder.Location = new Point(622, 532);
        openFolder.Click += delegate { OpenInstanceFolder(); };
        Controls.Add(openFolder);
        removeInstance = MakeButton("LÖSCHEN", Color.FromArgb(66, 49, 51), Color.White, 100, 38);
        removeInstance.Location = new Point(770, 532);
        removeInstance.Click += delegate { DeleteInstance(); };
        Controls.Add(removeInstance);
        status = new Label { Text = "Mods werden pro Instanz im eigenen mods-Ordner gespeichert.", Font = new Font("Segoe UI", 8F), ForeColor = muted, AutoSize = true, Location = new Point(31, 588) };
        Controls.Add(status);

        LoadInstances();
        UpdateDetails();
    }

    private Label DetailLabel(Control parent, string title, int y)
    {
        parent.Controls.Add(new Label { Text = title.ToUpperInvariant(), Font = new Font("Segoe UI", 8F, FontStyle.Bold), ForeColor = muted, AutoSize = true, Location = new Point(27, y) });
        Label value = new Label { Text = "—", Font = new Font("Segoe UI", 10F), ForeColor = Color.White, AutoSize = false, Size = new Size(498, 28), Location = new Point(27, y + 23) };
        parent.Controls.Add(value);
        return value;
    }

    private static Image LoadBrandImage()
    {
        using (Stream stream = typeof(LauncherForm).Assembly.GetManifestResourceStream("BlockBaseLogo"))
        using (Image source = Image.FromStream(stream)) return new Bitmap(source);
    }

    private Button MakeButton(string text, Color back, Color fore, int width, int height)
    {
        return new Button { Text = text, BackColor = back, ForeColor = fore, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, Size = new Size(width, height), Font = new Font("Segoe UI", 8.5F, FontStyle.Bold) };
    }

    private void LoadInstances()
    {
        try
        {
            Directory.CreateDirectory(root);
            string oldDataFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BlockStart", "instances.db");
            if (!File.Exists(dataFile) && File.Exists(oldDataFile)) File.Copy(oldDataFile, dataFile, false);
            if (!File.Exists(dataFile)) return;
            if (new FileInfo(dataFile).Length > 2L * 1024 * 1024) throw new InvalidDataException("Die Instanzliste ist ungewöhnlich groß und wurde nicht geladen.");
            int loaded = 0;
            foreach (string line in File.ReadAllLines(dataFile, Encoding.UTF8))
            {
                if (loaded >= MaxInstanceRecords) throw new InvalidDataException("Die Instanzliste enthält zu viele Einträge.");
                string[] parts = line.Split('|');
                if (parts.Length != 4 && parts.Length != 5) continue;
                try
                {
                    int memory = parts.Length == 5 ? ParseInt(Dec(parts[4])) : 4;
                    if (memory < 2 || memory > 16) memory = 4;
                    GameInstance item = new GameInstance { Name = Dec(parts[0]), Folder = Dec(parts[1]), Version = Dec(parts[2]), ProfileId = Dec(parts[3]), MemoryGb = memory };
                    Guid profileId;
                    if (String.IsNullOrWhiteSpace(item.Name) || item.Name.Length > 128 || !IsSafeVersionSegment(item.Version) || !Guid.TryParseExact(item.ProfileId, "N", out profileId))
                    { AppLog.Warning("Ungültiger Instanzeintrag wurde übersprungen."); continue; }
                    EnsureManagedInstanceFolder(item.Folder);
                    instances.Add(item);
                    loaded++;
                }
                catch (Exception entryError) { AppLog.Warning("Ungültiger oder nicht verwalteter Instanzeintrag wurde übersprungen: " + entryError.GetType().Name); }
            }
            NormalizeInstanceFolders();
            RemoveManagedLauncherProfiles();
            foreach (GameInstance item in instances) instanceList.Items.Add(item);
            if (instanceList.Items.Count > 0) instanceList.SelectedIndex = 0;
        }
        catch (Exception ex) { AppLog.Error("Instanzliste konnte nicht gelesen werden", ex); status.Text = "Die Instanzliste konnte nicht gelesen werden."; }
    }

    private void SaveInstances()
    {
        Directory.CreateDirectory(root);
        File.WriteAllLines(dataFile, instances.Select(i => Enc(i.Name) + "|" + Enc(i.Folder) + "|" + Enc(i.Version) + "|" + Enc(i.ProfileId) + "|" + Enc((i.MemoryGb < 2 || i.MemoryGb > 16 ? 4 : i.MemoryGb).ToString(CultureInfo.InvariantCulture))).ToArray(), Encoding.UTF8);
    }

    private void NormalizeInstanceFolders()
    {
        if (IsMinecraftRunning())
        {
            status.Text = "Schließe Minecraft, damit BlockBase die langen Instanzordner sicher umbenennen kann.";
            return;
        }
        string currentRoot = Path.Combine(root, "instances");
        string legacyRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BlockStart", "instances");
        bool changed = false;
        foreach (GameInstance item in instances)
        {
            if (!Directory.Exists(item.Folder) || (!IsPathInside(item.Folder, currentRoot) && !IsPathInside(item.Folder, legacyRoot))) continue;
            string target = GetUniqueInstanceFolder(item.Name, item.Folder);
            if (String.Equals(Path.GetFullPath(item.Folder), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                Directory.Move(item.Folder, target);
                item.Folder = target;
                changed = true;
            }
            catch (Exception ex) { AppLog.Warning("Ein Instanzordner konnte nicht automatisch umbenannt werden: " + ex.GetType().Name); status.Text = "Der Ordner von „" + item.Name + "“ konnte nicht umbenannt werden."; }
        }
        if (changed) SaveInstances();
    }

    internal static bool IsMinecraftRunning()
    {
        string[] processNames = { "javaw", "MinecraftLauncher", "Minecraft.Windows" };
        foreach (string processName in processNames)
            if (Process.GetProcessesByName(processName).Length > 0) return true;
        return false;
    }

    private static bool IsPathInside(string path, string folder)
    {
        if (String.IsNullOrWhiteSpace(path) || String.IsNullOrWhiteSpace(folder)) return false;
        string rootPath = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string candidate = Path.GetFullPath(path);
        return candidate.StartsWith(rootPath, StringComparison.OrdinalIgnoreCase);
    }

    private void EnsureManagedInstanceFolder(string path)
    {
        string currentRoot = Path.Combine(root, "instances");
        string legacyBase = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BlockStart");
        string legacyRoot = Path.Combine(legacyBase, "instances");
        bool current = IsPathInside(path, currentRoot);
        bool legacy = IsPathInside(path, legacyRoot);
        if (!current && !legacy)
            throw new UnauthorizedAccessException("Der Instanzordner liegt außerhalb des von BlockBase verwalteten Bereichs.");
        string boundary = current ? root : legacyBase;
        string cursor = Path.GetFullPath(path);
        string boundaryFull = Path.GetFullPath(boundary).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        while (cursor.Length >= boundaryFull.Length)
        {
            if (Directory.Exists(cursor) && (File.GetAttributes(cursor) & FileAttributes.ReparsePoint) != 0)
                throw new UnauthorizedAccessException("Ein Instanzpfad darf keine Verknüpfungsziele enthalten.");
            if (String.Equals(cursor.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), boundaryFull, StringComparison.OrdinalIgnoreCase)) break;
            DirectoryInfo parent = Directory.GetParent(cursor);
            if (parent == null) break;
            cursor = parent.FullName;
        }
    }

    private void EnsureNoReparsePointsUnder(string folder)
    {
        if (!Directory.Exists(folder)) return;
        Stack<string> pending = new Stack<string>();
        pending.Push(folder);
        while (pending.Count > 0)
        {
            string current = pending.Pop();
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new UnauthorizedAccessException("Die Instanz enthält einen Verknüpfungsordner. BlockBase löscht sie nicht rekursiv.");
            foreach (string child in Directory.GetDirectories(current)) pending.Push(child);
        }
    }

    private static bool IsSafeVersionSegment(string value)
    {
        if (String.IsNullOrWhiteSpace(value) || value.Length > 128 || value == "." || value == ".." || value.Contains("..")) return false;
        foreach (char c in value)
            if (!(c >= 'a' && c <= 'z') && !(c >= 'A' && c <= 'Z') && !(c >= '0' && c <= '9') && c != '.' && c != '-' && c != '_' && c != '+') return false;
        return Char.IsLetterOrDigit(value[0]) && value[value.Length - 1] != '.';
    }

    private string GetUniqueInstanceFolder(string name, string existingFolder = null)
    {
        string instancesRoot = Path.Combine(root, "instances");
        Directory.CreateDirectory(instancesRoot);
        string folderName = SafeFolderName(name);
        string candidate = Path.Combine(instancesRoot, folderName);
        int suffix = 2;
        while ((Directory.Exists(candidate) || File.Exists(candidate)) &&
            (String.IsNullOrWhiteSpace(existingFolder) || !String.Equals(Path.GetFullPath(candidate), Path.GetFullPath(existingFolder), StringComparison.OrdinalIgnoreCase)))
        {
            candidate = Path.Combine(instancesRoot, folderName + " (" + suffix + ")");
            suffix++;
        }
        return candidate;
    }

    private static string SafeFolderName(string name)
    {
        StringBuilder clean = new StringBuilder();
        string invalid = new string(Path.GetInvalidFileNameChars());
        foreach (char c in (name ?? "").Trim()) clean.Append(Char.IsControl(c) || invalid.IndexOf(c) >= 0 ? '-' : c);
        string result = clean.ToString().Trim().TrimEnd('.', ' ');
        if (result.Length > 72) result = result.Substring(0, 72).TrimEnd('.', ' ');
        if (String.IsNullOrWhiteSpace(result)) result = "Minecraft-Instanz";
        string upper = result.TrimEnd('.').ToUpperInvariant();
        if (upper == "CON" || upper == "PRN" || upper == "AUX" || upper == "NUL" ||
            upper == "COM1" || upper == "COM2" || upper == "COM3" || upper == "COM4" || upper == "COM5" || upper == "COM6" || upper == "COM7" || upper == "COM8" || upper == "COM9" ||
            upper == "LPT1" || upper == "LPT2" || upper == "LPT3" || upper == "LPT4" || upper == "LPT5" || upper == "LPT6" || upper == "LPT7" || upper == "LPT8" || upper == "LPT9") result = "_" + result;
        return result;
    }

    private static string Enc(string s) { return Convert.ToBase64String(Encoding.UTF8.GetBytes(s ?? "")); }
    private static string Dec(string s) { return Encoding.UTF8.GetString(Convert.FromBase64String(s)); }

    private void CreateInstance()
    {
        AppLog.Info("Neue Instanz wird eingerichtet.");
        List<string> versions;
        BusyIndicator.Show("Lade verfügbare Minecraft-Versionen …");
        try { versions = GetVersions(); }
        finally { BusyIndicator.Hide(); }
        using (NewInstanceForm dialog = new NewInstanceForm(versions))
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            string profilePath = GetLauncherProfilesPath();
            if (profilePath == null)
            {
                MessageBox.Show("Für den Java-Spielstart muss der offizielle Minecraft Launcher installiert und einmal gestartet worden sein. Installiere ihn zuerst und melde dich dort an.", "Minecraft Launcher erforderlich", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            GameInstance item = new GameInstance
            {
                Name = dialog.InstanceName.Trim(),
                Folder = GetUniqueInstanceFolder(dialog.InstanceName.Trim()),
                Version = dialog.SelectedVersion,
                ProfileId = Guid.NewGuid().ToString("N"),
                MemoryGb = 4
            };
            if (String.IsNullOrWhiteSpace(item.Name)) return;
            if (!IsSafeVersionSegment(item.Version))
            {
                MessageBox.Show("Bitte wähle eine gültige Minecraft-Version aus.", "Ungültige Version", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            try
            {
                BusyIndicator.Show("Bereite Instanz „" + item.Name + "“ vor …");
                Cursor = Cursors.WaitCursor;
                status.Text = "Installiere " + dialog.SelectedLoader + " für Minecraft " + item.Version + " …";
                Application.DoEvents();
                BusyIndicator.Update("Installiere " + dialog.SelectedLoader + " für Minecraft " + item.Version + " …");
                if (dialog.SelectedLoader != "Vanilla") item.Version = InstallLoader(dialog.SelectedLoader, item.Version);
                BusyIndicator.Update("Richte Instanzdateien ein …");
                Directory.CreateDirectory(Path.Combine(item.Folder, "mods"));
                instances.Add(item);
                SaveInstances();
                instanceList.Items.Add(item);
                instanceList.SelectedItem = item;
                status.Text = "Instanz angelegt. Füge passende Mods für " + item.Version + " hinzu.";
                AppLog.Info("Instanz wurde erstellt. Minecraft " + item.Version + ", Loader " + dialog.SelectedLoader + ".");
            }
            catch (Exception ex) { AppLog.Error("Instanz oder Mod-Loader konnte nicht eingerichtet werden", ex); MessageBox.Show("Die Instanz oder der Mod-Loader konnte nicht installiert werden.\n\n" + ex.Message, "BlockBase", MessageBoxButtons.OK, MessageBoxIcon.Error); }
            finally { BusyIndicator.Hide(); Cursor = Cursors.Default; }
        }
    }

    private List<string> GetVersions()
    {
        List<string> versions = new List<string>();
        try
        {
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
            using (TimeoutWebClient client = new TimeoutWebClient())
            {
                client.Timeout = 5000;
                Dictionary<string, object> manifest = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(client.DownloadString("https://launchermeta.mojang.com/mc/game/version_manifest_v2.json"));
                ArrayList rows = manifest["versions"] as ArrayList;
                if (rows != null)
                    foreach (object row in rows)
                    {
                        Dictionary<string, object> item = row as Dictionary<string, object>;
                        if (item != null && item.ContainsKey("type") && item["type"].ToString() == "release") versions.Add(item["id"].ToString());
                    }
            }
        }
        catch (Exception ex) { AppLog.Warning("Minecraft-Versionen konnten online nicht geladen werden: " + ex.GetType().Name); }
        try
        {
            string versionsPath = Path.Combine(minecraftFolder, "versions");
            if (Directory.Exists(versionsPath))
                foreach (string dir in Directory.GetDirectories(versionsPath))
                {
                    string jsonPath = Path.Combine(dir, Path.GetFileName(dir) + ".json");
                    if (!File.Exists(jsonPath)) continue;
                    string id = Path.GetFileName(dir);
                    try
                    {
                        Dictionary<string, object> data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(jsonPath));
                        if (data.ContainsKey("inheritsFrom")) id = data["inheritsFrom"].ToString();
                    }
                    catch { }
                    if (!versions.Contains(id)) versions.Add(id);
                }
        }
        catch { }
        versions = versions.Distinct().ToList();
        return versions;
    }

    private void OpenModrinthBrowser()
    {
        if (GetLauncherProfilesPath() == null)
        {
            MessageBox.Show("Starte den offiziellen Minecraft Launcher einmal und melde dich an, bevor du Modpacks installierst.", "Minecraft Launcher erforderlich", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        List<string> versions;
        BusyIndicator.Show("Lade Minecraft-Versionen für die Modrinth-Suche …");
        try { versions = GetVersions(); }
        finally { BusyIndicator.Hide(); }
        using (ModrinthBrowserForm browser = new ModrinthBrowserForm(versions))
        {
            if (browser.ShowDialog(this) == DialogResult.OK && !String.IsNullOrWhiteSpace(browser.PackFilePath))
                ImportModpackFile(browser.PackFilePath);
        }
    }

    private void ImportModpackFile(string packFilePath)
    {
        if (GetLauncherProfilesPath() == null)
        {
            MessageBox.Show("Starte den offiziellen Minecraft Launcher einmal und melde dich an, bevor du Modpacks importierst.", "Minecraft Launcher erforderlich", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        GameInstance item = null;
        string kind = null;
        int manifestModCount = 0;
        AppLog.Info("Modpack-Import gestartet.");
        Cursor = Cursors.WaitCursor;
        status.Text = "Lese Modpack …";
        BusyIndicator.Show("Lese Modpack …");
        Application.DoEvents();
        try
        {
            if (new FileInfo(packFilePath).Length > MaxPackArchiveBytes)
                throw new InvalidDataException("Das Modpack ist größer als die erlaubte Archivgröße.");
            ValidateZipContainer(packFilePath);
            using (ZipArchive archive = ZipFile.OpenRead(packFilePath))
            {
                ValidatePackArchive(archive);
                ZipArchiveEntry mrpackEntry = archive.GetEntry("modrinth.index.json");
                ZipArchiveEntry curseEntry = archive.GetEntry("manifest.json");
                if (mrpackEntry != null)
                {
                    kind = "Modrinth";
                    Dictionary<string, object> manifest = ReadJsonEntry(mrpackEntry);
                    if (!manifest.ContainsKey("game") || manifest["game"].ToString() != "minecraft") throw new InvalidDataException("Diese Modrinth-Datei ist kein Minecraft-Modpack.");
                    Dictionary<string, object> dependencies = manifest["dependencies"] as Dictionary<string, object>;
                    string gameVersion = GetValue(dependencies, "minecraft");
                    if (String.IsNullOrWhiteSpace(gameVersion)) throw new InvalidDataException("Im Modpack fehlt die Minecraft-Version.");
                    string loader, loaderBuild;
                    GetModrinthLoader(dependencies, out loader, out loaderBuild);
                    item = NewPackInstance(GetValue(manifest, "name", Path.GetFileNameWithoutExtension(packFilePath)), gameVersion);
                    status.Text = "Richte " + loader + " ein …";
                    BusyIndicator.Update("Richte " + loader + " für Minecraft " + gameVersion + " ein …");
                    Application.DoEvents();
                    if (loader != "Vanilla") item.Version = InstallLoader(loader, gameVersion, loaderBuild);
                    Directory.CreateDirectory(Path.Combine(item.Folder, "mods"));
                    DownloadModrinthFiles(archive, manifest, item.Folder);
                }
                else if (curseEntry != null)
                {
                    kind = "CurseForge";
                    Dictionary<string, object> manifest = ReadJsonEntry(curseEntry);
                    Dictionary<string, object> minecraft = manifest["minecraft"] as Dictionary<string, object>;
                    string gameVersion = GetValue(minecraft, "version");
                    if (String.IsNullOrWhiteSpace(gameVersion)) throw new InvalidDataException("Im CurseForge-Pack fehlt die Minecraft-Version.");
                    string loader, loaderBuild;
                    GetCurseForgeLoader(manifest, out loader, out loaderBuild);
                    item = NewPackInstance(GetValue(manifest, "name", Path.GetFileNameWithoutExtension(packFilePath)), gameVersion);
                    ArrayList manifestFiles = manifest.ContainsKey("files") ? manifest["files"] as ArrayList : null;
                    manifestModCount = manifestFiles == null ? 0 : manifestFiles.Count;
                    if (manifestModCount > MaxPackEntries) throw new InvalidDataException("Das Modpack enthält zu viele Mod-Einträge.");
                    status.Text = "Richte " + loader + " ein …";
                    BusyIndicator.Update("Richte " + loader + " für Minecraft " + gameVersion + " ein …");
                    Application.DoEvents();
                    if (loader != "Vanilla") item.Version = InstallLoader(loader, gameVersion, loaderBuild);
                    Directory.CreateDirectory(Path.Combine(item.Folder, "mods"));
                    CopyZipTree(archive, "overrides/", item.Folder, 0, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                }
                else throw new InvalidDataException("Das ZIP enthält kein erkanntes Modpack-Manifest. Unterstützt werden Modrinth .mrpack und CurseForge Export-ZIPs.");
            }

            BusyIndicator.Update("Speichere Modpack-Instanz …");
            instances.Add(item);
            SaveInstances();
            instanceList.Items.Add(item);
            instanceList.SelectedItem = item;
            UpdateDetails();
            if (kind == "CurseForge" && manifestModCount > 0)
            {
                status.Text = "CurseForge-Pack importiert: Einstellungen übernommen. Die " + manifestModCount + " Mod-Dateien sind im Export meist nicht enthalten und müssen separat hinzugefügt werden.";
                MessageBox.Show("Das CurseForge-Pack wurde als Instanz angelegt und seine Overrides wurden übernommen. Die Mod-Dateien selbst sind in CurseForge-Exports normalerweise nicht enthalten; automatischer Download benötigt einen genehmigten CurseForge-API-Schlüssel. Du kannst die .jar-Dateien über „Mods hinzufügen“ einsetzen.", "CurseForge-Pack importiert", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            else status.Text = kind + "-Pack „" + item.Name + "“ wurde importiert.";
            AppLog.Info("Modpack-Import abgeschlossen. Format " + kind + ", Minecraft " + item.Version + ".");
        }
        catch (Exception ex)
        {
            AppLog.Error("Modpack-Import fehlgeschlagen", ex);
            if (item != null)
            {
                try
                {
                    EnsureManagedInstanceFolder(item.Folder);
                    EnsureNoReparsePointsUnder(item.Folder);
                    if (Directory.Exists(item.Folder)) Directory.Delete(item.Folder, true);
                }
                catch (Exception cleanupError) { AppLog.Warning("Unvollständige Modpack-Dateien konnten nicht entfernt werden: " + cleanupError.GetType().Name); }
            }
            MessageBox.Show("Das Modpack konnte nicht vollständig importiert werden.\n\n" + ex.Message, "Modpack-Import", MessageBoxButtons.OK, MessageBoxIcon.Error);
            status.Text = "Modpack-Import fehlgeschlagen.";
        }
        finally { BusyIndicator.Hide(); Cursor = Cursors.Default; }
    }

    private GameInstance NewPackInstance(string name, string gameVersion)
    {
        if (!IsSafeVersionSegment(gameVersion)) throw new InvalidDataException("Das Modpack enthält eine ungültige Minecraft-Version.");
        string instanceName = String.IsNullOrWhiteSpace(name) ? "Modpack" : name.Trim();
        if (instanceName.Length > 128) instanceName = instanceName.Substring(0, 128);
        return new GameInstance
        {
            Name = instanceName,
            Folder = GetUniqueInstanceFolder(instanceName),
            Version = gameVersion,
            ProfileId = Guid.NewGuid().ToString("N"),
            MemoryGb = 4
        };
    }

    private static Dictionary<string, object> ReadJsonEntry(ZipArchiveEntry entry)
    {
        if (entry.Length > MaxManifestBytes) throw new InvalidDataException("Das Modpack-Manifest ist ungewöhnlich groß.");
        using (Stream stream = entry.Open())
        using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
        {
            StringBuilder json = new StringBuilder();
            char[] buffer = new char[4096];
            int count;
            while ((count = reader.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (json.Length > MaxManifestBytes - count) throw new InvalidDataException("Das Modpack-Manifest ist ungewöhnlich groß.");
                json.Append(buffer, 0, count);
            }
            return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json.ToString());
        }
    }

    private static void ValidatePackArchive(ZipArchive archive)
    {
        if (archive.Entries.Count > MaxPackEntries) throw new InvalidDataException("Das Modpack enthält zu viele Dateien.");
        long expandedBytes = 0;
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            if (entry.Length < 0 || entry.Length > MaxPackEntryBytes)
                throw new InvalidDataException("Eine Datei im Modpack überschreitet die erlaubte Größe.");
            if (entry.Length > MaxPackExpandedBytes - expandedBytes)
                throw new InvalidDataException("Das Modpack würde zu viel Speicherplatz benötigen.");
            expandedBytes += entry.Length;
        }
    }

    private static void ValidateZipContainer(string path)
    {
        using (FileStream stream = File.OpenRead(path))
        using (BinaryReader reader = new BinaryReader(stream))
        {
            if (stream.Length < 22) throw new InvalidDataException("Die Modpack-Datei ist kein gültiges ZIP-Archiv.");
            int tailSize = (int)Math.Min(65557, stream.Length);
            stream.Position = stream.Length - tailSize;
            byte[] tail = reader.ReadBytes(tailSize);
            int end = -1;
            for (int i = tail.Length - 22; i >= 0; i--)
            {
                if (ReadUInt32LittleEndian(tail, i) != 0x06054b50) continue;
                int commentLength = ReadUInt16LittleEndian(tail, i + 20);
                if (i + 22 + commentLength <= tail.Length) { end = i; break; }
            }
            if (end < 0) throw new InvalidDataException("Das Modpack-Archiv hat kein gültiges ZIP-Ende.");
            int endOffset = (int)(stream.Length - tailSize + end);
            int disk = ReadUInt16LittleEndian(tail, end + 4);
            int centralDisk = ReadUInt16LittleEndian(tail, end + 6);
            int diskEntries = ReadUInt16LittleEndian(tail, end + 8);
            int totalEntries = ReadUInt16LittleEndian(tail, end + 10);
            uint centralSize = ReadUInt32LittleEndian(tail, end + 12);
            uint centralOffset = ReadUInt32LittleEndian(tail, end + 16);
            if (disk != 0 || centralDisk != 0 || diskEntries != totalEntries || totalEntries == UInt16.MaxValue || centralSize == UInt32.MaxValue || centralOffset == UInt32.MaxValue)
                throw new InvalidDataException("Mehrteilige oder übergroße ZIP-Archive werden nicht unterstützt.");
            if (totalEntries > MaxPackEntries || centralSize > MaxZipCentralDirectoryBytes)
                throw new InvalidDataException("Das Modpack-Archiv enthält zu viele Einträge oder Metadaten.");
            long centralEnd = (long)centralOffset + centralSize;
            if (centralEnd > endOffset || centralOffset > stream.Length)
                throw new InvalidDataException("Die ZIP-Dateiliste liegt außerhalb des Archivs.");
            stream.Position = centralOffset;
            for (int i = 0; i < totalEntries; i++)
            {
                if (centralEnd - stream.Position < 46) throw new InvalidDataException("Die ZIP-Dateiliste ist beschädigt.");
                byte[] header = reader.ReadBytes(46);
                if (header.Length != 46 || ReadUInt32LittleEndian(header, 0) != 0x02014b50)
                    throw new InvalidDataException("Die ZIP-Dateiliste ist beschädigt.");
                int nameLength = ReadUInt16LittleEndian(header, 28);
                int extraLength = ReadUInt16LittleEndian(header, 30);
                int entryCommentLength = ReadUInt16LittleEndian(header, 32);
                long next = stream.Position + nameLength + extraLength + entryCommentLength;
                if (next > centralEnd) throw new InvalidDataException("Die ZIP-Dateiliste ist beschädigt.");
                stream.Position = next;
            }
            if (stream.Position != centralEnd) throw new InvalidDataException("Die ZIP-Dateiliste enthält unerwartete Zusatzdaten.");
        }
    }

    private static int ReadUInt16LittleEndian(byte[] bytes, int offset)
    {
        return bytes[offset] | (bytes[offset + 1] << 8);
    }

    private static uint ReadUInt32LittleEndian(byte[] bytes, int offset)
    {
        return (uint)(bytes[offset] | (bytes[offset + 1] << 8) | (bytes[offset + 2] << 16) | (bytes[offset + 3] << 24));
    }

    private static string GetValue(Dictionary<string, object> data, string key, string fallback = null)
    {
        return data != null && data.ContainsKey(key) && data[key] != null ? data[key].ToString() : fallback;
    }

    private static int ParseInt(string value)
    {
        int result;
        return Int32.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out result) ? result : 0;
    }

    private static void GetModrinthLoader(Dictionary<string, object> dependencies, out string loader, out string build)
    {
        loader = "Vanilla"; build = null;
        string[] keys = { "fabric-loader", "forge", "neoforge", "quilt-loader" };
        foreach (string key in keys)
        {
            string value = GetValue(dependencies, key);
            if (String.IsNullOrWhiteSpace(value)) continue;
            loader = key == "fabric-loader" ? "Fabric" : key == "quilt-loader" ? "Quilt" : key == "neoforge" ? "NeoForge" : "Forge";
            build = value;
            return;
        }
    }

    private static void GetCurseForgeLoader(Dictionary<string, object> manifest, out string loader, out string build)
    {
        loader = "Vanilla"; build = null;
        ArrayList rows = manifest.ContainsKey("minecraft") && manifest["minecraft"] is Dictionary<string, object>
            ? (((Dictionary<string, object>)manifest["minecraft"]).ContainsKey("modLoaders") ? ((Dictionary<string, object>)manifest["minecraft"])["modLoaders"] as ArrayList : null)
            : null;
        if (rows == null) return;
        Dictionary<string, object> chosen = null;
        foreach (object row in rows)
        {
            Dictionary<string, object> candidate = row as Dictionary<string, object>;
            if (candidate == null || !candidate.ContainsKey("id")) continue;
            if (candidate.ContainsKey("primary") && Convert.ToBoolean(candidate["primary"])) { chosen = candidate; break; }
            if (chosen == null) chosen = candidate;
        }
        if (chosen == null) return;
        string id = chosen["id"].ToString();
        int split = id.IndexOf('-');
        if (split < 1) throw new InvalidDataException("Der CurseForge-Mod-Loader ist unbekannt: " + id);
        string kind = id.Substring(0, split).ToLowerInvariant();
        build = id.Substring(split + 1);
        loader = kind == "fabric" ? "Fabric" : kind == "quilt" ? "Quilt" : kind == "neoforge" ? "NeoForge" : kind == "forge" ? "Forge" : null;
        if (loader == null) throw new InvalidDataException("Dieser Mod-Loader wird nicht unterstützt: " + kind);
    }

    private void DownloadModrinthFiles(ZipArchive archive, Dictionary<string, object> manifest, string instanceFolder)
    {
        ArrayList files = manifest.ContainsKey("files") ? manifest["files"] as ArrayList : null;
        if (files == null) return;
        if (files.Count > MaxPackEntries) throw new InvalidDataException("Das Modpack enthält zu viele Download-Dateien.");
        ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
        int fileIndex = 0;
        long downloadedBytes = 0;
        HashSet<string> writtenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (object value in files)
        {
            fileIndex++;
            BusyIndicator.Update("Prüfe Mod-Dateien: " + fileIndex + " von " + files.Count + " …");
            Dictionary<string, object> file = value as Dictionary<string, object>;
            if (file == null) continue;
            Dictionary<string, object> env = file.ContainsKey("env") ? file["env"] as Dictionary<string, object> : null;
            if (String.Equals(GetValue(env, "client"), "unsupported", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(GetValue(env, "client"), "optional", StringComparison.OrdinalIgnoreCase)) continue;
            string relative = GetValue(file, "path");
            string destination = SafeDestination(instanceFolder, relative);
            if (!writtenPaths.Add(Path.GetFullPath(destination))) throw new InvalidDataException("Das Modpack enthält doppelte Dateipfade.");
            ArrayList urls = file.ContainsKey("downloads") ? file["downloads"] as ArrayList : null;
            string url = null;
            if (urls != null)
                foreach (object candidate in urls)
                {
                    Uri uri;
                    if (Uri.TryCreate(candidate.ToString(), UriKind.Absolute, out uri) && uri.Scheme == Uri.UriSchemeHttps && uri.Port == 443 && String.IsNullOrEmpty(uri.UserInfo) &&
                        (uri.Host.Equals("cdn.modrinth.com", StringComparison.OrdinalIgnoreCase) || uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) || uri.Host.Equals("raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase) || uri.Host.Equals("gitlab.com", StringComparison.OrdinalIgnoreCase))) { url = uri.ToString(); break; }
                }
            if (url == null) throw new InvalidDataException("Für „" + relative + "“ fehlt eine unterstützte HTTPS-Downloadadresse.");
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            DownloadFileWithProgressHelper.Download(new Uri(url), destination, "Mod-Datei " + fileIndex + " von " + files.Count, MaxSingleDownloadBytes, 120000);
            long actualLength = new FileInfo(destination).Length;
            if (actualLength > MaxPackFilesDownloadBytes - downloadedBytes) throw new InvalidDataException("Die Mod-Dateien des Packs überschreiten die zulässige Gesamtgröße.");
            downloadedBytes += actualLength;
            Dictionary<string, object> hashes = file.ContainsKey("hashes") ? file["hashes"] as Dictionary<string, object> : null;
            ModrinthFileVerifier.VerifyHash(destination, hashes);
        }
        long expandedBytes = downloadedBytes;
        expandedBytes = CopyZipTree(archive, "overrides/", instanceFolder, expandedBytes, writtenPaths);
        CopyZipTree(archive, "client-overrides/", instanceFolder, expandedBytes, writtenPaths);
    }

    private long CopyZipTree(ZipArchive archive, string prefix, string destinationRoot, long expandedBytes, HashSet<string> writtenPaths)
    {
        int total = archive.Entries.Count(e => e.FullName.Replace('\\', '/').StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !e.FullName.EndsWith("/", StringComparison.Ordinal));
        int copied = 0;
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            string entryName = entry.FullName.Replace('\\', '/');
            if (!entryName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || entryName.EndsWith("/", StringComparison.Ordinal)) continue;
            copied++;
            BusyIndicator.Update("Übernehme Modpack-Dateien: " + copied + " von " + total + " …");
            string relative = entryName.Substring(prefix.Length);
            string destination = SafeDestination(destinationRoot, relative);
            if (!writtenPaths.Add(Path.GetFullPath(destination))) throw new InvalidDataException("Das Modpack enthält doppelte Dateipfade.");
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            using (Stream input = entry.Open())
            using (FileStream output = File.Create(destination))
            {
                byte[] buffer = new byte[64 * 1024];
                long entryBytes = 0;
                int count;
                while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (entryBytes > MaxPackEntryBytes - count || expandedBytes > MaxPackExpandedBytes - count)
                        throw new InvalidDataException("Das Modpack würde zu viel Speicherplatz benötigen.");
                    output.Write(buffer, 0, count);
                    entryBytes += count;
                    expandedBytes += count;
                }
            }
        }
        return expandedBytes;
    }

    private string SafeDestination(string baseFolder, string relative)
    {
        if (String.IsNullOrWhiteSpace(relative) || relative.StartsWith("/") || relative.StartsWith("\\") || Path.IsPathRooted(relative) || relative.Contains(":"))
            throw new InvalidDataException("Das Modpack enthält einen ungültigen Dateipfad.");
        string[] segments = relative.Replace('\\', '/').Split('/');
        string invalidChars = new string(Path.GetInvalidFileNameChars());
        foreach (string segment in segments)
        {
            if (String.IsNullOrWhiteSpace(segment) || segment == "." || segment == ".." || segment.EndsWith(".", StringComparison.Ordinal) || segment.EndsWith(" ", StringComparison.Ordinal) || segment.Any(c => invalidChars.IndexOf(c) >= 0))
                throw new InvalidDataException("Das Modpack enthält einen ungültigen Dateipfad.");
            string deviceName = segment.Split('.')[0].TrimEnd(' ', '.').ToUpperInvariant();
            if (deviceName == "CON" || deviceName == "PRN" || deviceName == "AUX" || deviceName == "NUL" || deviceName == "CONIN$" || deviceName == "CONOUT$" ||
                Regex.IsMatch(deviceName, "^(COM|LPT)([1-9]|[¹²³])$", RegexOptions.IgnoreCase))
                throw new InvalidDataException("Das Modpack enthält einen reservierten Windows-Dateinamen.");
        }
        string basePath = Path.GetFullPath(baseFolder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string target = Path.GetFullPath(Path.Combine(baseFolder, String.Join(Path.DirectorySeparatorChar.ToString(), segments)));
        if (!target.StartsWith(basePath, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Das Modpack versucht, Dateien außerhalb der Instanz abzulegen.");
        return target;
    }

    private string InstallLoader(string loader, string gameVersion)
    {
        return InstallLoader(loader, gameVersion, null);
    }

    private string InstallLoader(string loader, string gameVersion, string requestedBuild)
    {
        if (!IsSafeVersionSegment(gameVersion)) throw new InvalidDataException("Ungültige Minecraft-Version für den Mod-Loader.");
        if (loader == "Fabric" || loader == "Quilt")
        {
            string host = loader == "Fabric" ? "https://meta.fabricmc.net/v2" : "https://meta.quiltmc.org/v3";
            using (TimeoutWebClient client = new TimeoutWebClient())
            {
                client.Timeout = 15000;
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                ArrayList rows = serializer.DeserializeObject(client.DownloadString(host + "/versions/loader/" + Uri.EscapeDataString(gameVersion))) as ArrayList;
                string build = requestedBuild;
                if (String.IsNullOrWhiteSpace(build) && rows != null)
                    foreach (object row in rows)
                    {
                        Dictionary<string, object> item = row as Dictionary<string, object>;
                        Dictionary<string, object> info = item != null && item.ContainsKey("loader") ? item["loader"] as Dictionary<string, object> : null;
                        if (info == null || !info.ContainsKey("version")) continue;
                        string candidate = info["version"].ToString();
                        bool stable = !candidate.Contains("alpha") && !candidate.Contains("beta") && !candidate.Contains("rc");
                        if (info.ContainsKey("stable")) stable = Convert.ToBoolean(info["stable"]);
                        if (stable) { build = candidate; break; }
                    }
                if (!IsSafeVersionSegment(build)) throw new InvalidOperationException("Für diese Minecraft-Version ist kein gültiger " + loader + "-Build verfügbar.");
                string profileUrl = host + "/versions/loader/" + Uri.EscapeDataString(gameVersion) + "/" + Uri.EscapeDataString(build) + "/profile/json";
                Dictionary<string, object> profile = serializer.Deserialize<Dictionary<string, object>>(client.DownloadString(profileUrl));
                string id = profile["id"].ToString();
                if (!IsSafeVersionSegment(id)) throw new InvalidDataException("Der Mod-Loader lieferte eine ungültige Profilkennung.");
                WriteVersionProfile(id, serializer.Serialize(profile));
                return id;
            }
        }
        if (loader == "Forge" || loader == "NeoForge") return InstallJarLoader(loader, gameVersion, requestedBuild);
        throw new InvalidOperationException("Unbekannter Mod-Loader.");
    }

    private void WriteVersionProfile(string id, string json)
    {
        if (!IsSafeVersionSegment(id)) throw new InvalidDataException("Ungültige Profilkennung für den Mod-Loader.");
        string folder = Path.Combine(minecraftFolder, "versions", id);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, id + ".json"), json, new UTF8Encoding(false));
    }

    private string InstallJarLoader(string loader, string gameVersion, string requestedBuild)
    {
        BusyIndicator.Update("Suche passenden " + loader + "-Build …");
        string build = requestedBuild;
        if (!String.IsNullOrWhiteSpace(build))
        {
            string prefix = loader == "Forge" ? "forge-" : "neoforge-";
            if (build.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) build = build.Substring(prefix.Length);
            if (loader == "Forge" && build.StartsWith(gameVersion + "-", StringComparison.OrdinalIgnoreCase)) build = build.Substring(gameVersion.Length + 1);
        }
        else build = FindLoaderBuild(loader, gameVersion);
        if (!IsSafeVersionSegment(gameVersion) || !IsSafeVersionSegment(build)) throw new InvalidOperationException("Für Minecraft " + gameVersion + " gibt es keinen gültigen " + loader + "-Build.");
        string relative, expected;
        if (loader == "Forge")
        {
            relative = "net/minecraftforge/forge/" + gameVersion + "-" + build + "/forge-" + gameVersion + "-" + build + "-installer.jar";
            expected = gameVersion + "-forge-" + build;
        }
        else
        {
            relative = "net/neoforged/neoforge/" + build + "/neoforge-" + build + "-installer.jar";
            expected = "neoforge-" + build + "-" + gameVersion;
        }
        string baseUrl = loader == "Forge" ? "https://maven.minecraftforge.net/" : "https://maven.neoforged.net/releases/";
        string cache = Path.Combine(root, "cache");
        Directory.CreateDirectory(cache);
        string installer = Path.Combine(cache, loader + "-" + build + "-installer.jar");
        ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
        DownloadFileWithProgressHelper.Download(new Uri(baseUrl + relative), installer, "Lade " + loader + "-Installer", MaxSingleDownloadBytes, 120000);
        string java = FindJava();
        if (java == null) throw new InvalidOperationException("Java wurde nicht gefunden. Starte zuerst Minecraft Java Edition einmal, damit der Minecraft Launcher seine Java-Laufzeit installiert.");
        ProcessStartInfo start = new ProcessStartInfo();
        start.FileName = java;
        start.Arguments = "-Djava.awt.headless=true -jar \"" + installer + "\" --installClient \"" + minecraftFolder + "\"";
        start.WorkingDirectory = minecraftFolder;
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        using (Process process = Process.Start(start))
        {
            BusyIndicator.Update("Installiere " + loader + " … das kann etwas dauern.");
            StringBuilder output = new StringBuilder();
            object outputLock = new object();
            process.OutputDataReceived += delegate(object s, DataReceivedEventArgs a) { AppendLimitedOutput(output, outputLock, a.Data); };
            process.ErrorDataReceived += delegate(object s, DataReceivedEventArgs a) { AppendLimitedOutput(output, outputLock, a.Data); };
            process.BeginOutputReadLine(); process.BeginErrorReadLine();
            if (!process.WaitForExit(300000)) { try { process.Kill(); } catch { } throw new TimeoutException(loader + "-Installation dauerte länger als fünf Minuten."); }
            process.WaitForExit();
            if (process.ExitCode != 0) throw new InvalidOperationException(loader + "-Installer wurde mit Fehlercode " + process.ExitCode + " beendet.\n" + output.ToString());
        }
        string expectedPath = Path.Combine(minecraftFolder, "versions", expected, expected + ".json");
        if (File.Exists(expectedPath)) return expected;
        string found = FindInstalledLoader(gameVersion, loader, build);
        if (found != null) return found;
        throw new InvalidOperationException(loader + "-Installer lief durch, aber das installierte Spielprofil wurde nicht gefunden.");
    }

    private static void AppendLimitedOutput(StringBuilder output, object outputLock, string line)
    {
        if (line == null) return;
        lock (outputLock)
        {
            if (output.Length >= 65536) return;
            int length = Math.Min(line.Length, 65536 - output.Length);
            output.Append(line, 0, length);
            output.AppendLine();
        }
    }

    private string FindLoaderBuild(string loader, string gameVersion)
    {
        ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
        using (TimeoutWebClient client = new TimeoutWebClient())
        {
            client.Timeout = 20000;
            if (loader == "Forge")
            {
                try
                {
                    Dictionary<string, object> promotions = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(client.DownloadString("https://files.minecraftforge.net/net/minecraftforge/forge/promotions_slim.json"));
                    Dictionary<string, object> promos = promotions["promos"] as Dictionary<string, object>;
                    if (promos != null)
                    {
                        if (promos.ContainsKey(gameVersion + "-recommended")) return promos[gameVersion + "-recommended"].ToString();
                        if (promos.ContainsKey(gameVersion + "-latest")) return promos[gameVersion + "-latest"].ToString();
                    }
                }
                catch { }
                return LatestMavenBuild(client, "https://maven.minecraftforge.net/net/minecraftforge/forge/maven-metadata.xml", gameVersion + "-");
            }
            string[] gameParts = gameVersion.Split('.');
            string neoMajor = gameParts.Length > 2 && gameParts[0] == "1" ? gameParts[1] : gameParts[0];
            string neoMinor = gameParts.Length > 2 && gameParts[0] == "1" ? gameParts[2] : (gameParts.Length > 1 ? gameParts[1] : "0");
            string prefix = neoMajor + "." + neoMinor + ".";
            string neoBuild = LatestMavenBuild(client, "https://maven.neoforged.net/releases/net/neoforged/neoforge/maven-metadata.xml", prefix);
            return neoBuild == null ? null : prefix + neoBuild;
        }
    }

    private string LatestMavenBuild(WebClient client, string url, string prefix)
    {
        string document = client.DownloadString(url);
        if (document.Length > MaxManifestBytes) throw new InvalidDataException("Die Mod-Loader-Versionsliste ist ungewöhnlich groß.");
        System.Xml.XmlReaderSettings settings = new System.Xml.XmlReaderSettings();
        settings.DtdProcessing = System.Xml.DtdProcessing.Prohibit;
        settings.XmlResolver = null;
        settings.MaxCharactersInDocument = MaxManifestBytes;
        System.Xml.XmlDocument xml = new System.Xml.XmlDocument();
        xml.XmlResolver = null;
        using (StringReader textReader = new StringReader(document))
        using (System.Xml.XmlReader reader = System.Xml.XmlReader.Create(textReader, settings)) xml.Load(reader);
        List<string> builds = new List<string>();
        foreach (System.Xml.XmlNode node in xml.GetElementsByTagName("version"))
        {
            string value = node.InnerText;
            if (value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !value.Contains("alpha") && !value.Contains("beta") && !value.Contains("rc")) builds.Add(value.Substring(prefix.Length));
        }
        if (builds.Count == 0) return null;
        builds.Sort(CompareBuilds);
        return builds[builds.Count - 1];
    }

    private static int CompareBuilds(string a, string b)
    {
        string[] aa = a.Split('.'), bb = b.Split('.');
        for (int i = 0; i < Math.Max(aa.Length, bb.Length); i++)
        {
            int x = 0, y = 0;
            if (i < aa.Length) Int32.TryParse(new String(aa[i].TakeWhile(Char.IsDigit).ToArray()), out x);
            if (i < bb.Length) Int32.TryParse(new String(bb[i].TakeWhile(Char.IsDigit).ToArray()), out y);
            int c = x.CompareTo(y); if (c != 0) return c;
        }
        return String.Compare(a, b, StringComparison.OrdinalIgnoreCase);
    }

    private string FindJava()
    {
        string path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (string folder in path.Split(Path.PathSeparator))
        {
            try { string candidate = Path.Combine(folder.Trim('"'), "java.exe"); if (File.Exists(candidate)) return candidate; } catch { }
        }
        try
        {
            string runtimes = Path.Combine(minecraftFolder, "runtime");
            if (Directory.Exists(runtimes))
                foreach (string candidate in Directory.GetFiles(runtimes, "java.exe", SearchOption.AllDirectories)) return candidate;
        }
        catch { }
        return null;
    }

    private string FindInstalledLoader(string gameVersion, string loader, string build)
    {
        try
        {
            foreach (string dir in Directory.GetDirectories(Path.Combine(minecraftFolder, "versions")))
            {
                string id = Path.GetFileName(dir), json = Path.Combine(dir, id + ".json");
                if (!File.Exists(json) || id.IndexOf(loader, StringComparison.OrdinalIgnoreCase) < 0 || id.IndexOf(build, StringComparison.OrdinalIgnoreCase) < 0) continue;
                Dictionary<string, object> data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(json));
                if (data.ContainsKey("inheritsFrom") && data["inheritsFrom"].ToString() == gameVersion) return id;
            }
        }
        catch { }
        return null;
    }

    private void AddInstallationProfile(GameInstance item)
    {
        EnsureManagedInstanceFolder(item.Folder);
        Guid checkedProfileId;
        if (!IsSafeVersionSegment(item.Version) || !Guid.TryParseExact(item.ProfileId, "N", out checkedProfileId))
            throw new InvalidDataException("Die Instanz enthält ungültige Profilangaben.");
        string path = GetLauncherProfilesPath();
        if (path == null) throw new FileNotFoundException("Minecraft Java Launcher muss mindestens einmal gestartet worden sein.");
        string savesFolder = Path.Combine(item.Folder, "saves");
        Directory.CreateDirectory(savesFolder);
        string content = File.ReadAllText(path, Encoding.UTF8);
        JavaScriptSerializer serializer = new JavaScriptSerializer();
        Dictionary<string, object> rootData = serializer.Deserialize<Dictionary<string, object>>(content);
        Dictionary<string, object> profiles = rootData.ContainsKey("profiles") ? rootData["profiles"] as Dictionary<string, object> : null;
        if (profiles == null) { profiles = new Dictionary<string, object>(); rootData["profiles"] = profiles; }

        Dictionary<string, object> profile = new Dictionary<string, object>();
        string stamp = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'");
        profile["created"] = stamp;
        profile["gameDir"] = item.Folder;
        profile["icon"] = "Grass";
        profile["lastVersionId"] = item.Version;
        profile["lastUsed"] = stamp;
        profile["name"] = "BlockBase - " + item.Name;
        profile["type"] = "custom";
        int memoryGb = item.MemoryGb < 2 || item.MemoryGb > 16 ? 4 : item.MemoryGb;
        profile["javaArgs"] = "-Xms1G -Xmx" + memoryGb.ToString(CultureInfo.InvariantCulture) + "G";
        profiles[item.ProfileId] = profile;

        WriteLauncherProfiles(path, serializer.Serialize(rootData));
    }

    private void RemoveInstallationProfile(GameInstance item)
    {
        EnsureManagedInstanceFolder(item.Folder);
        Guid checkedProfileId;
        if (!Guid.TryParseExact(item.ProfileId, "N", out checkedProfileId)) throw new InvalidDataException("Die Instanz enthält eine ungültige Profilkennung.");
        string path = GetLauncherProfilesPath();
        if (path == null) return;
        JavaScriptSerializer serializer = new JavaScriptSerializer();
        Dictionary<string, object> rootData = serializer.Deserialize<Dictionary<string, object>>(File.ReadAllText(path, Encoding.UTF8));
        Dictionary<string, object> profiles = rootData.ContainsKey("profiles") ? rootData["profiles"] as Dictionary<string, object> : null;
        if (profiles == null || !profiles.ContainsKey(item.ProfileId)) return;
        Dictionary<string, object> profile = profiles[item.ProfileId] as Dictionary<string, object>;
        if (profile == null || !SameFolder(GetValue(profile, "gameDir", ""), item.Folder) || !GetValue(profile, "name", "").StartsWith("BlockBase - ", StringComparison.Ordinal))
        {
            AppLog.Warning("Minecraft-Profil wurde wegen abweichender Angaben nicht automatisch entfernt.");
            return;
        }
        profiles.Remove(item.ProfileId);
        WriteLauncherProfiles(path, serializer.Serialize(rootData));
    }

    private void RemoveManagedLauncherProfiles()
    {
        if (instances.Count == 0 || IsMinecraftRunning()) return;
        int removed = 0;
        foreach (GameInstance item in instances)
        {
            try
            {
                string path = GetLauncherProfilesPath();
                if (path == null) return;
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                Dictionary<string, object> rootData = serializer.Deserialize<Dictionary<string, object>>(File.ReadAllText(path, Encoding.UTF8));
                Dictionary<string, object> profiles = rootData.ContainsKey("profiles") ? rootData["profiles"] as Dictionary<string, object> : null;
                object raw;
                if (profiles == null || !profiles.TryGetValue(item.ProfileId, out raw)) continue;
                Dictionary<string, object> profile = raw as Dictionary<string, object>;
                if (profile == null || !SameFolder(GetValue(profile, "gameDir", ""), item.Folder) || !GetValue(profile, "name", "").StartsWith("BlockBase - ", StringComparison.Ordinal))
                {
                    AppLog.Warning("Ein Minecraft-Profil wurde wegen abweichender Angaben nicht automatisch entfernt.");
                    continue;
                }
                profiles.Remove(item.ProfileId);
                WriteLauncherProfiles(path, serializer.Serialize(rootData));
                removed++;
            }
            catch (Exception ex) { AppLog.Warning("Veraltetes Minecraft-Profil konnte nicht entfernt werden: " + ex.GetType().Name); }
        }
        if (removed > 0) AppLog.Info("Veraltete BlockBase-Profile aus dem Minecraft Launcher entfernt: " + removed + ".");
    }

    private static bool SameFolder(string first, string second)
    {
        if (String.IsNullOrWhiteSpace(first) || String.IsNullOrWhiteSpace(second)) return false;
        try { return String.Equals(Path.GetFullPath(first).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), Path.GetFullPath(second).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    private void WriteLauncherProfiles(string path, string json)
    {
        string temporary = path + ".blockstart.tmp";
        File.WriteAllText(temporary, json, new UTF8Encoding(false));
        if (File.Exists(path)) File.Replace(temporary, path, null);
        else File.Move(temporary, path);
    }

    private string GetLauncherProfilesPath()
    {
        string standard = Path.Combine(minecraftFolder, "launcher_profiles.json");
        string store = Path.Combine(minecraftFolder, "launcher_profiles_microsoft_store.json");
        if (File.Exists(standard)) return standard;
        if (File.Exists(store)) return store;
        return null;
    }

    private void ConfigureSelectedInstance()
    {
        GameInstance item = Selected;
        if (item == null)
        {
            MessageBox.Show("Wähle zuerst eine Instanz aus.", "Keine Instanz ausgewählt", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using (InstanceSettingsForm dialog = new InstanceSettingsForm(item.MemoryGb < 2 || item.MemoryGb > 16 ? 4 : item.MemoryGb))
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            int oldMemory = item.MemoryGb;
            try
            {
                item.MemoryGb = dialog.MemoryGb;
                SaveInstances();
                UpdateDetails();
                status.Text = "Für „" + item.Name + "“ sind jetzt " + item.MemoryGb + " GB RAM eingestellt.";
                AppLog.Info("RAM-Einstellung einer Instanz wurde geändert: " + item.MemoryGb + " GB.");
            }
            catch (Exception ex)
            {
                item.MemoryGb = oldMemory;
                AppLog.Error("RAM-Einstellung konnte nicht gespeichert werden", ex);
                MessageBox.Show("Die Einstellung konnte nicht gespeichert werden.\n\n" + ex.Message, "BlockBase", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    private void CheckForUpdates()
    {
        string repository = ReadUpdateRepository();
        if (String.IsNullOrWhiteSpace(repository))
        {
            using (UpdateSourceForm sourceDialog = new UpdateSourceForm(""))
            {
                if (sourceDialog.ShowDialog(this) != DialogResult.OK) return;
                repository = sourceDialog.Repository;
                try { SaveUpdateRepository(repository); }
                catch (Exception ex)
                {
                    AppLog.Error("Update-Repository konnte nicht gespeichert werden", ex);
                    MessageBox.Show("Die Update-Adresse konnte nicht gespeichert werden.\n\n" + ex.Message, "BlockBase", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
            }
        }

        string downloadedInstaller = null;
        try
        {
            AppLog.Info("BlockBase-Updateprüfung gestartet.");
            BusyIndicator.Show("Suche nach BlockBase-Updates …");
            Cursor = Cursors.WaitCursor;
            status.Text = "Suche im GitHub-Repository „" + repository + "“ nach einem Update …";
            Application.DoEvents();
            GitHubReleaseInfo release = GetLatestGitHubRelease(repository);
            Version current = GetNormalizedVersion(typeof(LauncherForm).Assembly.GetName().Version);
            if (release.Version.CompareTo(current) <= 0)
            {
                status.Text = "BlockBase ist aktuell · Version " + CurrentVersion;
                AppLog.Info("BlockBase ist auf dem aktuellen Stand.");
                MessageBox.Show("Du verwendest bereits die neueste veröffentlichte Version von BlockBase (" + CurrentVersion + ").", "Kein Update verfügbar", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            string notes = String.IsNullOrWhiteSpace(release.Notes) ? "Für dieses Update gibt es keine zusätzlichen Hinweise." : release.Notes.Trim();
            if (notes.Length > 1200) notes = notes.Substring(0, 1200) + " …";
            DialogResult answer = MessageBox.Show("BlockBase " + release.Version + " ist verfügbar (installiert: " + CurrentVersion + ").\n\n" + notes + "\n\nUpdate herunterladen und installieren? BlockBase wird danach neu gestartet.", "BlockBase-Update verfügbar", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
            if (answer != DialogResult.Yes) return;

            string installFolder, installToken;
            if (!TryGetRegisteredInstall(out installFolder, out installToken))
                throw new InvalidOperationException("Die installierte BlockBase-Version konnte nicht bestätigt werden. Installiere BlockBase bitte mit BlockBase-Setup, bevor du die Update-Funktion verwendest.");

            string tempFolder = Path.Combine(Path.GetTempPath(), "BlockBaseUpdate");
            Directory.CreateDirectory(tempFolder);
            downloadedInstaller = Path.Combine(tempFolder, "BlockBase-Setup-" + Guid.NewGuid().ToString("N") + ".exe");
            Uri downloadUri = new Uri(release.DownloadUrl);
            BusyIndicator.Show("Lade BlockBase " + release.Version + " herunter …");
            BusyIndicator.Update("Lade BlockBase-Update herunter …");
            DownloadFileWithProgressHelper.Download(downloadUri, downloadedInstaller, "BlockBase-Update", 128L * 1024 * 1024, 300000);
            long downloadedLength = new FileInfo(downloadedInstaller).Length;
            if (downloadedLength != release.AssetSize) throw new InvalidDataException("Das Update wurde unvollständig heruntergeladen.");
            VerifyUpdateDigest(downloadedInstaller, release.Digest);
            Version packageVersion = GetNormalizedVersion(System.Reflection.AssemblyName.GetAssemblyName(downloadedInstaller).Version);
            if (packageVersion.CompareTo(release.Version) != 0) throw new InvalidDataException("Die Version der Installationsdatei stimmt nicht mit dem GitHub-Release überein.");

            ProcessStartInfo start = new ProcessStartInfo();
            start.FileName = downloadedInstaller;
            start.Arguments = "--update \"" + installFolder + "\" " + installToken;
            start.WorkingDirectory = tempFolder;
            start.UseShellExecute = false;
            start.CreateNoWindow = true;
            start.WindowStyle = ProcessWindowStyle.Hidden;
            Process.Start(start);
            downloadedInstaller = null;
            AppLog.Info("Geprüftes BlockBase-Update wird installiert: " + release.Version + ".");
            status.Text = "Update wird installiert. BlockBase startet gleich neu …";
            Application.Exit();
        }
        catch (Exception ex)
        {
            AppLog.Error("BlockBase-Update fehlgeschlagen", ex);
            status.Text = "Update konnte nicht installiert werden.";
            MessageBox.Show("Das Update konnte nicht installiert werden. Deine BlockBase-Instanzen bleiben erhalten.\n\n" + ex.Message, "BlockBase-Update", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            if (downloadedInstaller != null) try { if (File.Exists(downloadedInstaller)) File.Delete(downloadedInstaller); } catch { }
            BusyIndicator.Hide();
            Cursor = Cursors.Default;
        }
    }

    private void ReportBug()
    {
        GameInstance item = Selected;
        using (BugReportForm dialog = new BugReportForm())
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            StringBuilder body = new StringBuilder();
            body.AppendLine("BlockBase-Fehlerbericht");
            body.AppendLine("Version: " + CurrentVersion);
            body.AppendLine("Windows: " + Environment.OSVersion.VersionString);
            if (item != null)
            {
                body.AppendLine("Instanz: " + item.Name);
                body.AppendLine("Minecraft: " + item.Version);
            }
            body.AppendLine();
            body.AppendLine("Beschreibung:");
            body.AppendLine(dialog.Description.Trim());
            if (dialog.IncludeLog)
            {
                body.AppendLine();
                body.AppendLine("Letzter Launcher-Logauszug:");
                body.AppendLine(AppLog.GetRecentExcerpt(1200));
            }

            string subject = "BlockBase-Fehlerbericht · " + CurrentVersion;
            string mailto = "mailto:" + BugReportEmail + "?subject=" + Uri.EscapeDataString(subject) + "&body=" + Uri.EscapeDataString(body.ToString());
            try
            {
                Process.Start(new ProcessStartInfo { FileName = mailto, UseShellExecute = true });
                status.Text = "E-Mail-Entwurf geöffnet. Prüfe ihn und sende ihn mit deinem Mailprogramm ab.";
                AppLog.Info("Ein Fehlerbericht wurde als E-Mail-Entwurf vorbereitet.");
            }
            catch (Exception ex)
            {
                AppLog.Error("E-Mail-Entwurf konnte nicht geöffnet werden", ex);
                try { Clipboard.SetText(body.ToString()); } catch { }
                MessageBox.Show("Das E-Mail-Programm konnte nicht geöffnet werden. Der Bericht wurde in die Zwischenablage kopiert.\n\nEmpfänger: " + BugReportEmail, "Fehlerbericht kopiert", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
    }

    private string ReadUpdateRepository()
    {
        string path = Path.Combine(root, "update-source.txt");
        if (!File.Exists(path)) return DefaultUpdateRepository;
        try
        {
            if (new FileInfo(path).Length > 512) return null;
            return NormalizeGitHubRepository(File.ReadAllText(path, Encoding.UTF8));
        }
        catch { return DefaultUpdateRepository; }
    }

    private void SaveUpdateRepository(string repository)
    {
        repository = NormalizeGitHubRepository(repository);
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, "update-source.txt");
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, repository, new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }
        finally { try { if (File.Exists(temporary)) File.Delete(temporary); } catch { } }
    }

    internal static string NormalizeGitHubRepository(string value)
    {
        if (String.IsNullOrWhiteSpace(value)) throw new InvalidDataException("Gib ein GitHub-Repository ein, zum Beispiel mein-name/BlockBase.");
        string candidate = value.Trim();
        if (candidate.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            Uri uri;
            if (!Uri.TryCreate(candidate, UriKind.Absolute, out uri) || !uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) || uri.Scheme != Uri.UriSchemeHttps || !String.IsNullOrEmpty(uri.Query) || !String.IsNullOrEmpty(uri.Fragment))
                throw new InvalidDataException("Die Adresse muss zu github.com führen.");
            candidate = uri.AbsolutePath.Trim('/');
        }
        candidate = candidate.Trim('/');
        if (!Regex.IsMatch(candidate, "^[A-Za-z0-9_.-]{1,100}/[A-Za-z0-9_.-]{1,100}$"))
            throw new InvalidDataException("Gib den GitHub-Pfad als Besitzer/Repository ein.");
        return candidate;
    }

    private static GitHubReleaseInfo GetLatestGitHubRelease(string repository)
    {
        repository = NormalizeGitHubRepository(repository);
        string apiUrl = "https://api.github.com/repos/" + repository + "/releases/latest";
        Dictionary<string, object> release;
        ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
        using (TimeoutWebClient client = new TimeoutWebClient())
        {
            client.Timeout = 20000;
            client.Headers[HttpRequestHeader.UserAgent] = "BlockBase/" + CurrentVersion + " (Minecraft Java launcher updater)";
            client.Headers[HttpRequestHeader.Accept] = "application/vnd.github+json";
            try { release = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(client.DownloadString(apiUrl)); }
            catch (WebException ex)
            {
                HttpWebResponse response = ex.Response as HttpWebResponse;
                if (response != null && response.StatusCode == HttpStatusCode.NotFound)
                    throw new InvalidOperationException("Im Repository „" + repository + "“ ist noch kein öffentliches, stabiles Release verfügbar. Sobald dort „BlockBase-Setup.exe“ veröffentlicht ist, kann der Launcher das Update installieren.", ex);
                throw;
            }
        }
        if (release == null || String.Equals(GetValue(release, "draft"), "True", StringComparison.OrdinalIgnoreCase) || String.Equals(GetValue(release, "prerelease"), "True", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Im Repository gibt es noch kein veröffentlichtes stabiles Update.");
        string tag = GetValue(release, "tag_name", "").Trim();
        if (tag.StartsWith("v", StringComparison.OrdinalIgnoreCase)) tag = tag.Substring(1);
        Version releaseVersion;
        if (!Version.TryParse(tag, out releaseVersion) || releaseVersion.Major < 0 || releaseVersion.Minor < 0 || releaseVersion.Build < 0 || releaseVersion.Revision > 0)
            throw new InvalidDataException("Das Release verwendet keine gültige Versionsnummer wie 1.2.0.");

        ArrayList assets = ToArrayList(release.ContainsKey("assets") ? release["assets"] : null);
        if (assets == null) throw new InvalidDataException("Das Release enthält keine Download-Dateien.");
        Dictionary<string, object> setup = assets.Cast<object>().Select(a => a as Dictionary<string, object>).FirstOrDefault(a => a != null && String.Equals(GetValue(a, "name"), "BlockBase-Setup.exe", StringComparison.OrdinalIgnoreCase));
        if (setup == null) throw new InvalidDataException("Das Release enthält keine Datei namens BlockBase-Setup.exe.");
        long assetSize;
        if (!Int64.TryParse(GetValue(setup, "size"), NumberStyles.Integer, CultureInfo.InvariantCulture, out assetSize) || assetSize < 1 || assetSize > 128L * 1024 * 1024)
            throw new InvalidDataException("Die Update-Datei ist zu groß oder hat eine ungültige Größe.");
        string digest = GetValue(setup, "digest", "");
        if (!Regex.IsMatch(digest, "(?i)^sha256:[0-9a-f]{64}$"))
            throw new InvalidDataException("GitHub liefert für diese Update-Datei keine gültige SHA-256-Prüfsumme.");
        string downloadUrl = GetValue(setup, "browser_download_url", "");
        Uri downloadUri;
        if (!Uri.TryCreate(downloadUrl, UriKind.Absolute, out downloadUri) || downloadUri.Scheme != Uri.UriSchemeHttps || !downloadUri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) || downloadUri.Port != 443 || !String.IsNullOrEmpty(downloadUri.UserInfo) || !Uri.UnescapeDataString(downloadUri.AbsolutePath).StartsWith("/" + repository + "/releases/download/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("GitHub hat eine ungültige Update-Adresse geliefert.");
        string notes = GetValue(release, "body", "");
        return new GitHubReleaseInfo { Version = releaseVersion, DownloadUrl = downloadUrl, AssetSize = assetSize, Digest = digest.Substring("sha256:".Length), Notes = notes };
    }

    private static Version GetNormalizedVersion(Version version)
    {
        return new Version(version.Major, version.Minor, version.Build < 0 ? 0 : version.Build);
    }

    private static void VerifyUpdateDigest(string path, string expected)
    {
        if (!Regex.IsMatch(expected ?? "", "(?i)^[0-9a-f]{64}$")) throw new InvalidDataException("Die Update-Prüfsumme ist ungültig.");
        byte[] actual;
        using (SHA256 hash = SHA256.Create())
        using (FileStream input = File.OpenRead(path)) actual = hash.ComputeHash(input);
        string hex = BitConverter.ToString(actual).Replace("-", "").ToLowerInvariant();
        if (!String.Equals(hex, expected, StringComparison.OrdinalIgnoreCase))
        {
            try { File.Delete(path); } catch { }
            throw new InvalidDataException("Die Update-Datei hat die GitHub-SHA-256-Prüfung nicht bestanden.");
        }
    }

    private bool TryGetRegisteredInstall(out string folder, out string token)
    {
        folder = null; token = null;
        try
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(UpdateRegistryKey))
            {
                if (key == null || key.GetValue("InstallLocation") == null) return false;
                string registeredFolder = Path.GetFullPath(key.GetValue("InstallLocation").ToString());
                if (!String.Equals(registeredFolder.TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(Application.StartupPath).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)) return false;
                if (!Directory.Exists(registeredFolder) || (File.GetAttributes(registeredFolder) & FileAttributes.ReparsePoint) != 0) return false;
                token = key.GetValue("InstallToken") as string;
                Guid parsedToken;
                if (String.IsNullOrWhiteSpace(token) || !Guid.TryParseExact(token, "N", out parsedToken)) return false;
                string marker = Path.Combine(registeredFolder, ".blockbase-install");
                if (!File.Exists(marker) || !String.Equals(File.ReadAllText(marker).Trim(), token, StringComparison.Ordinal)) return false;
                folder = registeredFolder;
                return true;
            }
        }
        catch { folder = null; token = null; return false; }
    }

    private static ArrayList ToArrayList(object value)
    {
        ArrayList existing = value as ArrayList;
        if (existing != null) return existing;
        IList list = value as IList;
        if (list == null) return null;
        ArrayList result = new ArrayList(list.Count);
        foreach (object item in list) result.Add(item);
        return result;
    }

    private void ManageSelectedMods()
    {
        GameInstance item = Selected;
        if (item == null)
        {
            MessageBox.Show("Wähle zuerst eine Instanz aus.", "Keine Instanz ausgewählt", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        try
        {
            EnsureManagedInstanceFolder(item.Folder);
            string gameVersion = GetInstanceMinecraftVersion(item);
            string loader = GetInstanceLoader(item);
            using (ModrinthModManagerForm dialog = new ModrinthModManagerForm(item, gameVersion, loader))
                dialog.ShowDialog(this);
            UpdateDetails();
        }
        catch (Exception ex)
        {
            AppLog.Error("Mod-Verwaltung konnte nicht geöffnet werden", ex);
            MessageBox.Show("Die Mods konnten nicht verwaltet werden.\n\n" + ex.Message, "BlockBase", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void BackupSelectedInstance()
    {
        GameInstance item = Selected;
        if (item == null)
        {
            MessageBox.Show("Wähle zuerst eine Instanz aus.", "Keine Instanz ausgewählt", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        EnsureManagedInstanceFolder(item.Folder);
        string backupFolder = Path.Combine(root, "backups");
        Directory.CreateDirectory(backupFolder);
        using (SaveFileDialog dialog = new SaveFileDialog())
        {
            dialog.Title = "BlockBase-Instanz sichern";
            dialog.Filter = "BlockBase-Sicherung (*.zip)|*.zip";
            dialog.FileName = SafeFolderName(item.Name) + "-backup.zip";
            dialog.InitialDirectory = backupFolder;
            dialog.DefaultExt = "zip";
            dialog.AddExtension = true;
            dialog.OverwritePrompt = true;
            if (dialog.ShowDialog(this) != DialogResult.OK) return;

            string temporary = Path.GetFullPath(dialog.FileName) + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                string destination = Path.GetFullPath(dialog.FileName);
                if (IsPathInside(destination, item.Folder)) throw new InvalidOperationException("Speichere die Sicherung außerhalb des Instanzordners.");
                BusyIndicator.Show("Erstelle Sicherung …");
                Cursor = Cursors.WaitCursor;
                int fileCount = CreateInstanceBackupFile(item, temporary);
                if (File.Exists(dialog.FileName)) File.Delete(dialog.FileName);
                File.Move(temporary, dialog.FileName);
                temporary = null;
                status.Text = "Sicherung erstellt: " + Path.GetFileName(dialog.FileName);
                AppLog.Info("Eine Instanzsicherung wurde erstellt. Dateien: " + fileCount + ".");
                MessageBox.Show("Die Sicherung wurde erstellt.", "BlockBase", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                AppLog.Error("Instanzsicherung fehlgeschlagen", ex);
                MessageBox.Show("Die Sicherung konnte nicht erstellt werden.\n\n" + ex.Message, "BlockBase", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                if (temporary != null) try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
                BusyIndicator.Hide();
                Cursor = Cursors.Default;
            }
        }
    }

    private List<string> EnumerateInstanceFiles(GameInstance item)
    {
        List<string> files = new List<string>();
        Stack<string> folders = new Stack<string>();
        folders.Push(item.Folder);
        long totalBytes = 0;
        while (folders.Count > 0)
        {
            string folder = folders.Pop();
            foreach (string file in Directory.GetFiles(folder))
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) throw new UnauthorizedAccessException("Sicherungen enthalten keine Verknüpfungsdateien.");
                long size = new FileInfo(file).Length;
                if (files.Count >= MaxPackEntries || size > MaxPackEntryBytes || size > MaxPackExpandedBytes - totalBytes)
                    throw new InvalidDataException("Die Instanz ist zu groß oder enthält zu viele Dateien für eine Sicherung.");
                files.Add(file);
                totalBytes += size;
            }
            foreach (string child in Directory.GetDirectories(folder))
            {
                if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0) throw new UnauthorizedAccessException("Sicherungen enthalten keine Verknüpfungsordner.");
                folders.Push(child);
            }
        }
        files.Sort(StringComparer.OrdinalIgnoreCase);
        return files;
    }

    private int CreateInstanceBackupFile(GameInstance item, string destination)
    {
        EnsureManagedInstanceFolder(item.Folder);
        EnsureNoReparsePointsUnder(item.Folder);
        List<string> files = EnumerateInstanceFiles(item);
        long totalBytes = files.Sum(f => new FileInfo(f).Length);
        using (ZipArchive archive = ZipFile.Open(destination, ZipArchiveMode.Create))
        {
            Dictionary<string, object> backupInfo = new Dictionary<string, object>();
            backupInfo["format"] = "blockbase-instance-backup";
            backupInfo["name"] = item.Name;
            backupInfo["version"] = item.Version;
            backupInfo["memoryGb"] = item.MemoryGb;
            backupInfo["created"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            ZipArchiveEntry infoEntry = archive.CreateEntry(BackupManifestEntry, CompressionLevel.Optimal);
            using (Stream stream = infoEntry.Open())
            using (StreamWriter writer = new StreamWriter(stream, new UTF8Encoding(false)))
                writer.Write(new JavaScriptSerializer().Serialize(backupInfo));

            long copiedBytes = 0;
            HashSet<string> archivePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < files.Count; i++)
            {
                string relative = files[i].Substring(Path.GetFullPath(item.Folder).TrimEnd(Path.DirectorySeparatorChar).Length + 1).Replace('\\', '/');
                if (String.Equals(relative, BackupManifestEntry, StringComparison.OrdinalIgnoreCase) || !archivePaths.Add(relative))
                    throw new InvalidDataException("Die Instanz enthält einen reservierten oder doppelten Dateipfad.");
                BusyIndicator.Update("Sichere Datei " + (i + 1) + " von " + files.Count + " …");
                ZipArchiveEntry entry = archive.CreateEntry(relative, CompressionLevel.Optimal);
                using (FileStream input = File.OpenRead(files[i]))
                using (Stream output = entry.Open())
                {
                    byte[] buffer = new byte[64 * 1024];
                    int count;
                    while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (count > MaxPackExpandedBytes - copiedBytes) throw new InvalidDataException("Die Instanz überschreitet die erlaubte Sicherungsgröße.");
                        output.Write(buffer, 0, count);
                        copiedBytes += count;
                        if (totalBytes > 0) BusyIndicator.SetProgress((int)Math.Min(100, copiedBytes * 100L / totalBytes), "Sichere Dateien · " + Math.Min(100, copiedBytes * 100L / totalBytes) + "%");
                    }
                }
            }
        }
        return files.Count;
    }

    private void RestoreInstanceBackup()
    {
        if (GetLauncherProfilesPath() == null)
        {
            MessageBox.Show("Starte den offiziellen Minecraft Launcher einmal und melde dich an, bevor du eine Sicherung wiederherstellst.", "Minecraft Launcher erforderlich", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using (OpenFileDialog dialog = new OpenFileDialog())
        {
            dialog.Title = "BlockBase-Sicherung auswählen";
            dialog.Filter = "BlockBase-Sicherungen (*.zip)|*.zip|Alle Dateien (*.*)|*.*";
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            Dictionary<string, object> backupInfo;
            try
            {
                BusyIndicator.Show("Prüfe Sicherung …");
                backupInfo = ReadBackupInfo(dialog.FileName);
            }
            catch (Exception ex)
            {
                AppLog.Error("Sicherung konnte nicht gelesen werden", ex);
                MessageBox.Show("Die Datei ist keine gültige BlockBase-Sicherung.\n\n" + ex.Message, "BlockBase", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            finally { BusyIndicator.Hide(); }

            string originalName = GetValue(backupInfo, "name", "Wiederhergestellte Instanz");
            string gameVersion = GetValue(backupInfo, "version");
            int memoryGb = ParseInt(GetValue(backupInfo, "memoryGb", "4"));
            if (memoryGb < 2 || memoryGb > 16) memoryGb = 4;
            using (RestoreInstanceForm nameForm = new RestoreInstanceForm(originalName))
            {
                if (nameForm.ShowDialog(this) != DialogResult.OK) return;
                GameInstance item = new GameInstance
                {
                    Name = nameForm.InstanceName.Trim(),
                    Folder = GetUniqueInstanceFolder(nameForm.InstanceName.Trim()),
                    Version = gameVersion,
                    ProfileId = Guid.NewGuid().ToString("N"),
                    MemoryGb = memoryGb
                };
                if (String.IsNullOrWhiteSpace(item.Name) || item.Name.Length > 128 || !IsSafeVersionSegment(item.Version))
                {
                    MessageBox.Show("Die Sicherung enthält ungültige Instanzdaten.", "BlockBase", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
                bool instanceAdded = false;
                try
                {
                    BusyIndicator.Show("Stelle Instanzdateien wieder her …");
                    Cursor = Cursors.WaitCursor;
                    using (ZipArchive archive = ZipFile.OpenRead(dialog.FileName))
                    {
                        ValidatePackArchive(archive);
                        Directory.CreateDirectory(item.Folder);
                        HashSet<string> writtenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        long restoredBytes = 0;
                        int restoredCount = 0;
                        foreach (ZipArchiveEntry entry in archive.Entries)
                        {
                            if (String.Equals(entry.FullName, BackupManifestEntry, StringComparison.OrdinalIgnoreCase) || entry.FullName.EndsWith("/", StringComparison.Ordinal)) continue;
                            string destination = SafeDestination(item.Folder, entry.FullName);
                            if (!writtenPaths.Add(Path.GetFullPath(destination))) throw new InvalidDataException("Die Sicherung enthält doppelte Dateipfade.");
                            Directory.CreateDirectory(Path.GetDirectoryName(destination));
                            restoredCount++;
                            BusyIndicator.Update("Stelle Datei " + restoredCount + " wieder her …");
                            using (Stream input = entry.Open())
                            using (FileStream output = File.Create(destination))
                            {
                                byte[] buffer = new byte[64 * 1024];
                                long entryBytes = 0;
                                int count;
                                while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
                                {
                                    if (entryBytes > MaxPackEntryBytes - count || restoredBytes > MaxPackExpandedBytes - count)
                                        throw new InvalidDataException("Die Sicherung überschreitet die erlaubte Wiederherstellungsgröße.");
                                    output.Write(buffer, 0, count);
                                    entryBytes += count;
                                    restoredBytes += count;
                                }
                            }
                        }
                    }
                    instances.Add(item);
                    instanceAdded = true;
                    SaveInstances();
                    instanceList.Items.Add(item);
                    instanceList.SelectedItem = item;
                    UpdateDetails();
                    status.Text = "Instanz aus Sicherung wiederhergestellt.";
                    AppLog.Info("Eine Instanz wurde aus einer Sicherung wiederhergestellt.");
                    MessageBox.Show("Die Instanz wurde wiederhergestellt. Mods und Welten sind in ihrer eigenen Instanz gespeichert.", "BlockBase", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (Exception ex)
                {
                    AppLog.Error("Wiederherstellung einer Instanz fehlgeschlagen", ex);
                    if (instanceAdded)
                    {
                        instances.Remove(item);
                        instanceList.Items.Remove(item);
                        try { SaveInstances(); } catch (Exception saveError) { AppLog.Warning("Instanzliste konnte nach fehlgeschlagener Wiederherstellung nicht bereinigt werden: " + saveError.GetType().Name); }
                    }
                    if (Directory.Exists(item.Folder))
                    {
                        try { EnsureManagedInstanceFolder(item.Folder); EnsureNoReparsePointsUnder(item.Folder); Directory.Delete(item.Folder, true); }
                        catch (Exception cleanupError) { AppLog.Warning("Teilweise wiederhergestellte Instanz konnte nicht entfernt werden: " + cleanupError.GetType().Name); }
                    }
                    MessageBox.Show("Die Sicherung konnte nicht vollständig wiederhergestellt werden.\n\n" + ex.Message, "BlockBase", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                finally { BusyIndicator.Hide(); Cursor = Cursors.Default; }
            }
        }
    }

    private static Dictionary<string, object> ReadBackupInfo(string path)
    {
        if (new FileInfo(path).Length > MaxPackArchiveBytes) throw new InvalidDataException("Die Sicherungsdatei ist zu groß.");
        ValidateZipContainer(path);
        using (ZipArchive archive = ZipFile.OpenRead(path))
        {
            ValidatePackArchive(archive);
            ZipArchiveEntry entry = archive.GetEntry(BackupManifestEntry);
            if (entry == null) throw new InvalidDataException("Die Sicherung enthält keine BlockBase-Instanzdaten.");
            Dictionary<string, object> info = ReadJsonEntry(entry);
            if (!String.Equals(GetValue(info, "format"), "blockbase-instance-backup", StringComparison.Ordinal))
                throw new InvalidDataException("Das Sicherungsformat wird nicht unterstützt.");
            if (!IsSafeVersionSegment(GetValue(info, "version"))) throw new InvalidDataException("Die Sicherung enthält eine ungültige Spielversion.");
            return info;
        }
    }

    private void AddMods()
    {
        GameInstance item = Selected;
        if (item == null) return;
        EnsureManagedInstanceFolder(item.Folder);
        using (OpenFileDialog dialog = new OpenFileDialog())
        {
            dialog.Title = "Java-Mods für " + item.Name + " auswählen";
            dialog.Filter = "Minecraft Java-Mods (*.jar)|*.jar|Alle Dateien (*.*)|*.*";
            dialog.Multiselect = true;
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                AppLog.Info("Lokale Mod-Dateien werden hinzugefügt. Anzahl: " + dialog.FileNames.Length + ".");
                BusyIndicator.Show("Füge Mod-Dateien zu „" + item.Name + "“ hinzu …");
                Cursor = Cursors.WaitCursor;
                string mods = Path.Combine(item.Folder, "mods");
                Directory.CreateDirectory(mods);
                for (int i = 0; i < dialog.FileNames.Length; i++)
                {
                    BusyIndicator.Update("Kopiere Mod-Datei " + (i + 1) + " von " + dialog.FileNames.Length + " …");
                    File.Copy(dialog.FileNames[i], Path.Combine(mods, Path.GetFileName(dialog.FileNames[i])), true);
                }
                UpdateDetails();
                status.Text = dialog.FileNames.Length + " Mod-Datei(en) hinzugefügt. Achte auf die passende Loader- und Spielversion.";
                AppLog.Info("Lokale Mod-Dateien wurden hinzugefügt.");
            }
            catch (Exception ex) { AppLog.Error("Lokale Mod-Dateien konnten nicht kopiert werden", ex); MessageBox.Show("Die Mod-Datei konnte nicht kopiert werden.\n\n" + ex.Message, "BlockBase", MessageBoxButtons.OK, MessageBoxIcon.Error); }
            finally { BusyIndicator.Hide(); Cursor = Cursors.Default; }
        }
    }

    private void SearchModrinthMods()
    {
        GameInstance item = Selected;
        if (item == null) return;
        EnsureManagedInstanceFolder(item.Folder);
        string loader = GetInstanceLoader(item);
        if (loader == "minecraft")
        {
            MessageBox.Show("Für Modrinth-Mods brauchst du eine Instanz mit Fabric, Forge, NeoForge oder Quilt. Erstelle zuerst eine Mod-Instanz.", "Mod-Loader erforderlich", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        string gameVersion = GetInstanceMinecraftVersion(item);
        using (ModrinthModBrowserForm browser = new ModrinthModBrowserForm(item, gameVersion, loader))
        {
            if (browser.ShowDialog(this) == DialogResult.OK)
            {
                UpdateDetails();
                status.Text = "Mod wurde zu „" + item.Name + "“ hinzugefügt.";
            }
        }
    }

    internal string GetInstanceMinecraftVersion(GameInstance item)
    {
        string profilePath = Path.Combine(minecraftFolder, "versions", item.Version, item.Version + ".json");
        try
        {
            if (File.Exists(profilePath))
            {
                Dictionary<string, object> profile = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(profilePath));
                string inherited = GetValue(profile, "inheritsFrom");
                if (!String.IsNullOrWhiteSpace(inherited)) return inherited;
            }
        }
        catch { }
        string id = item.Version ?? "";
        int forge = id.IndexOf("-forge-", StringComparison.OrdinalIgnoreCase);
        if (forge > 0) return id.Substring(0, forge);
        if (id.StartsWith("fabric-loader-", StringComparison.OrdinalIgnoreCase) || id.StartsWith("quilt-loader-", StringComparison.OrdinalIgnoreCase))
            return id.Substring(id.LastIndexOf('-') + 1);
        if (id.StartsWith("neoforge-", StringComparison.OrdinalIgnoreCase))
            return id.Substring(id.LastIndexOf('-') + 1);
        return id;
    }

    internal string GetInstanceLoader(GameInstance item)
    {
        string id = (item.Version ?? "").ToLowerInvariant();
        if (id.StartsWith("fabric-loader-")) return "fabric";
        if (id.StartsWith("quilt-loader-")) return "quilt";
        if (id.StartsWith("neoforge-")) return "neoforge";
        if (id.Contains("-forge-") || id.StartsWith("forge-")) return "forge";
        string profilePath = Path.Combine(minecraftFolder, "versions", item.Version, item.Version + ".json");
        try
        {
            if (File.Exists(profilePath))
            {
                Dictionary<string, object> profile = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(profilePath));
                ArrayList libraries = profile.ContainsKey("libraries") ? profile["libraries"] as ArrayList : null;
                if (libraries != null)
                    foreach (object value in libraries)
                    {
                        Dictionary<string, object> library = value as Dictionary<string, object>;
                        string name = GetValue(library, "name", "").ToLowerInvariant();
                        if (name.Contains("fabric-loader")) return "fabric";
                        if (name.Contains("quilt-loader")) return "quilt";
                        if (name.Contains("neoforge")) return "neoforge";
                        if (name.Contains("net.minecraftforge:forge")) return "forge";
                    }
            }
        }
        catch { }
        return "minecraft";
    }

    private void LaunchSelected()
    {
        GameInstance item = Selected;
        if (item == null)
        {
            MessageBox.Show("Wähle zuerst eine Instanz aus oder erstelle links eine neue.", "Keine Instanz ausgewählt", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        bool temporaryProfileAdded = false;
        bool launcherOpened = false;
        try
        {
            EnsureManagedInstanceFolder(item.Folder);
            if (!IsSafeVersionSegment(item.Version)) throw new InvalidDataException("Die Instanz enthält eine ungültige Minecraft-Version.");
            string launcher = FindJavaLauncher();
            if (launcher == null)
            {
                MessageBox.Show("Der Minecraft Launcher wurde weder als Programm noch als Store-App gefunden. Prüfe, ob „Minecraft Launcher“ installiert ist.", "Java Launcher nicht gefunden", MessageBoxButtons.OK, MessageBoxIcon.Information);
                Process.Start(new ProcessStartInfo { FileName = "https://www.minecraft.net/download", UseShellExecute = true });
                return;
            }
            BusyIndicator.Show("Bereite „" + item.Name + "“ zum Starten vor …");
            Cursor = Cursors.WaitCursor;
            AddInstallationProfile(item);
            temporaryProfileAdded = true;
            BusyIndicator.Update("Prüfe und verschiebe Welten in die Instanz …");
            List<string> migrationFailures;
            int movedWorlds = MoveDefaultWorldsToInstance(item, out migrationFailures);
            BusyIndicator.Update("Öffne den Minecraft Launcher …");
            if (launcher.StartsWith("AUMID:", StringComparison.Ordinal))
                Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = "shell:AppsFolder\\" + launcher.Substring(6), UseShellExecute = true });
            else
                Process.Start(new ProcessStartInfo { FileName = launcher, UseShellExecute = true });
            launcherOpened = true;
            ScheduleProfileCleanup(item);
            temporaryProfileAdded = false;
            status.Text = (movedWorlds > 0 ? movedWorlds + " Welt(en) nach BlockBase verschoben. " : "") + "Wähle im Minecraft Launcher „BlockBase - " + item.Name + "“. Das Profil wird nach dem Schließen wieder entfernt.";
            AppLog.Info("Minecraft Launcher wurde für eine BlockBase-Instanz geöffnet. Verschobene Welten: " + movedWorlds + ".");
            if (migrationFailures.Count > 0)
            {
                AppLog.Warning("Einige Welten konnten nicht verschoben werden. Anzahl: " + migrationFailures.Count + ".");
                MessageBox.Show("Einige Welten konnten nicht verschoben werden. Sie sind weiterhin im normalen Minecraft-Speicher:\n\n" + String.Join("\n", migrationFailures.Take(8).ToArray()), "Welten teilweise verschoben", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        catch (Exception ex)
        {
            if (temporaryProfileAdded && !launcherOpened)
                try { RemoveInstallationProfile(item); } catch (Exception profileError) { AppLog.Warning("Temporäres Minecraft-Profil konnte nach einem Startfehler nicht entfernt werden: " + profileError.GetType().Name); }
            AppLog.Error("Minecraft Java Launcher konnte nicht geöffnet werden", ex);
            MessageBox.Show("Der Java Launcher konnte nicht geöffnet werden.\n\n" + ex.Message, "BlockBase", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally { BusyIndicator.Hide(); Cursor = Cursors.Default; }
    }

    private void ScheduleProfileCleanup(GameInstance item)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = Application.ExecutablePath,
                Arguments = "--cleanup-profile " + item.ProfileId + " \"" + item.Folder + "\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = Path.GetDirectoryName(Application.ExecutablePath)
            });
            AppLog.Info("Bereinigung des temporären Minecraft-Profils wurde vorgemerkt.");
        }
        catch (Exception ex) { AppLog.Warning("Bereinigung des temporären Minecraft-Profils konnte nicht vorgemerkt werden: " + ex.GetType().Name); }
    }

    private int MoveDefaultWorldsToInstance(GameInstance item, out List<string> failures)
    {
        failures = new List<string>();
        string sourceSaves = Path.Combine(minecraftFolder, "saves");
        if (!Directory.Exists(sourceSaves)) return 0;
        string[] sourceWorlds;
        try { sourceWorlds = Directory.GetDirectories(sourceSaves); }
        catch (Exception ex) { failures.Add("Minecraft-Speicher: " + ex.Message); return 0; }
        string targetSaves = Path.Combine(item.Folder, "saves");
        Directory.CreateDirectory(targetSaves);
        int moved = 0;
        foreach (string sourceWorld in sourceWorlds)
        {
            BusyIndicator.Update("Prüfe Welten: " + (moved + 1) + " …");
            if (!File.Exists(Path.Combine(sourceWorld, "level.dat")) && !File.Exists(Path.Combine(sourceWorld, "level.dat_old"))) continue;
            string worldName = Path.GetFileName(sourceWorld);
            string targetWorld = Path.Combine(targetSaves, worldName);
            int copyNumber = 2;
            while (Directory.Exists(targetWorld) || File.Exists(targetWorld))
            {
                targetWorld = Path.Combine(targetSaves, worldName + " (" + copyNumber + ")");
                copyNumber++;
            }
            try
            {
                Directory.Move(sourceWorld, targetWorld);
                moved++;
            }
            catch (Exception ex) { failures.Add(worldName + ": " + ex.Message); }
        }
        return moved;
    }

    private string FindJavaLauncher()
    {
        string[] direct = {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Minecraft Launcher", "MinecraftLauncher.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Minecraft Launcher", "MinecraftLauncher.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Minecraft Launcher", "MinecraftLauncher.exe")
        };
        foreach (string p in direct) if (File.Exists(p)) return p;
        string[] roots = {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft", "Windows", "Start Menu", "Programs"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Windows", "Start Menu", "Programs")
        };
        foreach (string folder in roots)
        {
            try
            {
                if (!Directory.Exists(folder)) continue;
                string shortcut = Directory.GetFiles(folder, "*Minecraft*Launcher*.lnk", SearchOption.AllDirectories).FirstOrDefault();
                if (shortcut != null) return shortcut;
            }
            catch { }
        }
        string storeApp = FindStoreLauncherAppId();
        if (!String.IsNullOrWhiteSpace(storeApp)) return "AUMID:" + storeApp;
        return null;
    }

    private string FindStoreLauncherAppId()
    {
        try
        {
            ProcessStartInfo start = new ProcessStartInfo();
            start.FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell\\v1.0\\powershell.exe");
            start.Arguments = "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"Get-StartApps | Where-Object { $_.Name -match '(?i)Minecraft.*Launcher|Launcher.*Minecraft' } | Select-Object -First 1 -ExpandProperty AppID\"";
            start.UseShellExecute = false;
            start.CreateNoWindow = true;
            start.WindowStyle = ProcessWindowStyle.Hidden;
            start.RedirectStandardOutput = true;
            start.RedirectStandardError = true;
            using (Process process = Process.Start(start))
            {
                string appId = process.StandardOutput.ReadToEnd().Trim();
                if (!process.WaitForExit(7000)) { try { process.Kill(); } catch { } return null; }
                return appId.Contains("!") ? appId : null;
            }
        }
        catch { return null; }
    }

    private void UpdateDetails()
    {
        GameInstance item = Selected;
        bool enabled = item != null;
        launchButton.Enabled = true;
        addMods.Enabled = modrinthMods.Enabled = openFolder.Enabled = removeInstance.Enabled = enabled;
        if (!enabled) { detailName.Text = "Wähle eine Instanz"; detailVersion.Text = detailPath.Text = detailMods.Text = "—"; return; }
        detailName.Text = item.Name;
        detailVersion.Text = item.Version + "  ·  " + (item.MemoryGb < 2 || item.MemoryGb > 16 ? 4 : item.MemoryGb) + " GB RAM";
        detailPath.Text = Path.Combine(item.Folder, "saves");
        string mods = Path.Combine(item.Folder, "mods");
        detailMods.Text = Directory.Exists(mods) ? Directory.GetFiles(mods, "*.jar").Length + " Mod-Datei(en)" : "0 Mod-Dateien";
    }

    private void OpenInstanceFolder()
    {
        if (Selected == null) return;
        EnsureManagedInstanceFolder(Selected.Folder);
        string worldsFolder = Path.Combine(Selected.Folder, "saves");
        Directory.CreateDirectory(worldsFolder);
        Process.Start(new ProcessStartInfo { FileName = worldsFolder, UseShellExecute = true });
    }

    private void DeleteInstance()
    {
        GameInstance item = Selected;
        if (item == null) return;
        DialogResult answer = MessageBox.Show("Instanz „" + item.Name + "“ und alle zugehörigen Dateien wie Mods und Spielstände löschen? Vorher wird automatisch eine Sicherung in „" + Path.Combine(root, "backups") + "“ erstellt.", "Instanz löschen", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (answer != DialogResult.Yes) return;
        string backupTemporary = null;
        try
        {
            EnsureManagedInstanceFolder(item.Folder);
            AppLog.Info("Instanzlöschung gestartet.");
            BusyIndicator.Show("Erstelle Sicherung vor dem Löschen …");
            Cursor = Cursors.WaitCursor;
            string backupFolder = Path.Combine(root, "backups");
            Directory.CreateDirectory(backupFolder);
            string backupPath = Path.Combine(backupFolder, SafeFolderName(item.Name) + "-vor-loeschen-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".zip");
            backupTemporary = backupPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            int backedUpFiles = CreateInstanceBackupFile(item, backupTemporary);
            File.Move(backupTemporary, backupPath);
            backupTemporary = null;
            BusyIndicator.Update("Sicherung erstellt. Lösche Instanzdateien …");
            EnsureNoReparsePointsUnder(item.Folder);
            RemoveInstallationProfile(item);
            if (Directory.Exists(item.Folder)) Directory.Delete(item.Folder, true);
            instances.Remove(item);
            SaveInstances();
            int index = instanceList.SelectedIndex;
            instanceList.Items.Remove(item);
            if (instanceList.Items.Count > 0) instanceList.SelectedIndex = Math.Min(index, instanceList.Items.Count - 1);
            UpdateDetails();
            AppLog.Info("Instanz wurde gelöscht.");
            AppLog.Info("Vor der Instanzlöschung wurde eine automatische Sicherung erstellt. Dateien: " + backedUpFiles + ".");
            status.Text = "Instanz gelöscht. Eine Sicherung liegt im BlockBase-Backup-Ordner.";
        }
        catch (Exception ex) { AppLog.Error("Instanz konnte nicht vollständig gelöscht werden", ex); MessageBox.Show("Die Instanz konnte nicht vollständig gelöscht werden.\n\n" + ex.Message, "BlockBase", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        finally
        {
            if (backupTemporary != null) try { if (File.Exists(backupTemporary)) File.Delete(backupTemporary); } catch { }
            BusyIndicator.Hide(); Cursor = Cursors.Default;
        }
    }
}

internal sealed class InstanceSettingsForm : Form
{
    private NumericUpDown memoryBox;
    public int MemoryGb { get { return Decimal.ToInt32(memoryBox.Value); } }

    public InstanceSettingsForm(int currentMemory)
    {
        Text = "Instanz-Einstellungen";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(410, 205);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = false;
        BackColor = Color.FromArgb(18, 22, 27); ForeColor = Color.White;
        Font = new Font("Segoe UI", 9.5F);
        Controls.Add(new Label { Text = "RAM für diese Instanz", AutoSize = true, Location = new Point(24, 23), Font = new Font("Segoe UI", 11F, FontStyle.Bold) });
        Controls.Add(new Label { Text = "Der Wert wird beim nächsten Start verwendet.", AutoSize = true, Location = new Point(25, 55), ForeColor = Color.FromArgb(156, 169, 177) });
        memoryBox = new NumericUpDown { Minimum = 2, Maximum = 16, Value = Math.Max(2, Math.Min(16, currentMemory)), Location = new Point(27, 91), Size = new Size(100, 30), Font = new Font("Segoe UI", 11F) };
        Controls.Add(memoryBox);
        Controls.Add(new Label { Text = "GB", AutoSize = true, Location = new Point(135, 96), ForeColor = Color.White });
        Button cancel = new Button { Text = "Abbrechen", DialogResult = DialogResult.Cancel, Location = new Point(178, 148), Size = new Size(98, 32), BackColor = Color.FromArgb(54, 65, 72), ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
        Button save = new Button { Text = "Speichern", DialogResult = DialogResult.OK, Location = new Point(286, 148), Size = new Size(98, 32), BackColor = Color.FromArgb(111, 213, 133), ForeColor = Color.FromArgb(18, 22, 27), FlatStyle = FlatStyle.Flat };
        Controls.Add(cancel); Controls.Add(save); AcceptButton = save; CancelButton = cancel;
    }
}

internal sealed class RestoreInstanceForm : Form
{
    private TextBox nameBox;
    public string InstanceName { get { return nameBox.Text; } }

    public RestoreInstanceForm(string originalName)
    {
        Text = "Sicherung wiederherstellen";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(470, 190);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = false;
        BackColor = Color.FromArgb(18, 22, 27); ForeColor = Color.White;
        Font = new Font("Segoe UI", 9.5F);
        Controls.Add(new Label { Text = "Name für die wiederhergestellte Instanz", AutoSize = true, Location = new Point(24, 25), Font = new Font("Segoe UI", 10F, FontStyle.Bold) });
        string suggested = String.IsNullOrWhiteSpace(originalName) ? "Wiederhergestellte Instanz" : originalName.Trim() + " (Wiederhergestellt)";
        if (suggested.Length > 128) suggested = suggested.Substring(0, 128);
        nameBox = new TextBox { Text = suggested, MaxLength = 128, Location = new Point(26, 58), Size = new Size(418, 29), BackColor = Color.FromArgb(29, 35, 42), ForeColor = Color.White };
        Controls.Add(nameBox);
        Button cancel = new Button { Text = "Abbrechen", DialogResult = DialogResult.Cancel, Location = new Point(232, 124), Size = new Size(98, 32), BackColor = Color.FromArgb(54, 65, 72), ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
        Button restore = new Button { Text = "Wiederherstellen", DialogResult = DialogResult.OK, Location = new Point(340, 124), Size = new Size(104, 32), BackColor = Color.FromArgb(111, 213, 133), ForeColor = Color.FromArgb(18, 22, 27), FlatStyle = FlatStyle.Flat };
        Controls.Add(cancel); Controls.Add(restore); AcceptButton = restore; CancelButton = cancel;
    }
}

internal sealed class GitHubReleaseInfo
{
    public Version Version;
    public string DownloadUrl, Digest, Notes;
    public long AssetSize;
}

internal sealed class UpdateSourceForm : Form
{
    private TextBox repositoryBox;
    private Label errorLabel;
    public string Repository { get; private set; }

    public UpdateSourceForm(string existingRepository)
    {
        Text = "BlockBase-Updates einrichten";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(510, 255);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = false;
        BackColor = Color.FromArgb(18, 22, 27); ForeColor = Color.White;
        Font = new Font("Segoe UI", 9.5F);
        Controls.Add(new Label { Text = "UPDATE-QUELLE", Font = new Font("Segoe UI", 14F, FontStyle.Bold), ForeColor = Color.FromArgb(111, 213, 133), AutoSize = true, Location = new Point(24, 18) });
        Controls.Add(new Label { Text = "BlockBase sucht veröffentlichte Updates in einem GitHub-Repository.", AutoSize = true, Location = new Point(26, 54), ForeColor = Color.FromArgb(205, 214, 218) });
        Controls.Add(new Label { Text = "Repository (Besitzer/Name oder GitHub-Link)", AutoSize = true, Location = new Point(26, 91), Font = new Font("Segoe UI", 9F, FontStyle.Bold) });
        repositoryBox = new TextBox { Text = existingRepository ?? "", MaxLength = 220, Location = new Point(27, 116), Size = new Size(456, 29), BackColor = Color.FromArgb(29, 35, 42), ForeColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
        Controls.Add(repositoryBox);
        Controls.Add(new Label { Text = "Zum Beispiel: mein-name/BlockBase. Ohne veröffentlichtes Release gibt es noch kein Update.", AutoSize = true, Location = new Point(27, 153), ForeColor = Color.FromArgb(156, 169, 177), Font = new Font("Segoe UI", 8F) });
        errorLabel = new Label { Text = "", AutoSize = false, Size = new Size(456, 21), Location = new Point(27, 176), ForeColor = Color.FromArgb(242, 134, 134), Font = new Font("Segoe UI", 8F) };
        Controls.Add(errorLabel);
        Button cancel = new Button { Text = "Abbrechen", DialogResult = DialogResult.Cancel, Location = new Point(275, 208), Size = new Size(96, 31), BackColor = Color.FromArgb(54, 65, 72), ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
        Button save = new Button { Text = "Speichern", Location = new Point(382, 208), Size = new Size(101, 31), BackColor = Color.FromArgb(111, 213, 133), ForeColor = Color.FromArgb(18, 22, 27), FlatStyle = FlatStyle.Flat };
        save.Click += delegate
        {
            try { Repository = LauncherForm.NormalizeGitHubRepository(repositoryBox.Text); DialogResult = DialogResult.OK; Close(); }
            catch (Exception ex) { errorLabel.Text = ex.Message; }
        };
        Controls.Add(cancel); Controls.Add(save); AcceptButton = save; CancelButton = cancel;
    }
}

internal sealed class BugReportForm : Form
{
    private TextBox descriptionBox;
    private CheckBox logBox;
    public string Description { get { return descriptionBox.Text; } }
    public bool IncludeLog { get { return logBox.Checked; } }

    public BugReportForm()
    {
        Text = "Fehler melden";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(520, 365);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = false;
        BackColor = Color.FromArgb(18, 22, 27); ForeColor = Color.White;
        Font = new Font("Segoe UI", 9.5F);
        Controls.Add(new Label { Text = "FEHLER MELDEN", Font = new Font("Segoe UI", 14F, FontStyle.Bold), ForeColor = Color.FromArgb(111, 213, 133), AutoSize = true, Location = new Point(24, 18) });
        Controls.Add(new Label { Text = "Beschreibe kurz, was passiert ist und was du erwartet hast.", AutoSize = true, Location = new Point(26, 54), ForeColor = Color.FromArgb(205, 214, 218) });
        descriptionBox = new TextBox { Multiline = true, MaxLength = 2000, ScrollBars = ScrollBars.Vertical, Location = new Point(27, 82), Size = new Size(466, 173), BackColor = Color.FromArgb(29, 35, 42), ForeColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
        Controls.Add(descriptionBox);
        logBox = new CheckBox { Text = "Letzten kurzen Launcher-Logauszug in den Entwurf aufnehmen", Checked = true, AutoSize = true, Location = new Point(28, 268), ForeColor = Color.FromArgb(210, 218, 222) };
        Controls.Add(logBox);
        Controls.Add(new Label { Text = "Es öffnet sich ein E-Mail-Entwurf. Du kannst alles prüfen und selbst absenden.", AutoSize = true, Location = new Point(28, 294), ForeColor = Color.FromArgb(156, 169, 177), Font = new Font("Segoe UI", 8F) });
        Button cancel = new Button { Text = "Abbrechen", DialogResult = DialogResult.Cancel, Location = new Point(283, 324), Size = new Size(96, 31), BackColor = Color.FromArgb(54, 65, 72), ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
        Button prepare = new Button { Text = "E-Mail öffnen", Location = new Point(390, 324), Size = new Size(103, 31), BackColor = Color.FromArgb(111, 213, 133), ForeColor = Color.FromArgb(18, 22, 27), FlatStyle = FlatStyle.Flat };
        prepare.Click += delegate
        {
            if (String.IsNullOrWhiteSpace(descriptionBox.Text))
            {
                MessageBox.Show("Schreib bitte kurz dazu, was passiert ist.", "Beschreibung fehlt", MessageBoxButtons.OK, MessageBoxIcon.Information);
                descriptionBox.Focus();
                return;
            }
            DialogResult = DialogResult.OK;
            Close();
        };
        Controls.Add(cancel); Controls.Add(prepare); AcceptButton = prepare; CancelButton = cancel;
    }
}

internal sealed class InstalledModRecord
{
    public string FileName, ProjectId, VersionId, VersionNumber;
}

internal static class InstalledModMetadata
{
    private const string MetadataFile = ".blockbase-modrinth.db";
    private const int MaximumRecords = 5000;

    public static List<InstalledModRecord> Load(string folder)
    {
        List<InstalledModRecord> result = new List<InstalledModRecord>();
        string path = Path.Combine(folder, MetadataFile);
        if (!File.Exists(path)) return result;
        if (new FileInfo(path).Length > 1024 * 1024) throw new InvalidDataException("Die Mod-Metadaten sind zu groß.");
        foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
        {
            if (result.Count >= MaximumRecords) throw new InvalidDataException("Die Mod-Metadaten enthalten zu viele Einträge.");
            string[] parts = line.Split('|');
            if (parts.Length != 4) continue;
            try
            {
                InstalledModRecord record = new InstalledModRecord { FileName = Decode(parts[0]), ProjectId = Decode(parts[1]), VersionId = Decode(parts[2]), VersionNumber = Decode(parts[3]) };
                if (IsSafeJarName(record.FileName) && IsSafeId(record.ProjectId) && IsSafeId(record.VersionId) && record.VersionNumber.Length <= 256)
                    Set(result, record);
            }
            catch { }
        }
        return result;
    }

    public static void Set(List<InstalledModRecord> records, InstalledModRecord record)
    {
        if (records == null || record == null || !IsSafeJarName(record.FileName) || !IsSafeId(record.ProjectId) || !IsSafeId(record.VersionId))
            throw new InvalidDataException("Die Modrinth-Zuordnung ist ungültig.");
        records.RemoveAll(r => String.Equals(r.FileName, record.FileName, StringComparison.OrdinalIgnoreCase));
        records.Add(record);
        if (records.Count > MaximumRecords) throw new InvalidDataException("Für diese Instanz sind zu viele Mods gespeichert.");
    }

    public static void Remove(List<InstalledModRecord> records, string fileName)
    {
        if (records != null) records.RemoveAll(r => String.Equals(r.FileName, fileName, StringComparison.OrdinalIgnoreCase));
    }

    public static void Save(string folder, List<InstalledModRecord> records)
    {
        if (records == null || records.Count > MaximumRecords) throw new InvalidDataException("Die Mod-Metadaten sind ungültig.");
        StringBuilder text = new StringBuilder();
        foreach (InstalledModRecord record in records)
        {
            if (!IsSafeJarName(record.FileName) || !IsSafeId(record.ProjectId) || !IsSafeId(record.VersionId) || (record.VersionNumber ?? "").Length > 256)
                throw new InvalidDataException("Eine Modrinth-Zuordnung ist ungültig.");
            text.Append(Encode(record.FileName)).Append('|').Append(Encode(record.ProjectId)).Append('|').Append(Encode(record.VersionId)).Append('|').Append(Encode(record.VersionNumber ?? "")).AppendLine();
        }
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, MetadataFile);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, text.ToString(), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }
        finally { try { if (File.Exists(temporary)) File.Delete(temporary); } catch { } }
    }

    public static bool IsSafeJarName(string value)
    {
        return !String.IsNullOrWhiteSpace(value) && value.Length <= 240 && String.Equals(Path.GetFileName(value), value, StringComparison.Ordinal) && value.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) && value.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
    }

    public static bool IsSafeId(string value)
    {
        return !String.IsNullOrWhiteSpace(value) && value.Length <= 128 && Regex.IsMatch(value, "^[A-Za-z0-9_-]+$");
    }

    private static string Encode(string value) { return Convert.ToBase64String(Encoding.UTF8.GetBytes(value ?? "")); }
    private static string Decode(string value) { return Encoding.UTF8.GetString(Convert.FromBase64String(value)); }
}

internal sealed class ManagedModItem
{
    public string FileName;
    public bool Enabled;
    public InstalledModRecord Tracking;
    public ModrinthModVersion Update;
    public string UpdateError;
    public override string ToString()
    {
        string label = Enabled ? "Aktiv" : "Aus";
        if (!String.IsNullOrEmpty(UpdateError)) label += " · Update nicht prüfbar";
        else if (Update != null) label += " · Update verfügbar: " + Update.Number;
        else if (Tracking != null) label += " · aktuell: " + (Tracking.VersionNumber ?? "Modrinth");
        else label += " · lokaler Mod";
        return (Enabled ? "✓  " : "○  ") + FileName + "   —   " + label;
    }
}

internal sealed class ModrinthModManagerForm : Form
{
    private readonly Color green = Color.FromArgb(111, 213, 133);
    private readonly GameInstance instance;
    private readonly string gameVersion, loader, modsFolder;
    private ListBox mods;
    private Label status;
    private Button toggleButton, updateButton;
    private List<ManagedModItem> entries = new List<ManagedModItem>();

    public ModrinthModManagerForm(GameInstance target, string minecraftVersion, string modLoader)
    {
        instance = target; gameVersion = minecraftVersion; loader = modLoader; modsFolder = Path.Combine(instance.Folder, "mods");
        Text = "Mods verwalten · " + instance.Name;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(770, 470); MinimumSize = new Size(700, 420);
        FormBorderStyle = FormBorderStyle.Sizable; MaximizeBox = true; MinimizeBox = false;
        BackColor = Color.FromArgb(18, 22, 27); ForeColor = Color.White; Font = new Font("Segoe UI", 9F);
        Controls.Add(new Label { Text = "MODS VERWALTEN", Font = new Font("Segoe UI", 15F, FontStyle.Bold), ForeColor = green, AutoSize = true, Location = new Point(22, 18) });
        Controls.Add(new Label { Text = "Aktivieren/Deaktivieren für Minecraft " + gameVersion + " · " + loader, ForeColor = Color.FromArgb(190, 200, 205), AutoSize = true, Location = new Point(24, 49) });
        mods = new ListBox { Location = new Point(24, 82), Size = new Size(720, 270), Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right, BackColor = Color.FromArgb(29, 35, 42), ForeColor = Color.White, BorderStyle = BorderStyle.None, IntegralHeight = false, Font = new Font("Segoe UI", 9F) };
        mods.SelectedIndexChanged += delegate { UpdateButtons(); };
        Controls.Add(mods);
        toggleButton = MakeButton("DEAKTIVIEREN", Color.FromArgb(54, 65, 72), Color.White, 150, 38);
        toggleButton.Location = new Point(24, 368); toggleButton.Anchor = AnchorStyles.Bottom | AnchorStyles.Left; toggleButton.Click += delegate { ToggleSelected(); }; Controls.Add(toggleButton);
        Button checkButton = MakeButton("UPDATES SUCHEN", Color.FromArgb(54, 65, 72), Color.White, 160, 38);
        checkButton.Location = new Point(184, 368); checkButton.Anchor = AnchorStyles.Bottom | AnchorStyles.Left; checkButton.Click += delegate { CheckUpdates(); }; Controls.Add(checkButton);
        updateButton = MakeButton("UPDATE INSTALLIEREN", green, Color.FromArgb(18, 22, 27), 175, 38);
        updateButton.Location = new Point(354, 368); updateButton.Anchor = AnchorStyles.Bottom | AnchorStyles.Left; updateButton.Click += delegate { InstallUpdate(); }; Controls.Add(updateButton);
        Button close = MakeButton("SCHLIESSEN", Color.FromArgb(54, 65, 72), Color.White, 118, 38);
        close.Location = new Point(626, 368); close.Anchor = AnchorStyles.Bottom | AnchorStyles.Right; close.Click += delegate { Close(); }; Controls.Add(close);
        status = new Label { Text = "Modrinth-Updates sind für Mods verfügbar, die BlockBase über Modrinth installiert hat.", AutoSize = false, Size = new Size(720, 30), Location = new Point(24, 420), Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right, ForeColor = Color.FromArgb(156, 169, 177) };
        Controls.Add(status);
        RefreshMods();
    }

    private Button MakeButton(string text, Color back, Color fore, int width, int height)
    {
        return new Button { Text = text, BackColor = back, ForeColor = fore, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, Size = new Size(width, height), Font = new Font("Segoe UI", 8.5F, FontStyle.Bold) };
    }

    private ManagedModItem Selected { get { return mods.SelectedItem as ManagedModItem; } }

    private void RefreshMods(string selectFile = null)
    {
        Directory.CreateDirectory(modsFolder);
        List<InstalledModRecord> records = InstalledModMetadata.Load(modsFolder);
        entries.Clear();
        string[] files = Directory.GetFiles(modsFolder);
        if (files.Length > 5000) throw new InvalidDataException("Der Mods-Ordner enthält zu viele Dateien.");
        foreach (string path in files)
        {
            string fileName = Path.GetFileName(path);
            bool enabled = fileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase);
            string baseName = enabled ? fileName : (fileName.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase) ? fileName.Substring(0, fileName.Length - ".disabled".Length) : null);
            if (baseName == null || !InstalledModMetadata.IsSafeJarName(baseName)) continue;
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new UnauthorizedAccessException("Verknüpfungsdateien im Mods-Ordner können nicht verwaltet werden.");
            InstalledModRecord tracking = records.FirstOrDefault(r => String.Equals(r.FileName, baseName, StringComparison.OrdinalIgnoreCase));
            entries.Add(new ManagedModItem { FileName = baseName, Enabled = enabled, Tracking = tracking });
        }
        entries = entries.OrderBy(e => e.FileName, StringComparer.OrdinalIgnoreCase).ToList();
        mods.Items.Clear();
        foreach (ManagedModItem entry in entries) mods.Items.Add(entry);
        if (mods.Items.Count > 0)
        {
            int index = selectFile == null ? 0 : entries.FindIndex(e => String.Equals(e.FileName, selectFile, StringComparison.OrdinalIgnoreCase));
            mods.SelectedIndex = index < 0 ? 0 : index;
        }
        else status.Text = "In dieser Instanz sind noch keine .jar-Mods installiert.";
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        ManagedModItem selected = Selected;
        toggleButton.Enabled = selected != null;
        toggleButton.Text = selected == null || selected.Enabled ? "DEAKTIVIEREN" : "AKTIVIEREN";
        updateButton.Enabled = selected != null && selected.Update != null;
    }

    private void ToggleSelected()
    {
        ManagedModItem selected = Selected;
        if (selected == null) return;
        if (LauncherForm.IsMinecraftRunning())
        {
            MessageBox.Show("Schließe Minecraft zuerst, bevor du Mods änderst.", "Minecraft läuft noch", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        try
        {
            string oldPath = Path.Combine(modsFolder, selected.Enabled ? selected.FileName : selected.FileName + ".disabled");
            string newPath = Path.Combine(modsFolder, selected.Enabled ? selected.FileName + ".disabled" : selected.FileName);
            if (!File.Exists(oldPath) || File.Exists(newPath)) throw new IOException("Die Mod-Datei konnte nicht eindeutig umbenannt werden.");
            File.Move(oldPath, newPath);
            status.Text = selected.Enabled ? "Mod deaktiviert. Die Datei bleibt in dieser Instanz erhalten." : "Mod aktiviert.";
            AppLog.Info("Mod wurde in einer Instanz umgeschaltet.");
            RefreshMods(selected.FileName);
        }
        catch (Exception ex) { AppLog.Error("Mod konnte nicht aktiviert oder deaktiviert werden", ex); MessageBox.Show("Die Mod konnte nicht geändert werden.\n\n" + ex.Message, "BlockBase", MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }

    private void CheckUpdates()
    {
        if (String.IsNullOrWhiteSpace(gameVersion) || String.Equals(loader, "Vanilla", StringComparison.OrdinalIgnoreCase))
        {
            status.Text = "Für Vanilla gibt es keine passenden Mod-Updates. Wähle eine Mod-Loader-Instanz.";
            return;
        }
        int totalTracked = entries.Count(e => e.Tracking != null);
        List<ManagedModItem> tracked = entries.Where(e => e.Tracking != null).Take(100).ToList();
        if (tracked.Count == 0) { status.Text = "Keine Modrinth-Installationen gefunden. Lokale Mods lassen sich trotzdem aktivieren oder deaktivieren."; return; }
        try
        {
            BusyIndicator.Show("Prüfe Modrinth-Updates …"); Cursor = Cursors.WaitCursor;
            status.Text = "Prüfe " + tracked.Count + " Mod(s) auf passende Updates …"; Application.DoEvents();
            int checkedCount = 0, available = 0;
            foreach (ManagedModItem entry in tracked)
            {
                checkedCount++;
                BusyIndicator.Update("Prüfe Update " + checkedCount + " von " + tracked.Count + " …");
                Application.DoEvents();
                try
                {
                    entry.Update = FindLatestVersion(entry.Tracking.ProjectId);
                    if (entry.Update != null && String.Equals(entry.Update.VersionId, entry.Tracking.VersionId, StringComparison.OrdinalIgnoreCase)) entry.Update = null;
                    if (entry.Update != null) available++;
                    entry.UpdateError = null;
                }
                catch (Exception ex) { entry.UpdateError = ex.Message; entry.Update = null; AppLog.Warning("Modrinth-Update konnte nicht geprüft werden: " + ex.GetType().Name); }
            }
            int selectedIndex = mods.SelectedIndex;
            mods.BeginUpdate(); mods.Items.Clear(); foreach (ManagedModItem entry in entries) mods.Items.Add(entry); if (selectedIndex >= 0 && selectedIndex < mods.Items.Count) mods.SelectedIndex = selectedIndex; mods.EndUpdate();
            status.Text = available == 0 ? (totalTracked > tracked.Count ? "Die ersten " + tracked.Count + " Mod(s) sind aktuell; weitere kannst du nach und nach prüfen." : "Alle prüfbaren Mods sind aktuell oder für diese Version ist kein Update verfügbar.") : available + " Update(s) verfügbar. Wähle eine Mod aus und installiere ihr Update.";
            AppLog.Info("Modrinth-Updateprüfung abgeschlossen. Updates: " + available + ".");
        }
        catch (Exception ex) { AppLog.Error("Modrinth-Updateprüfung fehlgeschlagen", ex); status.Text = "Updates konnten nicht geprüft werden: " + ex.Message; }
        finally { BusyIndicator.Hide(); Cursor = Cursors.Default; UpdateButtons(); }
    }

    private ModrinthModVersion FindLatestVersion(string projectId)
    {
        if (!InstalledModMetadata.IsSafeId(projectId)) throw new InvalidDataException("Ungültige Modrinth-Projektkennung.");
        string url = "https://api.modrinth.com/v2/project/" + Uri.EscapeDataString(projectId) + "/version?game_versions=" + Uri.EscapeDataString("[\"" + gameVersion + "\"]") + "&loaders=" + Uri.EscapeDataString("[\"" + loader + "\"]") + "&include_changelog=false";
        object response;
        ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
        using (TimeoutWebClient client = new TimeoutWebClient())
        {
            client.Timeout = 20000; client.Headers[HttpRequestHeader.UserAgent] = "BlockBase/1.0 (Minecraft Java mod launcher)";
            response = new JavaScriptSerializer().DeserializeObject(client.DownloadString(url));
        }
        ArrayList versions = AsArrayList(response);
        if (versions == null) throw new InvalidDataException("Modrinth lieferte keine lesbare Versionsliste.");
        ModrinthModVersion newest = null;
        foreach (object item in versions)
        {
            Dictionary<string, object> version = item as Dictionary<string, object>;
            if (version == null) continue;
            ArrayList games = version.ContainsKey("game_versions") ? AsArrayList(version["game_versions"]) : null;
            ArrayList loaders = version.ContainsKey("loaders") ? AsArrayList(version["loaders"]) : null;
            if (games == null || !games.Cast<object>().Any(v => String.Equals(v.ToString(), gameVersion, StringComparison.OrdinalIgnoreCase))) continue;
            if (loaders == null || !loaders.Cast<object>().Any(v => String.Equals(v.ToString(), loader, StringComparison.OrdinalIgnoreCase))) continue;
            ArrayList files = version.ContainsKey("files") ? AsArrayList(version["files"]) : null;
            Dictionary<string, object> file = ChooseJarFile(files);
            if (file == null) continue;
            DateTime published;
            DateTime.TryParse(version.ContainsKey("date_published") ? Convert.ToString(version["date_published"], CultureInfo.InvariantCulture) : null, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out published);
            ModrinthModVersion candidate = new ModrinthModVersion
            {
                ProjectId = projectId,
                VersionId = version.ContainsKey("id") ? Convert.ToString(version["id"], CultureInfo.InvariantCulture) : null,
                Number = version.ContainsKey("version_number") ? Convert.ToString(version["version_number"], CultureInfo.InvariantCulture) : "latest",
                FileUrl = file.ContainsKey("url") ? Convert.ToString(file["url"], CultureInfo.InvariantCulture) : null,
                FileName = file.ContainsKey("filename") ? Convert.ToString(file["filename"], CultureInfo.InvariantCulture) : null,
                PublishedAt = published,
                Hashes = file.ContainsKey("hashes") ? file["hashes"] as Dictionary<string, object> : null
            };
            if (InstalledModMetadata.IsSafeId(candidate.VersionId) && (newest == null || candidate.PublishedAt > newest.PublishedAt)) newest = candidate;
        }
        return newest;
    }

    private void InstallUpdate()
    {
        ManagedModItem selected = Selected;
        if (selected == null || selected.Update == null) return;
        if (LauncherForm.IsMinecraftRunning()) { MessageBox.Show("Schließe Minecraft zuerst, bevor du Mods aktualisierst.", "Minecraft läuft noch", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        ModrinthModVersion update = selected.Update;
        string temporary = null, oldPath = null, destination = null, backup = null;
        bool metadataSaved = false;
        List<InstalledModRecord> records = null;
        InstalledModRecord oldRecord = selected.Tracking;
        try
        {
            Uri uri;
            if (!Uri.TryCreate(update.FileUrl, UriKind.Absolute, out uri) || uri.Scheme != Uri.UriSchemeHttps || !uri.Host.Equals("cdn.modrinth.com", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Modrinth lieferte eine ungültige Download-Adresse.");
            string newName = Path.GetFileName(update.FileName);
            if (!InstalledModMetadata.IsSafeJarName(newName)) throw new InvalidDataException("Die Modrinth-Datei hat keinen sicheren .jar-Dateinamen.");
            oldPath = Path.Combine(modsFolder, selected.Enabled ? selected.FileName : selected.FileName + ".disabled");
            destination = Path.Combine(modsFolder, selected.Enabled ? newName : newName + ".disabled");
            if (!File.Exists(oldPath)) throw new FileNotFoundException("Die installierte Mod-Datei wurde nicht gefunden.");
            if (!String.Equals(oldPath, destination, StringComparison.OrdinalIgnoreCase) && File.Exists(destination)) throw new IOException("Eine andere Mod-Datei verwendet bereits den neuen Dateinamen.");
            BusyIndicator.Show("Lade Modrinth-Update herunter …"); Cursor = Cursors.WaitCursor; status.Text = "Lade „" + newName + "“ herunter …"; Application.DoEvents();
            temporary = Path.Combine(modsFolder, Guid.NewGuid().ToString("N") + ".download");
            DownloadFileWithProgressHelper.Download(uri, temporary, "Mod-Update", LauncherForm.MaxSingleDownloadBytes, 180000);
            ModrinthFileVerifier.VerifyHash(temporary, update.Hashes);
            backup = oldPath + ".blockbase-backup-" + Guid.NewGuid().ToString("N");
            File.Move(oldPath, backup);
            File.Move(temporary, destination); temporary = null;
            records = InstalledModMetadata.Load(modsFolder);
            InstalledModMetadata.Remove(records, selected.FileName);
            InstalledModMetadata.Set(records, new InstalledModRecord { FileName = newName, ProjectId = update.ProjectId, VersionId = update.VersionId, VersionNumber = update.Number });
            InstalledModMetadata.Save(modsFolder, records); metadataSaved = true;
            if (File.Exists(backup)) File.Delete(backup); backup = null;
            status.Text = "Mod aktualisiert auf „" + update.Number + "“.";
            AppLog.Info("Eine Mod wurde über Modrinth aktualisiert.");
            RefreshMods(newName);
        }
        catch (Exception ex)
        {
            if (destination != null && File.Exists(destination) && backup != null && File.Exists(backup)) try { File.Delete(destination); } catch { }
            if (backup != null && File.Exists(backup) && oldPath != null && !File.Exists(oldPath))
            {
                try { File.Move(backup, oldPath); backup = null; }
                catch (Exception restoreError) { AppLog.Error("Alte Mod-Datei blieb als Sicherheitskopie liegen", restoreError); }
            }
            if (metadataSaved && records != null)
            {
                try { InstalledModMetadata.Remove(records, Path.GetFileName(destination)); if (oldRecord != null) InstalledModMetadata.Set(records, oldRecord); InstalledModMetadata.Save(modsFolder, records); } catch { }
            }
            AppLog.Error("Modrinth-Update konnte nicht installiert werden", ex);
            MessageBox.Show("Das Update konnte nicht installiert werden. Die bisherige Mod bleibt erhalten, wenn die Datei wiederhergestellt werden konnte.\n\n" + ex.Message, "BlockBase", MessageBoxButtons.OK, MessageBoxIcon.Error);
            try { RefreshMods(selected.FileName); } catch { }
        }
        finally { if (temporary != null) try { if (File.Exists(temporary)) File.Delete(temporary); } catch { } BusyIndicator.Hide(); Cursor = Cursors.Default; }
    }

    private static Dictionary<string, object> ChooseJarFile(ArrayList files)
    {
        if (files == null) return null;
        Dictionary<string, object> first = null;
        foreach (object value in files)
        {
            Dictionary<string, object> file = value as Dictionary<string, object>;
            if (file == null || !((file.ContainsKey("filename") ? Convert.ToString(file["filename"]) : "")).EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) continue;
            if (first == null) first = file;
            if (file.ContainsKey("primary") && file["primary"] != null && Convert.ToBoolean(file["primary"], CultureInfo.InvariantCulture)) return file;
        }
        return first;
    }

    private static ArrayList AsArrayList(object value)
    {
        ArrayList existing = value as ArrayList;
        if (existing != null) return existing;
        IList list = value as IList;
        if (list == null) return null;
        ArrayList converted = new ArrayList(list.Count);
        foreach (object item in list) converted.Add(item);
        return converted;
    }
}

internal sealed class NewInstanceForm : Form
{
    private TextBox nameBox;
    private ComboBox versionBox, loaderBox;
    public string InstanceName { get { return nameBox.Text; } }
    public string SelectedVersion { get { return versionBox.Text; } }
    public string SelectedLoader { get { return loaderBox.Text; } }

    public NewInstanceForm(List<string> versions)
    {
        Text = "Neue Java-Instanz";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(480, 320);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = false;
        BackColor = Color.FromArgb(18, 22, 27); ForeColor = Color.White;
        Font = new Font("Segoe UI", 10F);
        Controls.Add(new Label { Text = "Instanzname", AutoSize = true, Location = new Point(25, 25), Font = new Font("Segoe UI", 10F, FontStyle.Bold) });
        nameBox = new TextBox { Text = "Meine Mod-Instanz", MaxLength = 128, Location = new Point(27, 55), Size = new Size(425, 28), BackColor = Color.FromArgb(29, 35, 42), ForeColor = Color.White };
        Controls.Add(nameBox);
        Controls.Add(new Label { Text = "Mod-Loader", AutoSize = true, Location = new Point(25, 103), Font = new Font("Segoe UI", 9F, FontStyle.Bold) });
        loaderBox = new ComboBox { Location = new Point(27, 128), Size = new Size(425, 28), DropDownStyle = ComboBoxStyle.DropDownList };
        loaderBox.Items.AddRange(new object[] { "Vanilla", "Fabric", "Forge", "NeoForge", "Quilt" });
        loaderBox.SelectedIndex = 0;
        Controls.Add(loaderBox);
        Controls.Add(new Label { Text = "Minecraft Java-Version", AutoSize = true, Location = new Point(25, 171), Font = new Font("Segoe UI", 9F, FontStyle.Bold) });
        versionBox = new ComboBox { Location = new Point(27, 196), Size = new Size(425, 28), DropDownStyle = ComboBoxStyle.DropDown };
        foreach (string v in versions) versionBox.Items.Add(v);
        if (versionBox.Items.Count > 0) versionBox.SelectedIndex = 0;
        Controls.Add(versionBox);
        Controls.Add(new Label { Text = "Der passende Loader-Build wird automatisch ausgewählt.", AutoSize = true, Location = new Point(27, 237), ForeColor = Color.FromArgb(156, 169, 177), Font = new Font("Segoe UI", 8F) });
        Button cancel = new Button { Text = "Abbrechen", DialogResult = DialogResult.Cancel, Location = new Point(231, 271), Size = new Size(102, 31), BackColor = Color.FromArgb(54, 65, 72), ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
        Button create = new Button { Text = "Erstellen", DialogResult = DialogResult.OK, Location = new Point(344, 271), Size = new Size(108, 31), BackColor = Color.FromArgb(111, 213, 133), ForeColor = Color.FromArgb(18, 22, 27), FlatStyle = FlatStyle.Flat };
        Controls.Add(cancel); Controls.Add(create); AcceptButton = create; CancelButton = cancel;
    }
}

internal static class BusyIndicator
{
    private static readonly object sync = new object();
    private static BusyIndicatorForm current;
    private static System.Threading.Thread worker;

    public static void Show(string message)
    {
        System.Threading.Thread toStart = null;
        System.Threading.ManualResetEvent ready = null;
        lock (sync)
        {
            if (current == null)
            {
                ready = new System.Threading.ManualResetEvent(false);
                System.Threading.ManualResetEvent signal = ready;
                worker = new System.Threading.Thread(delegate()
                {
                    BusyIndicatorForm form = new BusyIndicatorForm();
                    lock (sync) current = form;
                    form.Shown += delegate { signal.Set(); };
                    System.Threading.Thread thisThread = System.Threading.Thread.CurrentThread;
                    Application.Run(form);
                    lock (sync)
                    {
                        if (current == form) current = null;
                        if (worker == thisThread) worker = null;
                    }
                });
                worker.IsBackground = true;
                worker.SetApartmentState(System.Threading.ApartmentState.STA);
                toStart = worker;
            }
        }
        if (toStart != null)
        {
            toStart.Start();
            ready.WaitOne(5000);
            ready.Dispose();
        }
        Update(message);
    }

    public static void Update(string message)
    {
        BusyIndicatorForm form;
        lock (sync) form = current;
        if (form == null || form.IsDisposed) return;
        try { form.BeginInvoke((MethodInvoker)delegate { if (!form.IsDisposed) form.SetMessage(message); }); }
        catch { }
    }

    public static void SetProgress(int value, string message)
    {
        BusyIndicatorForm form;
        lock (sync) form = current;
        if (form == null || form.IsDisposed) return;
        try { form.BeginInvoke((MethodInvoker)delegate { if (!form.IsDisposed) form.SetProgress(value, message); }); }
        catch { }
    }

    public static void Hide()
    {
        BusyIndicatorForm form;
        lock (sync) { form = current; current = null; }
        if (form == null || form.IsDisposed) return;
        try { form.BeginInvoke((MethodInvoker)delegate { if (!form.IsDisposed) form.Close(); }); }
        catch { }
    }
}

internal sealed class BusyIndicatorForm : Form
{
    private readonly Color dark = Color.FromArgb(18, 22, 27);
    private readonly Color green = Color.FromArgb(111, 213, 133);
    private Label messageLabel;
    private ProgressBar progressBar;

    public BusyIndicatorForm()
    {
        Text = "BlockBase";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(430, 128);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ControlBox = false;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = dark;
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 9.5F);
        Controls.Add(new Label { Text = "BLOCKBASE", Font = new Font("Segoe UI", 10F, FontStyle.Bold), ForeColor = green, AutoSize = true, Location = new Point(20, 17) });
        messageLabel = new Label { Text = "Bitte warten …", Font = new Font("Segoe UI", 9F), ForeColor = Color.White, AutoEllipsis = true, AutoSize = false, Size = new Size(390, 25), Location = new Point(20, 41) };
        Controls.Add(messageLabel);
        progressBar = new ProgressBar { Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 25, Location = new Point(20, 78), Size = new Size(390, 20), Minimum = 0, Maximum = 100 };
        Controls.Add(progressBar);
    }

    public void SetMessage(string message)
    {
        messageLabel.Text = message;
        progressBar.Style = ProgressBarStyle.Marquee;
    }

    public void SetProgress(int value, string message)
    {
        messageLabel.Text = message;
        progressBar.Style = ProgressBarStyle.Continuous;
        progressBar.Value = Math.Max(progressBar.Minimum, Math.Min(progressBar.Maximum, value));
    }
}

internal static class DownloadFileWithProgressHelper
{
    private const int MaximumRedirects = 5;

    public static void Download(Uri uri, string destination, string activity, long maximumBytes, int timeoutMilliseconds)
    {
        ValidateDownloadUri(uri);
        System.Threading.ManualResetEvent completed = new System.Threading.ManualResetEvent(false);
        object requestLock = new object();
        HttpWebRequest activeRequest = null;
        Exception failure = null;
        System.Threading.Thread worker = new System.Threading.Thread(delegate()
        {
            string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".download";
            try
            {
                Uri current = uri;
                HttpWebResponse response = null;
                for (int redirect = 0; redirect <= MaximumRedirects; redirect++)
                {
                    HttpWebRequest request = (HttpWebRequest)WebRequest.Create(current);
                    lock (requestLock) activeRequest = request;
                    request.AllowAutoRedirect = false;
                    request.Timeout = timeoutMilliseconds;
                    request.ReadWriteTimeout = timeoutMilliseconds;
                    request.UserAgent = "BlockBase/1.0 (Minecraft Java mod launcher)";
                    request.Proxy = WebRequest.DefaultWebProxy;
                    try { response = (HttpWebResponse)request.GetResponse(); }
                    catch (WebException ex)
                    {
                        response = ex.Response as HttpWebResponse;
                        if (response == null) throw;
                    }
                    int statusCode = (int)response.StatusCode;
                    if (statusCode >= 300 && statusCode < 400)
                    {
                        string location = response.Headers[HttpResponseHeader.Location];
                        response.Close(); response = null;
                        lock (requestLock) if (activeRequest == request) activeRequest = null;
                        if (String.IsNullOrWhiteSpace(location) || redirect == MaximumRedirects)
                            throw new InvalidDataException("Der Download hat zu viele oder ungültige Weiterleitungen verwendet.");
                        current = new Uri(current, location);
                        ValidateDownloadUri(current);
                        continue;
                    }
                    if (statusCode < 200 || statusCode >= 300)
                    {
                        response.Close(); response = null;
                        throw new WebException("Der Downloadserver antwortete mit HTTP " + statusCode + ".");
                    }
                    break;
                }
                if (response == null) throw new InvalidDataException("Der Downloadserver lieferte keine Datei.");
                using (response)
                {
                    long contentLength = response.ContentLength;
                    if (maximumBytes > 0 && contentLength > maximumBytes)
                        throw new InvalidDataException("Die Datei überschreitet die erlaubte Downloadgröße.");
                    long received = 0, lastReported = 0;
                    byte[] buffer = new byte[64 * 1024];
                    using (Stream input = response.GetResponseStream())
                    using (FileStream output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        int count;
                        while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            received += count;
                            if (maximumBytes > 0 && received > maximumBytes)
                                throw new InvalidDataException("Die Datei überschreitet die erlaubte Downloadgröße.");
                            output.Write(buffer, 0, count);
                            if (contentLength > 0)
                                BusyIndicator.SetProgress((int)Math.Min(100, received * 100L / contentLength), activity + " · " + Math.Min(100, received * 100L / contentLength) + "%");
                            else if (received - lastReported >= 512 * 1024)
                            {
                                BusyIndicator.Update(activity + " · " + (received / 1024).ToString("N0") + " KB");
                                lastReported = received;
                            }
                        }
                        output.Flush();
                    }
                    if (contentLength >= 0 && received != contentLength)
                        throw new InvalidDataException("Der Download wurde unvollständig übertragen.");
                }
                if (File.Exists(destination)) File.Delete(destination);
                File.Move(temporary, destination);
            }
            catch (Exception ex) { failure = ex; }
            finally
            {
                lock (requestLock) activeRequest = null;
                try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
                completed.Set();
            }
        });
        worker.IsBackground = true;
        worker.Start();
        try
        {
            if (!completed.WaitOne(30 * 60 * 1000))
            {
                HttpWebRequest request;
                lock (requestLock) request = activeRequest;
                if (request != null) try { request.Abort(); } catch { }
                completed.WaitOne(5000);
                throw new TimeoutException("Der Download dauerte länger als 30 Minuten.");
            }
            if (failure != null) throw failure;
        }
        finally { if (completed.WaitOne(0)) completed.Dispose(); }
    }

    private static void ValidateDownloadUri(Uri uri)
    {
        if (uri == null || !uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps || uri.Port != 443 || !String.IsNullOrEmpty(uri.UserInfo))
            throw new InvalidDataException("Der Download verwendet keine gültige HTTPS-Adresse.");
        string host = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
        string[] allowed = { "cdn.modrinth.com", "github.com", "raw.githubusercontent.com", "release-assets.githubusercontent.com", "objects.githubusercontent.com", "github-releases.githubusercontent.com", "gitlab.com", "storage.googleapis.com", "maven.minecraftforge.net", "files.minecraftforge.net", "maven.neoforged.net" };
        if (!allowed.Contains(host, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("Der Download wurde zu einem nicht unterstützten Server umgeleitet.");
    }
}

internal sealed class TimeoutWebClient : WebClient
{
    public int Timeout { get; set; }
    protected override WebRequest GetWebRequest(Uri address)
    {
        WebRequest request = base.GetWebRequest(address);
        request.Timeout = Timeout;
        return request;
    }
}

internal sealed class ModrinthHit
{
    public string Id, Title, Description;
    public int Downloads;
    public override string ToString() { return Title + "   ·   " + Downloads.ToString("N0") + " Downloads"; }
}

internal sealed class ModrinthVersion
{
    public string Name, Number, GameVersions, ReleaseType, FileUrl, FileName;
    public Dictionary<string, object> Hashes;
    public DateTime PublishedAt;
}

internal static class ModrinthFileVerifier
{
    public static void VerifyHash(string filePath, Dictionary<string, object> hashes)
    {
        string algorithm = null, expected = null;
        if (hashes != null)
        {
            if (hashes.ContainsKey("sha512") && hashes["sha512"] != null && !String.IsNullOrWhiteSpace(hashes["sha512"].ToString()))
            { algorithm = "sha512"; expected = hashes["sha512"].ToString(); }
            else if (hashes.ContainsKey("sha1") && hashes["sha1"] != null && !String.IsNullOrWhiteSpace(hashes["sha1"].ToString()))
            { algorithm = "sha1"; expected = hashes["sha1"].ToString(); }
        }
        if (expected == null)
        {
            try { if (File.Exists(filePath)) File.Delete(filePath); } catch { }
            throw new InvalidDataException("Für die Modrinth-Datei fehlt eine Prüfsumme.");
        }
        int expectedLength = algorithm == "sha512" ? 128 : 40;
        if (expected.Length != expectedLength || !Regex.IsMatch(expected, "^[0-9a-fA-F]+$"))
        {
            try { if (File.Exists(filePath)) File.Delete(filePath); } catch { }
            throw new InvalidDataException("Modrinth lieferte eine ungültige Prüfsumme.");
        }
        byte[] actual;
        using (HashAlgorithm hash = algorithm == "sha512" ? (HashAlgorithm)SHA512.Create() : SHA1.Create())
        using (FileStream stream = File.OpenRead(filePath)) actual = hash.ComputeHash(stream);
        string hex = BitConverter.ToString(actual).Replace("-", "").ToLowerInvariant();
        if (!String.Equals(hex, expected, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(filePath);
            throw new InvalidDataException("Die heruntergeladene Datei hat die Modrinth-Prüfsumme nicht bestanden.");
        }
    }
}

internal sealed class ModrinthBrowserForm : Form
{
    private readonly Color green = Color.FromArgb(111, 213, 133);
    private readonly Color dark = Color.FromArgb(18, 22, 27);
    private readonly Color panel = Color.FromArgb(29, 35, 42);
    private readonly List<string> gameVersions;
    private TextBox queryBox;
    private ComboBox gameVersionBox;
    private ListBox results;
    private Label description, status, selectedVersionLabel;
    private Button installButton;
    private ModrinthVersion selectedPackVersion;
    public string PackFilePath { get; private set; }

    public ModrinthBrowserForm(List<string> versions)
    {
        gameVersions = versions ?? new List<string>();
        Text = "Modrinth-Modpacks suchen";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(790, 540);
        MinimumSize = new Size(750, 500);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        BackColor = dark;
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 9.5F);

        Controls.Add(new Label { Text = "MODPACKS AUF MODRINTH", Font = new Font("Segoe UI", 15F, FontStyle.Bold), AutoSize = true, Location = new Point(24, 19), ForeColor = green });
        Controls.Add(new Label { Text = "Öffentliche Packs suchen und direkt als BlockBase-Instanz installieren.", Font = new Font("Segoe UI", 9F), AutoSize = true, Location = new Point(26, 50), ForeColor = Color.FromArgb(190, 200, 205) });

        Controls.Add(new Label { Text = "Packname (leer = beliebte Packs)", Font = new Font("Segoe UI", 8F), AutoSize = true, Location = new Point(26, 67), ForeColor = Color.FromArgb(190, 200, 205) });
        queryBox = new TextBox { Location = new Point(25, 83), Size = new Size(500, 30), BackColor = panel, ForeColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
        Controls.Add(queryBox);
        Button search = MakeButton("SUCHEN", Color.FromArgb(54, 65, 72), Color.White, 105, 31);
        search.Location = new Point(535, 82);
        search.Click += delegate { SearchPacks(); };
        Controls.Add(search);
        Controls.Add(new Label { Text = "MC-JAVA-VERSION", Font = new Font("Segoe UI", 7.5F, FontStyle.Bold), AutoSize = true, Location = new Point(649, 67), ForeColor = Color.FromArgb(190, 200, 205) });
        gameVersionBox = new ComboBox { Location = new Point(648, 83), Size = new Size(116, 30), DropDownStyle = ComboBoxStyle.DropDownList, BackColor = panel, ForeColor = Color.White, DropDownHeight = 240, MaxDropDownItems = 14, IntegralHeight = false };
        gameVersionBox.Items.Add("Alle Java-Versionen");
        foreach (string version in gameVersions) gameVersionBox.Items.Add(version);
        if (gameVersionBox.Items.Count > 0) gameVersionBox.SelectedIndex = 0;
        gameVersionBox.SelectedIndexChanged += delegate { if (results.Items.Count > 0) SearchPacks(); };
        Controls.Add(gameVersionBox);

        results = new ListBox { Location = new Point(25, 128), Size = new Size(355, 300), BackColor = panel, ForeColor = Color.White, BorderStyle = BorderStyle.None, IntegralHeight = false, Font = new Font("Segoe UI", 9F) };
        results.SelectedIndexChanged += delegate { LoadSelectedProjectVersions(); };
        Controls.Add(results);

        Panel right = new Panel { Location = new Point(398, 128), Size = new Size(366, 300), BackColor = panel };
        Controls.Add(right);
        right.Controls.Add(new Label { Text = "PACK", Font = new Font("Segoe UI", 8F, FontStyle.Bold), ForeColor = green, AutoSize = true, Location = new Point(18, 16) });
        description = new Label { Text = "Wähle links ein Modpack aus.", Font = new Font("Segoe UI", 9F), ForeColor = Color.White, Location = new Point(18, 42), Size = new Size(330, 118) };
        right.Controls.Add(description);
        right.Controls.Add(new Label { Text = "MODRINTH-VERSION", Font = new Font("Segoe UI", 8F, FontStyle.Bold), ForeColor = green, AutoSize = true, Location = new Point(18, 169) });
        selectedVersionLabel = new Label { Text = "Neueste Version wird automatisch geladen.", Font = new Font("Segoe UI", 9F), ForeColor = Color.White, Location = new Point(18, 193), Size = new Size(330, 30), AutoEllipsis = true };
        right.Controls.Add(selectedVersionLabel);
        installButton = MakeButton("NEUESTE VERSION INSTALLIEREN", green, dark, 330, 43);
        installButton.Location = new Point(18, 238);
        installButton.Enabled = false;
        installButton.Click += delegate { DownloadSelectedPack(); };
        right.Controls.Add(installButton);

        Button fromFile = MakeButton(".MRPACK-DATEI IMPORTIEREN", Color.FromArgb(54, 65, 72), Color.White, 355, 36);
        fromFile.Location = new Point(25, 444);
        fromFile.Click += delegate { ChoosePackFile(); };
        Controls.Add(fromFile);
        status = new Label { Text = "Keine Anmeldung oder API-Key nötig. Die Versionsliste ist auf Minecraft Java gefiltert.", Font = new Font("Segoe UI", 8F), ForeColor = Color.FromArgb(156, 169, 177), AutoSize = true, Location = new Point(26, 495) };
        Controls.Add(status);

        Shown += delegate { SearchPacks(); };
    }

    private Button MakeButton(string text, Color back, Color fore, int width, int height)
    {
        return new Button { Text = text, BackColor = back, ForeColor = fore, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, Size = new Size(width, height), Font = new Font("Segoe UI", 8.5F, FontStyle.Bold) };
    }

    private void SearchPacks()
    {
        AppLog.Info("Modrinth-Modpack-Suche gestartet.");
        try
        {
            BusyIndicator.Show("Suche Modpacks auf Modrinth …");
            Cursor = Cursors.WaitCursor;
            status.Text = "Suche auf Modrinth …";
            Application.DoEvents();
            string gameVersion = gameVersionBox.Text;
            bool anyGameVersion = gameVersion == "Alle Java-Versionen" || String.IsNullOrWhiteSpace(gameVersion);
            string facets = "[[\"project_type:modpack\"]" + (anyGameVersion ? "" : ",[\"versions:" + gameVersion + "\"]") + "]";
            string url = "https://api.modrinth.com/v2/search?query=" + Uri.EscapeDataString(queryBox.Text.Trim()) + "&facets=" + Uri.EscapeDataString(facets) + "&index=downloads&limit=30";
            Dictionary<string, object> data;
            using (TimeoutWebClient client = NewApiClient())
                data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(client.DownloadString(url));
            ArrayList hits = data.ContainsKey("hits") ? data["hits"] as ArrayList : null;
            results.Items.Clear();
            selectedPackVersion = null;
            selectedVersionLabel.Text = "Neueste Version wird automatisch geladen.";
            installButton.Enabled = false;
            if (hits != null)
                foreach (object hitObject in hits)
                {
                    Dictionary<string, object> hit = hitObject as Dictionary<string, object>;
                    if (hit == null) continue;
                    results.Items.Add(new ModrinthHit
                    {
                        Id = GetValue(hit, "project_id"),
                        Title = GetValue(hit, "title", "Modpack"),
                        Description = GetValue(hit, "description", ""),
                        Downloads = ParseInt(GetValue(hit, "downloads", "0"))
                    });
                }
            status.Text = results.Items.Count == 0 ? "Keine Packs für diese Minecraft-Version gefunden." : results.Items.Count + " Packs gefunden. Wähle eins aus, um passende Versionen zu sehen.";
            AppLog.Info("Modrinth-Modpack-Suche abgeschlossen. Ergebnisse: " + results.Items.Count + ".");
        }
        catch (Exception ex) { AppLog.Error("Modrinth-Modpack-Suche fehlgeschlagen", ex); status.Text = "Die Modrinth-Suche ist fehlgeschlagen: " + ex.Message; }
        finally { BusyIndicator.Hide(); Cursor = Cursors.Default; }
    }

    private void LoadSelectedProjectVersions()
    {
        ModrinthHit hit = results.SelectedItem as ModrinthHit;
        selectedPackVersion = null;
        selectedVersionLabel.Text = "Suche neueste Modrinth-Version …";
        installButton.Enabled = false;
        if (hit == null) { description.Text = "Wähle links ein Modpack aus."; return; }
        description.Text = hit.Title + "\r\n\r\n" + hit.Description + "\r\n\r\n" + hit.Downloads.ToString("N0") + " Downloads";
        try
        {
            BusyIndicator.Show("Lade Modpack-Versionen …");
            Cursor = Cursors.WaitCursor;
            status.Text = "Suche neueste Pack-Version …";
            Application.DoEvents();
            string url = "https://api.modrinth.com/v2/project/" + Uri.EscapeDataString(hit.Id) + "/version?include_changelog=false";
            ArrayList versions;
            using (TimeoutWebClient client = NewApiClient())
            {
                object response = new JavaScriptSerializer().DeserializeObject(client.DownloadString(url));
                versions = ToArrayList(response);
                if (versions == null)
                {
                    Dictionary<string, object> apiError = response as Dictionary<string, object>;
                    string detail = apiError == null ? "" : GetValue(apiError, "description", GetValue(apiError, "error", ""));
                    if (detail.Length > 180) detail = detail.Substring(0, 180) + "…";
                    throw new InvalidDataException("Modrinth hat statt einer Versionsliste eine andere Antwort zurückgegeben." + (String.IsNullOrWhiteSpace(detail) ? "" : " " + detail));
                }
            }
            ModrinthVersion newestVersion = null;
            int downloadableVersionCount = 0;
            foreach (object versionObject in versions)
                {
                    Dictionary<string, object> version = versionObject as Dictionary<string, object>;
                    if (version == null) continue;
                    string releaseType = GetValue(version, "version_type", "release");
                    ArrayList supportedGames = version.ContainsKey("game_versions") ? ToArrayList(version["game_versions"]) : null;
                    ArrayList files = version.ContainsKey("files") ? ToArrayList(version["files"]) : null;
                    Dictionary<string, object> file = ChooseMrpackFile(files);
                    if (file == null) continue;
                    downloadableVersionCount++;
                    string gameList = supportedGames == null ? "" : String.Join(", ", supportedGames.Cast<object>().Select(v => v.ToString()).ToArray());
                    DateTime publishedAt;
                    DateTime.TryParse(GetValue(version, "date_published"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out publishedAt);
                    ModrinthVersion candidate = new ModrinthVersion
                    {
                        Name = GetValue(version, "name", hit.Title),
                        Number = GetValue(version, "version_number", "latest"),
                        GameVersions = gameList,
                        ReleaseType = releaseType,
                        FileUrl = GetValue(file, "url"),
                        FileName = GetValue(file, "filename", "pack.mrpack"),
                        Hashes = file.ContainsKey("hashes") ? file["hashes"] as Dictionary<string, object> : null,
                        PublishedAt = publishedAt
                    };
                    if (newestVersion == null || candidate.PublishedAt > newestVersion.PublishedAt)
                        newestVersion = candidate;
                }
            if (newestVersion != null)
            {
                selectedPackVersion = newestVersion;
                selectedVersionLabel.Text = newestVersion.Number + (String.IsNullOrWhiteSpace(newestVersion.ReleaseType) ? "" : "  ·  " + newestVersion.ReleaseType.ToUpperInvariant()) + (String.IsNullOrWhiteSpace(newestVersion.GameVersions) ? "" : "  ·  Minecraft " + newestVersion.GameVersions);
                installButton.Text = "NEUESTE VERSION INSTALLIEREN";
                installButton.Enabled = true;
                status.Text = "Neueste Modrinth-Version „" + newestVersion.Number + "“ ausgewählt.";
            }
            else
            {
                selectedVersionLabel.Text = "Keine Pack-Datei gefunden.";
                installButton.Text = "VERSION INSTALLIEREN";
                string details = versions.Count == 0 ? "Modrinth lieferte für dieses Pack keine Versionen." : downloadableVersionCount == 0 ? "Die Modrinth-Versionen enthalten keine Dateien." : "Pack-Versionen konnten nicht ausgewählt werden.";
                status.Text = details;
            }
        }
        catch (Exception ex) { AppLog.Error("Modrinth-Pack-Versionen konnten nicht geladen werden", ex); status.Text = "Pack-Versionen konnten nicht geladen werden: " + ex.Message; }
        finally { BusyIndicator.Hide(); Cursor = Cursors.Default; }
    }

    private static Dictionary<string, object> ChooseMrpackFile(ArrayList files)
    {
        if (files == null) return null;
        Dictionary<string, object> primaryMrpack = null;
        Dictionary<string, object> firstMrpack = null;
        Dictionary<string, object> primaryZip = null;
        Dictionary<string, object> firstZip = null;
        Dictionary<string, object> primaryOther = null;
        Dictionary<string, object> firstOther = null;
        foreach (object obj in files)
        {
            Dictionary<string, object> file = obj as Dictionary<string, object>;
            if (file == null) continue;
            string fileName = GetValue(file, "filename", "");
            bool primary = file.ContainsKey("primary") && file["primary"] != null && Convert.ToBoolean(file["primary"]);
            if (fileName.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase))
            {
                if (firstMrpack == null) firstMrpack = file;
                if (primary && primaryMrpack == null) primaryMrpack = file;
            }
            else if (fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                if (firstZip == null) firstZip = file;
                if (primary && primaryZip == null) primaryZip = file;
            }
            else
            {
                if (firstOther == null) firstOther = file;
                if (primary && primaryOther == null) primaryOther = file;
            }
        }
        return primaryMrpack ?? firstMrpack ?? primaryZip ?? firstZip ?? primaryOther ?? firstOther;
    }

    private static ArrayList ToArrayList(object value)
    {
        ArrayList existing = value as ArrayList;
        if (existing != null) return existing;
        IList list = value as IList;
        if (list == null) return null;
        ArrayList result = new ArrayList(list.Count);
        foreach (object item in list) result.Add(item);
        return result;
    }

    private void DownloadSelectedPack()
    {
        ModrinthVersion version = selectedPackVersion;
        if (version == null) return;
        AppLog.Info("Modrinth-Modpack-Download gestartet.");
        try
        {
            Uri uri;
            if (!Uri.TryCreate(version.FileUrl, UriKind.Absolute, out uri) || uri.Scheme != Uri.UriSchemeHttps || !uri.Host.Equals("cdn.modrinth.com", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Modrinth hat eine ungültige Pack-Adresse geliefert.");
            if (uri.Port != 443 || !String.IsNullOrEmpty(uri.UserInfo)) throw new InvalidDataException("Modrinth hat eine ungültige Pack-Adresse geliefert.");
            Cursor = Cursors.WaitCursor;
            status.Text = "Lade „" + version.Name + "“ herunter …";
            BusyIndicator.Show("Lade Modpack „" + version.Name + "“ herunter …");
            Application.DoEvents();
            string cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BlockBase", "cache", "downloads");
            Directory.CreateDirectory(cache);
            string fileName = Path.GetFileName(version.FileName);
            if (String.IsNullOrWhiteSpace(fileName) || !fileName.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase)) fileName = "modrinth-pack.mrpack";
            PackFilePath = Path.Combine(cache, Guid.NewGuid().ToString("N") + "-" + fileName);
            DownloadFileWithProgressHelper.Download(uri, PackFilePath, "Modpack-Download", LauncherForm.MaxPackDownloadBytes, 300000);
            ModrinthFileVerifier.VerifyHash(PackFilePath, version.Hashes);
            DialogResult = DialogResult.OK;
            AppLog.Info("Modrinth-Modpack-Download abgeschlossen.");
            Close();
        }
        catch (Exception ex) { AppLog.Error("Modrinth-Modpack-Download fehlgeschlagen", ex); status.Text = "Download fehlgeschlagen: " + ex.Message; }
        finally { BusyIndicator.Hide(); Cursor = Cursors.Default; }
    }

    private void ChoosePackFile()
    {
        using (OpenFileDialog dialog = new OpenFileDialog())
        {
            dialog.Title = "Modrinth-Pack-Datei auswählen";
            dialog.Filter = "Modpacks (*.mrpack;*.zip)|*.mrpack;*.zip|Alle Dateien (*.*)|*.*";
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            PackFilePath = dialog.FileName;
            DialogResult = DialogResult.OK;
            Close();
        }
    }

    private static TimeoutWebClient NewApiClient()
    {
        ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
        TimeoutWebClient client = new TimeoutWebClient();
        client.Timeout = 20000;
        client.Headers[HttpRequestHeader.UserAgent] = "BlockBase/1.0 (Minecraft Java modpack launcher)";
        return client;
    }

    private static int ParseInt(string value)
    {
        int result; return Int32.TryParse(value, out result) ? result : 0;
    }

    private static string GetValue(Dictionary<string, object> data, string key, string fallback = null)
    {
        return data != null && data.ContainsKey(key) && data[key] != null ? data[key].ToString() : fallback;
    }
}

internal sealed class ModrinthModHit
{
    public string Id, Title, Description;
    public int Downloads;
    public override string ToString() { return Title + "   ·   " + Downloads.ToString("N0") + " Downloads"; }
}

internal sealed class ModrinthModVersion
{
    public string Number, FileUrl, FileName, ProjectId, VersionId;
    public DateTime PublishedAt;
    public Dictionary<string, object> Hashes;
}

internal sealed class ModrinthModBrowserForm : Form
{
    private readonly Color green = Color.FromArgb(111, 213, 133);
    private readonly Color dark = Color.FromArgb(18, 22, 27);
    private readonly Color panel = Color.FromArgb(29, 35, 42);
    private readonly GameInstance instance;
    private readonly string gameVersion, loader;
    private TextBox queryBox;
    private ListBox results;
    private Label description, status, versionLabel;
    private Button installButton;
    private bool loadingResults;
    private ModrinthModVersion selectedVersion;

    public ModrinthModBrowserForm(GameInstance target, string minecraftVersion, string modLoader)
    {
        instance = target;
        gameVersion = minecraftVersion;
        loader = modLoader;
        Text = "Modrinth-Mods suchen";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(790, 520);
        MinimumSize = new Size(750, 480);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        BackColor = dark;
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 9.5F);

        Controls.Add(new Label { Text = "MODS AUF MODRINTH", Font = new Font("Segoe UI", 15F, FontStyle.Bold), AutoSize = true, Location = new Point(24, 19), ForeColor = green });
        Controls.Add(new Label { Text = "Passend für Minecraft " + gameVersion + " · " + loader, Font = new Font("Segoe UI", 9F), AutoSize = true, Location = new Point(26, 50), ForeColor = Color.FromArgb(190, 200, 205) });
        Controls.Add(new Label { Text = "Modname suchen", Font = new Font("Segoe UI", 8F), AutoSize = true, Location = new Point(26, 67), ForeColor = Color.FromArgb(190, 200, 205) });
        queryBox = new TextBox { Location = new Point(25, 83), Size = new Size(630, 30), BackColor = panel, ForeColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
        Controls.Add(queryBox);
        Button search = MakeButton("SUCHEN", Color.FromArgb(54, 65, 72), Color.White, 105, 31);
        search.Location = new Point(660, 82);
        search.Click += delegate { SearchMods(); };
        Controls.Add(search);

        results = new ListBox { Location = new Point(25, 128), Size = new Size(355, 286), BackColor = panel, ForeColor = Color.White, BorderStyle = BorderStyle.None, IntegralHeight = false, Font = new Font("Segoe UI", 9F) };
        results.SelectedIndexChanged += delegate { if (!loadingResults) LoadSelectedModVersion(); };
        Controls.Add(results);
        Panel right = new Panel { Location = new Point(398, 128), Size = new Size(366, 286), BackColor = panel };
        Controls.Add(right);
        right.Controls.Add(new Label { Text = "MOD", Font = new Font("Segoe UI", 8F, FontStyle.Bold), ForeColor = green, AutoSize = true, Location = new Point(18, 16) });
        description = new Label { Text = "Wähle links einen Mod aus.", Font = new Font("Segoe UI", 9F), ForeColor = Color.White, Location = new Point(18, 42), Size = new Size(330, 122), AutoEllipsis = true };
        right.Controls.Add(description);
        right.Controls.Add(new Label { Text = "NEUESTE PASSENDE VERSION", Font = new Font("Segoe UI", 8F, FontStyle.Bold), ForeColor = green, AutoSize = true, Location = new Point(18, 169) });
        versionLabel = new Label { Text = "Wird beim Auswählen geladen.", Font = new Font("Segoe UI", 9F), ForeColor = Color.White, Location = new Point(18, 193), Size = new Size(330, 30), AutoEllipsis = true };
        right.Controls.Add(versionLabel);
        installButton = MakeButton("DOWNLOAD & INSTALLIEREN", green, dark, 330, 43);
        installButton.Location = new Point(18, 230);
        installButton.Enabled = false;
        installButton.Click += delegate { DownloadSelectedMod(); };
        right.Controls.Add(installButton);

        status = new Label { Text = "Keine Anmeldung oder API-Key nötig.", Font = new Font("Segoe UI", 8F), ForeColor = Color.FromArgb(156, 169, 177), AutoSize = true, Location = new Point(26, 468) };
        Controls.Add(status);
        Shown += delegate { SearchMods(); };
    }

    private Button MakeButton(string text, Color back, Color fore, int width, int height)
    {
        return new Button { Text = text, BackColor = back, ForeColor = fore, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, Size = new Size(width, height), Font = new Font("Segoe UI", 8.5F, FontStyle.Bold) };
    }

    private void SearchMods()
    {
        AppLog.Info("Modrinth-Mod-Suche gestartet.");
        try
        {
            BusyIndicator.Show("Suche passende Mods auf Modrinth …");
            Cursor = Cursors.WaitCursor;
            status.Text = "Suche passende Mods auf Modrinth …";
            Application.DoEvents();
            string facets = "[[\"project_type:mod\"],[\"versions:" + gameVersion + "\"],[\"categories:" + loader + "\"]]";
            string url = "https://api.modrinth.com/v2/search?query=" + Uri.EscapeDataString(queryBox.Text.Trim()) + "&facets=" + Uri.EscapeDataString(facets) + "&index=downloads&limit=30";
            Dictionary<string, object> data;
            using (TimeoutWebClient client = NewApiClient())
                data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(client.DownloadString(url));
            ArrayList hits = ToArrayList(data != null && data.ContainsKey("hits") ? data["hits"] : null);
            loadingResults = true;
            results.Items.Clear();
            selectedVersion = null;
            versionLabel.Text = "Wird beim Auswählen geladen.";
            installButton.Enabled = false;
            if (hits != null)
                foreach (object hitObject in hits)
                {
                    Dictionary<string, object> hit = hitObject as Dictionary<string, object>;
                    if (hit == null) continue;
                    results.Items.Add(new ModrinthModHit
                    {
                        Id = GetValue(hit, "project_id"),
                        Title = GetValue(hit, "title", "Mod"),
                        Description = GetValue(hit, "description", ""),
                        Downloads = ParseInt(GetValue(hit, "downloads", "0"))
                    });
                }
            loadingResults = false;
            if (results.Items.Count > 0) results.SelectedIndex = 0;
            else status.Text = "Keine passenden Mods gefunden.";
            AppLog.Info("Modrinth-Mod-Suche abgeschlossen. Ergebnisse: " + results.Items.Count + ".");
        }
        catch (Exception ex)
        {
            loadingResults = false;
            AppLog.Error("Modrinth-Mod-Suche fehlgeschlagen", ex);
            status.Text = "Die Modrinth-Suche ist fehlgeschlagen: " + ex.Message;
        }
        finally { BusyIndicator.Hide(); Cursor = Cursors.Default; }
    }

    private void LoadSelectedModVersion()
    {
        ModrinthModHit hit = results.SelectedItem as ModrinthModHit;
        selectedVersion = null;
        installButton.Enabled = false;
        if (hit == null) return;
        description.Text = hit.Title + "\r\n\r\n" + hit.Description + "\r\n\r\n" + hit.Downloads.ToString("N0") + " Downloads";
        versionLabel.Text = "Suche passende Version …";
        try
        {
            BusyIndicator.Show("Lade Mod-Version …");
            Cursor = Cursors.WaitCursor;
            status.Text = "Lade die neueste Version für " + gameVersion + " / " + loader + " …";
            Application.DoEvents();
            string url = "https://api.modrinth.com/v2/project/" + Uri.EscapeDataString(hit.Id) + "/version?game_versions=" + Uri.EscapeDataString("[\"" + gameVersion + "\"]") + "&loaders=" + Uri.EscapeDataString("[\"" + loader + "\"]") + "&include_changelog=false";
            object response;
            using (TimeoutWebClient client = NewApiClient())
                response = new JavaScriptSerializer().DeserializeObject(client.DownloadString(url));
            ArrayList versions = ToArrayList(response);
            if (versions == null)
            {
                Dictionary<string, object> apiError = response as Dictionary<string, object>;
                throw new InvalidDataException(apiError == null ? "Modrinth lieferte keine Versionsliste." : GetValue(apiError, "description", GetValue(apiError, "error", "Modrinth lieferte keine Versionsliste.")));
            }

            ModrinthModVersion newest = null;
            foreach (object versionObject in versions)
            {
                Dictionary<string, object> version = versionObject as Dictionary<string, object>;
                if (version == null) continue;
                ArrayList games = ToArrayList(version.ContainsKey("game_versions") ? version["game_versions"] : null);
                ArrayList loaders = ToArrayList(version.ContainsKey("loaders") ? version["loaders"] : null);
                if (games == null || !games.Cast<object>().Any(v => String.Equals(v.ToString(), gameVersion, StringComparison.OrdinalIgnoreCase))) continue;
                if (loaders == null || !loaders.Cast<object>().Any(v => String.Equals(v.ToString(), loader, StringComparison.OrdinalIgnoreCase))) continue;
                ArrayList files = ToArrayList(version.ContainsKey("files") ? version["files"] : null);
                Dictionary<string, object> file = ChooseJarFile(files);
                if (file == null) continue;
                DateTime published;
                DateTime.TryParse(GetValue(version, "date_published"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out published);
                ModrinthModVersion candidate = new ModrinthModVersion
                {
                    Number = GetValue(version, "version_number", "latest"),
                    ProjectId = hit.Id,
                    VersionId = GetValue(version, "id"),
                    FileUrl = GetValue(file, "url"),
                    FileName = GetValue(file, "filename", "mod.jar"),
                    PublishedAt = published,
                    Hashes = file.ContainsKey("hashes") ? file["hashes"] as Dictionary<string, object> : null
                };
                if (newest == null || candidate.PublishedAt > newest.PublishedAt) newest = candidate;
            }

            if (newest == null)
            {
                versionLabel.Text = "Keine passende .jar-Version gefunden.";
                status.Text = "Für diesen Mod gibt es keine Version für Minecraft " + gameVersion + " mit " + loader + ".";
                return;
            }
            selectedVersion = newest;
            versionLabel.Text = newest.Number;
            installButton.Enabled = true;
            status.Text = "Passende Version „" + newest.Number + "“ ist bereit.";
        }
        catch (Exception ex)
        {
            versionLabel.Text = "Version konnte nicht geladen werden.";
            AppLog.Error("Modrinth-Mod-Version konnte nicht geladen werden", ex);
            status.Text = "Modrinth-Version konnte nicht geladen werden: " + ex.Message;
        }
        finally { BusyIndicator.Hide(); Cursor = Cursors.Default; }
    }

    private void DownloadSelectedMod()
    {
        if (selectedVersion == null) return;
        string temporary = null, backup = null, destination = null;
        bool installed = false, metadataChanged = false;
        List<InstalledModRecord> records = null;
        InstalledModRecord previousRecord = null;
        AppLog.Info("Modrinth-Mod-Download gestartet.");
        try
        {
            Uri uri;
            if (!Uri.TryCreate(selectedVersion.FileUrl, UriKind.Absolute, out uri) || uri.Scheme != Uri.UriSchemeHttps || !uri.Host.Equals("cdn.modrinth.com", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Modrinth hat eine ungültige Download-Adresse geliefert.");
            string fileName = Path.GetFileName(selectedVersion.FileName);
            if (String.IsNullOrWhiteSpace(fileName) || !fileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Die ausgewählte Mod-Version ist keine .jar-Datei.");
            string modsFolder = Path.Combine(instance.Folder, "mods");
            Directory.CreateDirectory(modsFolder);
            destination = Path.Combine(modsFolder, fileName);
            if (File.Exists(destination) && MessageBox.Show("„" + fileName + "“ ist bereits vorhanden. Soll sie ersetzt werden?", "Mod ersetzen", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            Cursor = Cursors.WaitCursor;
            status.Text = "Lade „" + fileName + "“ herunter …";
            BusyIndicator.Show("Lade Mod „" + fileName + "“ herunter …");
            Application.DoEvents();
            temporary = Path.Combine(modsFolder, Guid.NewGuid().ToString("N") + ".download");
            DownloadFileWithProgressHelper.Download(uri, temporary, "Mod-Download", LauncherForm.MaxSingleDownloadBytes, 180000);
            BusyIndicator.Update("Prüfe heruntergeladene Mod-Datei …");
            ModrinthFileVerifier.VerifyHash(temporary, selectedVersion.Hashes);
            if (File.Exists(destination))
            {
                backup = destination + ".blockbase-backup-" + Guid.NewGuid().ToString("N");
                File.Move(destination, backup);
            }
            File.Move(temporary, destination);
            temporary = null;
            installed = true;
            if (!String.IsNullOrWhiteSpace(selectedVersion.ProjectId) && !String.IsNullOrWhiteSpace(selectedVersion.VersionId))
            {
                records = InstalledModMetadata.Load(modsFolder);
                previousRecord = records.FirstOrDefault(r => String.Equals(r.FileName, fileName, StringComparison.OrdinalIgnoreCase));
                InstalledModMetadata.Set(records, new InstalledModRecord { FileName = fileName, ProjectId = selectedVersion.ProjectId, VersionId = selectedVersion.VersionId, VersionNumber = selectedVersion.Number });
                metadataChanged = true;
                InstalledModMetadata.Save(modsFolder, records);
            }
            if (backup != null) { File.Delete(backup); backup = null; }
            AppLog.Info("Modrinth-Mod-Download abgeschlossen.");
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            if (installed && destination != null && File.Exists(destination)) try { File.Delete(destination); } catch { }
            if (backup != null && File.Exists(backup) && destination != null && !File.Exists(destination))
            {
                try { File.Move(backup, destination); backup = null; }
                catch (Exception restoreError) { AppLog.Error("Vorherige Mod-Datei blieb als Sicherheitskopie liegen", restoreError); }
            }
            if (metadataChanged && records != null)
            {
                try { InstalledModMetadata.Remove(records, Path.GetFileName(destination)); if (previousRecord != null) InstalledModMetadata.Set(records, previousRecord); InstalledModMetadata.Save(Path.GetDirectoryName(destination), records); }
                catch (Exception metadataError) { AppLog.Warning("Modrinth-Zuordnung konnte nach einem fehlgeschlagenen Mod-Download nicht zurückgesetzt werden: " + metadataError.GetType().Name); }
            }
            AppLog.Error("Modrinth-Mod konnte nicht installiert werden", ex); status.Text = "Mod konnte nicht installiert werden: " + ex.Message;
        }
        finally
        {
            if (temporary != null) try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
            if (backup != null) AppLog.Warning("Eine vorherige Mod-Datei blieb als Sicherheitskopie liegen: " + Path.GetFileName(backup));
            BusyIndicator.Hide();
            Cursor = Cursors.Default;
        }
    }

    private static Dictionary<string, object> ChooseJarFile(ArrayList files)
    {
        if (files == null) return null;
        Dictionary<string, object> first = null;
        foreach (object value in files)
        {
            Dictionary<string, object> file = value as Dictionary<string, object>;
            if (file == null || !GetValue(file, "filename", "").EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) continue;
            if (first == null) first = file;
            if (file.ContainsKey("primary") && file["primary"] != null && Convert.ToBoolean(file["primary"])) return file;
        }
        return first;
    }

    private static TimeoutWebClient NewApiClient()
    {
        ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
        TimeoutWebClient client = new TimeoutWebClient();
        client.Timeout = 20000;
        client.Headers[HttpRequestHeader.UserAgent] = "BlockBase/1.0 (Minecraft Java mod launcher)";
        return client;
    }

    private static ArrayList ToArrayList(object value)
    {
        ArrayList existing = value as ArrayList;
        if (existing != null) return existing;
        IList list = value as IList;
        if (list == null) return null;
        ArrayList result = new ArrayList(list.Count);
        foreach (object item in list) result.Add(item);
        return result;
    }

    private static int ParseInt(string value)
    {
        int result; return Int32.TryParse(value, out result) ? result : 0;
    }

    private static string GetValue(Dictionary<string, object> data, string key, string fallback = null)
    {
        return data != null && data.ContainsKey(key) && data[key] != null ? data[key].ToString() : fallback;
    }
}
