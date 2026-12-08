using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;

namespace StatForge.App.Shell;

/// <summary>
/// Checks GitHub Releases for a newer StatForge, and for an installed copy downloads the setup, verifies it
/// against the release's SHA256SUMS.txt and runs it silently (Inno Setup upgrades in place and starts the
/// program again). Automatic checks run at startup and every half hour while the program is open, and can be turned off.
/// </summary>
public static partial class Updater
{
    private const string Repo = "ArchitectMag/StatForge";
    private const string LatestApi = $"https://api.github.com/repos/{Repo}/releases/latest";
    public const string ReleasesPage = $"https://github.com/{Repo}/releases";

    public sealed record Release(Version Version, string Tag, string Page, string Notes, string? SetupUrl, string? SetupName, string? SumsUrl);

    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StatForge", "update.txt");

    public static Version Current { get; } = Normalize(Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0, 0));

    /// <summary>True when running from an Inno Setup installation (the uninstaller sits next to the program).</summary>
    public static bool IsInstalled => File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"));

    private static Version Normalize(Version v) => new(v.Major, M(v.Minor), M(v.Build));
    private static int M(int x) => x < 0 ? 0 : x;

    // ---- settings ---------------------------------------------------------------------------------

    private static Dictionary<string, string> Load()
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(SettingsPath))
                foreach (var line in File.ReadAllLines(SettingsPath))
                    if (line.Split('=', 2) is [var k, var v]) d[k.Trim()] = v.Trim();
        }
        catch (IOException) { }
        return d;
    }

    private static void Save(Dictionary<string, string> d)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllLines(SettingsPath, d.Select(kv => $"{kv.Key}={kv.Value}"));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static bool AutoCheck
    {
        get => !Load().TryGetValue("auto", out var v) || v != "0";
        set { var d = Load(); d["auto"] = value ? "1" : "0"; Save(d); }
    }

    // ---- checking ---------------------------------------------------------------------------------

    /// <summary>The latest published release, or null when it is not newer than this program.</summary>
    public static async Task<Release?> CheckAsync(CancellationToken ct = default)
    {
        using var http = Client(TimeSpan.FromSeconds(15));
        using var resp = await http.GetAsync(LatestApi, ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null;   // no release yet
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;
        string tag = root.GetProperty("tag_name").GetString() ?? "";
        if (root.TryGetProperty("draft", out var dr) && dr.GetBoolean()) return null;
        if (root.TryGetProperty("prerelease", out var pr) && pr.GetBoolean()) return null;
        if (ParseVersion(tag) is not { } version || version <= Current) return null;

        string? setupUrl = null, setupName = null, sumsUrl = null;
        if (root.TryGetProperty("assets", out var assets))
            foreach (var a in assets.EnumerateArray())
            {
                string name = a.GetProperty("name").GetString() ?? "";
                string url = a.GetProperty("browser_download_url").GetString() ?? "";
                if (SetupName().IsMatch(name)) { setupUrl = url; setupName = name; }
                else if (name.StartsWith("SHA256SUMS", StringComparison.OrdinalIgnoreCase)) sumsUrl = url;
            }
        return new Release(version, tag, root.TryGetProperty("html_url", out var h) ? h.GetString() ?? ReleasesPage : ReleasesPage,
            root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "", setupUrl, setupName, sumsUrl);
    }

    public static Version? ParseVersion(string tag)
    {
        var m = VersionRx().Match(tag);
        return m.Success && Version.TryParse(m.Value, out var v) ? Normalize(v) : null;
    }

    [GeneratedRegex(@"\d+\.\d+(\.\d+)?")] private static partial Regex VersionRx();
    [GeneratedRegex(@"^StatForge-Setup-.*win-x64\.exe$", RegexOptions.IgnoreCase)] private static partial Regex SetupName();

    private static HttpClient Client(TimeSpan timeout)
    {
        var http = new HttpClient { Timeout = timeout };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"StatForge-Updater/{Current}");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return http;
    }

    /// <summary>How often a running StatForge looks for a new release.</summary>
    public static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(30);

    private static System.Windows.Threading.DispatcherTimer? _timer;
    private static bool _prompting;
    /// <summary>Versions already offered in this session (after "Later" they are not offered again until restart).</summary>
    private static readonly HashSet<Version> Offered = [];

    /// <summary>
    /// Called once after the main window opens: checks right away and then every <see cref="PollInterval"/> while the
    /// program runs, so a release published during a session is announced without a restart. Silent when offline,
    /// when automatic checks are off, or for a skipped version.
    /// </summary>
    public static async void StartupCheck(Window owner)
    {
        if (_timer == null)
        {
            _timer = new System.Windows.Threading.DispatcherTimer { Interval = PollInterval };
            _timer.Tick += (_, _) => AutomaticCheck(owner);
            owner.Closed += (_, _) => _timer?.Stop();
            _timer.Start();
        }
        await Task.Delay(TimeSpan.FromSeconds(1));   // let the main window finish drawing first
        AutomaticCheck(owner);
    }

    private static async void AutomaticCheck(Window owner)
    {
        if (_prompting || !AutoCheck) return;
        try
        {
            var release = await CheckAsync();
            var d = Load();
            d["last"] = DateTime.UtcNow.ToString("o");
            Save(d);
            if (release == null || Offered.Contains(release.Version) || d.TryGetValue("skip", out var skip) && skip == release.Version.ToString()) return;
            if (!owner.IsLoaded || _prompting) return;
            // Do not interrupt a dialog the user is working in; try again on the next tick.
            if (owner.OwnedWindows.Cast<Window>().Any(w => w.IsVisible)) return;
            Offered.Add(release.Version);
            Prompt(owner, release);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or IOException or KeyNotFoundException or InvalidOperationException)
        {
            // Offline or GitHub unreachable: an automatic check stays silent.
        }
    }

    /// <summary>Help > Check for Updates.</summary>
    public static async void ManualCheck(Window owner)
    {
        Release? release;
        try { release = await CheckAsync(); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            MessageBox.Show(owner, Loc.T($"Could not check for updates:\n{ex.Message}", $"Güncellemeler denetlenemedi:\n{ex.Message}"),
                Loc.T("Check for Updates", "Güncellemeleri Denetle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var d = Load(); d["last"] = DateTime.UtcNow.ToString("o"); d.Remove("skip"); Save(d);
        if (release == null)
        {
            var r = MessageBox.Show(owner,
                Loc.T($"You are using the latest version of StatForge ({Current}).\n\nCheck for updates automatically?",
                      $"StatForge'un en güncel sürümünü kullanıyorsunuz ({Current}).\n\nGüncellemeler otomatik denetlensin mi?"),
                Loc.T("Check for Updates", "Güncellemeleri Denetle"), MessageBoxButton.YesNo, MessageBoxImage.Information,
                AutoCheck ? MessageBoxResult.Yes : MessageBoxResult.No);
            AutoCheck = r == MessageBoxResult.Yes;
            return;
        }
        Prompt(owner, release);
    }

    // ---- prompt, download, install ------------------------------------------------------------------

    private static void Prompt(Window owner, Release release)
    {
        _prompting = true;
        try { PromptCore(owner, release); }
        finally { _prompting = false; }
    }

    private static void PromptCore(Window owner, Release release)
    {
        bool canInstall = IsInstalled && release.SetupUrl != null;
        var w = new Window
        {
            Owner = owner, Title = Loc.T("StatForge Update", "StatForge Güncellemesi"), Width = 560, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize,
        };
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock
        {
            Text = Loc.T($"StatForge {release.Version} is available. You have {Current}.", $"StatForge {release.Version} kullanılabilir. Kurulu sürüm: {Current}."),
            FontWeight = FontWeights.SemiBold, FontSize = 14, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8),
        });
        if (!string.IsNullOrWhiteSpace(release.Notes))
            panel.Children.Add(new TextBox
            {
                Text = release.Notes.Trim(), IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 220,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 0, 0, 8),
            });
        panel.Children.Add(new TextBlock
        {
            Text = canInstall
                ? Loc.T("The update is downloaded and checked, StatForge closes (you are asked to save unsaved work) and the new version is installed and started.",
                        "Güncelleme indirilip doğrulanır, StatForge kapanır (kaydedilmemiş çalışmalar için sorulur) ve yeni sürüm kurulup başlatılır.")
                : Loc.T("This copy was not installed with the setup program (portable or development build). Download the new version from the releases page.",
                        "Bu kopya kurulum programıyla kurulmamış (taşınabilir veya geliştirme sürümü). Yeni sürümü sürümler sayfasından indirin."),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8),
        });
        var progress = new ProgressBar { Height = 14, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 4) };
        var status = new TextBlock { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 8) };
        panel.Children.Add(progress);
        panel.Children.Add(status);
        var auto = new CheckBox { Content = Loc.T("Check for updates automatically", "Güncellemeleri otomatik denetle"), IsChecked = AutoCheck, Margin = new Thickness(0, 4, 0, 12) };
        auto.Click += (_, _) => AutoCheck = auto.IsChecked == true;
        panel.Children.Add(auto);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        Button Btn(string text, bool isDefault = false) => new() { Content = text, MinWidth = 96, Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(10, 3, 10, 3), IsDefault = isDefault };
        var update = Btn(canInstall ? Loc.T("Update Now", "Şimdi Güncelle") : Loc.T("Open Releases Page", "Sürümler Sayfasını Aç"), true);
        var skip = Btn(Loc.T("Skip This Version", "Bu Sürümü Atla"));
        var later = Btn(Loc.T("Later", "Daha Sonra"));
        later.IsCancel = true;
        buttons.Children.Add(update); buttons.Children.Add(skip); buttons.Children.Add(later);
        panel.Children.Add(buttons);
        w.Content = panel;

        var cts = new CancellationTokenSource();
        w.Closed += (_, _) => cts.Cancel();
        skip.Click += (_, _) => { var d = Load(); d["skip"] = release.Version.ToString(); Save(d); w.Close(); };
        later.Click += (_, _) => w.Close();
        update.Click += async (_, _) =>
        {
            if (!canInstall) { OpenUrl(release.Page); w.Close(); return; }
            update.IsEnabled = skip.IsEnabled = false;
            progress.Visibility = status.Visibility = Visibility.Visible;
            try
            {
                var p = new Progress<double>(f => { progress.Value = f * 100; status.Text = Loc.T($"Downloading… {f:P0}", $"İndiriliyor… {f:P0}"); });
                string setup = await DownloadAsync(release, p, cts.Token);
                status.Text = Loc.T("Closing StatForge to install the update…", "Güncellemeyi kurmak için StatForge kapatılıyor…");
                w.Close();
                Install(owner, setup);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException)
            {
                update.IsEnabled = skip.IsEnabled = true;
                progress.Visibility = Visibility.Collapsed;
                status.Text = Loc.T($"The update failed: {ex.Message}", $"Güncelleme başarısız: {ex.Message}");
            }
        };
        w.ShowDialog();
    }

    /// <summary>Downloads the setup to %TEMP% and checks its SHA-256 against the release's SHA256SUMS.txt.</summary>
    private static async Task<string> DownloadAsync(Release release, IProgress<double> progress, CancellationToken ct)
    {
        using var http = Client(TimeSpan.FromMinutes(30));
        string? expected = null;
        if (release.SumsUrl != null)
        {
            string sums = await http.GetStringAsync(release.SumsUrl, ct);
            expected = sums.Split('\n')
                .Where(l => l.Contains(release.SetupName!, StringComparison.OrdinalIgnoreCase))
                .Select(l => Regex.Match(l, "[0-9a-fA-F]{64}").Value).FirstOrDefault(h => h.Length == 64);
        }
        if (expected == null) throw new InvalidDataException(Loc.T("the release has no checksum for the setup file.", "sürümde kurulum dosyasının sağlama toplamı yok."));

        string dir = Path.Combine(Path.GetTempPath(), "StatForge-Update");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, release.SetupName!);
        using (var resp = await http.GetAsync(release.SetupUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? -1;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(path);
            var buf = new byte[81920];
            long done = 0;
            int n;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                done += n;
                if (total > 0) progress.Report((double)done / total);
            }
        }
        string actual;
        await using (var fs = File.OpenRead(path)) actual = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct));
        if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(path);
            throw new InvalidDataException(Loc.T("the downloaded file does not match its checksum. It was deleted.", "indirilen dosya sağlama toplamıyla eşleşmiyor. Dosya silindi."));
        }
        return path;
    }

    /// <summary>Closes the program (with the usual save prompts) and runs the setup silently; it restarts StatForge when done.</summary>
    private static void Install(Window owner, string setup)
    {
        bool closed = false;
        owner.Closed += (_, _) => closed = true;
        owner.Close();
        if (!closed) return;   // the user cancelled closing (unsaved work)
        Process.Start(new ProcessStartInfo(setup, "/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS") { UseShellExecute = true });
        Application.Current.Shutdown();
    }

    public static void OpenUrl(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
}
