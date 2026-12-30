// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System;
using System.Drawing;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using OpenSmash.FriendsCore;
#if WEBVIEW || FRIENDS_HAS_StartPlayCore
using Microsoft.Web.WebView2.Core;
#endif

namespace OpenSmash.Launcher
{
    // Safe in-launcher confirmation for manual downloads. Never auto-clicks ad/provider buttons,
    // never follows popup/popunder windows, and blocks known ad-locker / misleading redirector hosts.
    internal static partial class DownloadConfirmation
    {
        internal sealed class ProviderUnavailable : IOException
        {
            public ProviderUnavailable() : base("Provider unavailable. Choose another source or try again later.") { }
        }

        internal sealed class BlockedAdHostException : IOException
        {
            public string Host { get; }
            public BlockedAdHostException(string host)
                : base($"Blocked {host}: routes clicks to misleading ad overlays or regional offer walls. Use an official project or maintainer release link instead.")
            {
                Host = host;
            }
        }

        internal static bool IsBlockedAdHost(string? host) => FeedFetcher.IsBlockedAdHost(host);

        internal static bool IsSafePublicHttps(Uri u) =>
            u.IsAbsoluteUri && u.Scheme == Uri.UriSchemeHttps && u.IsDefaultPort && !u.IsLoopback &&
            u.UserInfo.Length == 0 && u.HostNameType == UriHostNameType.Dns && u.Host.Contains('.') &&
            !IsBlockedAdHost(u.Host);

        /// <summary>Accept only archive URLs that are direct for their provider; page URLs must be resolved first.</summary>
        internal static bool IsExpectedDirectUrl(Uri u)
        {
            if (!IsSafePublicHttps(u) || !FeedFetcher.IsArchiveLink(u.AbsoluteUri)) return false;
            string host = u.IdnHost.ToLowerInvariant();
            if (host is "fuckingfast.co" or "www.fuckingfast.co") return false;
            if (host == "dl.fuckingfast.co") return u.AbsolutePath.StartsWith("/dl/", StringComparison.OrdinalIgnoreCase);
            return true;
        }

        static bool IsFuckingFastDirect(Uri u) => IsSafePublicHttps(u) &&
            string.Equals(u.IdnHost, "dl.fuckingfast.co", StringComparison.OrdinalIgnoreCase) &&
            u.AbsolutePath.StartsWith("/dl/", StringComparison.OrdinalIgnoreCase);

        internal static bool IsProviderPageUrl(Uri u)
        {
            if (!IsSafePublicHttps(u) || IsExpectedDirectUrl(u)) return false;
            string h = u.IdnHost.ToLowerInvariant();
            return h == "filekeeper.net" || h.EndsWith(".filekeeper.net", StringComparison.Ordinal) ||
                h == "fuckingfast.co" || h.EndsWith(".fuckingfast.co", StringComparison.Ordinal) ||
                h == "datanodes.to" || h.EndsWith(".datanodes.to", StringComparison.Ordinal) ||
                h == "keeplinks.org" || h.EndsWith(".keeplinks.org", StringComparison.Ordinal) ||
                h == "gofile.io" || h.EndsWith(".gofile.io", StringComparison.Ordinal) ||
                h == "pixeldrain.com" || h.EndsWith(".pixeldrain.com", StringComparison.Ordinal) ||
                h == "buzzheavier.com" || h.EndsWith(".buzzheavier.com", StringComparison.Ordinal) ||
                h == "1fichier.com" || h.EndsWith(".1fichier.com", StringComparison.Ordinal) ||
                h == "mediafire.com" || h.EndsWith(".mediafire.com", StringComparison.Ordinal) ||
                h == "qiwi.gg" || h.EndsWith(".qiwi.gg", StringComparison.Ordinal) ||
                h == "vikingfile.com" || h.EndsWith(".vikingfile.com", StringComparison.Ordinal) ||
                h.StartsWith("tunnel", StringComparison.Ordinal) && h.EndsWith(".dlproxy.uk", StringComparison.Ordinal);
        }

