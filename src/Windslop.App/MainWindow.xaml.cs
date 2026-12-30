using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using Windslop.Core;

namespace Windslop.App;

/// <summary>
/// The app window. It hosts the UI from wwwroot in WebView2 and answers its messages:
///   UI -> host: { type: "hello" } | { type: "acceptTerms" } | { type: "scan" } | { type: "scanAdmin" } | { type: "rendered" }
///             | { type: "feedback", action: "preview" | "copy" | "save" | "post" | "email", request } | { type: "open", link }
///             | { type: "update", action: "check" | "install" | "auto", on }
///   host -> UI: { type: "state", state, terms, forced } | { type: "progress", label } | { type: "result", scan }
///             | { type: "cancelled" } | { type: "error", message } | { type: "feedback", action, ok, message, title, markdown }
///             | { type: "update", status, version, canInstall, message, percent }
/// Scanning is read-only. The window itself never runs as administrator, and it sends nothing about the PC anywhere:
/// a feedback note is text the person reads; "post" only opens the project's feedback form in their own browser, and
/// "email" only opens a new message to the project in their own mail program. The one thing the window does online is
/// look for a new version of Windslop (see Updates), when the person asks or after they switched that on.
/// </summary>
public partial class MainWindow : Window
{
    const string Host = "windslop.example";

    readonly Options _options = Options.Parse(Environment.GetCommandLineArgs().Skip(1).ToArray());
    readonly string _settingsFile = SettingsFile.DefaultPath;
    readonly UpdateClient _updates = new(AppVersion.Current);
    Settings _settings = new();
    string? _scanJson;
    Release? _newer;
    bool _busy, _updating, _autoChecked;

    public MainWindow()
    {
        InitializeComponent();
        if (_options.Width is int w) Width = w;
        if (_options.Height is int h) Height = h;
        SourceInitialized += (_, _) => UseDarkTitleBar();
        Loaded += async (_, _) => await StartAsync();
        Loaded += async (_, _) => await ClearUpdateDownloadsAsync();
    }

