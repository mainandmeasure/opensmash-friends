// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using OpenSmash.FriendsCore;
#if WEBVIEW || FRIENDS_HAS_StartPlayCore
using Microsoft.Web.WebView2.Core;
#endif

namespace OpenSmash.Launcher;

internal static partial class DownloadConfirmation
{
    internal static bool BrowserFeedsEnabled =>
        string.Equals(Environment.GetEnvironmentVariable("OPENSMASH_CATALOG_BROWSER_FEEDS"), "on", StringComparison.OrdinalIgnoreCase);

    sealed record BrowserFeedProfile(string Source, string Endpoint, bool Challenged, bool ProbeByDefault, string? RssEndpoint);
    sealed record BrowserFeedConfig(BrowserFeedProfile[] BrowserFeeds);
    internal sealed record ManualBrowserProbe(TimeSpan Timeout, TimeSpan KeepOpen, Action<string> Report);
    sealed record BrowserText(int Status, string Type, string Body, bool Mitigated)
    {
        internal bool Challenged => Status == 403 || Mitigated ||
            Type.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) &&
            Body.Contains("Just a moment", StringComparison.OrdinalIgnoreCase);
    }

    static BrowserFeedProfile[] BrowserProfiles()
    {
        string configPath = Path.Combine(FriendsPage.CatalogFolder, "config", "sources.json");
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        BrowserFeedConfig? configured = null;
        try
        {
            if (File.Exists(configPath))
            {
                using var file = File.OpenRead(configPath);
                configured = JsonSerializer.Deserialize<BrowserFeedConfig>(file, options);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            System.Diagnostics.Debug.WriteLine("Using packaged browser profiles because the local profiles could not be read.");
        }
        using var defaults = typeof(FeedFetcher).Assembly.GetManifestResourceStream("Lumina.sources.json")!;
        return configured?.BrowserFeeds ??
            JsonSerializer.Deserialize<BrowserFeedConfig>(defaults, options)?.BrowserFeeds ?? Array.Empty<BrowserFeedProfile>();
    }

    internal static Func<CustomSourceRow, CancellationToken, Task<FeedFetchOutcome>?>? BrowserFeedReader(Form owner, bool interactive)
    {
        if (!BrowserFeedsEnabled) return null;
        var profiles = BrowserProfiles();
        return (source, token) =>
        {
            var profile = profiles.FirstOrDefault(p => p.Challenged &&
                string.Equals(p.Source, source.Url, StringComparison.OrdinalIgnoreCase));
            if (profile == null) return null;
            return ReadOnOwnerAsync(owner, profile, source.Cursor, interactive, token);
        };
    }

    static bool SameOrigin(Uri a, Uri b) => a.Scheme == b.Scheme && a.Port == b.Port &&
        string.Equals(a.IdnHost, b.IdnHost, StringComparison.OrdinalIgnoreCase);

    internal static int RunManualProbe(string source, int timeoutSeconds, int keepOpenSeconds)
    {
        var profile = BrowserProfiles().FirstOrDefault(p => source.Length == 0
            ? p.ProbeByDefault : string.Equals(source, p.Source, StringComparison.OrdinalIgnoreCase));
        if (profile is null || !Uri.TryCreate(profile.Endpoint, UriKind.Absolute, out var endpoint) ||
            !Uri.TryCreate(profile.Source, UriKind.Absolute, out var origin) ||
            !IsSafePublicHttps(origin) || !IsSafePublicHttps(endpoint) || !SameOrigin(origin, endpoint))
        {
            Console.Error.WriteLine("Probe requires a browser feed with a configured same-origin HTTPS endpoint.");
            return 2;
        }

        int result = 1;
        using var owner = new Form { ShowInTaskbar = false, Opacity = 0, Width = 1, Height = 1 };
        owner.Shown += async (_, _) =>
        {
            try
            {
                var probe = new ManualBrowserProbe(TimeSpan.FromSeconds(timeoutSeconds),
                    TimeSpan.FromSeconds(keepOpenSeconds), Console.WriteLine);
                var reply = await ReadBrowserTextAsync(owner, endpoint, CancellationToken.None, allowInteraction: true, probe);
                if (reply.Status == 200 && !reply.Challenged &&
                    reply.Type.StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
                {
                    int count = FeedFetcher.ParseWordPressPosts(reply.Body, endpoint.AbsoluteUri).Count;
                    Console.WriteLine($"posts: {count}");
                    if (count > 0) result = 0;
                }
            }
            catch (Exception ex) { Console.Error.WriteLine(ex.Message); }
            finally { owner.Close(); }
        };
        Application.Run(owner);
        return result;
    }

    static async Task<FeedFetchOutcome> ReadOnOwnerAsync(Form owner, BrowserFeedProfile profile, string? previousRoute,
        bool interactive, CancellationToken ct)
    {
        if (!Uri.TryCreate(profile.Source, UriKind.Absolute, out var root) || !IsSafePublicHttps(root) ||
            !Uri.TryCreate(profile.Endpoint, UriKind.Absolute, out var target) || !IsSafePublicHttps(target) ||
            !SameOrigin(root, target))
            throw new InvalidOperationException("Blocked: browser feed must stay on its configured HTTPS origin.");

        var result = new TaskCompletionSource<FeedFetchOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (owner.IsDisposed || !owner.IsHandleCreated)
            throw new InvalidOperationException("Blocked: the source window is closed.");
        owner.BeginInvoke((Action)(async () =>
        {
            try
            {
                bool hasRss = Uri.TryCreate(profile.RssEndpoint, UriKind.Absolute, out var rss) &&
                    IsSafePublicHttps(rss) && SameOrigin(root, rss);
                bool useRss = hasRss && previousRoute == "browser:rss";
                var reply = await ReadBrowserTextAsync(owner, useRss ? rss! : target, ct, allowInteraction: interactive);
                if (!useRss && hasRss && !reply.Challenged && reply.Status is 404 or 405 or 410)
                {
                    useRss = true;
                    reply = await ReadBrowserTextAsync(owner, rss!, ct, allowInteraction: interactive);
                }
                if (reply.Challenged)
                    throw new InvalidOperationException("Challenged: the browser session still needs a human check.");
                if (reply.Status != 200 || (!useRss && !reply.Type.StartsWith("application/json", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException($"Blocked: browser feed returned HTTP {reply.Status} or an unexpected response type.");
                var rows = useRss ? FeedFetcher.ParseRss(reply.Body, root.AbsoluteUri) :
                    FeedFetcher.ParseWordPressPosts(reply.Body, target.AbsoluteUri);
                if (rows.Count == 0)
                    throw new InvalidOperationException("Blocked: the browser feed returned no usable posts.");
                result.TrySetResult(new(false, rows, null, useRss ? "browser:rss" : "browser:wp-rest"));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { result.TrySetCanceled(ct); }
            catch (InvalidOperationException error) { result.TrySetException(error); }
            catch (Exception error)
            {
                result.TrySetException(new InvalidOperationException("Blocked: the browser could not read this feed.", error));
            }
        }));
        return await result.Task.WaitAsync(ct).ConfigureAwait(false);
    }

    static async Task<BrowserText> ReadBrowserTextAsync(Form owner, Uri target, CancellationToken ct, bool allowInteraction) =>
        await ReadBrowserTextAsync(owner, target, ct, allowInteraction, manual: null);

    static async Task<BrowserText> ReadBrowserTextAsync(Form owner, Uri target, CancellationToken ct,
        bool allowInteraction, ManualBrowserProbe? manual, GatewayListing? listingDocument = null)
    {
#if WEBVIEW || FRIENDS_HAS_StartPlayCore
        ct.ThrowIfCancellationRequested();
        var origin = new Uri(target.GetLeftPart(UriPartial.Authority) + "/");
        using var dialog = DiscoveryPane(owner, target, out var panel, out var status);
        var held = Stopwatch.StartNew();
        using var stopped = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var next = new Button { Text = "Continue", Dock = DockStyle.Bottom, Height = 36 };
        next.Visible = false;
        dialog.Controls.Add(next);
        dialog.FormClosing += (_, e) =>
        {
            if (e.CloseReason != CloseReason.UserClosing) return;
            e.Cancel = true;
            stopped.Cancel();
        };
        FormClosedEventHandler ownerClosed = (_, _) => stopped.Cancel();
        owner.FormClosed += ownerClosed;
        CoreWebView2Controller? controller = null;
        CoreWebView2? page = null;
        EventHandler<CoreWebView2NavigationStartingEventArgs>? onStarting = null;
        EventHandler<CoreWebView2NavigationCompletedEventArgs>? onCompleted = null;
        bool leased = false;
        try
        {
            using var probe = CancellationTokenSource.CreateLinkedTokenSource(stopped.Token);
            var reveal = listingDocument?.RevealFor(target);
            probe.CancelAfter(TimeSpan.FromSeconds(reveal == null ? 20 : 35));
            _ = dialog.Handle;
            _ = panel.Handle;
            await ResolutionSurface.WaitAsync(probe.Token);
            leased = true;
            controller = await GetResolutionControllerAsync(probe.Token);
            controller.ParentWindow = panel.Handle;
            controller.IsVisible = true;
            page = controller.CoreWebView2;
            controller.Bounds = panel.ClientRectangle;
            panel.Resize += (_, _) => { if (controller != null) controller.Bounds = panel.ClientRectangle; };

            var navigated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int navigationStatus = 0;
            long revision = 0;
            ulong navigationId = 0;
            onStarting = (_, e) =>
            {
                if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || !SameOrigin(origin, uri))
                {
                    e.Cancel = true;
                    return;
                }
                navigationId = e.NavigationId;
                navigationStatus = 0;
                revision++;
            };
            onCompleted = (_, e) =>
            {
                if (e.NavigationId != navigationId) return;
                navigationStatus = e.HttpStatusCode;
                manual?.Report($"navigated: HTTP {navigationStatus}");
                navigated.TrySetResult();
            };
            page.NavigationStarting += onStarting;
            page.NavigationCompleted += onCompleted;
            if (manual is not null)
            {
                dialog.ShowInTaskbar = true;
                dialog.TopMost = false;
                dialog.Show();
                held.Restart();
                manual.Report($"profile: {page.Profile.ProfilePath}");
            }
            page.Navigate((listingDocument != null ? target : origin).AbsoluteUri);
            using var interactive = CancellationTokenSource.CreateLinkedTokenSource(stopped.Token);
            if (manual is not null) interactive.CancelAfter(manual.Timeout);
            var first = manual is null ? probe.Token : interactive.Token;
            bool ready = false;
            try
            {
                await navigated.Task.WaitAsync(first);
                ready = await WaitForClearanceAsync(page, origin, () => (navigationStatus, revision),
                    manual?.Timeout ?? TimeSpan.FromSeconds(20), first, manual?.Report);
            }
            catch (OperationCanceledException) when (first.IsCancellationRequested && !stopped.IsCancellationRequested) { }
            BrowserText reply;
            if (ready)
            {
                if (listingDocument != null)
                {
                    if (reveal != null)
                        return await ObserveRevealAsync(page, target, reveal, first);
                    var settle = Stopwatch.StartNew();
                    while (settle.Elapsed < TimeSpan.FromSeconds(5))
                    {
                        if (!Uri.TryCreate(page.Source, UriKind.Absolute, out var current) || current != target)
                            return new BrowserText(400, "", "", false);
                        var encoded = await page.ExecuteScriptAsync(@"(() => [
                            document.body?.innerText || '',
                            ...Array.from(document.querySelectorAll('textarea,pre,code'), field => field.value || field.innerText)
                        ].join(String.fromCharCode(10)).slice(0, 1000000))()").WaitAsync(first);
                        string text = JsonSerializer.Deserialize<string>(encoded) ?? "";
                        if (listingDocument.ExtractCandidates(text).Count > 0)
                            return new BrowserText(200, "text/plain", text, false);
                        await Task.Delay(250, first);
                    }
                    return new BrowserText(200, "text/plain", "", false);
                }
                reply = await ReadInPageAsync(page, target, first);
                manual?.Report($"fetch status: HTTP {reply.Status}");
                if (!reply.Challenged || !allowInteraction) return reply;
            }
            else if (!allowInteraction || manual is not null)
            {
                manual?.Report("fetch status: not attempted while the document is challenged");
                return new BrowserText(navigationStatus == 0 ? 403 : navigationStatus, "text/html", "", true);
            }

            if (manual is null) interactive.CancelAfter(TimeSpan.FromSeconds(90));
            status.Text = "Complete the site's human check, then select Continue.";
            next.Visible = true;
            if (!dialog.Visible) dialog.Show(owner);
            if (ready) page.Navigate(target.AbsoluteUri);
            while (true)
            {
                var confirmed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                EventHandler confirm = (_, _) => confirmed.TrySetResult();
                next.Click += confirm;
                try { await confirmed.Task.WaitAsync(interactive.Token); }
                finally { next.Click -= confirm; }
                ready = await WaitForClearanceAsync(page, origin, () => (navigationStatus, revision),
                    TimeSpan.FromSeconds(20), interactive.Token, manual?.Report);
                if (!ready)
                {
                    status.Text = "The site's check is still active. Complete it before selecting Continue again.";
                    continue;
                }
                reply = await ReadInPageAsync(page, target, interactive.Token);
                manual?.Report($"fetch status: HTTP {reply.Status}");
                return reply;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException(stopped.IsCancellationRequested
                ? "Challenged: the browser check was closed."
                : "Challenged: the browser check expired.");
        }
        finally
        {
            if (manual is not null && dialog.Visible && !stopped.IsCancellationRequested)
            {
                TimeSpan remaining = manual.KeepOpen - held.Elapsed;
                if (remaining > TimeSpan.Zero)
                {
                    manual.Report("holding window for inspection");
                    try { await Task.Delay(remaining, stopped.Token); }
                    catch (OperationCanceledException) { }
                }
            }
            owner.FormClosed -= ownerClosed;
            var openController = controller;
            controller = null;
            try
            {
                if (page is not null && openController is not null)
                {
                    if (onStarting is not null) page.NavigationStarting -= onStarting;
                    if (onCompleted is not null) page.NavigationCompleted -= onCompleted;
                    page.Stop();
                    openController.IsVisible = false;
                    openController.ParentWindow = ResolutionParking!.Handle;
                    page.Navigate("about:blank");
                }
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                openController?.Close();
                ResolutionController = null;
            }
            finally { if (leased) ResolutionSurface.Release(); }
        }
#else
        await Task.CompletedTask;
        throw new InvalidOperationException("Blocked: WebView2 is required for this source.");
#endif
    }

    internal static async Task<IReadOnlyList<Uri>> ReadGatewayListingAsync(Form owner, GatewayListing profile,
        Uri gateway, CancellationToken ct)
    {
        if (!profile.MatchesGateway(gateway)) return Array.Empty<Uri>();
        var reply = await ReadBrowserTextAsync(owner, gateway, ct, allowInteraction: false, manual: null, listingDocument: profile);
        return reply.Status == 200 && !reply.Challenged ? profile.ExtractCandidates(reply.Body) : Array.Empty<Uri>();
    }

    internal static int PrintGatewayListing(string address, string fixture)
    {
        var profile = GatewayListing.Load(Path.Combine(FriendsPage.CatalogFolder, "config", "hosters.json"));
        bool diagnostics = string.Equals(Environment.GetEnvironmentVariable("OPENSMASH_CATALOG_REVEAL_PROBE"), "on", StringComparison.OrdinalIgnoreCase);
        if (!Uri.TryCreate(address, UriKind.Absolute, out var gateway) ||
            (!profile.MatchesGateway(gateway) && !(diagnostics && profile.RevealFor(gateway) != null)))
        {
            Console.Error.WriteLine("UnknownLayout: URL does not match the configured listing gateway.");
            return 2;
        }

        int Report(IReadOnlyList<Uri> candidates)
        {
            Console.WriteLine($"hop 0 | listing | {gateway.IdnHost} | {candidates.Count} deferred");
            foreach (var candidate in candidates)
            {
                string name = FeedFetcher.IsArchiveLink(candidate.AbsoluteUri) ? FeedFetcher.ArchiveFileName(candidate) : "(filename unavailable)";
                Console.WriteLine($"deferred | {candidate.IdnHost} | {name.Replace('\r', ' ').Replace('\n', ' ')}");
            }
            return candidates.Count == 0 ? 1 : 0;
        }

        try
        {
            if (diagnostics && profile.RevealFor(gateway) != null && fixture.Length > 0) return 2;
            if (fixture.Length > 0) return Report(profile.ExtractCandidates(File.ReadAllText(fixture)));
            int exit = 1;
            using var owner = new Form { ShowInTaskbar = false, Opacity = 0, Width = 1, Height = 1 };
            owner.Shown += async (_, _) =>
            {
                try
                {
                    bool observe = diagnostics && profile.RevealFor(gateway) != null;
                    using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(observe ? 36 : 25));
                    if (observe)
                    {
                        var observation = await ReadBrowserTextAsync(owner, gateway, budget.Token, false, null, profile);
                        Console.WriteLine(observation.Type == "observation" ? observation.Body : "UnknownLayout");
                        return;
                    }
                    exit = Report(await ReadGatewayListingAsync(owner, profile, gateway, budget.Token));
                }
                catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException)
                {
                    Console.Error.WriteLine("The listing could not be read in the browser.");
                }
                finally { owner.Close(); }
            };
            Application.Run(owner);
            return exit;
        }
        catch (IOException)
        {
            Console.Error.WriteLine("The listing fixture could not be read.");
            return 2;
        }
    }

#if WEBVIEW || FRIENDS_HAS_StartPlayCore
    static readonly SemaphoreSlim ResolutionSurface = new(1, 1);
    static Form? ResolutionParking;
    static CoreWebView2Controller? ResolutionController;

    static async Task<CoreWebView2Controller> GetResolutionControllerAsync(CancellationToken ct)
    {
        if (ResolutionController is not null) return ResolutionController;
        ResolutionParking ??= new Form { ShowInTaskbar = false };
        var environment = await GetWebViewEnvironmentAsync().WaitAsync(ct);
        var controller = await environment.CreateCoreWebView2ControllerAsync(ResolutionParking.Handle);
        if (ct.IsCancellationRequested)
        {
            controller.Close();
            ct.ThrowIfCancellationRequested();
        }
        var page = controller.CoreWebView2;
        page.Settings.AreHostObjectsAllowed = page.Settings.IsWebMessageEnabled = false;
        page.Settings.IsGeneralAutofillEnabled = page.Settings.IsPasswordAutosaveEnabled = false;
        page.Settings.AreDefaultScriptDialogsEnabled = page.Settings.AreDefaultContextMenusEnabled = false;
        page.PermissionRequested += (_, e) => { e.State = CoreWebView2PermissionState.Deny; e.Handled = true; };
        page.NewWindowRequested += (_, e) => e.Handled = true;
        page.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
        page.DownloadStarting += (_, e) => { e.Handled = true; e.Cancel = true; };
        return ResolutionController = controller;
    }

    static async Task<bool> WaitForClearanceAsync(CoreWebView2 page, Uri origin,
        Func<(int Status, long Revision)> navigation, TimeSpan wait, CancellationToken ct, Action<string>? report)
    {
        var clock = Stopwatch.StartNew();
        string? lastTitle = null;
        bool? lastClearance = null;
        while (clock.Elapsed < wait && !ct.IsCancellationRequested)
        {
            var (status, revision) = navigation();
            if (status != 0 && Uri.TryCreate(page.Source, UriKind.Absolute, out var here) && SameOrigin(origin, here))
            {
                string title = page.DocumentTitle;
                var raw = await page.ExecuteScriptAsync(@"(() => ({
                    ready:document.readyState==='complete',
                    challenge:/just a moment|checking your browser|verify you are human|attention required/i.test(
                        (document.title || '')+' '+(document.body?.innerText || '').slice(0,1000)) ||
                        !!document.querySelector('#challenge-form, [id^=""cf-chl-""]')
                }))()").WaitAsync(ct);
                using var result = JsonDocument.Parse(raw);
                if (report is not null)
                {
                    bool present = (await page.CookieManager.GetCookiesAsync(origin.AbsoluteUri).WaitAsync(ct))
                        .Any(cookie => cookie.Name == "cf_clearance" &&
                            (cookie.IsSession || cookie.Expires.ToUniversalTime() > DateTime.UtcNow));
                    if (lastTitle != title) report($"title: {title.Replace('\r', ' ').Replace('\n', ' ')}");
                    if (lastClearance != present) report($"cf_clearance: {(present ? "present" : "absent")}");
                    lastTitle = title;
                    lastClearance = present;
                }
                if (navigation().Revision == revision && status is >= 200 and < 400 &&
                    result.RootElement.ValueKind == JsonValueKind.Object &&
                    result.RootElement.GetProperty("ready").GetBoolean() &&
                    !result.RootElement.GetProperty("challenge").GetBoolean())
                    return true;
            }
            try { await Task.Delay(500, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return false; }
        }
        return false;
    }

    internal static Task ClearResolutionCookiesAsync(CoreWebView2 page) =>
        page.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.Cookies);

    static async Task<BrowserText> ReadInPageAsync(CoreWebView2 page, Uri target, CancellationToken ct)
    {
        if (!Uri.TryCreate(page.Source, UriKind.Absolute, out var here) || !SameOrigin(here, target))
            throw new InvalidOperationException("Blocked: the browser left the configured source origin.");
        var response = new TaskCompletionSource<BrowserText>(TaskCreationOptions.RunContinuationsAsynchronously);
        async void Observe(object? sender, CoreWebView2WebResourceResponseReceivedEventArgs e)
        {
            if (!string.Equals(e.Request.Uri, target.AbsoluteUri, StringComparison.Ordinal)) return;
            try
            {
                var headers = e.Response.Headers;
                string type = headers.Contains("content-type") ? headers.GetHeader("content-type") : "";
                bool mitigated = headers.Contains("cf-mitigated");
                int status = e.Response.StatusCode;
                if (status != 200 || mitigated ||
                    !(type.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) ||
                      type.StartsWith("text/", StringComparison.OrdinalIgnoreCase) ||
                      type.StartsWith("application/rss+xml", StringComparison.OrdinalIgnoreCase) ||
                      type.StartsWith("application/xml", StringComparison.OrdinalIgnoreCase)))
                {
                    response.TrySetResult(new(status, type, "", mitigated));
                    return;
                }
                using var stream = await e.Response.GetContentAsync();
                using var body = new MemoryStream();
                var buffer = new byte[16384];
                int count;
                while (stream != null && (count = await stream.ReadAsync(buffer.AsMemory(), ct)) > 0)
                {
                    if (body.Length + count > 8 * 1024 * 1024)
                        throw new InvalidOperationException("Blocked: browser feed response is too large.");
                    body.Write(buffer, 0, count);
                }
                response.TrySetResult(new(status, type, Encoding.UTF8.GetString(body.ToArray()).TrimStart('\uFEFF'), false));
            }
            catch (Exception error) { response.TrySetException(error); }
        }
        page.WebResourceResponseReceived += Observe;
        try
        {
            string targetJson = JsonSerializer.Serialize(target.AbsoluteUri);
            await page.ExecuteScriptAsync(
                $"void fetch({targetJson}, {{credentials:'same-origin', mode:'same-origin', redirect:'error', cache:'no-store'}}).catch(() => {{}});")
                .WaitAsync(ct);
            return await response.Task.WaitAsync(ct);
        }
        finally { page.WebResourceResponseReceived -= Observe; }
    }
#endif
}
