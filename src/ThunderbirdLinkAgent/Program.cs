using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using System.Net.Http;
using System.Security.Cryptography;

namespace ThunderbirdLinkAgent;

internal static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new AgentContext(AgentSettings.Load()));
    }
}

internal sealed class AgentSettings
{
    public string ServerAddress { get; set; } = "http://192.168.1.10:9876";
    public string DeviceId { get; set; } = "PC-BUREAU";
    public string Token { get; set; } = "";
    public string BrowserPath { get; set; } = "";
    public bool StartWithWindows { get; set; } = true;
    public bool AutomaticUpdateCheck { get; set; } = true;
    public string LastUpdateCheckUtc { get; set; } = "";

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "ThunderbirdLinkAgent", "settings.json");

    public static AgentSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AgentSettings>(File.ReadAllText(FilePath)) ?? new();
        }
        catch { }
        return new();
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}

internal sealed class AgentContext : ApplicationContext
{
    private readonly AgentSettings _settings;
    private readonly NotifyIcon _tray;
    private readonly ToolStripMenuItem _statusItem;
    private readonly LinkClient _client;
    private SettingsForm? _form;
    private Icon? _currentIcon;
    private readonly UpdateService _updater = new();
    private static readonly string AgentVersion = typeof(AgentContext).Assembly.GetName().Version?.ToString(3) ?? "inconnue";

    public AgentContext(AgentSettings settings)
    {
        _settings = settings;

        _statusItem = new ToolStripMenuItem("État : démarrage…") { Enabled = false };
        var menu = new ContextMenuStrip();
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Paramètres", null, (_, _) => ShowSettings());
        menu.Items.Add("Reconnecter", null, async (_, _) => await _client.ReconnectNow());
        menu.Items.Add("Rechercher une mise à jour", null, async (_, _) => await CheckForUpdates(true));
        menu.Items.Add("Tester l'ouverture", null, (_, _) => LinkClient.OpenUrl("https://www.google.fr", _settings.BrowserPath));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quitter", null, (_, _) => ExitThread());

        _currentIcon = StatusIcon.Create(Color.DarkOrange);
        _tray = new NotifyIcon
        {
            Icon = _currentIcon,
            Text = "TLink v" + AgentVersion + " | démarrage",
            ContextMenuStrip = menu,
            Visible = true
        };
        _tray.DoubleClick += (_, _) => ShowSettings();

        _client = new LinkClient(_settings, UpdateStatus);
        StartupManager.SetEnabled(_settings.StartWithWindows);
        _client.Start();
        if (_settings.AutomaticUpdateCheck)
            _ = CheckForUpdates(false);

        if (string.IsNullOrWhiteSpace(_settings.Token))
            ShowSettings();
    }

    private void UpdateStatus(string value, Color color)
    {
        if (_tray.ContextMenuStrip?.IsDisposed == false)
        {
            _statusItem.Text = "État : " + value;
            _tray.Text = "TLink v" + AgentVersion + " | " + value;

            var newIcon = StatusIcon.Create(color);
            var oldIcon = _currentIcon;
            _currentIcon = newIcon;
            _tray.Icon = newIcon;
            oldIcon?.Dispose();
        }
    }

