// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OpenSmash.FriendsCore;

public static class CatalogExtras
{
    static JsonElement SeedData(){
        using var file=typeof(CatalogExtras).Assembly.GetManifestResourceStream("Lumina.seed.json");
        using var doc=JsonDocument.Parse(file!);
        if(doc.RootElement.GetProperty("v").GetInt32()!=3)throw new InvalidDataException();
        return doc.RootElement.Clone();
    }
    static readonly Lazy<JsonElement> Seed=new(SeedData);
    public static (string Name,string Url)[] Feeds()=>Seed.Value.GetProperty("sources").EnumerateArray()
        .Select(e=>(e.GetProperty("n").GetString()!,e.GetProperty("u").GetString()!)).ToArray();
    public static int Rank(string name,string provider){
        string key=name.ToLowerInvariant().Split(' ')[0];
        if(!Seed.Value.GetProperty("order").TryGetProperty(key,out var order))return -1;
        int i=0;
        foreach(var v in order.EnumerateArray()){
            if(string.Equals(v.GetString(),provider=="FuckingFast"?"ff":provider,StringComparison.OrdinalIgnoreCase))return i;
            i++;
        }
        return -1;
    }

    public sealed record Project(string Title,string Platform,string Name,string Author,string Cover,string Hero,string Summary,
        string Developer,string Publisher,string Released,string Genres,string Modes,string Series,string Needs,string Size,string License,
        string Downloads,string Features,string Credits,string Description,string Rating,string Url,string Version,string Repo,string Requirements,string Support,string Stats);
    static readonly Lazy<Dictionary<string,Project>> Index=new(Read);
    static Dictionary<string,Project> Read(){
        var all=new Dictionary<string,Project>(StringComparer.OrdinalIgnoreCase);
        try{
            var path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"com.recomplauncher.app","cache","pc-catalog.json");
            if(!File.Exists(path)||new FileInfo(path).Length>64<<20)return all;
            using var doc=JsonDocument.Parse(File.ReadAllBytes(path));
            static string Get(JsonElement o,string k)=>o.ValueKind==JsonValueKind.Object && o.TryGetProperty(k,out var v)?
                v.ValueKind==JsonValueKind.Array?string.Join(", ",v.EnumerateArray().Select(i=>i.ToString())):v.ToString():"";
            var systems=new Dictionary<string,string>();
            foreach(var sys in doc.RootElement.GetProperty("origins").EnumerateArray())systems[Get(sys,"id")]=Get(sys,"name");
            foreach(var a in doc.RootElement.GetProperty("apps").EnumerateArray()){
                a.TryGetProperty("about",out var about);
                string A(string k)=>Get(a,k);
                string B(string k)=>Get(about,k);
                var repo=A("repo");
                if(repo.Length==0)continue;
                a.TryGetProperty("launcher",out var launcher);
                JsonElement Child(JsonElement o,string k)=>o.ValueKind==JsonValueKind.Object && o.TryGetProperty(k,out var v)?v:default;
                var system=Child(launcher,"system");
                string Specs(string k){
                    var section=Child(system,k);
                    if(section.ValueKind!=JsonValueKind.Object)return "";
                    return string.Join("   •   ",section.EnumerateObject().Select(e=>e.Name.Replace('_',' ')+" "+(e.Value.ValueKind==JsonValueKind.Object?
                        string.Join(" ",e.Value.EnumerateObject().Select(q=>q.Name+" "+q.Value)):Get(section,e.Name))));
                }
                var req=string.Join("\n",new[]{"windows","minimum","recommended"}.Select(k=>(k,v:Specs(k))).Where(x=>x.v!="").Select(x=>x.k.ToUpperInvariant()+"    "+x.v));
                var support=Child(a,"support");
                string flags=support.ValueKind==JsonValueKind.Object?string.Join("   •   ",support.EnumerateObject().Where(v=>v.Name!="verified").Select(v=>v.Name.Replace('_',' '))):"";
                string stats=string.Join("   •   ",new[]{"first","released","releases","stars","systems"}.Where(k=>A(k)!="").Select(k=>k+"  "+A(k)));
                var p=new Project(A("game"),systems.GetValueOrDefault(A("origin"),""),A("name"),A("author"),A("cover"),A("hero"),B("summary"),B("developer"),B("publisher"),B("released"),B("genres"),B("modes"),B("series"),A("needs"),A("size"),A("license"),A("downloads"),A("tags"),A("credits"),A("description"),B("rating"),B("url"),A("version"),repo,req,flags,stats);
                all.TryAdd(repo,p);
                if(p.Title.Length>0 && p.Summary.Length>0)all.TryAdd("title:"+p.Title,p);
            }
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException){all.Clear();}
        return all;
    }
    public static Project? Match(CatalogReleaseRow row){
        if(row.SourceKind=="github_releases" && Uri.TryCreate(row.SourceFeedUrl,UriKind.Absolute,out var url)){
            var parts=url.AbsolutePath.Split('/');
            if(parts.Length>=5 && parts[1]=="repos" && Index.Value.TryGetValue(parts[2]+"/"+parts[3],out var project))return project;
        }
        return null;
    }
    public static Project? About(string title)=>Index.Value.GetValueOrDefault("title:"+title);
}
