// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace OpenSmash.FriendsCore;

public static class Classics
{
    static readonly (string Name,string Hash)[] Games={
        ("Nova the Squirrel","b7cf50596f2f7ec1a1b7f77e033c9a52f743bb15e9ef15ae0cb0cf6ce9609a98"),
        ("Spacegulls (v1.1)","b69bd1809e26400336af288bc04403c00d77030b931bc31875594c9a0ae92f67"),
        ("Alter Ego","f96c68d233a62b0bc1bc51fb96a6a82f34b04ecd805e8597a6043a8a102a865c"),
        ("Bobl (v1.1)","446dc9203b26d342b44504fadd9394709ea02d2a840f7a3490e95c6ff81c6e76"),
        ("Super Tilt Bro (USA)","cd5aa1cd306c07fdf22ace164070dc7a7afe72c561e34945c2a0f5eefb6d1c20")
    };
    public static IEnumerable<CatalogReleaseRow> Rows(){
        int i=0;
        foreach(var (name,hash) in Games){
            var key=FeedFetcher.NormalizeTitleKey(name);
            yield return new(){Id=--i,Title=name,DisplayTitle=name,PlatformLabel="NES",ConsoleName="NES",DisplayKey=key,TitleKey=key,
                CardId="fr:catopen:"+i,SourceName="Libretro homebrew",SourceKind="homebrew",Sha256=hash};
        }
    }
    public static string SystemOf(string file)=>Path.GetExtension(file).ToLowerInvariant() switch{
        ".nes"=>"NES",".smc" or ".sfc"=>"SNES",".gb"=>"Game Boy",".gbc"=>"Game Boy Color",".pce"=>"PC Engine",".sms"=>"Master System",_=>""};
    static readonly SemaphoreSlim Gate=new(1);
    static readonly HttpClient Client=new(){MaxResponseContentBufferSize=64<<20,Timeout=TimeSpan.FromMinutes(2)};
    static void Verify(byte[] bytes,string hash){
        if(!Convert.ToHexString(SHA256.HashData(bytes)).Equals(hash,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Download checksum mismatch");
    }
    static async Task<byte[]> Fetch(string url,string hash){
        var bytes=await Client.GetByteArrayAsync(url);
        Verify(bytes,hash);
        return bytes;
    }
    static void Save(string file,byte[] bytes){
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        if(File.Exists(file)){Verify(File.ReadAllBytes(file),Convert.ToHexString(SHA256.HashData(bytes)));return;}
        var part=file+"."+Guid.NewGuid()+".part";
        try{File.WriteAllBytes(part,bytes);File.Move(part,file);}
        finally{File.Delete(part);}
    }
    public static async Task<string> Prepare(string root,long id=0){
        await Gate.WaitAsync();
        try{
            string dir=Path.Combine(root,"emulators","Mesen-2.1.1"),exe=Path.Combine(dir,"Mesen.exe"),zip=Path.Combine(dir,"mesen.zip");
            const string hash="23ccc2bc060b663c68dad3a8c5d6da7d23a50f872d04f135bafa2b04ff7d5cbe";
            var data=File.Exists(zip)?File.ReadAllBytes(zip):await Fetch("https://github.com/SourMesen/Mesen2/releases/download/2.1.1/Mesen_2.1.1_Windows.zip",hash);
            Verify(data,hash);
            using var archive=new ZipArchive(new MemoryStream(data));
            var item=archive.GetEntry("Mesen.exe")!;
            if(item.Length>160<<20)throw new InvalidDataException();
            using var output=new MemoryStream();
            using(var input=item.Open())input.CopyTo(output);
            Save(exe,output.ToArray());
            if(!File.Exists(zip))Save(zip,data);
            if(id==0)return exe;
            var game=Games[checked((int)(-id-1))];
            var file=Path.Combine(root,"homebrew",game.Name+".nes");
            if(File.Exists(file))Verify(File.ReadAllBytes(file),game.Hash);
            else Save(file,await Fetch("https://buildbot.libretro.com/assets/cores/Nintendo%20-%20Nintendo%20Entertainment%20System/"+Uri.EscapeDataString(game.Name+".nes"),game.Hash));
            return file;
        }finally{Gate.Release();}
    }
}