        static Uri NameResolvedLink(Uri direct, Uri source)
        {
            if (source.Fragment.Length <= 1) return direct;
            return new UriBuilder(direct) { Fragment = source.Fragment[1..] }.Uri;
        }

        internal static bool IsAllowedNavigation(Uri source, Uri target) =>
            FeedFetcher.IsAllowedSameSiteNavigation(source, target);

        static readonly Dictionary<string, double> Rates = new();
        internal static int DefaultTier(string? host) => host switch
        {
            "FuckingFast" => 3,
            "FileKeeper.net" => 2,
            "DataNodes" => 1,
            _ => 0
        };

        internal static double Rate(string? host)
        {
            if (host == null) return 0;
            if (Rates.TryGetValue(host, out double remembered)) return remembered;
            try
            {
                var file = Path.Combine(FriendsPage.CatalogFolder, host + ".speed");
                if (File.GetLastWriteTimeUtc(file) > DateTime.UtcNow.AddDays(-7) &&
                    long.TryParse(File.ReadAllText(file), out long value) && value > 0) return Rates[host] = value;
            }
            catch (Exception) { }
            return Rates[host] = 0;
        }

        internal static void RecordRate(string? host, long bytes, double seconds)
        {
            if (host == null || bytes < 1048576 || seconds < 1) return;
            double prior = Rate(host);
            double speed = bytes / seconds;
            Rates[host] = prior > 0 ? .3 * prior + .7 * speed : speed;
            try { File.WriteAllText(Path.Combine(FriendsPage.CatalogFolder, host + ".speed"), ((long)Rates[host]).ToString()); }
            catch (Exception) { }
        }
        internal sealed class ChangeProvider : Exception { }

#if WEBVIEW || FRIENDS_HAS_StartPlayCore
        static readonly object EnvLock = new();
        static Task<CoreWebView2Environment>? SharedEnvTask;
        internal static Task<CoreWebView2Environment> GetWebViewEnvironmentAsync()
        {
            lock (EnvLock)
            {
                if (SharedEnvTask == null || SharedEnvTask.IsFaulted || SharedEnvTask.IsCanceled)
                    SharedEnvTask = CoreWebView2Environment.CreateAsync(null, Path.Combine(FriendsPage.CatalogFolder, "ConfirmWeb"));
                return SharedEnvTask;
            }
        }
#endif

        static string StripWww(string host) =>
            host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;

        static bool SameSite(string a, string b) =>
            string.Equals(StripWww(a), StripWww(b), StringComparison.OrdinalIgnoreCase);