    private async Task CheckForUpdates(bool manual)
    {
        try
        {
            var release = await _updater.GetLatestReleaseAsync();
            _settings.LastUpdateCheckUtc = DateTime.UtcNow.ToString("O");
            _settings.Save();
            if (release is null || !Version.TryParse(release.Version.TrimStart('v'), out var latest) ||
                !Version.TryParse(Application.ProductVersion.Split('+')[0], out var current) || latest <= current)
            {
                if (manual) MessageBox.Show("Aucune mise à jour disponible.", "Thunderbird Link Agent");
                return;
            }
            var answer = MessageBox.Show($"La version {latest} est disponible (version actuelle : {current}).\nVoulez-vous la télécharger et l'installer maintenant ?", "Mise à jour Thunderbird Link Agent", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
            if (answer != DialogResult.Yes) return;
            var exe = await _updater.DownloadAsync(release);
            UpdateService.LaunchInstaller(exe);
            ExitThread();
        }
        catch (Exception ex)
        {
            if (manual) MessageBox.Show("La recherche de mise à jour a échoué : " + ex.Message, "Thunderbird Link Agent", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void ShowSettings()
    {
        if (_form is { IsDisposed: false })
        {
            _form.Activate();
            return;
        }

        _form = new SettingsForm(_settings, async () =>
        {
            _settings.Save();
            await _client.ReconnectNow();
        });
        _form.Show();
    }

    protected override void ExitThreadCore()
    {
        _client.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        _currentIcon?.Dispose();
        base.ExitThreadCore();
    }
}

internal static class StatusIcon
{
    public static Icon Create(Color statusColor)
    {
        using var bitmap = new Bitmap(64, 64);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            using var screenBrush = new SolidBrush(Color.FromArgb(35, 43, 55));
            using var screenPen = new Pen(Color.White, 4);
            g.FillRoundedRectangle(screenBrush, new Rectangle(7, 7, 50, 39), 7);
            g.DrawRoundedRectangle(screenPen, new Rectangle(7, 7, 50, 39), 7);

            using var innerBrush = new SolidBrush(Color.FromArgb(70, 125, 180));
            g.FillRectangle(innerBrush, 13, 13, 38, 27);

            using var standPen = new Pen(Color.White, 4);
            g.DrawLine(standPen, 32, 46, 32, 53);
            g.DrawLine(standPen, 22, 55, 42, 55);

            using var badgePen = new Pen(Color.White, 3);
            using var badgeBrush = new SolidBrush(statusColor);
            g.FillEllipse(badgeBrush, 39, 38, 22, 22);
            g.DrawEllipse(badgePen, 39, 38, 22, 22);
        }

        IntPtr hIcon = bitmap.GetHicon();
        try
        {
            using var temporary = Icon.FromHandle(hIcon);
            return (Icon)temporary.Clone();
        }
        finally
        {
            NativeMethods.DestroyIcon(hIcon);
        }
    }
}

internal static class NativeMethods
{
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DestroyIcon(IntPtr hIcon);
}

internal static class GraphicsExtensions
{
    public static void FillRoundedRectangle(this Graphics graphics, Brush brush, Rectangle bounds, int radius)
    {
        using var path = RoundedRect(bounds, radius);
        graphics.FillPath(brush, path);
    }

    public static void DrawRoundedRectangle(this Graphics graphics, Pen pen, Rectangle bounds, int radius)
    {
        using var path = RoundedRect(bounds, radius);
        graphics.DrawPath(pen, path);
    }

    private static GraphicsPath RoundedRect(Rectangle bounds, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

internal sealed class LinkClient : IDisposable
{
    private readonly AgentSettings _settings;
    private readonly Action<string, Color> _status;
    private readonly CancellationTokenSource _stop = new();
    private ClientWebSocket? _activeSocket;
    private Task? _worker;

    public LinkClient(AgentSettings settings, Action<string, Color> status)
    {
        _settings = settings;
        _status = status;
    }

    public void Start() => _worker ??= Task.Run(RunAsync);

    public async Task ReconnectNow()
    {
        try { _activeSocket?.Abort(); } catch { }
        await Task.Delay(100);
    }

    private async Task RunAsync()
    {
        var waitSeconds = 2;
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(_settings.Token))
                {
                    _status("configuration requise", Color.DarkOrange);
                    await Task.Delay(2000, _stop.Token);
                    continue;
                }

                if (!Uri.TryCreate(_settings.ServerAddress.Trim(), UriKind.Absolute, out var baseUri))
                    throw new InvalidOperationException("Adresse serveur invalide.");

                var wsUri = new UriBuilder(baseUri)
                {
                    Scheme = baseUri.Scheme == "https" ? "wss" : "ws",
                    Path = "/agent/ws",
                    Query = "",
                    Fragment = ""
                }.Uri;

                _status("connexion…", Color.DarkOrange);
                using var socket = new ClientWebSocket();
                _activeSocket = socket;
                socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
                await socket.ConnectAsync(wsUri, _stop.Token);

                var auth = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    type = "auth",
                    device_id = _settings.DeviceId,
                    token = _settings.Token
                });
                await socket.SendAsync(new ArraySegment<byte>(auth), WebSocketMessageType.Text, true, _stop.Token);

                var authBuffer = new byte[2048];
                var authResult = await socket.ReceiveAsync(new ArraySegment<byte>(authBuffer), _stop.Token);
                using (var authJson = JsonDocument.Parse(authBuffer.AsMemory(0, authResult.Count)))
                {
                    if (!authJson.RootElement.TryGetProperty("type", out var type) || type.GetString() != "connected")
                        throw new InvalidOperationException("Authentification refusée.");
                }

                waitSeconds = 2;
                _status("connecté", Color.ForestGreen);
                await ReceiveMessages(socket, _stop.Token);
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                _status("déconnecté — reconnexion", Color.IndianRed);
                try { await Task.Delay(TimeSpan.FromSeconds(waitSeconds), _stop.Token); } catch { }
                waitSeconds = Math.Min(waitSeconds * 2, 30);
            }
        }
    }

