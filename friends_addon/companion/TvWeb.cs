// SPDX-License-Identifier: GPL-3.0-or-later
// A page in Windows' own browser part (WebView2) that is never seen: it belongs to a window that cannot be shown, takes no keys and no
// focus, and only its pictures come out, as the browser gives them to a recorder. It runs in the browser's own processes, below normal.
#nullable enable
#if WEBVIEW
using System.Drawing;
using System.Drawing.Imaging;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace OpenSmash.Launcher
{
    sealed class TvWeb : ITvPage
    {
        internal const string Place = "https://tv.opensmash.example/";
        // The window it belongs to is made and never shown, far from every screen, and takes no keys. (HWND_MESSAGE will not do: the browser
        // then puts a window of its own at the corner of the desktop, which counts as seen.)
        sealed class Unseen : NativeWindow { public Unseen() => CreateHandle(new CreateParams { Caption = "", X = -32000, Y = -32000, Width = TvLink.Wide, Height = TvLink.High, Style = unchecked((int)0x88000000), ExStyle = 0x08000080 }); }   // POPUP, DISABLED; NOACTIVATE, TOOLWINDOW
        Unseen? _window;
        readonly Action<string> _heard;
        readonly Func<int> _every;
        readonly string _html;
        CoreWebView2Controller? _web;
        volatile TvPicture? _newest;
        volatile string _trouble = "";
        volatile bool _done;
        int _serial;
        long _last;

        public TvPicture? Newest => _newest;
        public string Trouble => _trouble;

        /// <param name="folder">where the browser keeps its own things</param>
        /// <param name="every">how many milliseconds are to be between two pictures</param>
        /// <param name="heard">what the page says, on this thread</param>
        public TvWeb(string folder, string html, Func<int> every, Action<string> heard) { (_html, _every, _heard) = (html, every, heard); _ = Open(folder); }

        async Task Open(string folder)
        {
            try
            {
                var how = new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required --disable-features=CalculateNativeWinOcclusion,HardwareMediaKeyHandling --disable-backgrounding-occluded-windows --disable-renderer-backgrounding") { IsCustomCrashReportingEnabled = true };
                var place = await CoreWebView2Environment.CreateAsync(null, folder, how);
                var web = await place.CreateCoreWebView2ControllerAsync((_window = new Unseen()).Handle);
                if (_done) { web.Close(); _window.DestroyHandle(); return; }
                _web = web;
                web.ShouldDetectMonitorScaleChanges = false;
                web.RasterizationScale = 1;
                web.Bounds = new Rectangle(0, 0, TvLink.Wide, TvLink.High);
                web.IsVisible = true;
                var v = web.CoreWebView2;
                var s = v.Settings;
                s.AreDevToolsEnabled = s.AreDefaultContextMenusEnabled = s.AreDefaultScriptDialogsEnabled = s.AreHostObjectsAllowed = s.IsStatusBarEnabled = s.IsZoomControlEnabled = false;
                s.AreBrowserAcceleratorKeysEnabled = s.IsGeneralAutofillEnabled = s.IsPasswordAutosaveEnabled = s.IsBuiltInErrorPageEnabled = false;
                v.NewWindowRequested += (_, e) => e.Handled = true;   // (no other window, ever)
                v.NavigationStarting += (_, e) => e.Cancel = e.Uri != Place;
                v.DownloadStarting += (_, e) => { e.Cancel = true; e.Handled = true; };
                v.PermissionRequested += (_, e) => { e.State = CoreWebView2PermissionState.Deny; e.Handled = true; };
                v.ProcessFailed += (_, e) => { if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited) _trouble = "It stopped. Turn the TV off and on"; };
                v.WebMessageReceived += (_, e) => { if (!_done && e.Source.StartsWith(Place, StringComparison.Ordinal)) try { _heard(e.TryGetWebMessageAsString()); } catch (ArgumentException) { } };
                v.AddWebResourceRequestedFilter(Place + "*", CoreWebView2WebResourceContext.All);
                v.WebResourceRequested += (_, e) => e.Response = place.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(e.Request.Uri == Place ? _html : "")), e.Request.Uri == Place ? 200 : 404, "OK", "Content-Type: text/html; charset=utf-8");
                v.GetDevToolsProtocolEventReceiver("Page.screencastFrame").DevToolsProtocolEventReceived += (_, e) => Frame(e.ParameterObjectAsJson);
                v.Navigate(Place);
                await v.CallDevToolsProtocolMethodAsync("Page.startScreencast", $"{{\"format\":\"jpeg\",\"quality\":80,\"maxWidth\":{TvLink.Wide},\"maxHeight\":{TvLink.High},\"everyNthFrame\":1}}");
            }
            catch (WebView2RuntimeNotFoundException) { _trouble = "Windows' WebView2 is missing on this PC"; }
            catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException or DllNotFoundException or ObjectDisposedException) { if (!_done) _trouble = "It did not start on this PC"; }
        }

        // The browser waits with the next one until this one is said to be done: so they come only as fast as the game takes them
        async void Frame(string json)
        {
            int session = 0;
            try
            {
                var next = await Task.Run(() =>
                {
                    using var all = JsonDocument.Parse(json);
                    session = all.RootElement.GetProperty("sessionId").GetInt32();
                    using var b = new Bitmap(new MemoryStream(all.RootElement.GetProperty("data").GetBytesFromBase64()));
                    return b.Width is < 1 or > 4096 || b.Height is < 1 or > 4096 ? null : new TvPicture(TvCards.Bytes(b), b.Width, b.Height, 0);
                });
                if (next != null && !_done) _newest = next with { Serial = ++_serial };
            }
            catch (Exception e) when (e is JsonException or ArgumentException or KeyNotFoundException or FormatException or InvalidOperationException or System.Runtime.InteropServices.ExternalException) { }
            // (it sends two or three ahead: each has its own turn, so that all of them together come no faster)
            long now = Environment.TickCount64;
            _last = Math.Clamp(_last + _every(), now, now + 2000);
            if (_last > now) await Task.Delay((int)(_last - now));
            if (_done || _web is not { } web) return;
            try { await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Page.screencastFrameAck", "{\"sessionId\":" + session + "}"); }
            catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or ObjectDisposedException) { }
        }

        public void Tell(string json)
        {
            if (_done || _web is not { } web) return;
            try { web.CoreWebView2.PostWebMessageAsJson(json); } catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException) { }
        }

        public void Dispose()
        {
            if (_done) return;
            _done = true;
            try { _web?.Close(); } catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException) { }
            if (_web != null || _trouble.Length > 0) _window?.DestroyHandle();   // (else Open does it)
            _web = null; _newest = null;
        }
    }
}
#endif
