// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using OpenSmash.FriendsCore;
#if WEBVIEW || FRIENDS_HAS_StartPlayCore
using Microsoft.Web.WebView2.Core;
#endif
namespace OpenSmash.Launcher;

sealed partial class FriendsPage
{
#if WEBVIEW || FRIENDS_HAS_StartPlayCore
    CoreWebView2Controller? _clip;
    string _candidate="";
    bool _attempted, _clipFull, _restoreCinema;
    long _since;
    Rectangle _small;
    Task<CoreWebView2Environment>? _previewEnv;
    bool InsideClip(){
        if(_clip==null)return false;
        return _clipFull || Rectangle.Inflate(_clip.Bounds,13,8).Contains(_h.Window.PointToClient(Cursor.Position));
    }
    void ExpandClip(){
        if(_clip==null)return;
        if(!_clipFull){
            _clipFull=true; _restoreCinema=!_cinema;
            if(_restoreCinema)ToggleCinema();
            _clip.Bounds=_h.Window.ClientRectangle;
        }else{
            if(_restoreCinema)ToggleCinema();
            _clip.Bounds=_small;
            _restoreCinema=_clipFull=false;
        }
    }
    int _generation;
    bool CanPreview => !_disposed && !Still && _pcProfile.EnableHoverTrailers && _lastAutoCovers && !_link.View.Playing && !IsScrolling &&
        _pointerActive && _card=="" && _h.Window.Visible && _h.Window.Enabled && _h.Window.ClientRectangle.Contains(_pointer);
        void ClosePreview(){
        if(_clipFull)ExpandClip();
        _candidate=""; _generation++; _attempted=false;
        var clip=_clip;_clip=null;
        try{clip?.Close();}catch(InvalidOperationException){}
        UpdateBgmState();
    }
    async void HoverPreview(){
        if(InsideClip() && !_disposed && !_link.View.Playing && _card=="")return;
        if(!CanPreview || !(_hovered.StartsWith("fr:catopen:") || _hovered.StartsWith("fr:game:"))){ClosePreview();return;}
        if(_candidate!=_hovered){ClosePreview();_candidate=_hovered;_since=Environment.TickCount64;return;}
        if(_attempted || Environment.TickCount64-_since<450)return;
        _attempted=true;
        int generation=_generation;
        bool Current()=>generation==_generation && _candidate==_hovered && CanPreview;
        try{
            var game=_candidate.StartsWith("fr:catopen:") && long.TryParse(_candidate.AsSpan(11),out long rid)?
                _catalogCovers.GetValueOrDefault(rid):_games.FirstOrDefault(x=>_candidate=="fr:game:play:"+x.Id || _candidate=="fr:game:last:"+x.Id);
            if(game==null)return;
            var meta=CoverArt.ReadInfo(FriendsPlace.Folder,game.Name);
            if(meta==null || meta.Preview.Length==0){
                using var limit=new CancellationTokenSource(5500);
                meta=await CoverArt.RefreshDetails(FriendsPlace.Folder,game.Name,game.SteamId,limit.Token);
            }
            if(!Current() || meta==null || !CoverArt.ValidClip(meta.AppId,meta.Preview))return;
            if(_previewEnv==null||_previewEnv.IsFaulted)
                _previewEnv=CoreWebView2Environment.CreateAsync(null,System.IO.Path.Combine(CatalogFolder,"TrailerWeb"),new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required"));
            var env=await _previewEnv;
            if(!Current())return;
            var view=await env.CreateCoreWebView2ControllerAsync(_h.Window.Handle);
            if(!Current()){view.Close();return;}
            _clip=view;
            var card=_spots.First(s=>s.Id==_candidate).R;
            int width=(int)Math.Min(460*_u,_w*.37),height=width*9/16;
            int x=(int)(card.Right+width+16<_w?card.Right+10:card.Left-width-10);
            view.Bounds=_small=new Rectangle(x,Math.Clamp((int)(card.Top+card.Height/2)-height/2,0,(int)_hh-height),width,height);
            var web=view.CoreWebView2;
            web.IsMuted=false;
            web.Settings.AreDefaultContextMenusEnabled=false;
            web.WebMessageReceived+=(_,e)=>{
                if(_clip!=view)return;
                var action=e.TryGetWebMessageAsString();
                if(action=="expand")ExpandClip();
                if(action=="close"){ClosePreview();_hovered="";_pointerActive=false;}
            };
            string srcUrl = meta.Preview.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                ? meta.Preview
                : "https://video.akamai.steamstatic.com/store_trailers/" + meta.Preview;
            web.NavigateToString("""
                <style>
                body{margin:0;background:linear-gradient(120deg,#55e5df,#232d45 45%,#ff6365);padding:3px;box-sizing:border-box}
                video{background:#0f1521;width:100%;height:100%;border-radius:10px}
                aside{position:absolute;right:12px;top:12px;opacity:.85;display:flex;gap:6px}body:hover aside{opacity:1}
                button{border:0;border-radius:16px;color:white;background:#142033df;padding:7px 13px;cursor:pointer;font:600 12px "Segoe UI",sans-serif}button:hover{background:#55e5df;color:#102130}
                video::-webkit-media-controls-fullscreen-button{display:none}
                </style><video controls playsinline loop disablepictureinpicture controlslist="nofullscreen nodownload"></video>
                <aside><button id="snd">🔊 Sound</button><button id="wide">Full screen</button><button onclick="send('close')">Close</button></aside>
                <script>
                const v=document.querySelector('video'),snd=document.getElementById('snd'),send=s=>chrome.webview.postMessage(s);
                wide.onclick=()=>{send('expand');wide.innerText=wide.innerText=='Full screen'?'Restore':'Full screen'};
                snd.onclick=()=>{v.muted=!v.muted;if(!v.muted&&v.volume<.1)v.volume=.5;snd.innerText=v.muted?'🔇 Muted':'🔊 Sound'};
                document.onkeydown=e=>{if(e.key=='Escape')wide.innerText=='Restore'?wide.click():send('close')};
                v.ondblclick=()=>wide.click();v.volume=.5;v.muted=false;
                v.src='
                """.TrimEnd() + srcUrl + """
                ';
                v.play().catch(()=>{v.muted=true;snd.innerText='🔇 Muted';v.play().catch(()=>{});});
                </script>
                """);
            view.IsVisible=true;
            UpdateBgmState();
        }catch(Exception e){System.Diagnostics.Trace.WriteLine(e);if(Current()){ClosePreview();_candidate=_hovered;_attempted=true;}}
    }
#else
    bool InsideClip()=>false;
    void ClosePreview(){}
    void HoverPreview(){}
#endif
}