    async Task StartAsync()
    {
        try
        {
            var dataDir = _options.DataDir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Windslop", "WebView2");
            Web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(0x0D, 0x11, 0x17);
            var environment = await CoreWebView2Environment.CreateAsync(null, dataDir);
            await Web.EnsureCoreWebView2Async(environment);
        }
        catch (Exception e) when (e is WebView2RuntimeNotFoundException or COMException or UnauthorizedAccessException or IOException)
        {
            var missing = e is WebView2RuntimeNotFoundException;
            ShowFallback(missing
                ? "Windslop draws its window with the Microsoft Edge WebView2 Runtime, and it is not installed on this PC. Windows 11 includes it; for Windows 10 it is a free download from Microsoft. Install it, then start Windslop again."
                : $"The browser component failed to start: {e.Message}", offerInstall: missing);
            return;
        }

        _settings = SettingsFile.Load(_settingsFile);
        var core = Web.CoreWebView2;
        // The UI is served from local files under a made-up host name. Nothing is fetched from the internet.
        core.SetVirtualHostNameToFolderMapping(Host, Path.Combine(AppContext.BaseDirectory, "wwwroot"), CoreWebView2HostResourceAccessKind.Deny);
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        // Only local files are ever shown, so the browser component has no address to look up with Microsoft.
        core.Settings.IsReputationCheckingRequired = false;
#if !DEBUG
        core.Settings.AreDevToolsEnabled = false;
#endif
        core.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith($"https://{Host}/", StringComparison.OrdinalIgnoreCase)) e.Cancel = true; };
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.WebMessageReceived += OnMessage;
        core.Navigate($"https://{Host}/index.html{_options.Query}");
    }

    async void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        // Only our own page may talk to the host.
        if (!e.Source.StartsWith($"https://{Host}/", StringComparison.OrdinalIgnoreCase)) return;
        JsonElement message;
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
            message = doc.RootElement.Clone();
        }
        catch (JsonException) { return; }

        try
        {
            switch (Text(message, "type"))
            {
                case "hello":
                    await PostStateAsync();
                    await CheckAtStartAsync();
                    break;
                case "acceptTerms":
                    _settings = SettingsFile.AcceptTerms(_settingsFile, DateTime.Now);
                    await PostStateAsync();
                    break;
                case "scan": await ScanAsync(); break;
                case "scanAdmin": await ScanAsAdministratorAsync(); break;
                case "rendered": await CaptureAsync(); break;
                case "feedback": BuildFeedback(message); break;
                case "open": OpenLink(Text(message, "link")); break;
                case "update": await UpdateAsync(message); break;
            }
        }
        catch (Exception ex)
        {
            _busy = false;
            Post(new { type = "error", message = ex.Message });
        }
    }

    static string Text(JsonElement message, string name) =>
        message.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    /// <summary>
    /// Tells the page what it needs before the first scan: whether the terms are accepted, their text, and what this PC
    /// has and lacks. The page shows the welcome steps when the terms are not accepted yet.
    /// </summary>
    async Task PostStateAsync()
    {
        var facts = await Task.Run(() => Setup.Probe(AppContext.BaseDirectory));
        // This page is being drawn by WebView2, so its real version is known here whatever the installer recorded.
        facts = facts with { WebView2 = Web.CoreWebView2.Environment.BrowserVersionString };
        var state = Setup.State(facts, _settings, forWindow: true) with { Updates = new UpdateSettings(_settings.AutoUpdateCheck, Updates.Installed(AppContext.BaseDirectory)) };
        Post(new { type = "state", state, terms = Docs.Terms, forced = _options.Onboarding });
    }

    // ---------- updates: the only place where the window goes online ----------

    void PostUpdate(string status, string? version = null, bool canInstall = false, string message = "", int? percent = null) =>
        Post(new { type = "update", status, version, canInstall, message, percent });

    async Task UpdateAsync(JsonElement message)
    {
        switch (Text(message, "action"))
        {
            case "check":
                await CheckForUpdateAsync(quiet: false);
                break;
            case "auto":
                var on = message.TryGetProperty("on", out var value) && value.ValueKind == JsonValueKind.True;
                _settings = SettingsFile.SetAutoUpdate(_settingsFile, on);
                await PostStateAsync();
                if (on) await CheckForUpdateAsync(quiet: true);
                break;
            case "install":
                await InstallUpdateAsync();
                break;
        }
    }

    /// <summary>At start, and only for a person who switched it on: one quiet look, at most once a day. Silence unless there is news.</summary>
    async Task CheckAtStartAsync()
    {
        if (_autoChecked || _options.LoadFile != null || !_settings.TermsAccepted || !Updates.Due(_settings, DateTime.Now)) return;
        _autoChecked = true;
        await CheckForUpdateAsync(quiet: true);
    }

    async Task CheckForUpdateAsync(bool quiet)
    {
        if (_updating) return;
        _updating = true;
        try
        {
            if (!quiet) PostUpdate("checking");
            var release = await _updates.LatestAsync();
            _settings = SettingsFile.UpdateChecked(_settingsFile, DateTime.Now);
            if (release == null || !Updates.IsNewer(release.Version, AppVersion.Current))
            {
                if (!quiet) PostUpdate(release == null ? "none" : "current");
                return;
            }
            _newer = release;
            // Only a copy that the setup program put here can be replaced by it. Any other copy is shown the download page.
            var canInstall = Updates.Installed(AppContext.BaseDirectory) && Updates.Pick(release, RuntimeInformation.ProcessArchitecture) != null;
            PostUpdate("available", release.Version, canInstall);
        }
        catch (UpdateException e)
        {
            if (!quiet) PostUpdate("failed", message: e.Message);
        }
        finally { _updating = false; }
    }

    /// <summary>
    /// Downloads the setup program of the newer release, checks it against the checksum published with that release,
    /// and starts it. The file is held open from the check to the start, so what was checked is what runs. Setup then
    /// replaces the app's files, which is why this window closes; setup starts the app again when it is done.
    /// </summary>
    async Task InstallUpdateAsync()
    {
        if (_updating || _newer is not Release release) return;
        _updating = true;
        try
        {
            PostUpdate("downloading", release.Version, percent: 0);
            var progress = new Progress<int>(percent => PostUpdate("downloading", release.Version, percent: percent));
            var (file, checksum) = await _updates.DownloadAsync(release, RuntimeInformation.ProcessArchitecture, Updates.DownloadFolder, progress);

            using var held = Updates.OpenVerified(file, checksum) ?? throw new UpdateException("The downloaded file changed before it could be started. It was not run.");
            using var setup = Process.Start(new ProcessStartInfo(file) { Arguments = "/SILENT /NORESTART /RELAUNCH=1", UseShellExecute = true });
            PostUpdate("starting", release.Version);
            await Task.Delay(1500);
            Application.Current.Shutdown();
        }
        catch (UpdateException e) { PostUpdate("failed", release.Version, message: e.Message); }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException) { PostUpdate("failed", release.Version, message: "The setup program could not be started. Nothing was installed."); }
        finally { _updating = false; }
    }

    /// <summary>
    /// A setup program this app downloaded has done its work once the app is running again, so it is removed at start
    /// instead of staying on the disk until the next update. Right after an update the setup program may still be
    /// closing, and Windows does not delete a program that runs: a few more tries cover that, and whatever is left
    /// goes at the next start. Nothing is removed while this window is downloading or starting a setup program itself.
    /// </summary>
    async Task ClearUpdateDownloadsAsync()
    {
        for (var tries = 0; tries < 8; tries++)
        {
            if (!_updating && Updates.ClearDownloads(Updates.DownloadFolder)) return;
            await Task.Delay(TimeSpan.FromSeconds(4));
        }
    }

    /// <summary>No scan before the terms are accepted. The page asks first; this is the same rule on the side that scans.</summary>
    void RequireTerms()
    {
        if (!_settings.TermsAccepted) throw new InvalidOperationException("The terms of use have not been accepted yet.");
    }

    async Task ScanAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            if (_options.LoadFile is string file)
            {
                PostResult(await File.ReadAllTextAsync(file));
                return;
            }
            RequireTerms();
            var result = await Task.Run(() => Scanner.Run(label => Dispatcher.BeginInvoke(() => Post(new { type = "progress", label }))));
            PostResult(Scanner.ToJson(result));
        }
        finally { _busy = false; }
    }

    /// <summary>
    /// Runs the same read-only scan in the small command-line helper, started through the Windows permission prompt,
    /// and loads the file it writes. Only that helper is elevated; this window stays a standard-user process.
    /// </summary>
    async Task ScanAsAdministratorAsync()
    {
        if (_busy) return;
        _busy = true;
        var outFile = Path.Combine(Path.GetTempPath(), $"windslop-scan-{Guid.NewGuid():N}.json");
        try
        {
            RequireTerms();
            var helper = Path.Combine(AppContext.BaseDirectory, "Windslop.Cli.exe");
            if (!File.Exists(helper)) throw new FileNotFoundException("The scan helper (Windslop.Cli.exe) is missing from the app folder.");

            Post(new { type = "progress", label = "Waiting for Windows to ask for permission" });
            Process? process;
            try
            {
                process = Process.Start(new ProcessStartInfo(helper)
                {
                    // The terms were accepted in this window. The helper may run under another account, which has not been asked.
                    Arguments = $"--accept-terms --out \"{outFile}\"",
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden,
                });
            }
            catch (Win32Exception e) when (e.NativeErrorCode == 1223) // the permission prompt was declined
            {
                Post(new { type = "cancelled" });
                return;
            }
            if (process == null) throw new InvalidOperationException("The scan helper did not start.");

            Post(new { type = "progress", label = "Scanning as administrator" });
            using (process) await process.WaitForExitAsync();
            if (!File.Exists(outFile)) throw new InvalidOperationException("The administrator scan did not produce a result.");
            PostResult(await File.ReadAllTextAsync(outFile));
        }
        finally
        {
            _busy = false;
            try { File.Delete(outFile); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    void PostResult(string scanJson)
    {
        using (JsonDocument.Parse(scanJson)) { } // refuse anything that is not JSON before handing it to the page
        _scanJson = scanJson;
        Web.CoreWebView2.PostWebMessageAsJson($"{{\"type\":\"result\",\"scan\":{scanJson}}}");
    }

    void Post(object message) => Web.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(message, Scanner.Json));

    /// <summary>
    /// Builds a feedback note from the scan on screen and shows, copies or saves it. "post" copies the note and opens
    /// the project's feedback form in the person's browser, where they paste, read and submit it. "email" does the same
    /// with a new message to the project in the person's mail program. Nothing is sent from here.
    /// </summary>
    void BuildFeedback(JsonElement message)
    {
        var action = Text(message, "action");
        FeedbackRequest? request = null;
        try
        {
            if (message.TryGetProperty("request", out var asked) && asked.ValueKind == JsonValueKind.Object) request = asked.Deserialize<FeedbackRequest>(Scanner.Json);
        }
        catch (JsonException) { }
        if (request == null) return;
        // The window is used by a person, so a note from here is never marked as written by an assistant.
        request = request with { Kind = request.Kind ?? "", Note = request.Note ?? "", Agent = null };

        void Reply(bool ok, string text, FeedbackReport? note = null) =>
            Post(new { type = "feedback", action, ok, message = text, title = note?.Title, markdown = note?.Markdown });

        var scan = _scanJson == null ? null : Scanner.FromJson(_scanJson);
        if (Feedback.Problem(request, scan) is string problem)
        {
            Reply(false, problem);
            return;
        }
        var report = Feedback.Build(scan, request, Identity.Current(), AppVersion.Current, Environment.OSVersion.VersionString);
        switch (action)
        {
            case "preview":
                Reply(true, "", report);
                break;
            case "copy":
                Reply(Copy(report.Markdown), "", report);
                break;
            case "save":
                var file = Feedback.Save(report, Feedback.DefaultFolder, DateTime.Now);
                Reply(file != "", file, report);
                break;
            case "post":
                var (url, hasNote) = Feedback.IssueUrl(report);
                var copied = Copy(report.Markdown);
                var opened = Open(url);
                Reply(opened && (copied || hasNote), !opened ? "browser" : hasNote ? "filled" : copied ? "paste" : "clipboard", report);
                break;
            case "email":
                var (mail, mailHasNote) = Feedback.MailUrl(report);
                var mailCopied = Copy(report.Markdown);
                var mailOpened = Open(mail);
                // "manual": no mail program answered. The address is not shown, so the page points to the other ways.
                Reply(mailOpened && (mailCopied || mailHasNote), !mailOpened ? "manual" : mailHasNote ? "filled" : mailCopied ? "paste" : "clipboard", report);
                break;
        }
    }

    static bool Copy(string text)
    {
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch (ExternalException) { return false; } // another program is holding the clipboard
    }

    /// <summary>Opens one of the project's pages in the person's own browser. The page names it; the address comes from the app.</summary>
    static void OpenLink(string name)
    {
        if (Project.Links.TryGetValue(name, out var url)) Open(url);
    }

    /// <summary>Opens a web page in the person's browser, or a new message to the project in their mail program. Nothing else.</summary>
    static bool Open(string url)
    {
        var allowed = url.StartsWith("https://", StringComparison.Ordinal) || url.StartsWith(Feedback.MailTo + "?", StringComparison.Ordinal);
        if (!allowed) return false;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return true;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or FileNotFoundException) { return false; }
    }

    void GetWebView2(object sender, RoutedEventArgs e) => OpenLink("webview2");

    /// <summary>After WebView2 was installed, the simplest safe way to pick it up is a fresh start of the app.</summary>
    void StartAgain(object sender, RoutedEventArgs e)
    {
        if (Environment.ProcessPath is string exe)
        {
            try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false })?.Dispose(); }
            catch (Exception error) when (error is Win32Exception or InvalidOperationException) { return; }
        }
        Application.Current.Shutdown();
    }

    /// <summary>Development aid: with --capture, saves a picture of the window once the results are on screen, then exits.</summary>
    async Task CaptureAsync()
    {
        if (_options.CaptureFile is not string file) return;
        await Task.Delay(600);
        await using (var stream = File.Create(file))
            await Web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
        Close();
    }

    void ShowFallback(string text, bool offerInstall)
    {
        Web.Visibility = Visibility.Collapsed;
        FallbackText.Text = text;
        FallbackInstall.Visibility = offerInstall ? Visibility.Visible : Visibility.Collapsed;
        Fallback.Visibility = Visibility.Visible;
    }

    void UseDarkTitleBar()
    {
        var on = 1;
        _ = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref on, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}

/// <summary>
/// Development switches. None is needed for normal use.
///   --load file.json   show a saved scan instead of scanning
///   --capture file.png save a picture of the window once results are shown, then exit
///   --width N --height N   window size
///   --data-dir path    where the browser component keeps its cache
///   --geek             start with geek details on
///   --select id        start with this check open
///   --onboarding       show the welcome steps even when the terms are already accepted
/// </summary>
sealed record Options(string? LoadFile, string? CaptureFile, int? Width, int? Height, string? DataDir, bool Geek, string? Select, bool Onboarding)
{
    public string Query
    {
        get
        {
            var parts = new List<string>();
            if (Geek) parts.Add("geek=1");
            if (Select != null) parts.Add("select=" + Uri.EscapeDataString(Select));
            return parts.Count == 0 ? "" : "?" + string.Join("&", parts);
        }
    }

    public static Options Parse(string[] args)
    {
        string? Value(string name)
        {
            var i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
        int? Number(string name) => int.TryParse(Value(name), out var n) && n > 0 ? n : null;
        return new Options(Value("--load"), Value("--capture"), Number("--width"), Number("--height"), Value("--data-dir"), args.Contains("--geek"), Value("--select"), args.Contains("--onboarding"));
    }
}
