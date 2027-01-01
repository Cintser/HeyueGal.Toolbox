using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Encodings.Web;
using System.Windows;
using System.Windows.Interop;
using HeyueGal.Toolbox.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace HeyueGal.Toolbox;

public partial class MainWindow : Window
{
    private int _clientProtocol = 1;
    private readonly NoticeClock _noticeClock = new(DateTime.Now);
    private readonly System.Windows.Threading.DispatcherTimer _noticeTimer = new();
    private void CheckNoticeDate(object sender, EventArgs args)
    {
        var now = DateTime.Now;
        _noticeTimer.Interval = NoticeClock.Delay(now);
        if (_ready && _noticeClock.Due(now)) PostEvent("announcement.refresh",new {});
    }

    private readonly JsonSerializerOptions _json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private AppSettings _settings;
    private PortableUpdates _updates;
    private SavedPasswords _savedPasswords;
    private readonly SemaphoreSlim _settingsGate = new(1, 1);
    private bool _choosingBackground;
    private EngineLocator _engines;
    private WikiState _wiki;
    private readonly TaskSessions _sessions = new();
    private bool _ready;
    private Task _moduleRestore;
    private ModulePageView _modulePage;
    private const string MainPage = "https://app.local/index.html";
    private bool _adjusting;
    private double _lastW;
    private double _lastH;
    private TaskCompletionSource<bool> _pendingAnalyzeAnswer;
    private CancellationTokenSource _analyzeCts;
    private AnalysisLog _analysisLog;
    private CancellationTokenSource _recoverCts;
    private bool _useWindowRegion;
    private readonly List<IntPtr> _dropHwnds = new();
    private IOleDropTarget _dropTarget;
    private System.Threading.Timer _ratingsTimer;
    private int _ratingsBusy;
    private const string RatingApiUrl = "https://heyue-rating-worker.heyue-rating-api.workers.dev/ratings";

    [StructLayout(LayoutKind.Sequential)]
    private struct POINTL
    {
        public int x;
        public int y;
    }

