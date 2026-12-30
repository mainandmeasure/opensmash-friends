// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using System.Windows.Forms;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher;
sealed partial class FriendsPage
{
    string _collection="All games";
    Dictionary<string,HashSet<string>>? _folders;
    readonly Dictionary<string,string> _genres=new();
    string GenreOf(GameEntry game) => _genres.TryGetValue(game.Id,out var value)?value:(_genres[game.Id]=GameIndex.Category(game));
    List<GameEntry> FilteredGames() => _collection=="All games"?_games:_games.Where(game=>
        _collection=="Platform / "+GameIndex.Platform(game) || _collection=="Genre / "+GenreOf(game) ||
        (_collection.StartsWith("Folder / ") && _folders?.GetValueOrDefault(_collection[9..])?.Contains(game.Id)==true)).ToList();

    void Collections(GameEntry? game)
    {
        try {
            var db=TryGetCatalogStore();
            _folders??=JsonSerializer.Deserialize<Dictionary<string,HashSet<string>>>(db?.GetSetting("library_folders")??"{}")??new();
            float scale=_h.Window.DeviceDpi/96f;
            using var sheet=new Sheet("Collections",640,scale);
            sheet.Title(game?.Name??"Browse your library");
            var list=sheet.Add(new ListBox {Width=(int)(590*scale),Height=(int)(300*scale),Font=Theme.Body(16*scale),
                BackColor=Modern.Field,ForeColor=Modern.Ink,AccessibleName="Collections"});
            var names=_folders.Keys.OrderBy(x=>x).ToList();
            if(game==null){
                list.Items.Add("All games");
                foreach(var n in names)list.Items.Add("Folder / "+n);
                foreach(var n in _games.Select(GameIndex.Platform).Distinct().OrderBy(x=>x))list.Items.Add("Platform / "+n);
                foreach(var n in _games.Select(GenreOf).Distinct().OrderBy(x=>x))list.Items.Add("Genre / "+n);
                list.SelectedItem=_collection;
            } else foreach(var n in names)list.Items.Add((_folders[n].Contains(game.Id)?"Remove from ":"Add to ")+n);
            if(list.Items.Count>0 && list.SelectedIndex<0)list.SelectedIndex=0;
            void Save(){
                if(db==null)throw new InvalidOperationException();
                db.SetSetting("library_folders",JsonSerializer.Serialize(_folders));
                sheet.Close();
            }
            void Apply(){
                if(list.SelectedIndex<0)return;
                if(game==null){_collection=(string)list.SelectedItem!;_slide=0;sheet.Close();return;}
                var ids=_folders[names[list.SelectedIndex]];
                if(!ids.Add(game.Id))ids.Remove(game.Id);
                Save();
            }
            list.DoubleClick+=(_,_)=>Apply();
            sheet.Row((game==null?"View":"Apply",true,Apply),("New folder",false,()=>{
                string name=PromptText("New folder","Folder name","")?.Trim()??"";
                if(name.Length==0)return;
                if(!_folders.TryGetValue(name,out var ids))_folders[name]=ids=new();
                if(game!=null)ids.Add(game.Id);
                Save();
            }),("Back",false,()=>sheet.Close()));
            sheet.ShowDialog(_h.Window);
        } catch(Exception){_folders=null;_note="Could not open or save collections";}
        _h.Redraw();
    }
    void LibraryBar(Graphics g,int count)
    {
        void Button(string id,string text,float left,float width){
            float x=X(left),y=Y(146),w=width*_u,h=46*_u;
            Fill(g,Marked(id)?Look.ChipActiveBg:Look.GlassStrong,x,y,w,h,h/2);
            Words(g,text,20,Look.Ink,x,y,w,h);
            Place(id,x,y,w,h);
        }
        Button("fr:gamefiltertop",_collection+"   /   "+count+"   +",82,400);
        Button("fr:gameaddtop","+ Add game",500,180);
        Button("fr:gamescantop",_looking?"Scanning...":"Scan PC",696,160);
        Words(g,_steamStatus,19,Look.Soft,X(880),Y(146),630*_u,46*_u,2);
    }

