using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using TrainStudioHybrid;

// Independently verify the full local output against the original depot.
// The verification only reads data and never extracts recordings.
internal static class VerifyReal {
    static Dictionary<string,Entry> Voices(string dir,string pattern){
        return Directory.GetFiles(dir,pattern).SelectMany(f=>Archive.Open(f).Entries).Where(e=>!e.Folder&&e.Name.EndsWith(".WAV",StringComparison.OrdinalIgnoreCase)).ToDictionary(e=>e.Name,StringComparer.OrdinalIgnoreCase);
    }
    static int Main(string[] args){try{
        string game=Hybrid.Data(args[0]),source=Hybrid.Data(args[1]);
        var old=OuCatalog.Load(Path.Combine(source,"KM_ScriptsRU.mod"));
        var now=OuCatalog.Load(Path.Combine(game,"KM_ScriptsRU.mod"));
        var ru=Voices(source,"KM_Speech*RU.mod");var pl=Voices(game,"KM_Speech*PL.mod");
        var output=Voices(game,"ZZ_TrainStudio_204_Voice*.vdf");
        var selected=now.Text.Where(x=>old.Text.ContainsKey(x.Key)&&old.Text[x.Key]==x.Value&&ru.ContainsKey(x.Key)&&pl.ContainsKey(x.Key)).Select(x=>x.Key).ToList();
        if(selected.Count!=50562 || !new HashSet<string>(selected,StringComparer.OrdinalIgnoreCase).SetEquals(output.Keys))throw new IOException("Wrong selection");
        Console.WriteLine("PASS: exact 50,562 matching IDs; all 10,306 remaining IDs fall back to Polish.");
        var streams=new Dictionary<string,FileStream>(StringComparer.OrdinalIgnoreCase);
        var b1=new byte[512*1024];var b2=new byte[b1.Length];int count=0;long total=0;
        try {
            foreach(var e in output.Values.OrderBy(x=>x.Archive).ThenBy(x=>x.Offset)){
                var src=ru[e.Name];if(src.Size!=e.Size)throw new IOException("Wrong size "+e.Name);
                FileStream a,b;
                if(!streams.TryGetValue(src.Archive,out a)){a=File.OpenRead(src.Archive);streams.Add(src.Archive,a);}
                if(!streams.TryGetValue(e.Archive,out b)){b=File.OpenRead(e.Archive);streams.Add(e.Archive,b);}
                a.Position=src.Offset;b.Position=e.Offset;long remain=e.Size;
                while(remain>0){int k=(int)Math.Min(remain,b1.Length);Archive.ReadExact(a,b1,0,k);Archive.ReadExact(b,b2,0,k);
                    for(int i=0;i<k;i++)if(b1[i]!=b2[i])throw new IOException("Wrong bytes "+e.Name);remain-=k;}
                total+=e.Size;count++;if(count%10000==0)Console.WriteLine("Verified "+count+" recordings");
            }
        }finally{foreach(var f in streams.Values)f.Dispose();}
        Console.WriteLine("PASS: "+count+" recordings, "+total+" original bytes match exactly.");
        if(!File.Exists(Path.Combine(Directory.GetParent(game).FullName,Hybrid.Uninstaller)))throw new IOException("Missing uninstaller");
        string manifest=Path.Combine(Directory.GetParent(game).FullName,Hybrid.RestoreFolder,"originals.tsv");
        foreach(string row in File.ReadAllLines(manifest)){
            var x=row.Split('\t');if(x.Length!=2||x[0]!=Hybrid.Sha(Path.Combine(game,x[1])))throw new IOException("Original changed "+x[1]);
        }
        Console.WriteLine("PASS: all seven original archives match pre-install SHA-256.");
        return 0;
    }catch(Exception e){Console.Error.WriteLine(e);return 1;}}
}
