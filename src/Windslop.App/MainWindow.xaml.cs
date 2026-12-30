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
///   UI -> host: { type: "scan" } | { type: "scanAdmin" } | { type: "rendered" }
///   host -> UI: { type: "progress", label } | { type: "result", scan } | { type: "cancelled" } | { type: "error", message }
/// Scanning is read-only. The window itself never runs as administrator.
/// </summary>
public partial class MainWindow : Window
{
    const string Host = "windslop.example";

    readonly Options _options = Options.Parse(Environment.GetCommandLineArgs().Skip(1).ToArray());
    bool _busy;

    public MainWindow()
    {
        InitializeComponent();
        if (_options.Width is int w) Width = w;
        if (_options.Height is int h) Height = h;
        SourceInitialized += (_, _) => UseDarkTitleBar();
        Loaded += async (_, _) => await StartAsync();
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
            ShowFallback(e is WebView2RuntimeNotFoundException
                ? "The Microsoft Edge WebView2 Runtime is not installed. It comes with Windows 11 and can be installed from Microsoft for Windows 10."
                : $"The browser component failed to start: {e.Message}");
            return;
        }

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
        string? type;
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            type = doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("type", out var t) ? t.GetString() : null;
        }
        catch (JsonException) { return; }

        try
        {
            switch (type)
            {
                case "scan": await ScanAsync(); break;
                case "scanAdmin": await ScanAsAdministratorAsync(); break;
                case "rendered": await CaptureAsync(); break;
            }
        }
        catch (Exception ex)
        {
            _busy = false;
            Post(new { type = "error", message = ex.Message });
        }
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
            var helper = Path.Combine(AppContext.BaseDirectory, "Windslop.Cli.exe");
            if (!File.Exists(helper)) throw new FileNotFoundException("The scan helper (Windslop.Cli.exe) is missing from the app folder.");

            Post(new { type = "progress", label = "Waiting for Windows to ask for permission" });
            Process? process;
            try
            {
                process = Process.Start(new ProcessStartInfo(helper)
                {
                    Arguments = $"--out \"{outFile}\"",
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
        Web.CoreWebView2.PostWebMessageAsJson($"{{\"type\":\"result\",\"scan\":{scanJson}}}");
    }

    void Post(object message) => Web.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(message));

    /// <summary>Development aid: with --capture, saves a picture of the window once the results are on screen, then exits.</summary>
    async Task CaptureAsync()
    {
        if (_options.CaptureFile is not string file) return;
        await Task.Delay(600);
        await using (var stream = File.Create(file))
            await Web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
        Close();
    }

    void ShowFallback(string text)
    {
        Web.Visibility = Visibility.Collapsed;
        FallbackText.Text = text;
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
/// </summary>
sealed record Options(string? LoadFile, string? CaptureFile, int? Width, int? Height, string? DataDir, bool Geek, string? Select)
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
        return new Options(Value("--load"), Value("--capture"), Number("--width"), Number("--height"), Value("--data-dir"), args.Contains("--geek"), Value("--select"));
    }
}