    private async Task ReceiveMessages(ClientWebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[8192];
        while (socket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
        {
            using var stream = new MemoryStream();
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken);
                if (result.MessageType == WebSocketMessageType.Close)
                    return;
                stream.Write(buffer, 0, result.Count);
            } while (!result.EndOfMessage);

            if (result.MessageType != WebSocketMessageType.Text)
                continue;

            using var message = JsonDocument.Parse(stream.ToArray());
            var root = message.RootElement;
            if (root.TryGetProperty("type", out var type) && type.GetString() == "open_url" &&
                root.TryGetProperty("url", out var urlElement) && urlElement.GetString() is string url)
            {
                OpenUrl(url, _settings.BrowserPath);
            }
            else if (root.TryGetProperty("type", out type) && type.GetString() == "open_attachment" &&
                     root.TryGetProperty("attachment_id", out var attachmentElement) &&
                     attachmentElement.GetString() is string attachmentId)
            {
                await DownloadAndOpenAttachmentAsync(attachmentId, cancellationToken);
            }
        }
    }

    private static readonly HttpClient AttachmentHttp = new() { Timeout = TimeSpan.FromMinutes(3) };

    private async Task DownloadAndOpenAttachmentAsync(string attachmentId, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(_settings.ServerAddress.Trim(), UriKind.Absolute, out var baseUri)) return;
        var downloadUri = new UriBuilder(baseUri) { Path = "/api/attachments/" + Uri.EscapeDataString(attachmentId), Query = "", Fragment = "" }.Uri;
        using var request = new HttpRequestMessage(HttpMethod.Get, downloadUri);
        request.Headers.Add("X-Device-Id", _settings.DeviceId);
        request.Headers.Add("X-Device-Token", _settings.Token);
        using var response = await AttachmentHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        var suppliedName = response.Content.Headers.ContentDisposition?.FileNameStar ?? response.Content.Headers.ContentDisposition?.FileName ?? "piece-jointe";
        suppliedName = suppliedName.Trim('"');
        var safeName = Path.GetFileName(suppliedName);
        foreach (var invalid in Path.GetInvalidFileNameChars()) safeName = safeName.Replace(invalid, '_');
        if (string.IsNullOrWhiteSpace(safeName)) safeName = "piece-jointe";
        var folder = Path.Combine(Path.GetTempPath(), "ThunderbirdLinkAgent", "Attachments");
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, Guid.NewGuid().ToString("N") + "_" + safeName);
        await using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await response.Content.CopyToAsync(output, cancellationToken);
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            _ = Task.Run(async () => { await Task.Delay(TimeSpan.FromHours(24)); try { File.Delete(target); } catch { } });
        }
        catch { try { File.Delete(target); } catch { } throw; }
    }
        }
    }

    public static void OpenUrl(string value, string browserPath)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return;

        try
        {
            if (!string.IsNullOrWhiteSpace(browserPath) && File.Exists(browserPath))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = browserPath,
                    Arguments = "\"" + uri.AbsoluteUri.Replace("\"", "") + "\"",
                    UseShellExecute = false
                });
            }
            else
            {
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            }
        }
        catch { }
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _activeSocket?.Abort(); } catch { }
        try { _worker?.Wait(1000); } catch { }
        _activeSocket?.Dispose();
        _stop.Dispose();
    }
}

