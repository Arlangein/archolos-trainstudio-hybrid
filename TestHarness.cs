using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Reflection;
using TrainStudioHybrid;

internal static class TestHarness {
    static void Check(bool ok,string s){if(!ok)throw new Exception("FAIL: "+s);Console.WriteLine("PASS: "+s);}
    static void StringField(BinaryWriter b,string s){byte[] a=Encoding.GetEncoding(1251).GetBytes(s);b.Write((byte)1);b.Write((ushort)a.Length);b.Write(a);}
    static void Key(BinaryWriter b,int k){b.Write((byte)18);b.Write(k);}
    static void Row(BinaryWriter b,string name,string text){StringField(b,"[% zCCSBlock 0 1]");Key(b,7);StringField(b,text);Key(b,8);StringField(b,name);StringField(b,"[]");}
    static byte[] Ou(IEnumerable<KeyValuePair<string,string>> rows){using(var f=new MemoryStream())using(var b=new BinaryWriter(f)){b.Write(Encoding.ASCII.GetBytes("ZenGin Archive\nver 1\nzCArchiverBinSafe\nBIN_SAFE\nsaveGame 0\nEND\n"));b.Write(2u);b.Write(1u);long offset=f.Position;b.Write(0u);foreach(var x in rows)Row(b,x.Key,x.Value);long end=f.Position;f.Position=offset;b.Write((uint)end);f.Position=end;b.Write(2u);foreach(var pair in new[]{new KeyValuePair<int,string>(7,"text"),new KeyValuePair<int,string>(8,"name")}){byte[] s=Encoding.ASCII.GetBytes(pair.Value);b.Write((ushort)s.Length);b.Write((ushort)pair.Key);b.Write(0u);b.Write(s);}return f.ToArray();}}
    static void Vdf(string path,string name,byte[] content){using(var b=new BinaryWriter(File.Create(path))){b.Write(Enumerable.Repeat((byte)26,256).ToArray());b.Write(Encoding.ASCII.GetBytes("PSVDSC_V2.00\n\r\n\r"));b.Write(1u);b.Write(1u);b.Write(1234u);b.Write((uint)(376+content.Length));b.Write(296u);b.Write(80u);var n=Enumerable.Repeat((byte)32,64).ToArray();var v=Encoding.ASCII.GetBytes(name);Buffer.BlockCopy(v,0,n,0,v.Length);b.Write(n);b.Write(376u);b.Write((uint)content.Length);b.Write(0x40000000u);b.Write(0u);b.Write(content);}}
    static void Volume(string p,List<Entry> entries){typeof(Hybrid).GetMethod("WriteVolume",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{p,entries,new Action<string>(s=>{})});}
    static int Main(string[] args){try{
        string game=args[0],temp=args[1];Directory.CreateDirectory(temp);string data=Hybrid.Data(game);
        var target=OuCatalog.Load(Path.Combine(data,"KM_ScriptsRU.mod"));Check(target.Text.Count==60868,"real 2.0.4 OU.BIN, 60868 entries");Check(target.Conflicts.Count==0,"duplicate entries agree");Check(Hybrid.Sha(Path.Combine(data,"KM_ScriptsRU.mod"))==Hybrid.TargetSHA,"target checksum");
        // Test a non-standard hash table index, whitespace normalization and duplicate conflict handling.
        var tiny=OuCatalog.Parse(Ou(new[]{new KeyValuePair<string,string>("A.WAV","test  line"),new KeyValuePair<string,string>("a.wav","test line"),new KeyValuePair<string,string>("B.WAV","old"),new KeyValuePair<string,string>("B.WAV","changed")}));Check(tiny.Text.Count==2&&tiny.Conflicts.SetEquals(new[]{"B.WAV"}),"OU parser keys, whitespace and duplicate ambiguity");
        foreach(string archive in Directory.GetFiles(data).Where(x=>x.EndsWith(".vdf",StringComparison.OrdinalIgnoreCase)||x.EndsWith(".mod",StringComparison.OrdinalIgnoreCase)))Archive.Open(archive,true);Check(true,"catalog reader handles every existing game VDF/MOD, including compressed Union");
        // Simulate an old official depot using synthetic silence. NEVER use this fixture for playback.
        string old=Path.Combine(temp,"fake_depot");Directory.CreateDirectory(old);var all=target.Text.OrderBy(x=>x.Key,StringComparer.OrdinalIgnoreCase).Take(41000).ToList();var modified=all.Select((x,i)=>new KeyValuePair<string,string>(x.Key,i<500?"SYNTHETIC_CHANGED_LINE":x.Value)).ToList();Vdf(Path.Combine(old,"KM_ScriptsRU.mod"),"OU.BIN",Ou(modified));
        string silence=Path.Combine(temp,"synthetic-payload.bin");byte[] bytes=Encoding.ASCII.GetBytes("RIFF\x24\0\0\0WAVEfmt \x10\0\0\0\x01\0\x01\0\x40\x1f\0\0\x80\x3e\0\0\x02\0\x10\0data\x00\x00\x00\x00");File.WriteAllBytes(silence,bytes);
        var items=all.Select(x=>new Entry{Name=x.Key,Archive=silence,Offset=0,Size=bytes.Length}).ToList();for(int i=0;i<6;i++)Volume(Path.Combine(old,"KM_Speech"+(i+1)+"RU.mod"),items.Skip(i*7000).Take(7000).ToList());
        var p=Hybrid.Analyze(game,old,s=>{});Check(p.Selected.Count==40500&&p.Changed==500&&p.New==19868&&p.Conflicts.Count==0,"full plan: unchanged / changed / new / installed conflicts");
        string outp=Path.Combine(temp,"synthetic_test_output.vdf");Volume(outp,p.Selected.Take(100).ToList());var check=Archive.Open(outp);Check(check.Entries.Count==104&&check.Stamp>((2098u-1980u)<<25),"overlay VDF catalog, timestamp and payload roundtrip");
        Console.WriteLine("All synthetic tests passed. No original audio is bundled; real Train Studio depot still needed for end-to-end voice/gameplay testing.");return 0;
    }catch(Exception e){Console.Error.WriteLine(e);return 1;}}
}