        static async Task<List<Listing>> TryDiscoverNswVaultStaticAsync(Uri source, CancellationToken token)
        {
            var found = new List<Listing>();
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
                cts.CancelAfter(TimeSpan.FromSeconds(5));
                using var http = new System.Net.Http.HttpClient();
                using var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, source);
                req.Headers.UserAgent.ParseAdd(FeedFetcher.UserAgent);
                using var resp = await http.SendAsync(req, System.Net.Http.HttpCompletionOption.ResponseContentRead, cts.Token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return found;
                string html = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(
                    html, @"<a\b[^>]{0,1024}?\bhref\s*=\s*[""'](https://(?:www\.)?nswvault\.com/[^""'<>]*/download/\d+/?)[""'][^>]*>([\s\S]{1,300}?)</a>",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant,
                    TimeSpan.FromMilliseconds(500)))
                {
                    if (!Uri.TryCreate(System.Net.WebUtility.HtmlDecode(m.Groups[1].Value), UriKind.Absolute, out var link) || !seen.Add(link.AbsoluteUri)) continue;
                    if (!IsSafePublicHttps(link)) continue;
                    string text = System.Text.RegularExpressions.Regex.Replace(m.Groups[2].Value, @"<[^>]+>", " ");
                    text = System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ")).Trim();
                    if (text.Length > 0) found.Add(new(text.Length > 90 ? text[..90] : text, link));
                }
            }
            catch (Exception) { }
            return found;
        }

        // Some feeds list a game page, with direct archive choices rendered only after its scripts run.
        // Ad-locker redirectors (e.g. link-vault.org / helloword123.uk) are strictly refused.
        internal sealed record Listing(string Label, Uri Link);
        internal static async Task<List<Listing>> DiscoverAsync(Form owner, Uri source, bool interactive,
            CancellationToken token, Action<bool>? interactionChanged = null)
        {
#if WEBVIEW || FRIENDS_HAS_StartPlayCore
            if (IsBlockedAdHost(source.Host)) throw new BlockedAdHostException(source.Host);
            if (!IsSafePublicHttps(source)) return new();
            if (!interactive && SameSite(source.Host, "nswvault.com"))
            {
                var fastNsw = await TryDiscoverNswVaultStaticAsync(source, token);
                if (fastNsw.Count > 0) return fastNsw;
            }
            using var form = DiscoveryPane(owner, source, out var panel, out var status);
            _ = form.Handle;
            _ = panel.Handle;
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            bool closed = false;
            bool announcedInteraction = false;
            form.FormClosed += (_, _) => { closed = true; stop.Cancel(); };
            var env = await GetWebViewEnvironmentAsync();
            if (closed || owner.IsDisposed) throw new OperationCanceledException();
            var browser = await env.CreateCoreWebView2ControllerAsync(panel.Handle);
            try
            {
                if (closed) throw new OperationCanceledException();
                var page = browser.CoreWebView2;
                browser.Bounds = panel.ClientRectangle;
                panel.Resize += (_, _) => { if (!closed) browser.Bounds = panel.ClientRectangle; };
                browser.IsVisible = true;
                page.Settings.IsPasswordAutosaveEnabled = page.Settings.IsGeneralAutofillEnabled = false;
                page.Settings.AreHostObjectsAllowed = page.Settings.IsWebMessageEnabled = false;
                page.Settings.AreDefaultScriptDialogsEnabled = page.Settings.AreDefaultContextMenusEnabled = false;
                page.PermissionRequested += (_, e) => { e.State = CoreWebView2PermissionState.Deny; e.Handled = true; };
                page.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
                var discovered = new List<Listing>();
                bool sawBlockedAdLocker = false;

                // NEVER navigate the main view to popup/popunder URLs (fixes clicks opening Add Layer / free.helloword123.uk).
                page.NewWindowRequested += (_, e) =>
                {
                    e.Handled = true;
                    if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) && IsExpectedDirectUrl(NameResolvedLink(u, source)))
                    {
                        discovered.Add(new("", NameResolvedLink(u, source)));
                        return;
                    }
                    if (!closed) status.Text = "  Blocked popup / ad redirect. Only direct file downloads are allowed.";
                };

                // Enforce strict same-site navigation EVEN in interactive mode; block all off-site and ad-host redirects.
                page.NavigationStarting += (_, e) =>
                {
                    if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var u)) { e.Cancel = true; return; }
                    if (IsBlockedAdHost(u.Host))
                    {
                        sawBlockedAdLocker = true;
                        e.Cancel = true;
                        if (!closed) status.Text = "  Blocked ad-redirect host (" + u.Host + "). Use an official source instead.";
                        return;
                    }
                    if (IsExpectedDirectUrl(NameResolvedLink(u, source)))
                    {
                        e.Cancel = true;
                        discovered.Add(new("", NameResolvedLink(u, source)));
                        return;
                    }
                    if (IsFuckingFastDirect(u))
                    {
                        e.Cancel = true;
                        discovered.Add(new("", NameResolvedLink(u, source)));
                        return;
                    }
                    if (!IsAllowedNavigation(source, u))
                    {
                        e.Cancel = true;
                        if (!closed) status.Text = "  Blocked off-site redirect to " + u.Host + ".";
                        return;
                    }
                    if (interactive) form.Text = "Find files — " + u.Host;
                };

                page.DownloadStarting += (_, e) =>
                {
                    e.Handled = e.Cancel = true;
                    if (!Uri.TryCreate(e.DownloadOperation.Uri, UriKind.Absolute, out var u) || !IsSafePublicHttps(u)) return;
                    string file = Path.GetFileName(e.ResultFilePath);
                    var named = new UriBuilder(u) { Fragment = Uri.EscapeDataString(file) }.Uri;
                    if ((IsExpectedDirectUrl(named) || IsFuckingFastDirect(u) && source.Fragment.Length > 1))
                        discovered.Add(new("", NameResolvedLink(named, source)));
                    else if (!interactive) return;
                    else status.Text = "  This file type is unsupported. Choose another provider.";
                };

                bool followed = false;
                bool hardError = false;
                void ShowHumanCheck(string instruction)
                {
                    interactive = true;
                    status.Text = instruction;
                    if (!announcedInteraction)
                    {
                        announcedInteraction = true;
                        interactionChanged?.Invoke(true);
                    }
                    if (!form.Visible) form.Show(owner);
                }
                page.NavigationCompleted += (_, e) =>
                {
                    if (e.HttpStatusCode == 403 && !interactive && !closed && !owner.IsDisposed)
                    {
                        ShowHumanCheck("  Complete the security check on " + source.Host + " to load download options.");
                        return;
                    }
                    hardError = (!e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled) ||
                        (e.HttpStatusCode >= 400 && e.HttpStatusCode != 403);
                };
                page.Navigate(source.AbsoluteUri);
                var watch = System.Diagnostics.Stopwatch.StartNew();
                while (!closed && !owner.IsDisposed)
                {
                    await Task.Delay(250, stop.Token);
                    if (discovered.Count > 0) return discovered;
                    if (interactive && !form.Visible && watch.ElapsedMilliseconds > 500) form.Show(owner);
                    if (!interactive && watch.ElapsedMilliseconds > 7000) break;
                    if (!interactive && hardError) break;
                    if (!Uri.TryCreate(page.Source, UriKind.Absolute, out var here) || !IsSafePublicHttps(here)) continue;
                    string raw;
                    try
                    {
                        raw = await page.ExecuteScriptAsync(@"(() => {
                          const results=[];
                          const pageText=(document.title||'')+' '+(document.body?.innerText||'').slice(0,1000);
                          if(/verify you are human|checking your browser|just a moment|attention required/i.test(pageText)) return [['@human-check','']];
                          const arch=/\.(zip|7z|rar|nsp|xci|nsz|xcz|r\d\d)(\.\d+)?([?#]|$)/i;
                          let sawAdLocker=false;
                          for(const a of document.links){
                            if(!a.href.startsWith('https://') || a.href.length>4096) continue;
                            const host=(a.hostname||'').toLowerCase();
                            if(host==='link-vault.org'||host.endsWith('.link-vault.org')||host==='helloword123.uk'||host.endsWith('.helloword123.uk')){
                              sawAdLocker=true; continue;
                            }
                            const text=a.innerText.trim();
                            if(/(^|\.)(filekeeper\.net|fuckingfast\.co|datanodes\.to|keeplinks\.org|gofile\.io|pixeldrain\.com|buzzheavier\.com|1fichier\.com|mediafire\.com|qiwi\.gg|vikingfile\.com)$/.test(host) ||
                               /^tunnel.*\.dlproxy\.uk$/.test(host)) results.push(['@provider',a.href]);
                            if(location.hostname.endsWith('nswvault.com') && a.hostname.endsWith('nswvault.com')){
                              if(a.pathname.endsWith('/download') && text==='Download')results.push(['@next',a.href]);
                              else if(/\/download\/[0-9]+\/?$/.test(a.pathname) && a.offsetWidth)results.push([text.replace(/\s+/g,' ').slice(0,90),a.href]);
                            } else if(arch.test(a.href) || (a.hash.length>2 && arch.test(a.hash.slice(1))))results.push(['',a.href]);
                            if(results.length>=1000)break;
                          }
                          if(results.length===0){
                            for(const box of document.querySelectorAll('textarea,pre,code,[data-url],[data-href]')){
                              const txt=(box.value||box.getAttribute('data-url')||box.getAttribute('data-href')||box.textContent||'');
                              for(const m of txt.matchAll(/https:\/\/[^\s""'<>]+/g)){
                                const u=m[0];
                                if(u.length<=4096 && arch.test(u)){results.push(['',u]); if(results.length>=1000)break;}
                              }
                              if(results.length>=1000)break;
                            }
                          }
                          if(results.length===0 && sawAdLocker) results.push(['@blocked-ad-locker','https://link-vault.org/']);
                          return results;
                        })()");
                    }
                    catch (System.Runtime.InteropServices.COMException) { continue; }
                    if (closed || raw == "null" || page.Source != here.AbsoluteUri) continue;
                    var rows = System.Text.Json.JsonSerializer.Deserialize<string[][]>(raw);
                    if (rows == null) continue;
                    if (rows.Length > 0 && rows[0].Length == 2 && rows[0][0] == "@human-check")
                    {
                        ShowHumanCheck("  Complete the human check on " + here.Host + ". No check is automated.");
                        continue;
                    }
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var pair in rows)
                    {
                        if (pair.Length != 2) continue;
                        if (pair[0] == "@blocked-ad-locker") { sawBlockedAdLocker = true; continue; }
                        if (!Uri.TryCreate(pair[1], UriKind.Absolute, out var u) || !IsSafePublicHttps(u) || !seen.Add(u.AbsoluteUri)) continue;
                        if (pair[0] == "@next" && !followed && SameSite(u.Host, source.Host) && SameSite(u.Host, "nswvault.com"))
                        {
                            followed = true;
                            page.Navigate(u.AbsoluteUri);
                            break;
                        }
                        if (pair[0] == "@provider" && IsProviderPageUrl(u)) discovered.Add(new("Provider link", u));
                        if (pair[0].Length == 0 && FeedFetcher.IsArchiveLink(u.AbsoluteUri)) discovered.Add(new("", u));
                        else if (!interactive && pair[0].Length > 0 && pair[0] != "@next" && SameSite(u.Host, "nswvault.com"))
                            discovered.Add(new(pair[0], u));
                    }
                    if (discovered.Count > 0) return discovered;
                    if (!interactive && sawBlockedAdLocker) throw new BlockedAdHostException("link-vault.org");
                }
                if (closed) throw new OperationCanceledException();
                if (sawBlockedAdLocker) throw new BlockedAdHostException("link-vault.org");
                return new();
            }
            finally
            {
                browser.Close();
                if (announcedInteraction) interactionChanged?.Invoke(false);
            }
#else
            await Task.CompletedTask;
            return new();
#endif
        }