internal sealed class SettingsForm : Form
{
    private readonly AgentSettings _settings;
    private readonly Func<Task> _save;
    private readonly UpdateService _updater = new();
    private readonly TextBox _server = new();
    private readonly TextBox _device = new();
    private readonly TextBox _token = new();
    private readonly TextBox _browser = new();
    private readonly Label _versionInfo = new() { AutoSize = true, Text = "Vérification de la version disponible…" };
    private readonly Button _checkVersion = new() { Text = "Vérifier", AutoSize = true };
    private readonly CheckBox _startup = new() { Text = "Démarrer automatiquement avec Windows", AutoSize = true };
    private readonly CheckBox _updates = new() { Text = "Rechercher automatiquement les mises à jour", AutoSize = true };

    public SettingsForm(AgentSettings settings, Func<Task> save)
    {
        _settings = settings;
        _save = save;
        Text = "Thunderbird Link Agent — Paramètres";
        Width = 680;
        Height = 410;
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;

        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(14),
            ColumnCount = 2,
            RowCount = 8
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 165));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Controls.Add(table);

        AddRow(table, 0, "Adresse Link Manager", _server);
        AddRow(table, 1, "Identifiant du PC", _device);
        AddRow(table, 2, "Jeton individuel", _token);
        AddRow(table, 3, "Navigateur (facultatif)", _browser);

        _token.UseSystemPasswordChar = true;
        _server.Text = settings.ServerAddress;
        _device.Text = settings.DeviceId;
        _token.Text = settings.Token;
        _browser.Text = settings.BrowserPath;
        _startup.Checked = settings.StartWithWindows;
        _updates.Checked = settings.AutomaticUpdateCheck;
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        table.Controls.Add(_startup, 1, 4);
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        table.Controls.Add(_updates, 1, 5);

        var versionPanel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
        versionPanel.Controls.Add(_versionInfo);
        versionPanel.Controls.Add(_checkVersion);
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        table.Controls.Add(new Label { Text = "Version", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 6);
        table.Controls.Add(versionPanel, 1, 6);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        var saveButton = new Button { Text = "Enregistrer", AutoSize = true };
        var closeButton = new Button { Text = "Fermer", AutoSize = true };
        buttons.Controls.Add(saveButton);
        buttons.Controls.Add(closeButton);
        table.Controls.Add(buttons, 1, 7);

        saveButton.Click += async (_, _) =>
        {
            settings.ServerAddress = _server.Text.Trim().TrimEnd('/');
            settings.DeviceId = _device.Text.Trim();
            settings.Token = _token.Text.Trim();
            settings.BrowserPath = _browser.Text.Trim();
            settings.StartWithWindows = _startup.Checked;
            settings.AutomaticUpdateCheck = _updates.Checked;
            StartupManager.SetEnabled(settings.StartWithWindows);
            await _save();
            MessageBox.Show("Paramètres enregistrés.", "Thunderbird Link Agent");
        };
        closeButton.Click += (_, _) => Close();
        _checkVersion.Click += async (_, _) => await RefreshVersionInfo();
        Shown += async (_, _) => await RefreshVersionInfo();
    }

    private async Task RefreshVersionInfo()
    {
        _checkVersion.Enabled = false;
        _versionInfo.Text = "Recherche…";
        try
        {
            var installed = typeof(SettingsForm).Assembly.GetName().Version?.ToString(3) ?? "inconnue";
            var release = await _updater.GetLatestReleaseAsync();
            if (release is null || !Version.TryParse(release.Version.TrimStart('v'), out var latest))
            {
                _versionInfo.Text = $"Installée : {installed} — aucune version publiée";
                return;
            }

            var current = Version.TryParse(installed, out var parsed) ? parsed : new Version(0, 0);
            _versionInfo.Text = latest > current
                ? $"Installée : {installed} — disponible : {latest}"
                : $"Installée : {installed} — à jour";
        }
        catch
        {
            var installed = typeof(SettingsForm).Assembly.GetName().Version?.ToString(3) ?? "inconnue";
            _versionInfo.Text = $"Installée : {installed} — vérification impossible";
        }
        finally
        {
            _checkVersion.Enabled = true;
        }
    }

    private static void AddRow(TableLayoutPanel table, int row, string label, Control control)
    {
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        table.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
        control.Dock = DockStyle.Fill;
        table.Controls.Add(control, 1, row);
    }
}