    [ComImport, Guid("00000122-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IOleDropTarget
    {
        [PreserveSig] int DragEnter([MarshalAs(UnmanagedType.Interface)] System.Runtime.InteropServices.ComTypes.IDataObject data, uint keyState, POINTL pt, ref uint effect);
        [PreserveSig] int DragOver(uint keyState, POINTL pt, ref uint effect);
        [PreserveSig] int DragLeave();
        [PreserveSig] int Drop([MarshalAs(UnmanagedType.Interface)] System.Runtime.InteropServices.ComTypes.IDataObject data, uint keyState, POINTL pt, ref uint effect);
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("ole32.dll")]
    private static extern int OleInitialize(IntPtr pvReserved);

    [DllImport("ole32.dll")]
    private static extern int RegisterDragDrop(IntPtr hwnd, IOleDropTarget target);

    [DllImport("ole32.dll")]
    private static extern int RevokeDragDrop(IntPtr hwnd);

    [DllImport("ole32.dll")]
    private static extern void ReleaseStgMedium(ref System.Runtime.InteropServices.ComTypes.STGMEDIUM medium);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc proc, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder sb, int max);

    private static string ClassOf(IntPtr hwnd)
    {
        try
        {
            var sb = new System.Text.StringBuilder(256);
            GetClassName(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }
        catch
        {
            return "";
        }
    }

    private sealed class DropTargetImpl : IOleDropTarget
    {
        private readonly MainWindow _owner;
        private bool _hasFiles;

        public DropTargetImpl(MainWindow owner)
        {
            _owner = owner;
        }

        private static System.Runtime.InteropServices.ComTypes.FORMATETC FileFormat() => new()
        {
            cfFormat = 15,
            dwAspect = System.Runtime.InteropServices.ComTypes.DVASPECT.DVASPECT_CONTENT,
            lindex = -1,
            tymed = System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL
        };

        public int DragEnter(System.Runtime.InteropServices.ComTypes.IDataObject data, uint keyState, POINTL pt, ref uint effect)
        {
            _hasFiles = false;
            try
            {
                var fmt = FileFormat();
                _hasFiles = data != null && data.QueryGetData(ref fmt) == 0;
            }
            catch
            {
            }
            effect = _hasFiles ? 1u : 0u;
            return 0;
        }

        public int DragOver(uint keyState, POINTL pt, ref uint effect)
        {
            effect = _hasFiles ? 1u : 0u;
            return 0;
        }

        public int DragLeave()
        {
            _hasFiles = false;
            return 0;
        }

        public int Drop(System.Runtime.InteropServices.ComTypes.IDataObject data, uint keyState, POINTL pt, ref uint effect)
        {
            effect = 0;
            if (data == null) return 0;
            try
            {
                var fmt = FileFormat();
                if (data.QueryGetData(ref fmt) == 0)
                {
                    data.GetData(ref fmt, out var med);
                    try
                    {
                        var h = med.unionmember;
                        if (h != IntPtr.Zero)
                        {
                            var count = DragQueryFile(h, 0xFFFFFFFF, null, 0);
                            var paths = new List<string>();
                            for (uint i = 0; i < count; i++)
                            {
                                var len = DragQueryFile(h, i, null, 0);
                                if (len == 0) continue;
                                var sb = new System.Text.StringBuilder((int)len + 1);
                                if (DragQueryFile(h, i, sb, (uint)sb.Capacity) > 0) paths.Add(sb.ToString());
                            }
                            if (paths.Count > 0)
                            {
                                effect = 1;
                                _owner.OnNativeDrop(paths);
                            }
                        }
                    }
                    finally
                    {
                        ReleaseStgMedium(ref med);
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Write("dnd drop error: " + ex.Message);
            }
            _hasFiles = false;
            return 0;
        }
    }

    private void OnNativeDrop(List<string> paths)
    {
        Logger.Write("dropped(ole): " + string.Join(";", paths));
        PostEvent("filesDropped", new { paths });
    }

    private void InstallDropTarget()
    {
        try
        {
            OleInitialize(IntPtr.Zero);
            var targets = new List<IntPtr>();
            EnumChildWindows(Web.Handle, (h, l) =>
            {
                var cls = ClassOf(h);
                if (cls.StartsWith("Chrome_WidgetWin", StringComparison.Ordinal) || cls.StartsWith("Chrome_RenderWidgetHost", StringComparison.Ordinal)) targets.Add(h);
                return true;
            }, IntPtr.Zero);
            if (targets.Count == 0)
            {
                var cls = ClassOf(Web.Handle);
                Logger.Write("dnd fallback to web hwnd cls=" + cls);
                targets.Add(Web.Handle);
            }
            _dropTarget = new DropTargetImpl(this);
            foreach (var h in targets)
            {
                RevokeDragDrop(h);
                var hr = RegisterDragDrop(h, _dropTarget);
                Logger.Write($"dnd register cls={ClassOf(h)} hr=0x{hr:X8}");
                if (hr == 0) _dropHwnds.Add(h);
            }
        }
        catch (Exception ex)
        {
            Logger.Write("dnd install error: " + ex.Message);
        }
    }

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int widthEllipse, int heightEllipse);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool redraw);

    [DllImport("shell32.dll")]
    private static extern void DragAcceptFiles(IntPtr hWnd, bool accept);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint DragQueryFile(IntPtr hDrop, uint iFile, System.Text.StringBuilder lpszFile, uint cch);

    [DllImport("shell32.dll")]
    private static extern void DragFinish(IntPtr hDrop);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        try
        {
            var pref = 2;
            if (DwmSetWindowAttribute(hwnd, 33, ref pref, sizeof(int)) == 0)
            {
            }
            else
            {
                _useWindowRegion = true;
                UpdateWindowRegion();
            }
        }
        catch
        {
            _useWindowRegion = true;
            UpdateWindowRegion();
        }
        try
        {
            DragAcceptFiles(hwnd, true);
            (PresentationSource.FromVisual(this) as HwndSource)?.AddHook(WndProc);
        }
        catch
        {
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x0233 && wParam != IntPtr.Zero)
        {
            try
            {
                var count = DragQueryFile(wParam, 0xFFFFFFFF, null, 0);
                var paths = new List<string>();
                for (uint i = 0; i < count; i++)
                {
                    var len = DragQueryFile(wParam, i, null, 0);
                    if (len == 0) continue;
                    var sb = new System.Text.StringBuilder((int)len + 1);
                    if (DragQueryFile(wParam, i, sb, (uint)sb.Capacity) > 0) paths.Add(sb.ToString());
                }
                DragFinish(wParam);
                if (paths.Count > 0)
                {
                    Logger.Write("dropped(wm): " + string.Join(";", paths));
                    PostEvent("filesDropped", new { paths });
                }
            }
            catch
            {
            }
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void UpdateWindowRegion()
    {
        if (!_useWindowRegion) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        if (WindowState == WindowState.Maximized)
        {
            SetWindowRgn(hwnd, IntPtr.Zero, true);
            return;
        }
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX;
        var w = (int)Math.Round(ActualWidth * dpi);
        var h = (int)Math.Round(ActualHeight * dpi);
        if (w <= 0 || h <= 0) return;
        var r = (int)Math.Round(16 * dpi);
        var hRgn = CreateRoundRectRgn(0, 0, w + 1, h + 1, r, r);
        SetWindowRgn(hwnd, hRgn, true);
    }

    private void BeginWindowDrag()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        ReleaseCapture();
        SendMessage(hwnd, 0xA1, (IntPtr)2, IntPtr.Zero);
    }

    public MainWindow()
    {
        InitializeComponent();
        _noticeTimer.Interval = NoticeClock.Delay(DateTime.Now);
        _noticeTimer.Tick += CheckNoticeDate;
        Activated += CheckNoticeDate;
        _noticeTimer.Start();
    }

#if (DEBUG && HY_LOCAL_MODULES) || HY_PORTABLE
    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINTL point);
    [DllImport("user32.dll")]
    private static extern bool IsChild(IntPtr parent, IntPtr child);
    private static bool NativeHit(Microsoft.Web.WebView2.Wpf.WebView2 view, double x, double y)
    {
        var screen = view.PointToScreen(new Point(x, y));
        var hit = WindowFromPoint(new POINTL { x = (int)Math.Round(screen.X), y = (int)Math.Round(screen.Y) });
        return hit != IntPtr.Zero && IsChild(view.Handle, hit);
    }
#endif

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _settings = SettingsStore.Load();
        _savedPasswords=new SavedPasswords(AppPaths.DataDir);
        _updates = new PortableUpdates(AppPaths.DataDir,AppInfo.Version);

        _lastW = Width;
        _lastH = Height;

        try
        {
            var assets = Task.Run(() => (wiki: WikiService.Load(), engines: new EngineLocator()));
            var env = await CoreWebView2Environment.CreateAsync(null, AppPaths.WebViewDataDir);
            await Web.EnsureCoreWebView2Async(env);
            (_wiki, _engines) = await assets;
            if (!IsLoaded) return;
            var core = Web.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.SetVirtualHostNameToFolderMapping("app.local", AppPaths.WebRoot, CoreWebView2HostResourceAccessKind.Allow);
            Web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 17, 21, 29);
            Web.AllowExternalDrop = false;
            Web.AllowDrop = true;
            Logger.Write("webview init, wwwroot=" + AppPaths.WebRoot);
#if (DEBUG && HY_LOCAL_MODULES) || HY_PORTABLE
#if HY_PORTABLE
            Title += " · 便携版";
#else
            Title += " · 本地开发";
#endif
#else
            StartRatingsBackgroundRefresh();
#endif
            core.WebMessageReceived += OnWebMessage;
            core.NewWindowRequested += (s2, e2) =>
            {
                OpenExternalUrl(e2.Uri);
                e2.Handled = true;
            };
            // 安全边界：只允许应用自身页面在 WebView 内导航；其余跳转一律拦截并交给系统浏览器。
            core.NavigationStarting += (s2, e2) =>
            {
                try
                {
                    var uri = e2.Uri ?? "";
                    if (uri == MainPage)
                    {
                        _modulePage?.Close();
                        return;
                    }
                    e2.Cancel = true;
                    Logger.Write("blocked in-app navigation: " + uri);
                    OpenExternalUrl(uri);
                }
                catch
                {
                }
            };
            core.NavigationCompleted += async (s, args) =>
            {
                _ready = true;
                ApplyAspectLock(_settings.AspectLocked, false);
                InstallDropTarget();
                var shot = Environment.GetEnvironmentVariable("HEYUE_SHOT");
                if (!string.IsNullOrEmpty(shot))
                {
                    var waitMs = 2500;
                    int.TryParse(Environment.GetEnvironmentVariable("HEYUE_SHOT_WAIT"), out waitMs);
                    if (waitMs <= 0) waitMs = 2500;
                    await Task.Delay(waitMs);
                    var shotPage = Environment.GetEnvironmentVariable("HEYUE_SHOT_PAGE");
                    if (!string.IsNullOrEmpty(shotPage))
                    {
                        try
                        {
#if (DEBUG && HY_LOCAL_MODULES) || HY_PORTABLE
                            if (shotPage is "mod-gamecenter" or "mod-translation")
                                await core.ExecuteScriptAsync("document.querySelector('.rail [data-page=" + shotPage + "]').click()");
                            else
#endif
                            await core.ExecuteScriptAsync("go(" + JsonSerializer.Serialize(shotPage) + ")");
                            var pageWait = 900;
                            int.TryParse(Environment.GetEnvironmentVariable("HEYUE_SHOT_PAGEWAIT"), out pageWait);
                            if (pageWait <= 0) pageWait = 900;
                            await Task.Delay(pageWait);
                        }
                        catch
                        {
                        }
                    }
                    try
                    {
#if (DEBUG && HY_LOCAL_MODULES) || HY_PORTABLE
                        Logger.Write("desktop smoke " + await core.ExecuteScriptAsync("[currentPage,root.dataset.theme,customImg.naturalWidth,customImg.naturalHeight,lookBg.value,lookCard.value,lookBlur.value,document.querySelector('#runtimeBox .env-row')?.textContent]"));
                        if (shotPage is "mod-gamecenter" or "mod-translation")
                        {
                            string nav = await core.ExecuteScriptAsync("[...document.querySelectorAll('.rail .nav')].map(b=>{const r=b.getBoundingClientRect();return [b.dataset.page,b.classList.contains('active'),r.top>=0&&r.bottom<=innerHeight&&b.contains(document.elementFromPoint(r.x+r.width/2,r.y+r.height/2))]})");
                            var coords = JsonSerializer.Deserialize<double[]>(await core.ExecuteScriptAsync("(()=>{const s=document.querySelector('.page.active').shadowRoot,b=s.querySelector('header button'),r=b.getBoundingClientRect(),x=r.x+r.width/2,y=r.y+r.height/2;return b.contains(s.elementFromPoint(x,y))?[x,y]:[]})()"));
                            bool onTop = Surface.Children.Count == 1 && coords.Length == 2 && NativeHit(Web,coords[0]*Web.ZoomFactor,coords[1]*Web.ZoomFactor) && NativeHit(Web,35,180);
                            string content = await core.ExecuteScriptAsync("(()=>{const s=document.querySelector('.page.active').shadowRoot;return [s.querySelector('h1').innerText,s.querySelector('header button').innerText,getComputedStyle(s.querySelector('#intro,#rows')).backdropFilter]})()");
                            Logger.Write("module smoke singleSurface=" + onTop + " " + nav + " " + content);
                        }
#endif
                        using var fs = File.Create(shot);
                        await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fs);
                    }
                    catch
                    {
                    }
                    Close();
                }
            };
            _modulePage = new ModulePageView(Surface, Web, AppInfo.Version, id => PostEvent("module.page.failed", new { id }));
            core.Navigate(MainPage);
        }
        catch (Exception ex)
        {
            MessageBox.Show("界面初始化失败：" + ex.Message + "\n请确认已安装 Microsoft Edge WebView2 运行时。", "合月亭｜GAL工具箱");
        }
    }

    private bool _waitingForSettings;
    protected override async void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _settingsGate.CurrentCount != 0) return;
        e.Cancel = true;
        if (_waitingForSettings) return;
        _waitingForSettings = true;
        try
        {
            // Let queued settings writes reach disk before WPF shuts down.
            await _settingsGate.WaitAsync();
            _settingsGate.Release();
            await System.Windows.Threading.Dispatcher.Yield();
        }
        finally { _waitingForSettings = false; }
        if (IsLoaded) Close();
    }

    private void OnClosed(object sender, EventArgs e)
    {
        _noticeTimer.Stop();
        Activated -= CheckNoticeDate;
        try
        {
            _analyzeCts?.Cancel();
            _sessions.CancelAll();
            _pendingAnalyzeAnswer?.TrySetResult(false);
            foreach (var h in _dropHwnds)
            {
                try { RevokeDragDrop(h); } catch { }
            }
            try { _ratingsTimer?.Dispose(); } catch { }
            try { _modulePage?.Close(); } catch { }
            try { ModuleSupervisor.ShutdownAll(); } catch { }
            Web.Dispose();
        }
        catch
        {
        }
    }

    private void OnFilesDropped(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        var paths = (string[])e.Data.GetData(DataFormats.FileDrop);
        if (paths == null || paths.Length == 0) return;
        Logger.Write("dropped(wpf): " + string.Join(";", paths));
        PostEvent("filesDropped", new { paths });
        e.Handled = true;
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_ready && !IsLoaded) return;
        if (_adjusting || !_settings.AspectLocked || WindowState != WindowState.Normal)
        {
            _lastW = ActualWidth;
            _lastH = ActualHeight;
            return;
        }
        var dw = Math.Abs(ActualWidth - _lastW);
        var dh = Math.Abs(ActualHeight - _lastH);
        if (dw < 0.5 && dh < 0.5) return;
        _adjusting = true;
        try
        {
            if (dw >= dh)
            {
                var h = ActualWidth * 3.0 / 5.0;
                if (h >= MinHeight && Math.Abs(h - ActualHeight) > 0.5) Height = h;
            }
            else
            {
                var w = ActualHeight * 5.0 / 3.0;
                if (w >= MinWidth && Math.Abs(w - ActualWidth) > 0.5) Width = w;
            }
        }
        finally
        {
            _lastW = ActualWidth;
            _lastH = ActualHeight;
            _adjusting = false;
            UpdateWindowRegion();
        }
    }

    private void OnStateChanged(object sender, EventArgs e)
    {
        if (!_ready || _settings == null) return;
        if (WindowState == WindowState.Normal)
        {
            _lastW = ActualWidth;
            _lastH = ActualHeight;
            if (_settings.AspectLocked)
            {
                _adjusting = true;
                Height = Math.Max(MinHeight, ActualWidth * 3.0 / 5.0);
                _adjusting = false;
            }
        }
        UpdateWindowRegion();
    }

    private void ApplyAspectLock(bool locked, bool notify)
    {
        if (WindowState == WindowState.Normal && locked)
        {
            _adjusting = true;
            Height = Math.Max(MinHeight, ActualWidth * 3.0 / 5.0);
            _adjusting = false;
        }
        _lastW = ActualWidth;
        _lastH = ActualHeight;
        if (notify) PostEvent("toast", locked ? "已锁定窗口比例 5:3" : "已取消比例锁定，可自由拉伸");
    }

    private static void OpenExternalUrl(string url)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(url)) return;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u))
            {
                Logger.Write("reject url: " + url);
                return;
            }
            if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeMailto)
            {
                Logger.Write("blocked url scheme: " + u.Scheme);
                return;
            }
            Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Logger.Write("open external failed: " + ex.Message);
        }
    }

    private void Post(object obj)
    {
        var json = JsonSerializer.Serialize(obj, _json);
        Dispatcher.BeginInvoke(() =>
        {
            try
            {
                if (Web.CoreWebView2?.Source == MainPage) Web.CoreWebView2.PostWebMessageAsJson(json);
            }
            catch
            {
            }
        });
    }

    private void PostEvent(string name, object data)
    {
        if (name == "moduleState") Dispatcher.InvokeAsync(() => _modulePage?.CheckCurrent());
        if (_clientProtocol == 2)
            Post(new Dictionary<string, object> { ["type"] = "event", ["protocolVersion"] = 2, ["event"] = name, ["data"] = data });
        else
            Post(new Dictionary<string, object> { ["event"] = name, ["data"] = data });
    }

    private async void OnWebMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        int id = 0;
        int protocol = 1;
        string action = "";
        JsonElement payload = default;
        bool isV2 = false;
        try
        {
            if (!ReferenceEquals(sender, Web.CoreWebView2) || e.Source != MainPage || Web.CoreWebView2.Source != MainPage) return;
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;

            if (root.TryGetProperty("protocolVersion", out var pvEl) && pvEl.ValueKind == JsonValueKind.Number)
            {
                var pv = pvEl.GetInt32();
                if (pv >= 2) { protocol = pv; isV2 = true; }
            }

            if (isV2)
            {
                if (root.TryGetProperty("requestId", out var ridEl) && ridEl.ValueKind == JsonValueKind.Number) id = ridEl.GetInt32();
            }
            else
            {
                if (root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.Number) id = idEl.GetInt32();
            }

            if (root.TryGetProperty("action", out var actEl)) action = actEl.GetString() ?? "";
            if (isV2)
            {
                if (root.TryGetProperty("params", out var pr) && pr.ValueKind == JsonValueKind.Object) payload = pr.Clone();
                else if (root.TryGetProperty("payload", out var pl2) && pl2.ValueKind == JsonValueKind.Object) payload = pl2.Clone();
            }
            else
            {
                if (root.TryGetProperty("payload", out var pl) && pl.ValueKind == JsonValueKind.Object) payload = pl.Clone();
            }
        }
        catch
        {
            return;
        }

        if (isV2)
        {
            if (protocol != 2)
            {
                Logger.Write("action " + action + " protocol_unsupported: " + protocol);
                PostV2Error(id, "protocol_unsupported", "不支持的协议版本：" + protocol);
                return;
            }
            _clientProtocol = 2;
        }
        else
        {
            _clientProtocol = 1;
        }

        Logger.Write("action " + action + (isV2 ? " (v2)" : ""));
        try
        {
            var data = await DispatchAsync(action, payload);
            if (isV2) PostV2Ok(id, data);
            else Post(new Dictionary<string, object> { ["id"] = id, ["ok"] = true, ["data"] = data });
        }
        catch (Exception ex)
        {
            Logger.Write("action " + action + " failed: " + ex.Message);
            if (isV2) PostV2Error(id, "action_failed", ex.Message);
            else Post(new Dictionary<string, object> { ["id"] = id, ["ok"] = false, ["error"] = ex.Message });
        }
    }

    private void PostV2Ok(int requestId, object data)
    {
        Post(new Dictionary<string, object>
        {
            ["type"] = "response",
            ["protocolVersion"] = 2,
            ["requestId"] = requestId,
            ["status"] = "ok",
            ["data"] = data,
            ["error"] = null
        });
    }

    private void PostV2Error(int requestId, string code, string message)
    {
        Post(new Dictionary<string, object>
        {
            ["type"] = "response",
            ["protocolVersion"] = 2,
            ["requestId"] = requestId,
            ["status"] = "error",
            ["data"] = null,
            ["error"] = new Dictionary<string, object> { ["code"] = code, ["message"] = message }
        });
    }

    private static string GetString(JsonElement p, string name) => CoreUtils.GetString(p, name);

    private static int ClampPercent(JsonElement el) => CoreUtils.ClampPercent(el);

    private ModuleListResult ModuleList()
    {
        var list = ModuleHost.List();
        foreach (var m in list.Modules)
        {
            m.WebEntry = "";
            if (m.State != "enabled") continue;
            m.RuntimeState = ModuleSupervisor.IsRunning(m.Id) ? "running" : _moduleRestore?.IsCompleted == false ? "starting" : "stopped";
            if (m.RuntimeState == "running") m.WebEntry = ModuleSupervisor.Page(m.Id)?.Entry ?? "";
        }
        return list;
    }

    private async Task<object> DispatchAsync(string action, JsonElement payload)
    {
        switch (action)
        {
            case "init":
            {
#if (DEBUG && HY_LOCAL_MODULES) || HY_PORTABLE
                _moduleRestore ??= Task.Run(() => StartBundledModulesAsync(ModuleCtx()));
                await _moduleRestore;
#else
                _moduleRestore ??= Task.Run(() => ModuleInstaller.RestoreEnabled(ModuleCtx()));
#endif
                return new
                {
                    version = AppInfo.Version,
                    settings = new
                    {
                        theme = _settings.Theme,
                        aspectLocked = _settings.AspectLocked,
                        outputDir = _settings.OutputDir,
                        rememberPassword = _settings.RememberPassword,
                        updateMode = _settings.UpdateMode,
                        autoSyncWiki = _settings.AutoSyncWiki,
                        updateRepo = _settings.UpdateRepo,
                        customBg = _settings.CustomBgData,
                        bgZoom = _settings.BgZoom,
                        bgOffsetX = _settings.BgOffsetX,
                        bgOffsetY = _settings.BgOffsetY,
                        afterAction = _settings.AfterAction,
                        bgBrightness = _settings.BgBrightness,
                        fontBrightness = _settings.FontBrightness,
                        cardBrightness = _settings.CardBrightness,
                        cardBlur = _settings.CardBlur
                    },
                    wiki = _wiki,
                    runtime = RuntimeService.Scan(),
                    engines = _engines.Describe(),
                    modules = ModuleList().Modules.Where(m => m.RuntimeState == "running").ToList()
                };
            }
            case "module.list":
                return await Task.Run(ModuleList);
            case "module.ui.open":
                return _modulePage.OpenOfficial(GetString(payload, "id"));
            case "module.ui.call":
                return await _modulePage.CallOfficialAsync(payload);
            case "module.page.open":
                return await _modulePage.OpenAsync(GetString(payload, "id"), payload);
            case "module.page.layout":
                return _modulePage.Layout(payload);
            case "module.page.close":
                _modulePage.Close();
                return true;
            case "module.checkUpdate":
            {
                return await Task.Run(() => ModuleInstaller.CheckUpdateAsync(ModuleCtx()));
            }
            case "module.install":
            {
                return await Task.Run(() => ModuleInstaller.InstallAsync(GetString(payload, "id"), ModuleCtx()));
            }
            case "module.update":
            {
                return await Task.Run(() => ModuleInstaller.UpdateAsync(GetString(payload, "id"), ModuleCtx()));
            }
            case "module.uninstall":
            {
                bool purge = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("purgeData", out var pd) && pd.ValueKind == JsonValueKind.True;
                return await Task.Run(() => ModuleInstaller.Uninstall(GetString(payload, "id"), purge, ModuleCtx()));
            }
            case "module.setEnabled":
            {
                bool en = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("enabled", out var enEl) && enEl.ValueKind == JsonValueKind.True;
                return await Task.Run(() => ModuleInstaller.SetEnabled(GetString(payload, "id"), en, ModuleCtx()));
            }
            case "module.call":
            {
                var mid = GetString(payload, "id") ?? "";
                var method = GetString(payload, "method") ?? "";
                var args = new Dictionary<string, object>();
                if (payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("params", out var pr) && pr.ValueKind == JsonValueKind.Object)
                {
                    foreach (var pp in pr.EnumerateObject())
                    {
                        args[pp.Name] = pp.Value.ValueKind == JsonValueKind.String ? pp.Value.GetString()
                            : pp.Value.ValueKind == JsonValueKind.Number ? (pp.Value.TryGetInt64(out var l) ? l : 0)
                            : pp.Value.ValueKind == JsonValueKind.True ? true
                            : pp.Value.ValueKind == JsonValueKind.False ? false
                            : (object)null;
                    }
                }
                var raw = await Task.Run(() => ModuleSupervisor.Call(mid, method, args, 5000));
                if (raw == null) return new { ok = false, error = "module_not_running" };
                try
                {
                    using var rdoc = JsonDocument.Parse(raw);
                    return new { ok = true, result = rdoc.RootElement.Clone() };
                }
                catch
                {
                    return new { ok = true, result = raw };
                }
            }
            case "window":
            {
                var op = GetString(payload, "op");
                switch (op)
                {
                    case "min": WindowState = WindowState.Minimized; break;
                    case "max": WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; break;
                    case "close": Close(); break;
                    case "drag": BeginWindowDrag(); break;
                }
                return true;
            }
            case "background.pick":
            {
                if (_choosingBackground) throw new InvalidOperationException("已有选图窗口打开。");
                _choosingBackground = true;
                try
                {
                    // Leave the WebView callback before entering the native dialog's message loop.
                    await System.Windows.Threading.Dispatcher.Yield();
                    if (!IsLoaded || Web.CoreWebView2?.Source != MainPage) return null;
                    var picker = new OpenFileDialog { Title = "选择背景图片", Filter = "背景图片|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.webp;*.tif;*.tiff", Multiselect = false, CheckFileExists = true, AddToRecent = false };
                    if (picker.ShowDialog(this) != true) return null;
                    string path = picker.FileName;
                    return await Task.Run(() => BackgroundImageLoader.Load(path));
                }
                finally { _choosingBackground = false; }
            }
            case "settings.save":
            {
                if (payload.ValueKind != JsonValueKind.Object) throw new InvalidDataException("设置格式不正确。");
                await _settingsGate.WaitAsync();
                try
                {
                    var next = _settings.Copy();
                    foreach (var prop in payload.EnumerateObject())
                    {
                        switch (prop.Name)
                        {
                            case "theme": next.Theme = prop.Value.GetString() ?? "night"; break;
                            case "aspectLocked": next.AspectLocked = prop.Value.GetBoolean(); break;
                            case "outputDir": next.OutputDir = prop.Value.GetString() ?? ""; break;
                            case "rememberPassword": next.RememberPassword = prop.Value.GetBoolean(); break;
                            case "updateMode":
                                var mode = prop.Value.GetString();
                                if(mode is not ("off" or "auto" or "ask")) throw new ArgumentException("无效的更新模式");
                                next.UpdateMode=mode;
                                break;
                            case "autoSyncWiki": next.AutoSyncWiki = prop.Value.GetBoolean(); break;
                            case "updateRepo": next.UpdateRepo = prop.Value.GetString() ?? ""; break;
                            case "customBg": next.CustomBgData = prop.Value.GetString() ?? ""; break;
                            case "bgZoom": next.BgZoom = Math.Clamp(prop.Value.GetDouble(), 1, 3); break;
                            case "bgOffsetX": next.BgOffsetX = Math.Clamp(prop.Value.GetDouble(), -1, 1); break;
                            case "bgOffsetY": next.BgOffsetY = Math.Clamp(prop.Value.GetDouble(), -1, 1); break;
                            case "bgBrightness": next.BgBrightness = ClampPercent(prop.Value); break;
                            case "fontBrightness": next.FontBrightness = ClampPercent(prop.Value); break;
                            case "cardBrightness": next.CardBrightness = ClampPercent(prop.Value); break;
                            case "cardBlur": next.CardBlur = ClampPercent(prop.Value); break;
                            case "afterAction":
                                var actionValue = prop.Value.GetString();
                                if (actionValue is not ("仅通知" or "完成后打开输出目录" or "完成后无动作")) throw new ArgumentException("无效的完成后动作");
                                next.AfterAction = actionValue;
                                break;
                        }
                    }
#if DEBUG && HY_LOCAL_MODULES
                    next.AutoSyncWiki = false;
#endif
                    if (string.IsNullOrEmpty(next.CustomBgData)) { next.BgZoom = 1; next.BgOffsetX = next.BgOffsetY = 0; }
                    await Task.Run(() => SettingsStore.Save(next));
                    _settings = next;
                    if (payload.TryGetProperty("aspectLocked", out _) && IsLoaded) ApplyAspectLock(next.AspectLocked, true);
                    return true;
                }
                finally { _settingsGate.Release(); }
            }
            case "pickFile":
            {
                var dlg = new OpenFileDialog { Multiselect = true, Filter = "所有文件|*.*" };
                return dlg.ShowDialog(this) == true ? dlg.FileNames : Array.Empty<string>();
            }
            case "pickFolder":
            {
                var dlg = new OpenFolderDialog();
                return dlg.ShowDialog(this) == true ? dlg.FolderName : null;
            }
            case "task.start":
            {
                var path = GetString(payload, "path") ?? "";
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) throw new Exception("文件不存在");
                if (string.IsNullOrWhiteSpace(_settings.OutputDir)) return new { ok = false, code = "NO_OUTPUT_DIR" };
                var output = DesktopOutput.Create(_settings.OutputDir, path);
                var runner = new ExtractionRunner(_engines);
                var (taskId, token) = _sessions.Start();
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var snap = new TaskSnapshot();
                        var pending=new Dictionary<string,string>();
                        int epoch=_savedPasswords.Epoch;
                        async Task<string> Ask(string file,string layer)
                        {
                            int nodeId=snap.Layers.LastOrDefault()?.NodeId ?? 0;
                            string key=null;
                            bool canRemember=_settings.RememberPassword;
                            bool hasSaved=false;
                            try
                            {
                                key=SavedPasswords.Identity(path,layer,nodeId);
                                pending.Remove(key);
                                if(canRemember) hasSaved=_savedPasswords.Find(key)!=null;
                            }
                            catch(Exception){canRemember=false;PostEvent("toast","无法读取已保存密码，请手动输入");}
                            while(true)
                            {
                                var reply=await _sessions.AskInputAsync(token,promptId=>PostEvent("askPassword",
                                    new {file,layer,path,taskId,promptId,nodeId,canRemember,hasSaved}));
                                if(reply.UseSaved)
                                {
                                    if(hasSaved && _settings.RememberPassword && epoch==_savedPasswords.Epoch)
                                    {
                                        try { var saved=_savedPasswords.Find(key); if(saved!=null)return saved; }
                                        catch(Exception){PostEvent("toast","密码记录无法读取，请手动输入");}
                                    }
                                    hasSaved=false;
                                    continue;
                                }
                                if(reply.Remember && canRemember && !string.IsNullOrEmpty(reply.Value)) pending[key]=reply.Value;
                                return reply.Value;
                            }
                        }
                        await runner.RunAsync(path, output, s0 => { snap = s0; PostEvent("task", s0); },
                            Ask, token, taskId);
                        if(snap.Status=="done" && _settings.RememberPassword && !token.IsCancellationRequested && pending.Count>0)
                        {
                            try { if(_savedPasswords.Save(pending,epoch)) PostEvent("toast","已加密保存本次勾选的密码"); }
                            catch(Exception){PostEvent("toast","任务已完成，密码未能保存");}
                        }
                        pending.Clear();
                        if (snap.Status == "done" && _settings.AfterAction == "完成后打开输出目录" && Directory.Exists(output))
                        {
                            try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{output}\"") { UseShellExecute = true }); } catch { }
                        }
                    }
                    finally
                    {
                        _sessions.Finish(taskId);
                    }
                });
                return new { ok = true, taskId };
            }
            case "task.cancel":
            {
                var id = GetString(payload, "id") ?? "";
                _sessions.Cancel(id);
                Logger.Write("cancel task " + id);
                return true;
            }
            case "password.clear":
                await Task.Run(_savedPasswords.Clear);
                return true;
            case "password.answer":
            {
                var v = GetString(payload, "value");
                return _sessions.Answer(GetString(payload, "promptId"), v,
                    payload.TryGetProperty("remember",out var remember) && remember.ValueKind==JsonValueKind.True,
                    payload.TryGetProperty("useSaved",out var use) && use.ValueKind==JsonValueKind.True);
            }
            case "task.open":
            {
                var path = GetString(payload, "path");
                if (!string.IsNullOrEmpty(path) && Directory.Exists(path)) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
                return true;
            }
            case "analyze.start":
            {
                var path = GetString(payload, "path") ?? "";
                if (!File.Exists(path)) throw new Exception("文件不存在");
                _ = RunAnalysisAsync(path, "deep", GetString(payload,"run"));
                return new { ok = true };
            }
            case "open.archpr":
            {
                var path = GetString(payload, "path") ?? "";
                var exe = !string.IsNullOrEmpty(_settings.ArchprPath) && File.Exists(_settings.ArchprPath) ? _settings.ArchprPath : _engines.Archpr;
                if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) throw new Exception("未找到 ARCHPR.exe（可将其放在程序目录，或在设置中配置路径）");
                Process.Start(new ProcessStartInfo(exe, File.Exists(path) ? $"\"{path}\"" : "") { UseShellExecute = true });
                return "已启动 ARCHPR";
            }
            case "analyze.export":
            {
                var log = _analysisLog;
                if (log == null || log.Run != GetString(payload,"run")) throw new InvalidOperationException("分析结果已更新，请重新选择");
                var dialog = new SaveFileDialog { Title = "导出分析日志", FileName = log.SuggestedName,
                    DefaultExt = ".txt", AddExtension = true, Filter = "文本日志 (*.txt)|*.txt", OverwritePrompt = true };
                if (dialog.ShowDialog(this) != true) return new { canceled = true };
                await log.SaveAsync(dialog.FileName, File.Exists(dialog.FileName));
                return new { file = Path.GetFileName(dialog.FileName) };
            }
            case "analyze.cancel":
            {
                _analyzeCts?.Cancel();
                return true;
            }
            case "analyze.answer":
            {
                var go = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("go", out var g) && g.ValueKind == JsonValueKind.True;
                _pendingAnalyzeAnswer?.TrySetResult(go);
                return true;
            }
            case "analyze.hex":
            {
                var path = GetString(payload, "path") ?? "";
                if (!File.Exists(path)) throw new Exception("文件不存在");
                long offset = 0;
                var count = 512;
                if (payload.ValueKind == JsonValueKind.Object)
                {
                    if (payload.TryGetProperty("offset", out var o) && o.TryGetInt64(out var ov)) offset = ov;
                    if (payload.TryGetProperty("count", out var c) && c.TryGetInt32(out var cv)) count = Math.Max(16, Math.Min(4096, cv));
                }
                var total = new FileInfo(path).Length;
                if (offset < 0) offset = 0;
                if (offset > total) offset = total;
                var dump = Formats.HexDumpRange(path, offset, count, out _);
                return new { dump, offset, total };
            }
            case "file.props":
            {
                var path = GetString(payload, "path") ?? "";
                if (!File.Exists(path)) throw new Exception("文件不存在");
                return await Task.Run(() => FileInspector.Describe(path));
            }
            case "file.hash":
            {
                var path = GetString(payload, "path") ?? "";
                if (!File.Exists(path)) throw new Exception("文件不存在");
                return await Task.Run(() => FileInspector.Sha256(path));
            }
            case "open.external":
            {
                var tool = GetString(payload, "tool") ?? "";
                var path = GetString(payload, "path") ?? "";
                if (tool == "folder")
                {
                    if (File.Exists(path)) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
                    else if (Directory.Exists(path)) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
                    return "已打开所在文件夹";
                }
                return "未执行操作";
            }
            case "pw.recover":
            {
                var rp = GetString(payload, "path") ?? "";
                if (!File.Exists(rp)) throw new Exception("文件不存在");
                _recoverCts?.Cancel();
                _recoverCts = new CancellationTokenSource();
                var cts = _recoverCts;
                var rpath = rp;
                var opt = new RecoverOptions();
                if (payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("options", out var op) && op.ValueKind == JsonValueKind.Object)
                {
                    opt.Mode = GetString(op, "mode") ?? "dict";
                    opt.WordlistPath = GetString(op, "wordlistPath") ?? "";
                    if (op.TryGetProperty("rules", out var rEl) && rEl.ValueKind == JsonValueKind.True) opt.Rules = true;
                    opt.Mask = GetString(op, "mask") ?? "";
                    opt.Charset = GetString(op, "charset") ?? "0123456789";
                    if (op.TryGetProperty("minLen", out var mn) && mn.TryGetInt32(out var mnv)) opt.MinLen = mnv;
                    if (op.TryGetProperty("maxLen", out var mx) && mx.TryGetInt32(out var mxv)) opt.MaxLen = mxv;
                    if (op.TryGetProperty("threads", out var th) && th.TryGetInt32(out var thv)) opt.Threads = thv;
                    opt.StartFrom = GetString(op, "startFrom") ?? "";
                    opt.EndAt = GetString(op, "endAt") ?? "";
                    if (op.TryGetProperty("dictStartLine", out var dl) && dl.TryGetInt32(out var dlv)) opt.DictStartLine = dlv;
                    if (op.TryGetProperty("smartMutations", out var sm) && sm.ValueKind == JsonValueKind.True) opt.SmartMutations = true;
                    if (op.TryGetProperty("casePerms", out var cp) && cp.ValueKind == JsonValueKind.True) opt.CasePerms = true;
                    if (op.TryGetProperty("oem", out var om) && om.ValueKind == JsonValueKind.True) opt.Oem = true;
                    opt.RulesText = GetString(op, "rulesText") ?? "";
                    opt.HashFilePath = GetString(op, "hashFilePath") ?? "";
                    if (op.TryGetProperty("autoSave", out var asv) && asv.ValueKind == JsonValueKind.False) opt.AutoSave = false;
                }
                try
                {
                    var res = await Task.Run(() => RecoveryService.Recover(rpath, opt, pr => PostEvent("pw.progress", new { tries = pr.Tries, speed = pr.Speed, current = pr.Current, msg = pr.Message }), cts.Token));
                    return new { found = res.Found, password = res.Password, message = res.Message, tries = res.Tries };
                }
                catch (OperationCanceledException)
                {
                    return new { found = false, password = "", message = "已停止恢复", tries = 0 };
                }
                finally { if(_recoverCts==cts) _recoverCts=null; }
            }
            case "pw.recoverCancel":
                _recoverCts?.Cancel();
                return true;
            case "nav.ratings":
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd(AppInfo.UserAgent);
                var keysJson = "[]";
                if (payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("keys", out var kEl) && kEl.ValueKind == JsonValueKind.Array)
                {
                    keysJson = kEl.GetRawText();
                }
                var content = new StringContent("{\"keys\":" + keysJson + "}", System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync("https://heyue-rating-worker.heyue-rating-api.workers.dev/ratings", content);
                return await resp.Content.ReadAsStringAsync();
            }
            case "nav.cache":
            {
                var txt = TryReadText(AppPaths.NavCacheFile);
#if HY_PORTABLE
                if (!IsNavigationData(txt)) { var bundled=BundledNavigation(); return new { bundled.text, bundled.version, updatedAt = "", bundled = true }; }
#endif
                if (string.IsNullOrEmpty(txt)) return null;
                var meta = MetaStore.Load(AppPaths.NavMetaFile);
                return new { text = txt, version = meta?.Version ?? "", updatedAt = meta?.UpdatedAt ?? "" };
            }
            case "nav.fetch":
            {
                var (txt, srcUsed) = await FetchFirstAsync(NavSourceCandidates(), 10, dataRefresh: true);
                if (string.IsNullOrEmpty(txt))
                    throw new Exception("获取导航数据失败，请检查网络连接");
                txt=txt.Replace("\r\n", "\n");
                if (!IsNavigationData(txt)) throw new InvalidDataException("导航数据格式有误，已保留原有数据");
                // sha256 校验：与 manifest 不符（被篡改/传输损坏）则拒绝落盘并回退旧缓存
                var (expectedSha, ver) = await GetManifestDigestAsync("nav");
#if HY_PORTABLE
                if (string.IsNullOrEmpty(expectedSha)) throw new InvalidDataException("无法验证导航数据，已保留原有数据");
#endif
                if (!string.IsNullOrEmpty(expectedSha) && !Sha256Hex(txt).Equals(expectedSha, StringComparison.OrdinalIgnoreCase))
                {
                    Logger.Write("nav.fetch sha256 mismatch: expected " + expectedSha + " got " + Sha256Hex(txt));
                    var oldTxt = TryReadText(AppPaths.NavCacheFile);
                    if (IsNavigationData(oldTxt))
                    {
                        var oldMeta = MetaStore.Load(AppPaths.NavMetaFile);
                        return new { text = oldTxt, version = oldMeta?.Version ?? "", updatedAt = oldMeta?.UpdatedAt ?? "", warning = "数据校验失败，已使用本地缓存" };
                    }
                    throw new Exception("导航数据校验失败（sha256 不匹配），且无本地缓存可用");
                }
                File.WriteAllText(AppPaths.NavCacheFile, txt, Encoding.UTF8);
                var meta = new DataMeta
                {
                    Version = ver ?? "",
                    UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                    Source = srcUsed
                };
                MetaStore.Save(AppPaths.NavMetaFile, meta);
                Logger.Write("nav.fetch ok bytes=" + txt.Length + " version=" + meta.Version + " src=" + srcUsed);
                return new { text = txt, version = meta.Version, updatedAt = meta.UpdatedAt };
            }
            case "community.list":
            {
                var (txt, _) = await FetchFirstAsync(AppDataCandidates("community.json"), 8);
                var groups = new List<object>();
                if (!string.IsNullOrEmpty(txt))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(txt);
                        var root = doc.RootElement;
                        if (root.TryGetProperty("groups", out var g) && g.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var it in g.EnumerateArray())
                            {
                                bool active = true;
                                if (it.TryGetProperty("active", out var av) && (av.ValueKind == JsonValueKind.True || av.ValueKind == JsonValueKind.False)) active = av.GetBoolean();
                                groups.Add(new
                                {
                                    id = GetString(it, "id") ?? "",
                                    name = GetString(it, "name") ?? "",
                                    platform = GetString(it, "platform") ?? "qq",
                                    number = GetString(it, "number") ?? "",
                                    link = GetString(it, "link") ?? "",
                                    desc = GetString(it, "desc") ?? "",
                                    active
                                });
                            }
                        }
                        return new { groups, version = GetString(root, "version") ?? "", updatedAt = GetString(root, "updatedAt") ?? "" };
                    }
                    catch (Exception ex)
                    {
                        Logger.Write("community.list parse fail: " + ex.Message);
                    }
                }
                return new { groups, version = "", updatedAt = "", warning = "community fetch failed" };
            }
            case "announce.get":
                return await Announcements.GetAsync();
            case "data.check":
            {
                try
                {
                    var vers = await FetchManifestVersionsAsync();
                    var navLatest = vers.ContainsKey("nav") ? vers["nav"] : "";
                    var wikiLatest = vers.ContainsKey("wiki") ? vers["wiki"] : "";
                    if (string.IsNullOrEmpty(navLatest) && string.IsNullOrEmpty(wikiLatest))
                        {
#if HY_PORTABLE
                        var local = IsNavigationData(TryReadText(AppPaths.NavCacheFile)) ? MetaStore.Load(AppPaths.NavMetaFile)?.Version : null;
                        return new { nav = new { current = local ?? BundledNavigation().version, localOnly=true, bundled=local==null } };
#else
                        return new { error = "无法读取数据版本清单" };
#endif
                        }
                    var navCur = MetaStore.Load(AppPaths.NavMetaFile)?.Version ?? "";
                    var wikiCur = MetaStore.Load(AppPaths.WikiMetaFile)?.Version ?? "";
                    return new
                    {
                        nav = new { latest = navLatest, current = navCur, hasUpdate = !string.IsNullOrEmpty(navCur) && IsNewer(navLatest, navCur) },
                        wiki = new { latest = wikiLatest, current = wikiCur, hasUpdate = !string.IsNullOrEmpty(wikiCur) && IsNewer(wikiLatest, wikiCur) }
                    };
                }
                catch (Exception ex)
                {
                    return new { error = ex.Message };
                }
            }
            case "runtime.scan":
                return RuntimeService.Scan();
            case "runtime.install":
            {
                var key = GetString(payload, "key") ?? "";
                var msg = await RuntimeService.InstallAsync(key);
                return new { msg };
            }
            case "wiki.sync":
            {
                var (txt, srcUsed) = await FetchFirstAsync(WikiSourceCandidates(), 12, dataRefresh:true);
                if (string.IsNullOrEmpty(txt)) throw new Exception("同步 Wiki 失败：无法连接数据源");
                txt=txt.Replace("\r\n","\n");
                var (expectedSha, version) = await GetManifestDigestAsync("wiki");
                if (string.IsNullOrEmpty(expectedSha)) throw new InvalidDataException("无法验证 Wiki 数据，保留原有内容");
                if (!string.IsNullOrEmpty(expectedSha) && !Sha256Hex(txt).Equals(expectedSha, StringComparison.OrdinalIgnoreCase))
                {
                    Logger.Write("wiki.sync sha256 mismatch: expected " + expectedSha + " got " + Sha256Hex(txt));
                    throw new Exception("Wiki 数据校验失败（sha256 不匹配），已保留本地缓存");
                }
                _wiki = await WikiService.SyncFromTextAsync(txt, srcUsed, _settings.DataManifestUrl, version);
                return _wiki;
            }
            case "update.check":
                return await _updates.Inspect(false);
            case "update.pending":
                return await _updates.Inspect(true);
