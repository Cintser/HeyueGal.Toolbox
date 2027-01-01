using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace HeyueGal.Toolbox.Services;

internal sealed class ModulePageView(Grid surface, WebView2 main, string version, Action<string> failed, Func<string, string> picker = null,
    Action<System.Diagnostics.ProcessStartInfo> startProcess = null)
{
    // Bind launch/reveal to the latest visible library page of this official session.
    private readonly Dictionary<string, (int Revision, string Path)> _targets = new(StringComparer.Ordinal);
    private string GameAction(string method, JsonElement request, JsonElement reply)
    {
        if (method == "library.query")
        {
            _targets.Clear();
            foreach (var item in reply.GetProperty("items").EnumerateArray())
            {
                var game = item.GetProperty("game");
                _targets.Add(game.GetProperty("id").GetString(), (game.GetProperty("revision").GetInt32(), game.GetProperty("executable").GetString()));
            }
            return null;
        }
        var id = request.GetProperty("gameId").GetString();
        if (!Guid.TryParseExact(id, "N", out _) || !_targets.TryGetValue(id, out var target) ||
            target.Revision != request.GetProperty("revision").GetInt32() || reply.GetProperty("id").GetString() != id ||
            reply.GetProperty("revision").GetInt32() != target.Revision || reply.GetProperty("executable").GetString() != target.Path) return "stale_revision";
        var path = target.Path;
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path) || !char.IsAsciiLetter(path[0]) || path[1] != ':' ||
            path.AsSpan(2).Contains(':') || Path.GetFullPath(path) != path || !string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase) ||
            new DriveInfo(Path.GetPathRoot(path)).DriveType == DriveType.Network) return "invalid_path";
        var folder = Path.GetDirectoryName(path);
        if (!Directory.Exists(folder)) return "folder_missing";
        bool present = File.Exists(path);
        for (var part = present ? path : folder; part != null; part = Path.GetDirectoryName(part))
            if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0) return "linked_path";
        var info = new System.Diagnostics.ProcessStartInfo { UseShellExecute = false };
        if (method == "library.launch")
        {
            if (!present) return "candidate_missing";
            info.FileName = path;
            info.WorkingDirectory = folder;
        }
        else if (method == "library.reveal")
        {
            info.FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            if (present) info.ArgumentList.Add("/select,");
            info.ArgumentList.Add(present ? path : folder);
        }
        else return "permission_denied";
        try
        {
            if (startProcess != null) startProcess(info);
            else using (var process = System.Diagnostics.Process.Start(info)) { if (process == null) return "launch_failed"; }
            return null;
        }
        catch (System.ComponentModel.Win32Exception ex) { return ex.NativeErrorCode == 740 ? "requires_admin" : "launch_failed"; }
    }

    private string Pick(string action)
    {
        var owner = Window.GetWindow(surface);
        if (action == "library.pick")
        {
            var exe = new Microsoft.Win32.OpenFileDialog { Title = "选择游戏启动程序（仅选择，不运行）", Filter = "游戏启动程序|*.exe", CheckFileExists = true, Multiselect = false, AddToRecent = false, DereferenceLinks = false };
            return exe.ShowDialog(owner) == true ? exe.FileName : null;
        }
        if (action is "patch.importFile" or "save.importFile")
        {
            var kind = action == "save.importFile" ? "存档" : "补丁";
            var pickFile = new Microsoft.Win32.OpenFileDialog { Title = $"选择{kind}文件（只备份，不运行）", Filter = $"{kind}文件|*.*", CheckFileExists = true, Multiselect = false, AddToRecent = false };
            return pickFile.ShowDialog(owner) == true ? pickFile.FileName : null;
        }
        if (action is "library.scan" or "patch.importFolder" or "patch.restore" or "save.importFolder" or "save.restore")
        {
            var title = action switch { "patch.importFolder" => "选择只包含补丁的文件夹", "save.importFolder" => "选择存档文件夹（例如 savedata）", "patch.restore" or "save.restore" => "选择恢复位置（新建子目录，不覆盖原文件）", _ => "选择要扫描的游戏目录" };
            var folder = new Microsoft.Win32.OpenFolderDialog { Title = title, Multiselect = false, AddToRecent = false };
            return folder.ShowDialog(owner) == true ? folder.FolderName : null;
        }
        var file = new Microsoft.Win32.OpenFileDialog { Title = "选择明文脚本或对白", Filter = "明文脚本|*.txt;*.ks;*.rpy", CheckFileExists = true, Multiselect = false, AddToRecent = false };
        return file.ShowDialog(owner) == true ? file.FileName : null;
    }

    // Both WPF WebViews are native sibling HWNDs. Grid order alone does not order them.
    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

    private static void Raise(WebView2 view)
    {
        const uint noMoveSizeOrActivate = 0x0002 | 0x0001 | 0x0010 | 0x0200;
        if (view.Handle != IntPtr.Zero && !SetWindowPos(view.Handle, IntPtr.Zero, 0, 0, 0, 0, noMoveSizeOrActivate))
            Logger.Write("module window order failed: " + System.Runtime.InteropServices.Marshal.GetLastWin32Error());
    }

    private string _session;
    internal string OpenOfficial(string id)
    {
        if (id is not ("gamecenter" or "translation")) return null;
        Close();
        _source = ModuleSupervisor.Page(id);
        if (_source == null) return null;
        _session = Guid.NewGuid().ToString("N");
        return _session;
    }

    internal async Task<JsonElement?> CallOfficialAsync(JsonElement payload)
    {
        var source = _source;
        var session = _session;
        if (session == null || source == null || payload.ValueKind != JsonValueKind.Object ||
            !payload.TryGetProperty("session", out var key) || key.ValueKind != JsonValueKind.String || key.GetString() != session ||
            !payload.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object) return null;
        bool Active() => _session == session && _source == source && source.Current;
        // Leave the WebView message callback before opening a modal file picker.
        await System.Windows.Threading.Dispatcher.Yield();
        if (!Active()) return null;
        var response = await source.DispatchAsync(message.GetRawText(), version, picker ?? Pick, Active, GameAction);
        return response != null && Active() ? JsonSerializer.Deserialize<JsonElement>(response) : null;
    }

    private ModulePageSource _source;
    private WebView2 _view;
    private CancellationTokenSource _pending;
    private Thickness _margin;
    private const string Policy = "Cache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nContent-Security-Policy: default-src 'none'; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; font-src 'self'; connect-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'; worker-src 'none'";

    internal void Close()
    {
        _session = null;
        _targets.Clear();
        _source = null;
        _pending?.Cancel();
        _pending = null;
        var old = _view;
        _view = null;
        if (old == null) return;
        surface.Children.Remove(old);
        old.Dispose();
    }

    internal void CheckCurrent()
    {
        if (_source == null || _source.Current) return;
        var id = _source.Id;
        Close();
        failed(id);
    }

    internal bool Layout(JsonElement payload)
    {
        if (_session != null || _source == null || payload.ValueKind != JsonValueKind.Object || !payload.TryGetProperty("id", out var id) || id.GetString() != _source.Id) return false;
        double Side(string name)
        {
            if (!payload.TryGetProperty(name, out var field) || !field.TryGetDouble(out var value) || !double.IsFinite(value) || value < 0) throw new InvalidDataException();
            return value * main.ZoomFactor;
        }
        var next = new Thickness(Side("left"), Side("top"), Side("right"), Side("bottom"));
        if (next.Left <= 0 || next.Top <= 0 || next.Left + next.Right >= main.ActualWidth || next.Top + next.Bottom >= main.ActualHeight) return false;
        _margin = next;
        if (_view != null)
        {
            _view.Margin = next;
            if (_view.IsVisible) Raise(_pending == null ? _view : main);
        }
        return true;
    }

    internal async Task<bool> OpenAsync(string id, JsonElement payload)
    {
        if (id is "gamecenter" or "translation") return false;
        Close();
        var source = ModuleSupervisor.Page(id);
        if (source == null) return false;
        _source = source;
        using var pending = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        _pending = pending;
        var token = pending.Token;
        bool success = false;
        try
        {
            if (!Layout(payload)) return false;
            var assets = await Task.Run(() => source.ReadAssets(token), token);
            if (token.IsCancellationRequested || !source.Current) return false;
            // A controller created while Hidden can retain a 0 x 0 browser HWND
            // after navigation. Lay it out first, behind the loading message.
            var view = new WebView2 { Margin = _margin, AllowExternalDrop = false,
                DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 25, 29, 39) };
            _view = view;
            surface.Children.Add(view);
            surface.UpdateLayout();
            if (!view.IsVisible || view.ActualWidth <= 0 || view.ActualHeight <= 0) return false;
            Raise(main);
            var env = main.CoreWebView2.Environment;
            await view.EnsureCoreWebView2Async(env).WaitAsync(token);
            if (token.IsCancellationRequested || !source.Current) return false;
            var core = view.CoreWebView2;
            bool Active() => _view == view && source.Current;
            var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDefaultScriptDialogsEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.DownloadStarting += (_, e) => e.Cancel = true;
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.NavigationStarting += (_, e) => e.Cancel = !Active() || e.Uri != source.Url;
            core.FrameNavigationStarting += (_, e) => e.Cancel = true;
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) =>
            {
                var req = e.Request;
                if (Active() && req.Method == "GET" && assets.TryGetValue(req.Uri, out var asset))
                    e.Response = env.CreateWebResourceResponse(new MemoryStream(asset.Bytes, false), 200, "OK", "Content-Type: " + asset.Type + "\r\n" + Policy);
                else e.Response = env.CreateWebResourceResponse(null, 403, "Forbidden", "Cache-Control: no-store");
            };
            core.WebMessageReceived += async (sender, e) =>
            {
                if (!Active() || !ReferenceEquals(sender, core) || core.Source != source.Url) return;
                try
                {
                    var origin = e.Source;
                    var json = e.WebMessageAsJson;
                    await System.Windows.Threading.Dispatcher.Yield();
                    if (!Active() || core.Source != source.Url) return;
                    var reply = await source.ReplyAsync(origin, json, version, picker ?? Pick, Active);
                    if (reply != null && Active() && core.Source == source.Url) core.PostWebMessageAsJson(reply);
                }
                catch (Exception ex) { Logger.Write("module page message: " + ex.GetType().Name); }
            };
            core.ProcessFailed += (_, _) =>
            {
                loaded.TrySetResult(false);
                surface.Dispatcher.InvokeAsync(() =>
                {
                    if (_view != view) return;
                    Close();
                    failed(id);
                });
            };
            core.NavigationCompleted += (_, e) => loaded.TrySetResult(Active() && e.IsSuccess && core.Source == source.Url && e.HttpStatusCode == 200);
            core.Navigate(source.Url);
            if (!await loaded.Task.WaitAsync(token) || !Active() || token.IsCancellationRequested) return false;
            if (await core.ExecuteScriptAsync("innerWidth > 0 && innerHeight > 0").WaitAsync(token) != "true") return false;
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Loaded);
            if (!Active() || token.IsCancellationRequested) return false;
            Raise(view);
            success = true;
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex) { Logger.Write("module page " + id + ": " + ex.Message); return false; }
        finally
        {
            if (_pending == pending)
            {
                _pending = null;
                if (!success) Close();
            }
        }
    }
}