    int _featured;
    string _featuredTitle="";
    CoverArt.GameInfo? _featureInfo;
    Bitmap? _shelfHeroCache;
    (int W, int H, string Id, Image? Img) _shelfHeroKey;
    void DisposeShelvesResources() { _shelfHeroCache?.Dispose(); _shelfHeroCache = null; _shelfHeroKey = default; }
    void DrawShelves(Graphics g)
    {
        var clip = g.ClipBounds;
        float y=824,available=_extra-18;
        if (Y(y) > clip.Bottom && clip.Height > 1) { /* still below dirty rect: only register hits below */ }
        var games=_games.Where(x=>!x.FilesLost).OrderByDescending(x=>x.Played).ToList();
        if(available>=660 && games.Count>0){
            var game=games[_featured%games.Count];
            float h=Math.Min(420,available-300);
            var rect=new RectangleF(X(72),Y(y),1456*_u,h*_u);
            if (rect.IntersectsWith(clip))
            {
                var heroImg = PrepareCover(game, h * _u, true)?.Image;
                int rw = Math.Max(2, (int)MathF.Round(rect.Width)), rh = Math.Max(2, (int)MathF.Round(rect.Height));
                if (_shelfHeroCache == null || _shelfHeroKey != (rw, rh, game.Id, heroImg))
                {
                    _shelfHeroCache?.Dispose();
                    _shelfHeroCache = new Bitmap(rw, rh, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                    _shelfHeroKey = (rw, rh, game.Id, heroImg);
                    using var hg = Graphics.FromImage(_shelfHeroCache);
                    hg.SmoothingMode = SmoothingMode.AntiAlias;
                    hg.CompositingQuality = CompositingQuality.HighSpeed;
                    hg.InterpolationMode = InterpolationMode.Bilinear;
                    using var mask = Pill(0, 0, rw, rh, 26 * _u);
                    using var gradient = new LinearGradientBrush(new RectangleF(0, 0, rw, rh), Color.FromArgb(24, 32, 52), Color.FromArgb(23, 108, 121), 14);
                    hg.FillPath(gradient, mask);
                    if (heroImg != null)
                    {
                        var keep = hg.Save();
                        hg.SetClip(mask, CombineMode.Intersect);
                        float crop = heroImg.Width * (float)rh / rw;
                        hg.DrawImage(heroImg, new RectangleF(0, 0, rw, rh), new RectangleF(0, (heroImg.Height - crop) * .5f, heroImg.Width, crop), GraphicsUnit.Pixel);
                        using var shade = new LinearGradientBrush(new RectangleF(0, 0, rw, rh), Color.FromArgb(252, 13, 22, 42), Color.FromArgb(110, 19, 40, 52), 0f);
                        hg.FillRectangle(shade, 0, 0, rw, rh);
                        hg.Restore(keep);
                        hg.DrawImage(heroImg, (1130 - 72) * _u, 18 * _u, (h - 36) * .67f * _u, (h - 36) * _u);
                    }
                }
                g.DrawImageUnscaled(_shelfHeroCache, (int)MathF.Round(rect.X), (int)MathF.Round(rect.Y));
                if(_featuredTitle!=game.Name){
                    _featuredTitle=game.Name;
                    _featureInfo=CoverArt.ReadInfo(FriendsPlace.Folder,game.Name);
                }
                if(_featureInfo is {} info){
                    using var format=new StringFormat{Trimming=StringTrimming.EllipsisWord,FormatFlags=StringFormatFlags.LineLimit};
                    g.DrawString(info.Summary,F(22,false),Brushes.White,new RectangleF(X(118),Y(y+182),870*_u,(h-294)*_u),format);
                }
                Words(g,GameIndex.Platform(game).ToUpperInvariant()+"    /    "+GenreOf(game),20,Look.Green,X(118),Y(y+40),940*_u,36*_u,0,true);
                Words(g,game.Name,46,Color.White,X(118),Y(y+94),970*_u,72*_u,0,true);
            }
            void ActionChip(string id,string label,float left,float width){
                float x=X(left),top=Y(y+h-98),w=width*_u;
                if (new RectangleF(x, top, w, 62 * _u).IntersectsWith(clip))
                {
                    Fill(g,Marked(id)?Look.Green:Color.FromArgb(55,255,255,255),x,top,w,62*_u,18*_u);
                    Words(g,label,23,Marked(id)?Look.Back:Color.White,x,top,w,62*_u);
                }
                Place(id,x,top,w,62*_u);
            }
            ActionChip("fr:game:play:"+game.Id,"Play",118,180);
            ActionChip("fr:gtab:games","Open library",318,220);
            if(games.Count>1)ActionChip("fr:gamenextfeature","Next  >",556,150);
            y+=h+20; available-=h+20;
        }
        if(available>=288){
            if(_news==null){
                var installed=games.Select(a=>FeedFetcher.NormalizeTitleKey(a.Name)).ToHashSet();
                _news=_catalogRows.Where(r=>r.SourceKind=="github_releases" && !string.IsNullOrEmpty(r.PublishedAt))
                    .OrderByDescending(r=>installed.Contains(r.DisplayKey))
                    .ThenByDescending(r=>r.PublishedAt).Take(2).ToArray();
            }
            if(_news.Length>0){
                available-=198;
                float by=Y(y+available);
                bool drawNews = new RectangleF(X(74), by, 1460 * _u, 190 * _u).IntersectsWith(clip);
                if (drawNews) Words(g,"What’s new for your games",26,Look.Ink,X(74),by,980*_u,40*_u,0,true);
                for(int i=0;i<_news.Length;i++){
                    var r=_news[i];float x=X(74+i*736),top=by+48*_u;
                    if (drawNews)
                    {
                        Fill(g,Look.GlassStrong,x,top,710*_u,134*_u,15*_u);
                        if(PrepareCover(CatalogCoverEntry(r),74*_u,true)?.Image is {} img)
                        {
                            if (Math.Abs(img.Width - 74 * _u) <= 2f) g.DrawImageUnscaled(img, (int)MathF.Round(x + 14 * _u), (int)MathF.Round(top + 11 * _u));
                            else g.DrawImage(img,x+14*_u,top+11*_u,74*_u,111*_u);
                        }
                        Words(g,r.DisplayTitle+"   "+r.Version,21,Look.Green,x+109*_u,top+10*_u,582*_u,32*_u,0);
                        Words(g,r.PublishedAt!.Split('T')[0],17,Look.Soft,x+109*_u,top+42*_u,570*_u,27*_u,0,false);
                        using var fmt=new StringFormat{Trimming=StringTrimming.EllipsisWord,FormatFlags=StringFormatFlags.LineLimit};
                        using var ink=new SolidBrush(Look.Ink);
                        g.DrawString(Notes(r),F(17,false),ink,new RectangleF(x+109*_u,top+73*_u,575*_u,50*_u),fmt);
                    }
                    Place(r.CardId,x,top,710*_u,134*_u);
                }
            }
        }
        if(available<190)return;
        int rows=Math.Clamp((int)(available/230),1,4);
        float row=Math.Min(365,available/rows);
        for(int r=0;r<rows;r++,y+=row){
            bool library=r==0 && games.Count>0;
            string heading=library?"Your library":"Discover";
            if(!library && (r-(games.Count>0?1:0))*7>=_catalogRows.Count)break;
            if(r>1)heading="More from the catalog";
            bool drawRow = new RectangleF(X(74), Y(y), 1480 * _u, row * _u).IntersectsWith(clip);
            if (drawRow) Words(g,heading,28,Look.Ink,X(74),Y(y),900*_u,44*_u,0,true);
            for(int i=0;i<7;i++){
                GameEntry game;string id;
                if(library){
                    if(i>=games.Count)break;
                    game=games[i];id="fr:game:last:"+game.Id;
                }else{
                    int index=(r-(games.Count>0?1:0))*7+i;
                    if(index>=_catalogRows.Count)break;
                    var rel=_catalogRows[index];game=CatalogCoverEntry(rel);id=rel.CardId;
                }
                float x=X(74+210*i),top=Y(y+56),size=Math.Min(186,row-106)*_u,lift=FloatLift(id);
                float width=Math.Min(194*_u,(row-100)*_u/1.5f);
                if (!drawRow)
                {
                    Place(id, x + (194 * _u - width) / 2, top, width, width * 1.5f);
                    continue;
                }
                if(PrepareCover(game,width,true)?.Image is {} art){
                    size=width*1.5f;
                    x+=(194*_u-width)/2;
                    if (Math.Abs(art.Width - width) <= 2f && Math.Abs(art.Height - size) <= 2f)
                        g.DrawImageUnscaled(art, (int)MathF.Round(x), (int)MathF.Round(top - lift));
                    else
                        g.DrawImage(art,x,top-lift,width,size);
                    Place(id,x,top,width,size);
                    x-=(194*_u-width)/2;
                }else{
                    Cover(g,game,x,top-lift,size,14*_u);
                    Place(id,x,top,size,size);
                }
                Words(g,game.Name,19,Look.Ink,x,top+size-lift+5*_u,194*_u,32*_u,1,true);
            }
        }
    }
}