#if HY_PORTABLE
            case "update.download":
                return await _updates.Download(GetString(payload,"tag"), pct => PostEvent("update.progress",new { pct }));
            case "update.install":
            {
                var mode=GetString(payload,"automatic")== "auto";
                bool Ready()=> IsLoaded && !_sessions.Busy && _analyzeCts==null && _recoverCts==null &&
                    _settingsGate.CurrentCount==1 && !_choosingBackground && _moduleRestore?.IsCompleted!=false &&
                    (!mode || _settings.UpdateMode=="auto");
                var result=await _updates.Install(GetString(payload,"tag"), GetString(payload,"acceptedLatest"),
                    ()=>Task.FromResult(Ready()), (file,p)=>UpdateFiles.Launch(file,p,Ready));
                if(!result.Stale) _=Dispatcher.BeginInvoke(new Action(Close));
                return result;
            }
#endif
        }
        throw new Exception("未知操作：" + action);
    }

    private void StartRatingsBackgroundRefresh()
    {
        try
        {
            var meta = MetaStore.Load(AppPaths.RatingsMetaFile);
            var due = TimeSpan.FromSeconds(5);
            if (meta != null && DateTime.TryParse(meta.UpdatedAt, out var last))
            {
                var elapsed = DateTime.Now - last;
                if (elapsed.TotalHours < 24) due = TimeSpan.FromHours(24) - elapsed;
            }
            if (due < TimeSpan.FromSeconds(3)) due = TimeSpan.FromSeconds(3);
            _ratingsTimer = new System.Threading.Timer(_ => _ = RefreshRatingsAsync(true), null, due, TimeSpan.FromHours(24));
            Logger.Write("ratings refresh scheduled, first in " + (int)due.TotalSeconds + "s");
        }
        catch (Exception ex)
        {
            Logger.Write("ratings timer init fail: " + ex.Message);
        }
    }

    private static string RatingKeyOf(JsonElement it) => CoreUtils.RatingKeyOf(it);

    /// <summary>后台评分刷新：读取缓存的导航数据生成全部评分键，分批实时拉取评分，写缓存并推送给界面。</summary>
    private async Task RefreshRatingsAsync(bool pushEvent)
    {
        if (Interlocked.Exchange(ref _ratingsBusy, 1) == 1) return;
        try
        {
            var navTxt = TryReadText(AppPaths.NavCacheFile);
            if (string.IsNullOrEmpty(navTxt)) return;
            var keys = new List<string>();
            using (var doc = JsonDocument.Parse(navTxt))
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
                foreach (var cat in doc.RootElement.EnumerateObject())
                {
                    if (cat.Value.ValueKind != JsonValueKind.Array) continue;
                    foreach (var it in cat.Value.EnumerateArray())
                    {
                        if (it.ValueKind != JsonValueKind.Object) continue;
                        var k = RatingKeyOf(it);
                        if (!keys.Contains(k)) keys.Add(k);
                    }
                }
            }
            if (keys.Count == 0) return;
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd(AppInfo.UserAgent);
            var merged = new System.Text.Json.Nodes.JsonObject();
            for (var off = 0; off < keys.Count; off += 120)
            {
                var chunk = keys.GetRange(off, Math.Min(120, keys.Count - off));
                var body = "{\"keys\":" + JsonSerializer.Serialize(chunk) + "}";
                using var content = new StringContent(body, Encoding.UTF8, "application/json");
                using var resp = await http.PostAsync(RatingApiUrl, content);
                if (!resp.IsSuccessStatusCode)
                {
                    Logger.Write("ratings refresh http " + (int)resp.StatusCode);
                    return;
                }
                var txt = await resp.Content.ReadAsStringAsync();
                using var d2 = JsonDocument.Parse(txt);
                if (d2.RootElement.ValueKind != JsonValueKind.Object) continue;
                foreach (var p in d2.RootElement.EnumerateObject())
                    merged[p.Name] = System.Text.Json.Nodes.JsonNode.Parse(p.Value.GetRawText());
            }
            var now = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            var payload = new System.Text.Json.Nodes.JsonObject { ["refreshedAt"] = now, ["ratings"] = merged };
            File.WriteAllText(AppPaths.RatingsCacheFile, payload.ToJsonString(), Encoding.UTF8);
            MetaStore.Save(AppPaths.RatingsMetaFile, new DataMeta { Version = now, UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), Source = RatingApiUrl });
            Logger.Write("ratings refreshed keys=" + keys.Count);
            if (pushEvent) PostEvent("ratings", new { ratings = merged, refreshedAt = now });
        }
        catch (Exception ex)
        {
            Logger.Write("ratings refresh fail: " + ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _ratingsBusy, 0);
        }
    }

    private static string TryReadText(string path) => CoreUtils.TryReadText(path);

    private const string PagesDataBase = "https://cintser.github.io/HeyueGal.Toolbox/data/";
    private const string LegacyNavUrl = "https://heyue-org.github.io/web/assets/nav-pages/data.json";
    private const string LegacyWikiUrl = "https://heyue-org.github.io/web/WIKI-data.json";

    private IEnumerable<string> NavSourceCandidates()
    {
        yield return PagesDataBase + "nav-data.json";
        yield return _settings.NavSourceUrl;
        yield return LegacyNavUrl;
    }

    private IEnumerable<string> WikiSourceCandidates()
    {
        yield return PagesDataBase + "wiki-data.json";
        yield return _settings.WikiSourceUrl;
        yield return LegacyWikiUrl;
    }

    private IEnumerable<string> ManifestCandidates()
    {
        yield return PagesDataBase + "manifest.json";
        yield return _settings.DataManifestUrl;
    }


    private IEnumerable<string> AppDataCandidates(string file)
    {
        yield return PagesDataBase + file;
        yield return AppSettings.DefaultRepoRaw + "data/" + file;
    }