internal static class StartupManager
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "ThunderbirdLinkAgent";

    public static void SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true)
                ?? Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            if (enabled)
                key.SetValue(ValueName, "\"" + Application.ExecutablePath + "\"");
            else
                key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch { }
    }
}

internal sealed class UpdateService
{
    private const string LatestReleaseApi = "https://api.github.com/repos/aumoste/ThunderbirdLink/releases/latest";
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient();
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ThunderbirdLinkAgent/0.3.0");
        client.Timeout = TimeSpan.FromMinutes(5);
        return client;
    }

    public sealed record ReleaseInfo(string Version, string DownloadUrl, string? Sha256);

    public async Task<ReleaseInfo?> GetLatestReleaseAsync()
    {
        using var response = await Http.GetAsync(LatestReleaseApi);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        var tag = root.GetProperty("tag_name").GetString() ?? "";
        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            var name = asset.GetProperty("name").GetString() ?? "";
            var url = asset.GetProperty("browser_download_url").GetString() ?? "";
            if (name.Equals("ThunderbirdLinkAgent-win-x64.exe", StringComparison.OrdinalIgnoreCase) &&
                Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.Host == "github.com")
            {
                string? digest = null;
                if (asset.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String)
                    digest = d.GetString()?.Replace("sha256:", "", StringComparison.OrdinalIgnoreCase);
                return new ReleaseInfo(tag, url, digest);
            }
        }
        throw new InvalidOperationException("Le fichier d'installation Windows est absent de la dernière publication GitHub.");
    }

    public async Task<string> DownloadAsync(ReleaseInfo release)
    {
        var path = Path.Combine(Path.GetTempPath(), "ThunderbirdLinkAgent-update.exe");
        var bytes = await Http.GetByteArrayAsync(release.DownloadUrl);
        if (!string.IsNullOrWhiteSpace(release.Sha256))
        {
            var actual = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(actual), Encoding.ASCII.GetBytes(release.Sha256.ToLowerInvariant())))
                throw new InvalidOperationException("La vérification SHA-256 du téléchargement a échoué.");
        }
        await File.WriteAllBytesAsync(path, bytes);
        return path;
    }

    public static void LaunchInstaller(string downloadedExe)
    {
        var currentExe = Application.ExecutablePath;
        var scriptPath = Path.Combine(Path.GetTempPath(), "ThunderbirdLinkAgent-update.ps1");
        var script = "$ErrorActionPreference='Stop'\n" +
            "$source='" + downloadedExe.Replace("'", "''") + "'\n" +
            "$target='" + currentExe.Replace("'", "''") + "'\n" +
            "Start-Sleep -Seconds 2\n" +
            "Copy-Item -LiteralPath $source -Destination $target -Force\n" +
            "Start-Process -FilePath $target\n" +
            "Remove-Item -LiteralPath $source -Force -ErrorAction SilentlyContinue\n" +
            "Remove-Item -LiteralPath $MyInvocation.MyCommand.Path -Force -ErrorAction SilentlyContinue\n";
        File.WriteAllText(scriptPath, script, Encoding.UTF8);
        Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + scriptPath + "\"") { UseShellExecute = false, CreateNoWindow = true });
    }
}

