// SPDX-License-Identifier: GPL-3.0-or-later
// The TV's YouTube channel: YouTube's own player, as it is embedded everywhere, in a browser that is never seen (TvWeb.cs). What plays,
// and where, says TvShow; here the player is only made to follow it. Its advertisements are left as YouTube shows them.
#nullable enable
using System.Globalization;
using System.Text.Json;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    /// <summary>a page that nobody sees: its pictures, and words to it and from it</summary>
    interface ITvPage : IDisposable
    {
        TvPicture? Newest { get; }
        /// <summary>why there is none, "": there is, or it comes</summary>
        string Trouble { get; }
        void Tell(string json);
    }

    static class TvPage
    {
        /// <summary>that page in the unseen browser; null: this build has none</summary>
        public static ITvPage? Open(string html, Func<int> every, Action<string> heard) =>
#if WEBVIEW
            new TvWeb(Path.Combine(FriendsPlace.Folder, "tv"), html, every, heard);
#else
            null;
#endif
    }

    sealed class TvYouTube : ITvSource
    {
        readonly TvShow _show;
        readonly Func<Action<string>, ITvPage?> _open;   // (null: this build has no browser in it)
        ITvPage? _page;
        bool _on, _ready;
        int _volume = 20, _said = -1, _serial;
        string _card = "", _failed = "", _began = "";   // (_began: the page said that this one plays)
        volatile TvPicture? _still;

        public string Name => "YouTube";
        /// <summary>the title of what plays, as YouTube says it</summary>
        public string Title { get; private set; } = "";

        public TvYouTube(TvShow show, Func<Action<string>, ITvPage?> open) { (_show, _open) = (show, open); }

        public TvPicture? Newest => _still ?? _page?.Newest;
        public int Volume { get => _volume; set { value = Math.Clamp(value, 0, 100); if (value == _volume) return; _volume = value; _said = -1; } }
        public bool Plays => _on && _ready && _page is { Trouble.Length: 0 } && _volume > 0 && _show.Now is { Playing: true, Id: { Length: > 0 } id } && _began == id;
        internal bool Troubled => _page is { Trouble.Length: > 0 };
        public void Start() { _on = true; Tick(); }
        public void Stop() { _on = false; Shut(); }
        void Shut() { _page?.Dispose(); _page = null; _ready = false; _said = -1; Title = _began = ""; }

        /// <summary>now and then while it is on, on the window's thread</summary>
        public void Tick()
        {
            if (!_on) return;
            var now = _show.Now;
            if (now.Id.Length == 0) { if (_page != null) Shut(); Card("YOUTUBE", "Copy a link, then: Arena Menu, TV Remote"); return; }
            if (_page == null)
            {
                _page = _open(Heard);
                if (_page == null) { Card("YOUTUBE", "It is not in this version yet"); return; }
            }
            if (_page.Trouble.Length > 0) { _ready = false; _began = ""; Card("YOUTUBE", _page.Trouble); return; }
            if (_failed == now.Id) Card("NOT HERE", "This video cannot be shown on a TV"); else if (_page.Newest == null) Card("YOUTUBE", "One moment..."); else (_still, _card) = (null, "");
            if (!_ready || _said == _show.Turn) return;
            _said = _show.Turn;
            _page.Tell(string.Create(CultureInfo.InvariantCulture, $"{{\"id\":\"{now.Id}\",\"at\":{_show.At / 1000.0:0.0},\"play\":{(now.Playing ? "true" : "false")},\"volume\":{_volume}}}"));
        }
        void Card(string big, string small) { if (_card == big + small) return; _card = big + small; _still = TvCards.Say(--_serial, big, small); }

        // the page's word: not trusted, whatever runs in it
        void Heard(string json)
        {
            if (json.Length > 2000) return;
            try
            {
                using var all = JsonDocument.Parse(json);
                var o = all.RootElement;
                if (o.ValueKind != JsonValueKind.Object) return;
                string Word(string name, int most) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { } s ? s.Length > most ? s[..most] : s : "";
                string id = Word("id", 11);
                switch (Word("is", 10))
                {
                    case "ready": _ready = true; _said = -1; break;
                    case "ended": _show.Ended(id); break;
                    case "failed": if (id == _show.Now.Id) { _failed = id; _show.Ended(id); } break;
                    case "title": if (id == _show.Now.Id) (_began, Title) = (id, new string(Word("title", 120).Where(c => !char.IsControl(c)).ToArray())); break;
                }
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException) { }
        }

        /// <summary>the page around YouTube's player. It takes only what Tick says</summary>
        internal const string Page = """
<!doctype html><html><head><meta charset="utf-8"><meta name="referrer" content="strict-origin-when-cross-origin"><title>TV</title>
<style>html,body{margin:0;height:100%;background:#000;overflow:hidden}#p,iframe{position:absolute;inset:0;width:100%;height:100%;border:0}</style></head><body><div id="p"></div><script>
let player=null,ready=false,want=null,on='',ended='';
const say=o=>chrome.webview.postMessage(JSON.stringify(o));
function follow(){
  if(!ready||!want)return;
  player.setVolume(want.volume);if(want.volume>0)player.unMute();else player.mute();
  if(want.id!==on){on=want.id;ended='';if(want.play)player.loadVideoById({videoId:on,startSeconds:want.at});else player.cueVideoById({videoId:on,startSeconds:want.at});return}
  if(Math.abs((player.getCurrentTime()||0)-want.at)>2.5)player.seekTo(want.at,true);
  if(want.play)player.playVideo();else player.pauseVideo();
}
function onYouTubeIframeAPIReady(){
  player=new YT.Player('p',{host:'https://www.youtube-nocookie.com',width:'100%',height:'100%',playerVars:{autoplay:1,controls:0,disablekb:1,fs:0,playsinline:1,rel:0,origin:location.origin},events:{
    onReady(){ready=true;say({is:'ready'});follow()},
    onStateChange(e){if(e.data===0&&ended!==on){ended=on;say({is:'ended',id:on})}if(e.data===1){const d=player.getVideoData();say({is:'title',id:on,title:(d&&d.title)||''})}},
    onError(){say({is:'failed',id:on})}}});
}
chrome.webview.addEventListener('message',e=>{want=e.data;follow()});
</script><script src="https://www.youtube.com/iframe_api"></script></body></html>
""";
    }
}