#if (DEBUG && HY_LOCAL_MODULES) || HY_PORTABLE
    private static async Task StartBundledModulesAsync(ModuleInstallContext ctx)
    {
        // Only seed once per module. Subsequent starts respect explicit disable/uninstall.
        foreach (var id in new[] { "gamecenter", "translation" })
        {
            try
            {
                var seeded = Path.Combine(AppPaths.DataDir, id + ".seeded");
                var record = ModuleHost.LoadState().Modules.FirstOrDefault(x => x.Id == id);
                bool initial = !File.Exists(seeded);
                if (record == null && !initial) continue;
                var sig = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "catalog", "modules.json.sig"));
                if (record == null || record.State == "install_failed" || record.Signature != sig)
                {
                    var result = record == null || record.State == "install_failed"
                        ? await ModuleInstaller.InstallAsync(id, ctx)
                        : await ModuleInstaller.UpdateAsync(id, ctx);
                    if (!(bool)result["ok"]) throw new InvalidDataException(JsonSerializer.Serialize(result));
                    if (record?.State == "disabled") ModuleInstaller.SetEnabled(id, false, ctx);
                }
                if (initial)
                {
                    var state = ModuleHost.LoadState().Modules.First(x => x.Id == id).State;
                    if (state == "installed")
                    {
                        var result = ModuleInstaller.SetEnabled(id, true, ctx);
                        if (!(bool)result["ok"]) throw new InvalidDataException(JsonSerializer.Serialize(result));
                    }
                    File.WriteAllText(seeded, id);
                }
            }
            catch (Exception ex) { Logger.Write("local module " + id + ": " + ex.Message); }
        }
        ModuleInstaller.RestoreEnabled(ctx);
    }