#if WEBVIEW || FRIENDS_HAS_StartPlayCore
        static Form DiscoveryPane(Form owner, Uri source, out Panel panel, out Label status)
        {
            var form = new Form { Text = "Find files — " + source.Host, Size = new Size(870, 640),
                Owner = owner, StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false,
                BackColor = Modern.Surface, ForeColor = Modern.Ink };
            panel = new Panel { Dock = DockStyle.Fill };
            status = new Label { Dock = DockStyle.Top, Height = 44, TextAlign = ContentAlignment.MiddleLeft,
                UseMnemonic = false, BackColor = Modern.Surface, ForeColor = Modern.Ink,
                Text = "  Checking for direct files on " + source.Host + " (popups & off-site ads are blocked)." };
            form.Controls.Add(panel);
            form.Controls.Add(status);
            return form;
        }
#endif

        public static async Task ShowAsync(Form owner, ArchivePart part, string target, CancellationToken token,
            Func<long, long, bool> report, bool more = false, TimeSpan? resolutionBudget = null)
        {
#if WEBVIEW || FRIENDS_HAS_StartPlayCore
            if (IsBlockedAdHost(part.Link.Host)) throw new BlockedAdHostException(part.Link.Host);
            using var dialog = new Form { Text = "Confirm download — " + part.Link.Host,
                StartPosition = FormStartPosition.CenterParent, Size = new Size(900, 650), MinimumSize = new Size(500, 360),
                ShowInTaskbar = false, BackColor = Modern.Surface, ForeColor = Modern.Ink };
            var panel = new Panel { Dock = DockStyle.Fill };
            var status = new Label { Dock = DockStyle.Top, Height = 60, TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(12, 0, 12, 0), AutoEllipsis = true, UseMnemonic = false,
                BackColor = Modern.Surface, ForeColor = Modern.Ink,
                Text = "Manual confirmation on " + part.Link.Host + " (popups & off-site ads blocked). Complete any check yourself." };
            dialog.Controls.Add(panel);
            var bar = new Panel { Dock = DockStyle.Top, Height = status.Height, BackColor = Modern.Surface };
            status.Dock = DockStyle.Fill;
            var change = new Button { Text = "Switch provider", Dock = DockStyle.Right, Width = 155,
                BackColor = Color.FromArgb(36, 100, 198), ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
            var finished = new TaskCompletionSource<DialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var timer = new System.Windows.Forms.Timer { Interval = 200 };
            using var resolutionTimer = resolutionBudget.HasValue
                ? new System.Windows.Forms.Timer { Interval = Math.Max(1, (int)resolutionBudget.Value.TotalMilliseconds) }
                : null;
            if (resolutionTimer != null)
                resolutionTimer.Tick += (_, _) => finished.TrySetResult(DialogResult.Abort);
            change.Click += (_, _) => finished.TrySetResult(DialogResult.Retry);
            bar.Controls.Add(status);
            bar.Controls.Add(change);
            dialog.Controls.Add(bar);
            CoreWebView2Controller? controller = null;
            CoreWebView2DownloadOperation? transfer = null;
            string? error = null;
            bool closed = false;
            dialog.FormClosed += (_, _) =>
            {
                closed = true;
                timer.Stop();
                finished.TrySetResult(DialogResult.Cancel);
                if (transfer != null && transfer.State != CoreWebView2DownloadState.Completed) transfer.Cancel();
                controller?.Close();
            };
            panel.Resize += (_, _) => { if (!closed && controller != null) controller.Bounds = panel.ClientRectangle; };

            async Task OpenPage()
            {
                try
                {
                    var env = await GetWebViewEnvironmentAsync();
                    if (closed) return;
                    var web = await env.CreateCoreWebView2ControllerAsync(panel.Handle);
                    if (closed) { web.Close(); return; }
                    controller = web;
                    web.Bounds = panel.ClientRectangle;
                    var page = web.CoreWebView2;
                    var settings = page.Settings;
                    settings.AreDevToolsEnabled = settings.AreDefaultContextMenusEnabled = settings.AreHostObjectsAllowed = false;
                    settings.IsWebMessageEnabled = settings.IsGeneralAutofillEnabled = settings.IsPasswordAutosaveEnabled = false;
                    settings.AreDefaultScriptDialogsEnabled = settings.AreBrowserAcceleratorKeysEnabled = false;
                    page.PermissionRequested += (_, e) => { e.State = CoreWebView2PermissionState.Deny; e.Handled = true; };

                    // Unconditionally block ALL popup/popunder windows so clicks never hijack to an ad page.
                    page.NewWindowRequested += (_, e) =>
                    {
                        e.Handled = true;
                        if (!closed && transfer == null)
                            status.Text = "Popup / ad window blocked. Only direct downloads from " + part.Link.Host + " are allowed.";
                    };

                    ulong navigation = 0;
                    page.NavigationCompleted += (_, e) =>
                    {
                        if (closed || transfer != null || e.NavigationId != navigation) return;
                        if (e.HttpStatusCode == 429)
                        {
                            error = "Storage provider rate limit reached. Wait before retrying or choose another mirror.";
                            status.Text = error;
                        }
                        else if (!e.IsSuccess && e.HttpStatusCode < 400 && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                            status.Text = "Page failed to load (" + e.WebErrorStatus + "). Choose another mirror or official release.";
                        else if (e.HttpStatusCode == 403)
                            status.Text = "Complete any human check shown on " + part.Link.Host + ", or click Switch provider.";
                        else if (e.HttpStatusCode >= 400)
                            status.Text = "Host returned HTTP " + e.HttpStatusCode + ". Choose another mirror or official release.";
                    };

                    page.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;

                    // Strictly require same-site HTTPS navigation and block known ad-redirect hosts.
                    page.NavigationStarting += (_, e) =>
                    {
                        navigation = e.NavigationId;
                        error = null;
                        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var u))
                        {
                            e.Cancel = true;
                            status.Text = "Unsafe navigation blocked.";
                            return;
                        }
                        if (IsBlockedAdHost(u.Host))
                        {
                            e.Cancel = true;
                            status.Text = "Blocked ad-redirect host (" + u.Host + "). Click Switch provider or use an official source.";
                            return;
                        }
                        if (!IsAllowedNavigation(part.Link, u))
                        {
                            e.Cancel = true;
                            status.Text = "Blocked off-site redirect to " + u.Host + ". Stay on " + part.Link.Host + " or switch provider.";
                            return;
                        }
                        status.Text = u.Host + "\nConfirm only this file: " + part.Name;
                    };

                    page.DownloadStarting += (_, e) =>
                    {
                        e.Handled = true;
                        var op = e.DownloadOperation;
                        if (closed || finished.Task.IsCompleted || token.IsCancellationRequested || transfer != null ||
                            !Uri.TryCreate(op.Uri, UriKind.Absolute, out var dlUri) || !IsSafePublicHttps(dlUri) ||
                            !IsExpectedDirectUrl(NameResolvedLink(dlUri, part.Link)) ||
                            !string.Equals(Path.GetFileName(e.ResultFilePath), part.Name, StringComparison.OrdinalIgnoreCase))
                        {
                            e.Cancel = true;
                            status.Text = "Unexpected download blocked. Confirm only " + part.Name;
                            return;
                        }
                        e.ResultFilePath = target;
                        resolutionTimer?.Stop();
                        error = null;
                        change.Enabled = false;
                        transfer = op;
                        dialog.Hide();
                        bool paused = false;
                        var elapsed = System.Diagnostics.Stopwatch.StartNew();
                        long lastBytes = 0, lastChange = Environment.TickCount64;
                        void Tick()
                        {
                            if (closed || finished.Task.IsCompleted) return;
                            try
                            {
                                if (op.State == CoreWebView2DownloadState.Completed)
                                {
                                    RecordRate(part.BrowserMirror, op.BytesReceived, elapsed.Elapsed.TotalSeconds);
                                    finished.TrySetResult(DialogResult.OK);
                                    return;
                                }
                                if (op.State == CoreWebView2DownloadState.Interrupted && !paused)
                                    throw new ProviderUnavailable();
                                long now = Environment.TickCount64;
                                if (paused || op.BytesReceived != lastBytes) { lastBytes = op.BytesReceived; lastChange = now; }
                                else if (now - lastChange > 90000) throw new ProviderUnavailable();
                                bool requested = report(op.BytesReceived, (long)(op.TotalBytesToReceive ?? 0));
                                if (requested != paused)
                                {
                                    if (requested) { op.Pause(); elapsed.Stop(); } else { op.Resume(); elapsed.Start(); }
                                    paused = requested;
                                }
                            }
                            catch (Exception ex) { finished.TrySetException(ex); }
                        }
                        timer.Tick += (_, _) => Tick();
                        timer.Start();
                    };
                    web.IsVisible = true;
                    page.Navigate(part.Link.AbsoluteUri);
                }
                catch (Exception ex)
                {
                    if (closed) return;
                    error = "The confirmation page could not open. " + ex.Message;
                    finished.TrySetResult(DialogResult.Abort);
                }
            }
            token.ThrowIfCancellationRequested();
            DialogResult result;
            try
            {
                // Always display the confirmation window explicitly — never auto-click buttons in the background.
                dialog.Show(owner);
                resolutionTimer?.Start();
                _ = OpenPage();
                result = await finished.Task.WaitAsync(token);
            }
            finally
            {
                timer.Stop();
                if (!closed) dialog.Close();
            }
            token.ThrowIfCancellationRequested();
            if (result == DialogResult.Retry) throw new ChangeProvider();
            if (error != null) throw new IOException(error);
            if (result == DialogResult.Abort) throw new ProviderUnavailable();
            if (result != DialogResult.OK) throw new OperationCanceledException();
#else
            throw new IOException("WebView2 is required for this mirror. Choose a direct file instead.");
#endif
        }
    }
}
