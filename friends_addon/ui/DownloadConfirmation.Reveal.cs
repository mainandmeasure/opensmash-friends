// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
#if WEBVIEW || FRIENDS_HAS_StartPlayCore
using System;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher;

internal static partial class DownloadConfirmation
{
    // Diagnostic only. Never hand out a gateway link as a validated file.
    static async Task<BrowserText> ObserveRevealAsync(CoreWebView2 page, Uri target,
        GatewayListing.RevealProfile profile, CancellationToken ct)
    {
        var session = new RevealSession();
        void Changed(object? sender, EventArgs e) => session.OnTunnelTransition();
        BrowserText Finish(string result) => new(200, "observation", session.Finish(result), false);
        var script = $$"""
        (() => {
          for(const selector of {{JsonSerializer.Serialize(profile.Matchers)}})
          for(const el of document.querySelectorAll(selector)){
            if(el.tagName!=='A'||!el.hasAttribute('href'))continue;
            const box=el.getBoundingClientRect();
            if(!box.width||!box.height||box.bottom<=0||box.right<=0||box.top>=innerHeight||box.left>=innerWidth)continue;
            if(!el.checkVisibility({opacityProperty:true,visibilityProperty:true}))continue;
            const words=el.innerText.toLowerCase().split(/\W+/);
            if(!{{JsonSerializer.Serialize(profile.RequireTextAny)}}.some(w=>w&&words.includes(w.toLowerCase())))continue;
            const raw=el.getAttribute('href').trim();
            if(!raw||raw.startsWith('#'))continue;
            const same=el.protocol==='https:' && el.origin===location.origin && !el.username && !el.password;
            return {selector,same};
          }
          return null;
        })()
        """;
        var request = JsonSerializer.Serialize(new { expression = script, userGesture = false, returnByValue = true });
        NetworkChange.NetworkAddressChanged += Changed;
        try
        {
            var timer = Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < profile.TimeoutMs)
            {
                if (session.IsExpired || !Uri.TryCreate(page.Source, UriKind.Absolute, out var current) || current != target)
                    return Finish("Expired");
                using var result = JsonDocument.Parse(await page.CallDevToolsProtocolMethodAsync("Runtime.evaluate", request).WaitAsync(ct));
                if (!result.RootElement.GetProperty("result").TryGetProperty("value", out var value))
                    return Finish("UnknownLayout");
                if (value.ValueKind == JsonValueKind.Object)
                {
                    var kind = value.GetProperty("same").GetBoolean() ? "same-origin" : "unvalidated";
                    return Finish($"hop 0 | reveal | {value.GetProperty("selector").GetString()} | {timer.ElapsedMilliseconds}ms | {kind} | UnknownLayout");
                }
                await Task.Delay(profile.PollMs, ct);
            }
            return Finish("Expired");
        }
        finally { NetworkChange.NetworkAddressChanged -= Changed; }
    }
}
#endif