#endif

    private ModuleInstallContext ModuleCtx()
    {
        return new ModuleInstallContext
        {
            HostVersion = AppInfo.Version,
#if (DEBUG && HY_LOCAL_MODULES) || HY_PORTABLE
            RegistryEnabled = true,
            RegistryUrls = [new Uri(Path.Combine(AppContext.BaseDirectory, "catalog", "modules.json")).AbsoluteUri],
            SigUrls = [new Uri(Path.Combine(AppContext.BaseDirectory, "catalog", "modules.json.sig")).AbsoluteUri],
#else
            RegistryEnabled = false,
            RegistryUrls = AppDataCandidates("modules.json").ToList(),
            SigUrls = AppDataCandidates("modules.json.sig").ToList(),
            PackageMirrorBase = PagesDataBase + "packages/",
#endif
            Emit = (id, data) => PostEvent("moduleState", data),
            OnEnable = (id, rec) => ModuleSupervisor.Enable(id, rec, AppPaths.ModulesDir, Path.Combine(AppPaths.DataDir, "module-data"), AppInfo.Version, (mid, d) => PostEvent("moduleState", d)),
            OnDisable = id => ModuleSupervisor.Disable(id)
        };
    }

    private static bool IsNavigationData(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("gal", out _) &&
                root.EnumerateObject().All(p => p.Value.ValueKind == JsonValueKind.Array &&
                    p.Value.EnumerateArray().All(item => item.ValueKind == JsonValueKind.Object));
        }
        catch (JsonException) { return false; }
    }

