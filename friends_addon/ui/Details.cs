// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.IO;
using System.Diagnostics;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher;
sealed partial class FriendsPage
{
    CatalogReleaseRow? _detail;
    CatalogReleaseRow[] _related=Array.Empty<CatalogReleaseRow>();
    CatalogReleaseRow[]? _news;
    CoverArt.GameInfo? _facts;
    float _extended;
    string _priorScreen="",_priorFocus="",_section="Overview",_release="";
    float _priorSlide;
    Bitmap? _landscape;
    Bitmap? _heroCache;
    (int W, int H, Image? Src) _heroCacheKey;
    bool _classicBusy;
    static readonly Lazy<HashSet<string>> FixNames=new(()=>{
        using var input=new StreamReader(typeof(Classics).Assembly.GetManifestResourceStream("Lumina.fixTitles")!);
        return input.ReadToEnd().Split('\n').Select(FeedFetcher.NormalizeTitleKey).ToHashSet();
    });
    async void ClassicSetup(long id,GameEntry? game=null){
        if(_classicBusy)return;
        _classicBusy=true;_note="Checking Mesen and game files…";_h.Redraw();
        try{
            string file=await Task.Run(()=>Classics.Prepare(FriendsPlace.Folder,id));
            if(_disposed)return;
            if(game==null){
                if(Library.Add(file)=="")throw new InvalidDataException();
                LookForGames(true);_note="Ready in your library";
            }else{
                var how=new ProcessStartInfo(file){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(file)!};
                how.ArgumentList.Add(game.File);
                if(!SteamLibrary.Play(game))Process.Start(how)?.Dispose();
                Library.WasPlayed(game.Id);game.Played=DateTime.UtcNow;_note="";
            }
        }catch(Exception e){_note="Classic setup failed. "+e.Message;}
        finally{_classicBusy=false;if(!_disposed)_h.Redraw();}
    }
    static string Notes(CatalogReleaseRow r){
        try{
            using var doc=JsonDocument.Parse(r.RawJson);
            if(doc.RootElement.ValueKind==JsonValueKind.Object && doc.RootElement.TryGetProperty("body",out var body) && body.ToString().Length>0)return body.ToString();
        }catch(JsonException){}
        return string.Join("   ·   ",new[]{r.SourceName,r.Version,r.PublishedAt,r.ModifiedAt}.Where(x=>!string.IsNullOrEmpty(x)).Distinct());
    }
    async void OpenDetails(CatalogReleaseRow r){
        ClosePreview();
        if(_screen!="details")(_priorScreen,_priorFocus,_priorSlide)=(_screen,_focus,_slide);
        _detail=r;_screen="details";_slide=0;_springs.Remove("slide");_section="Overview";
        _focus="fr:detaildownload";_card=_hovered="";_release=Notes(r);
        var project=CatalogExtras.Match(r);
        _extended=project==null?0:Math.Clamp((project.Description.Length+project.Credits.Length)/88*27+190,220,3200);
        _landscape?.Dispose();_landscape=null;
        _heroCache?.Dispose();_heroCache=null;_heroCacheKey=default;
        _related=_catalogRows.Where(x=>x.Id!=r.Id && x.ConsoleName==r.ConsoleName).Take(6).ToArray();
        var game=CatalogCoverEntry(r);
        _facts=CoverArt.ReadInfo(FriendsPlace.Folder,game.Name);
        _h.Redraw();
        if(!_lastAutoCovers || r.SourceKind=="homebrew")return;
        try{
            using var limit=new CancellationTokenSource(12000);
            var info=_facts;
            var picture=await Task.Run(async ()=>{
                var p=CatalogExtras.Match(r)??CatalogExtras.About(r.DisplayTitle);
                if(p==null && (info==null || info.AppId==0))
                    info=await CoverArt.RefreshDetails(FriendsPlace.Folder,game.Name,game.SteamId,limit.Token)??info;
                string url=p?.Hero??"";
                if(url=="" && info is {AppId:>0})url=$"https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/{info.AppId}/library_hero.jpg";
                if(url=="")return null;
                string file=await CoverArt.DirectArt(FriendsPlace.Folder,"hero|"+url,url,limit.Token);
                if(file=="")return null;
                using var src=Image.FromFile(file);
                return new Bitmap(src);
            });
            if(_disposed || _detail!=r){picture?.Dispose();return;}
            _facts=info;_landscape?.Dispose();_landscape=picture;_heroCache?.Dispose();_heroCache=null;_heroCacheKey=default;_h.Redraw();
        }catch(Exception e){Trace.WriteLine(e);}
    }
    void ReturnDetails(){
        _landscape?.Dispose();_landscape=null;_heroCache?.Dispose();_heroCache=null;_heroCacheKey=default;_detail=null;
        (_screen,_focus,_slide)=(_priorScreen,_priorFocus,_priorSlide);
        _springs.Remove("slide");_h.Redraw();
    }
    bool DetailClick(string id){
        if(id=="fr:classics"){_console="NES";_catalogSearch="";_catalogFilter="all";_slide=0;return true;}
        if(_screen!="details" || _detail is not {} r)return false;
        if(id.StartsWith("fr:section:")){_section=id[11..];_slide=0;return true;}
        if(id=="fr:detaildownload"){
            if(r.SourceKind=="homebrew"){
                var game=_games.FirstOrDefault(x=>x.Kind=="NES" && x.Name==r.Title);
                ClassicSetup(game==null?r.Id:0,game);
            }else StartCatalogCardDownload(r);
            return true;
        }
        if(id.StartsWith("fr:detailsrc:") && long.TryParse(id.AsSpan(13), out long srcId)){
            var chosen = Versions(r).FirstOrDefault(v => v.Id == srcId);
            if(chosen != null){
                if(chosen.Id == r.Id) StartCatalogCardDownload(r);
                else {
                    _detail = chosen;
                    StartCatalogCardDownload(chosen);
                }
            }
            return true;
        }
        if(id=="fr:detailgtahub"){
            _landscape?.Dispose(); _landscape=null; _detail=null;
            SwitchTab("gta");
            _gtaSubTab="ranked";
            return true;
        }
        if(id=="fr:versions"){ChooseVersion(r);return true;}
        if(id=="fr:fixreview" || id=="fr:readme"){
            var url=id=="fr:fixreview"?"https://online-fix.me/index.php?do=search&subaction=search&story="+Uri.EscapeDataString(r.DisplayTitle):
                "https://github.com/"+CatalogExtras.Match(r)?.Repo+"#readme";
            try{Process.Start(new ProcessStartInfo(url){UseShellExecute=true})?.Dispose();}catch(Exception e){_note=e.Message;}
            return true;
        }
        return false;
    }
    void DrawDetails(Graphics g){
        if(_detail is not {} r)return;
        var proj=CatalogExtras.Match(r);
        var p=proj??CatalogExtras.About(r.DisplayTitle);
        var f=_facts;
        bool classic=r.SourceKind=="homebrew";
        var allSources = Versions(r).ToList();
        bool showSourcesBox = !classic && allSources.Count > 0;
        float sourcesBoxH = showSourcesBox ? Math.Min(6, allSources.Count) * 62f + 78f : 0f;
        bool isGtaSix = GameIndex.IsGtaSixTitle(r.DisplayTitle) || GameIndex.IsGtaSixTitle(r.Title);
        if (isGtaSix) EnsureGtaLoaded();
        float gtaRankH = isGtaSix && _gtaRanked != null ? (_gtaRanked.Count * 86f + 110f) : 0f;
        float extraSectionsH = (showSourcesBox ? sourcesBoxH + 22f : 0f) + (gtaRankH > 0 ? gtaRankH + 22f : 0f);
        _slide = Math.Clamp(_slide, 0, Math.Max(0, 1730 + _extended + extraSectionsH - 820 - _extra));
        float offset = Sway("slide", _slide, _slide, 420, 36);
        float T(float y) => Y(y - offset);
        var state=g.Save();
        g.SetClip(new RectangleF(X(0),Y(0),1600*_u,(825+_extra)*_u),CombineMode.Intersect);
        var white=Color.FromArgb(244,248,255);
        var gray=Color.FromArgb(178,194,216);
        var mint=Color.FromArgb(85,232,211);
        var dark=Color.FromArgb(23,30,43);
        var panel=Color.FromArgb(33,43,61);
        using(var bg=new SolidBrush(dark))g.FillRectangle(bg,X(0),Y(0),1600*_u,(825+_extra)*_u);
        void Box(float x,float y,float w,float h)=>Fill(g,panel,X(x),T(y),w*_u,h*_u,15*_u);
        void TextAt(string? s,float x,float y,float w,float size=21,bool bold=false,Color? c=null)=>
            Words(g,string.IsNullOrWhiteSpace(s)?"—":s,size,c??white,X(x),T(y),w*_u,(size+14)*_u,0,bold);
        void Paragraph(string? s,float x,float y,float w,float h){
            using var fmt=new StringFormat{Trimming=StringTrimming.EllipsisWord,FormatFlags=StringFormatFlags.LineLimit};
            using var brush=new SolidBrush(gray);
            g.DrawString(s??"",F(20,false),brush,new RectangleF(X(x),T(y),w*_u,h*_u),fmt);
        }
        void Btn(string id,string title,float x,float y,float w,bool on=false){
            bool active=on||Marked(id);
            Fill(g,active?mint:Color.FromArgb(48,63,84),X(x),T(y),w*_u,51*_u,13*_u);
            Words(g,title,20,active?dark:white,X(x),T(y),w*_u,51*_u);
            if(T(y)>=Y(0)&&T(y+51)<=Y(825+_extra))Place(id,X(x),T(y),w*_u,51*_u);
        }
        var game=CatalogCoverEntry(r);
        var poster=PrepareCover(game,230*_u,true)?.Image;
        var hero=new RectangleF(X(0),T(0),1600*_u,461*_u);
        if (hero.Bottom > Y(0) && hero.Top < Y(825 + _extra))
        {
            Image? heroSrc = _landscape ?? poster;
            int hw = Math.Max(2, (int)MathF.Round(hero.Width)), hh = Math.Max(2, (int)MathF.Round(hero.Height));
            if (_heroCache == null || _heroCacheKey != (hw, hh, heroSrc))
            {
                _heroCache?.Dispose();
                _heroCache = new Bitmap(hw, hh, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                _heroCacheKey = (hw, hh, heroSrc);
                using var hg = Graphics.FromImage(_heroCache);
                hg.CompositingQuality = CompositingQuality.HighSpeed;
                hg.InterpolationMode = InterpolationMode.Bilinear;
                hg.Clear(dark);
                if (heroSrc != null)
                {
                    float scale = Math.Max((float)hw / heroSrc.Width, (float)hh / heroSrc.Height);
                    float w = hw / scale, h = hh / scale;
                    hg.DrawImage(heroSrc, new RectangleF(0, 0, hw, hh), new RectangleF((heroSrc.Width - w) / 2, (heroSrc.Height - h) * .38f, w, h), GraphicsUnit.Pixel);
                }
                using var shade = new LinearGradientBrush(new RectangleF(0, 0, hw, hh), Color.FromArgb(58, dark), dark, 90f);
                shade.InterpolationColors = new ColorBlend { Positions = new[] { 0f, .5f, 1f }, Colors = new[] { Color.FromArgb(45, dark), Color.FromArgb(193, dark), dark } };
                hg.FillRectangle(shade, 0, 0, hw, hh);
            }
            var prevCm = g.CompositingMode;
            g.CompositingMode = CompositingMode.SourceCopy;
            g.DrawImageUnscaled(_heroCache, (int)MathF.Round(hero.X), (int)MathF.Round(hero.Y));
            g.CompositingMode = prevCm;
        }
        Btn("fr:leave","‹   Back",72,34,122);
        if(poster!=null)g.DrawImage(poster,X(86),T(117),220*_u,330*_u);
        else Cover(g,game,X(86),T(185),220*_u,15*_u);
        TextAt(r.PlatformLabel.ToUpperInvariant(),346,188,840,19,true,mint);
        TextAt(game.Name,346,225,1140,46,true);
        TextAt(proj==null?(r.SourceName.Length>0?r.SourceName:f?.Source):"Based on "+proj.Title+"    /    "+proj.Name,346,298,825,22,true);
        TextAt(proj?.Author??f?.Studio??p?.Developer,346,337,825,19,false,gray);
        TextAt(classic?"Mesen 2.1.1   /   SHA-256":proj?.Features??f?.Modes,346,389,520,18,true,mint);
        if(!classic)Btn("fr:versions",r.OtherSources.Count==0?"1 source":$"{1+r.OtherSources.Count} sources",944,383,230);
        Btn("fr:detaildownload",classic?_classicBusy?"Preparing…":_games.Any(x=>x.Kind=="NES" && x.Name==r.Title)?"Play":"Add to library":_startingDownloads.Contains(r.Id)?"Pause / resume":"Download",1190,383,314,true);
        int k=0;
        foreach(string label in new[]{"Overview","Updates","Achievements"})Btn("fr:section:"+label,label,86+194*k++,478,180,label==_section);
        Box(86,553,1008,410);
        if(_section=="Overview"){
            TextAt("About the game",114,573,770,26,true);
            if(p?.Rating.Length>0)TextAt(p.Rating,937,574,130,20,true,mint);
            Paragraph(classic?"NES homebrew from Libretro. Add the game to your library to download and verify the ROM and Mesen together.":p?.Summary is {Length:>0}?p.Summary:f?.Summary??_release,114,625,942,113);
            int n=0;
            foreach(var pair in new[]{("Released",p?.Released??f?.Year??r.PublishedAt),("Developer",p?.Developer??f?.Studio),("Publisher",p?.Publisher),("Series",p?.Series),("Genre",p?.Genres??f?.Genre??GameIndex.InferCatalogGenre(game.Name,r.ConsoleName)),("Modes",p?.Modes??f?.Modes)}){
                float x=114+(n%2)*485,y=743+n/2*69;
                TextAt(pair.Item1,x,y,455,16,false,gray);TextAt(pair.Item2,x,y+25,454,20,true);n++;
            }
        }else{
            TextAt(_section,114,578,940,25,true);
            Paragraph(_section=="Updates"?_release+"\n"+string.Join("\n",r.OtherSources.Take(7).Select(Notes)):"No achievement data supplied for this release.",114,636,942,300);
        }
        Box(1116,553,388,410);
        TextAt("Before you play",1140,575,340,23,true);
        Paragraph(classic?"Includes automatic emulator setup.":proj?.Needs is {Length:>0}?proj.Needs:"Check the selected source and platform before downloading.",1140,622,334,92);
        TextAt("Version    "+(r.Version??proj?.Version??"—"),1140,724,340);
        TextAt("Size    "+(proj?.Size??"—"),1140,766,340);
        TextAt("Downloads    "+(proj?.Downloads??"—"),1140,808,340);
        if(!classic && Versions(r).Any(v=>v.ConsoleName=="PC"))Btn("fr:fixreview",FixNames.Value.Contains(FeedFetcher.NormalizeTitleKey(r.DisplayTitle))?"Review possible Online-Fix":"Search Online-Fix",1140,878,338);
        Box(86,984,1008,292);Box(1116,984,388,292);
        TextAt("System requirements",114,1004,900,23,true);
        TextAt("Your PC     "+Environment.OSVersion.VersionString+"    /    "+Environment.ProcessorCount+" logical CPUs",114,1050,942,19,false,mint);
        Paragraph(proj?.Requirements is {Length:>0}?proj.Requirements:"No hardware requirements listed.",114,1088,937,83);
        TextAt("Reviews",114,1170,920,22,true);
        TextAt("No reviews supplied by this source.",114,1211,940,19,false,gray);
        TextAt("Launcher support",1140,1005,340,22,true);
        Paragraph(proj?.Support??(classic?"Mesen • NES":"Source selection and local cover cache"),1140,1056,331,87);
        TextAt(proj?.License,1140,1151,330,18,false,gray);
        if(proj!=null)Btn("fr:readme","Project README",1140,1200,330);

        float curY = 1294;
        // Deduplicated multi-source selector directly inside the game's download page
        if (showSourcesBox)
        {
            Box(86, curY, 1418, sourcesBoxH);
            TextAt($"Available sources ({allSources.Count})   —   all mirrors & editions grouped here", 114, curY + 18, 1180, 23, true);
            if (allSources.Count > 6) Btn("fr:versions", $"View all {allSources.Count}", 1298, curY + 12, 180);
            float sy = curY + 66;
            foreach (var src in allSources.Take(6))
            {
                Fill(g, Color.FromArgb(42, 54, 76), X(114), T(sy), 1362 * _u, 52 * _u, 11 * _u);
                string srcMeta = string.Join("  ·  ", new[] { src.SourceName, src.ConsoleName, src.Version, !string.IsNullOrEmpty(src.Sha256) ? "SHA-256 Verified" : "" }.Where(x => !string.IsNullOrWhiteSpace(x)));
                TextAt(src.Title, 132, sy + 5, 760, 17, true, white);
                TextAt(srcMeta, 132, sy + 27, 940, 14, false, mint);
                string srcBtnId = "fr:detailsrc:" + src.Id;
                Btn(srcBtnId, "Download", 1298, sy + 1, 170, src.Id == r.Id);
                sy += 62;
            }
            curY += sourcesBoxH + 22;
        }

        // Ranked GTA VI Emulators / Compatibility Layers (Best → Worst) directly on GTA VI's download page
        if (isGtaSix && _gtaRanked != null)
        {
            Box(86, curY, 1418, gtaRankH);
            TextAt("GTA VI Emulators & Compatibility Layers   —   Ranked Best to Worst", 114, curY + 18, 1080, 24, true, mint);
            TextAt("Sourced from verified 1440p RTX frame-time runs, VICTORY_PIPELINE_BOOK support, SHA-256 checks & maintainer cadence.", 114, curY + 52, 1100, 16, false, gray);
            Btn("fr:detailgtahub", "Full GTA Hub ›", 1278, curY + 20, 200);
            float gy = curY + 94;
            foreach (var rk in _gtaRanked)
            {
                Color tierC = rk.Tier switch { "S" => Look.Green, "A" => mint, "B" => Look.Blue, "C" => Look.Orange, _ => gray };
                Fill(g, Color.FromArgb(40, 52, 74), X(114), T(gy), 1362 * _u, 76 * _u, 12 * _u);
                Fill(g, Color.FromArgb(52, tierC), X(126), T(gy + 10), 64 * _u, 56 * _u, 10 * _u);
                Words(g, $"#{rk.Rank}", 20, tierC, X(126), T(gy + 12), 64 * _u, 28 * _u, 1, true);
                Words(g, $"TIER {rk.Tier}", 12, tierC, X(126), T(gy + 42), 64 * _u, 20 * _u, 1, true);
                TextAt($"{rk.Name}   ({rk.Version})   —   {rk.BestFor}", 204, gy + 10, 1020, 18, true, white);
                TextAt($"{rk.MeasuredSummary}   ·   {rk.EvidenceBasis}", 204, gy + 40, 1020, 14, false, rk.Measured ? mint : gray);
                Btn("fr:gtaopen:" + rk.ProjectId, "Releases", 1296, gy + 12, 168);
                gy += 86;
            }
            curY += gtaRankH + 22;
        }

        Box(86, curY, 1418, 135 + _extended);
        TextAt(proj!=null?"From the developer   /   Credits":"What’s new", 114, curY + 11, 1250, 22, true);
        Paragraph(proj!=null?proj.Stats+"\n\n"+proj.Description+"\n\n"+proj.Credits:_release, 114, curY + 54, 1350, 72 + _extended);
        float moreY = curY + 156 + _extended;
        TextAt("More like this", 86, moreY, 900, 25, true);
        int j=0;
        foreach(var row in _related){
            float x=86+237*j++;
            var entry=CatalogCoverEntry(row);
            if(PrepareCover(entry,112*_u,true)?.Image is {} art)g.DrawImage(art,X(x),T(moreY+50),112*_u,168*_u);
            else Cover(g,entry,X(x),T(moreY+50),112*_u,10*_u);
            TextAt(entry.Name,x,moreY+222,222,17,true);
            if(T(moreY+50)>Y(0)&&T(moreY+218)<Y(825+_extra))Place(row.CardId,X(x),T(moreY+50),220*_u,168*_u);
        }
        g.Restore(state);
        // Pinned top-right Downloads button on the Game's Download / Details page (always visible beside window controls!)
        float dlRingX = _h.HeaderPx > 0 ? X(1476) : X(1352);
        float dlRingY = Y(24);
        DownloadRing(g, dlRingX, dlRingY, false);
    }
}