#if HY_PORTABLE
    private static (string text,string version) BundledNavigation()
    {
        var assembly = typeof(MainWindow).Assembly;
        using var source = new StreamReader(assembly.GetManifestResourceStream("Offline.Navigation"), Encoding.UTF8);
        using var manifest = assembly.GetManifestResourceStream("Offline.Manifest");
        using var doc = JsonDocument.Parse(manifest);
        var nav = doc.RootElement.GetProperty("data").GetProperty("nav");
        var text = source.ReadToEnd().Replace("\r\n", "\n");
        if (!Sha256Hex(text).Equals(nav.GetProperty("sha256").GetString(), StringComparison.OrdinalIgnoreCase)
            || !IsNavigationData(text)) throw new InvalidDataException("内置导航数据校验失败");
        return (text, nav.GetProperty("version").GetString());
    }
#endif

    /// <summary>多数据源并发竞速：谁先成功用谁，避免某个源超时拖慢整体（单源限时）。</summary>
    private static async Task<(string text, string url)> FetchFirstAsync(IEnumerable<string> urls, int perTryTimeoutSec, bool dataRefresh = false)
    {
#if HY_PORTABLE
        // 首次进入使用内置数据。只在刷新导航或 Wiki 时访问官方数据源。
        if (!dataRefresh) return (null, null);
        urls = urls.Where(u => u == AppSettings.DefaultRepoRaw + "data/nav-data.json" ||
                               u == AppSettings.DefaultRepoRaw + "data/manifest.json" ||
                               u == PagesDataBase + "nav-data.json" || u == PagesDataBase + "manifest.json" ||
                               u == PagesDataBase + "wiki-data.json" || u == AppSettings.DefaultRepoRaw + "data/wiki-data.json");
#elif DEBUG && HY_LOCAL_MODULES
        urls = Array.Empty<string>();
#endif
        var list = urls.Where(u => !string.IsNullOrWhiteSpace(u)).Distinct().ToList();
        if (list.Count == 0) return (null, null);
        var tasks = list.Select(async u =>
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(perTryTimeoutSec));
            using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            http.DefaultRequestHeaders.UserAgent.ParseAdd(AppInfo.UserAgent);
            try
            {
                var txt = await http.GetStringAsync(u, cts.Token);
                return (u: u, txt: txt, err: (Exception)null);
            }
            catch (Exception ex)
            {
                return (u: u, txt: (string)null, err: ex);
            }
        }).ToList();
        while (tasks.Count > 0)
        {
            var done = await Task.WhenAny(tasks);
            tasks.Remove(done);
            var r = await done;
            if (r.txt != null) return (r.txt, r.u);
            Logger.Write("fetch fail " + r.u + ": " + r.err?.Message);
        }
        return (null, null);
    }

    private async Task<Dictionary<string, string>> FetchManifestVersionsAsync()
    {
        var res = new Dictionary<string, string>();
        var (txt, _) = await FetchFirstAsync(ManifestCandidates(), 8);
        if (string.IsNullOrEmpty(txt)) return res;
        using var doc = JsonDocument.Parse(txt);
        if (doc.RootElement.TryGetProperty("data", out var dd) && dd.ValueKind == JsonValueKind.Object)
        {
            foreach (var key in new[] { "nav", "wiki" })
            {
                if (dd.TryGetProperty(key, out var node) && node.TryGetProperty("version", out var v))
                    res[key] = v.GetString() ?? "";
            }
        }
        return res;
    }

    private static string Sha256Hex(string text) => CoreUtils.Sha256Hex(text);

    /// <summary>从 manifest 读取指定数据项的 version 与 sha256（并发竞速取第一个可用 manifest）。</summary>
    private async Task<(string sha, string version)> GetManifestDigestAsync(string key)
    {
        var (txt, _) = await FetchFirstAsync(ManifestCandidates(), 8, dataRefresh: key is "nav" or "wiki");
        if (string.IsNullOrEmpty(txt)) return ("", "");
        try
        {
            using var doc = JsonDocument.Parse(txt);
            if (doc.RootElement.TryGetProperty("data", out var data) && data.TryGetProperty(key, out var node))
            {
                var sha = node.TryGetProperty("sha256", out var sh) ? (sh.GetString() ?? "") : "";
                var ver = node.TryGetProperty("version", out var vv) ? (vv.GetString() ?? "") : "";
                return (sha, ver);
            }
        }
        catch (Exception ex)
        {
            Logger.Write("manifest parse fail: " + ex.Message);
        }
        return ("", "");
    }

    private static bool IsNewer(string latest, string current) => CoreUtils.IsNewer(latest, current);

    private async Task RunAnalysisAsync(string path, string mode, string run)
    {
        _analyzeCts?.Cancel();
        var cts = new CancellationTokenSource();
        _analyzeCts = cts;
        _analysisLog = null;
        var log = new AnalysisLog(path,run);
        void PostAnalyze(string type, string branch, string text, object layers = null)
        {
            if (cts.IsCancellationRequested) return;
            if (type == "leaf" && branch != "concl")
                log.Record(branch switch { "head" => "文件头", "ext" => "后缀与体积", "tail" => "尾部结构", "rule" => "规则匹配", _ => "分析" },text);
            if (type == "ask") log.Record("询问",text);
            if (type == "structure" && layers is List<AnalysisPreview.Layer> list) log.Structure(list);
            if (type is "done" or "error") { log.Finish(text); _analysisLog = log; }
            PostEvent("analyze", new { type, branch, text, run, layers });
        }
        try
        {
            PostAnalyze("status", null, "准备分析…");
            log.Record("文件大小",new FileInfo(path).Length.ToString("N0") + " 字节");
            var plan = await Task.Run(() => Analyzer.BuildPlan(path, mode == "deep"), cts.Token);
            await Task.Delay(300, cts.Token);
            foreach (var step in plan)
            {
                cts.Token.ThrowIfCancellationRequested();
                if (!string.IsNullOrEmpty(step.Ask))
                {
                    _pendingAnalyzeAnswer = new TaskCompletionSource<bool>();
                    PostAnalyze("ask", null, step.Ask);
                    var go = await _pendingAnalyzeAnswer.Task.WaitAsync(cts.Token);
                    log.Record("选择",go ? "继续分析" : "采用当前结果");
                    if (!go)
                    {
                        PostAnalyze("done", null, step.Stop);
                        return;
                    }
                    PostAnalyze("status", null, "继续分析…");
                    continue;
                }
                if (!string.IsNullOrEmpty(step.Status)) PostAnalyze("status", null, step.Status);
                await Task.Delay(mode == "deep" ? 650 : 750, cts.Token);
                PostAnalyze("leaf", step.Branch, step.Text);
            }
            cts.Token.ThrowIfCancellationRequested();
            PostAnalyze("status",null,"读取文件结构…");
            var layers = await Task.Run(() => AnalysisPreview.Read(path, cts.Token), cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            PostAnalyze("structure", null, "", layers);
            var final = await Task.Run(() => Analyzer.ComposeFinal(path, false, null), cts.Token);
            PostAnalyze("leaf", "concl", final);
            await Task.Delay(200, cts.Token);
            PostAnalyze("done", null, final);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            PostAnalyze("error", null, "分析失败：" + ex.Message);
        }
        finally
        {
            if (_analyzeCts == cts) { _analyzeCts = null; _pendingAnalyzeAnswer = null; }
            cts.Dispose();
        }
    }

}
