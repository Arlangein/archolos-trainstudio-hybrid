using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyVersion("1.0.3.0")]
[assembly: AssemblyFileVersion("1.0.3.0")]

namespace TrainStudioHybrid {
    sealed class Entry {
        public string Name, Archive;
        public long Offset, Size;
        public uint Flags;
        public bool Folder { get { return (Flags & 0x80000000u) != 0; } }
    }
    sealed class Archive {
        public string Path;
        public List<Entry> Entries = new List<Entry>();
        public uint Stamp;
        public static Archive Open(string path, bool catalogOnly=false) {
            var a = new Archive { Path = path };
            using (var f = File.OpenRead(path)) using (var b = new BinaryReader(f)) {
                if (f.Length < 296) throw new InvalidDataException("Слишком короткий VDF: " + path);
                f.Position = 256;
                string sig = Encoding.ASCII.GetString(b.ReadBytes(16));
                if (!sig.StartsWith("PSVDSC_V2.00", StringComparison.Ordinal)) throw new InvalidDataException("Неизвестный формат VDF: " + path);
                uint n=b.ReadUInt32(), files=b.ReadUInt32(); a.Stamp=b.ReadUInt32();
                uint size=b.ReadUInt32(), cat=b.ReadUInt32(), version=b.ReadUInt32();
                if (n==0 || n>1000000 || files>n || (version!=80 && !(catalogOnly && version==160)) || cat<296 || (long)cat+80L*n>f.Length) throw new InvalidDataException("Неподдерживаемый или повреждённый заголовок VDF: " + path);
                f.Position=cat;
                for (uint i=0;i<n;i++) {
                    string name=Encoding.ASCII.GetString(b.ReadBytes(64)).TrimEnd(' ', '\0');
                    uint off=b.ReadUInt32(), len=b.ReadUInt32(), flags=b.ReadUInt32(); b.ReadUInt32();
                    var e=new Entry{Name=name,Archive=path,Offset=off,Size=len,Flags=flags};
                    if (name.Length==0 || (!e.Folder && (off>=f.Length || (version==80 && (long)off+len>f.Length)))) throw new InvalidDataException("Некорректная запись VDF: "+path);
                    a.Entries.Add(e);
                }
            }
            return a;
        }
        public byte[] Read(Entry e) {
            if(e.Size>128*1024*1024) throw new InvalidDataException("Слишком большой объект: "+e.Name);
            byte[] data=new byte[(int)e.Size]; using(var f=File.OpenRead(e.Archive)){f.Position=e.Offset; ReadExact(f,data,0,data.Length);} return data;
        }
        public static void ReadExact(Stream f, byte[] a,int i,int count) {while(count>0){int k=f.Read(a,i,count);if(k==0) throw new EndOfStreamException();i+=k;count-=k;}}
    }
    sealed class OuCatalog {
        public Dictionary<string,string> Text = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Conflicts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public int Rows;
        static string Normal(string text) {return Regex.Replace(text.Normalize(NormalizationForm.FormC).Trim(), @"\s+", " ");}
        public static OuCatalog Load(string archive) {
            var a=Archive.Open(archive);var entries=a.Entries.Where(x=>!x.Folder&&x.Name.Equals("OU.BIN",StringComparison.OrdinalIgnoreCase)).ToList();
            if(entries.Count!=1) throw new InvalidDataException("В архиве должен быть ровно один OU.BIN: "+archive);
            return Parse(a.Read(entries[0]));
        }
        public static OuCatalog Parse(byte[] data) {
            var result=new OuCatalog(); var enc=Encoding.GetEncoding(1251); var ascii=Encoding.ASCII;
            using(var f=new MemoryStream(data)) using(var b=new BinaryReader(f)) {
                // BIN_SAFE prefix can have CRLF or LF. Header terminator is a complete line END.
                string header=ascii.GetString(data,0,Math.Min(256,data.Length));
                var match=Regex.Match(header,@"(?m)^END\r?\n");
                if(!match.Success || !header.StartsWith("ZenGin Archive",StringComparison.Ordinal) || !header.Contains("BIN_SAFE")) throw new InvalidDataException("OU.BIN не является BIN_SAFE архивом.");
                f.Position=match.Index+match.Length; uint ver=b.ReadUInt32(), obj=b.ReadUInt32(), end=b.ReadUInt32();
                if(ver!=2 || end>data.Length || end<f.Position || obj>1000000) throw new InvalidDataException("Неподдерживаемая версия OU.BIN.");
                long entriesStart=f.Position;f.Position=end;uint keys=b.ReadUInt32();if(keys>10000)throw new InvalidDataException("Некорректная таблица полей OU.BIN.");
                int textKey=-1,nameKey=-1;for(uint i=0;i<keys;i++){int len=b.ReadUInt16(),index=b.ReadUInt16();b.ReadUInt32();string field=ascii.GetString(b.ReadBytes(len));if(field=="text")textKey=index;if(field=="name")nameKey=index;}
                if(textKey<0||nameKey<0)throw new InvalidDataException("В OU.BIN отсутствуют поля текста/озвучки.");f.Position=entriesStart;
                int key=-1; string current=null; int seen=0;
                while(f.Position<end) {
                    int type=b.ReadByte();
                    if(type==1) {
                        int len=b.ReadUInt16(); if(f.Position+len>end) throw new InvalidDataException("Некорректная строка OU.BIN.");
                        string value=enc.GetString(b.ReadBytes(len));
                        if(value.StartsWith("[% zCCSBlock ",StringComparison.Ordinal)) current=null;
                        if(key==textKey) current=Normal(value);
                        if(key==nameKey) {
                            string id=value.Trim().ToUpperInvariant();
                            if(current==null || !id.EndsWith(".WAV",StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Не удалось связать реплику с WAV.");
                            string old; if(result.Text.TryGetValue(id,out old) && old!=current) result.Conflicts.Add(id);
                            else result.Text[id]=current;
                            result.Rows++;current=null;seen++;
                        }
                        key=-1;
                    } else if(type==18) key=(int)b.ReadUInt32();
                    else if(type==2||type==3||type==4||type==5||type==6||type==9||type==17) {b.ReadUInt32();key=-1;}
                    else throw new InvalidDataException("Неизвестный тип OU.BIN: "+type);
                }
                if(f.Position!=end || seen==0) throw new InvalidDataException("OU.BIN прочитан не полностью.");
            }
            return result;
        }
    }
    sealed class Plan {
        public string GameData, SourceData, TargetHash, SourceHash;
        public int TargetLines, OldLines, SourceVoices, PolishVoices, Changed, New, Ambiguous, OldMissingVoice, MissingPolish;
        public List<Entry> Selected=new List<Entry>();
        public List<string> Conflicts=new List<string>();
        public long Bytes { get { return Selected.Sum(x=>x.Size); } }
        public string Summary() {
            return String.Format("Всего польских записей 2.0.4: {0:N0}\nСтарых оригинальных WAV: {1:N0}\nНеизменённых реплик Train Studio: {2:N0}\nНовых реплик (останутся польскими): {3:N0}\nИзменённых / несовпавших реплик (польские): {4:N0}\nНеоднозначных реплик (польские): {5:N0}\nСтарых реплик без оригинального WAV (польские): {6:N0}\nРазмер создаваемых архивов: {7:F2} ГиБ",PolishVoices,SourceVoices,Selected.Count,New,Changed,Ambiguous,OldMissingVoice,Bytes/1073741824.0);
        }
    }
    static class Hybrid {
        public const string TargetSHA="E900FE4B4F47158FA042683A9287C3D6000FE7016D33D73BA6EA4810FF899FD6";
        public const string SourceSHA="3E25BFDB8A14B4AC43903E07CB292BE959B6F7D81C2E52D2B78C2D1BDCF777F0";
        static readonly string[] SourceSpeechSHA={
            "CD66A3D10570DE32F92B65CF73E3B2DC2FA2A64B5C4918CF5432A4FA81A2F240",
            "DEA1FD211282528CC6355AC7B96EB4F402BF0BEC00694FF016E51AE0EEE38FE1",
            "8DE0E22913E6D9321E4766908430DDB3C7686B946F166DC04A1A8F410547D44B",
            "52E3F699E987D6D6CFAFE06951479EDCBAC62112E8FBE0D8BCFCD27531AC6556",
            "FF422A30F660A486E46D669C4A7F315BFE17B3F403BB819240AE22893BA787AD",
            "EEC7DD5995EBEF79483A4FB16EFF7ABD87D76B1EB082A6DA990202B01F2662D1"
        };
        public const string DepotCommand="download_depot 1467450 1467459 5493830270771354337";
        public const string Prefix="ZZ_TrainStudio_204_Voice";
        public const string Uninstaller="Uninstall_TrainStudioHybrid.exe";
        public const string RestoreFolder="TrainStudioHybrid_Backup";
        const long Limit=1500L*1024*1024;
        public static string Data(string root) {root=System.IO.Path.GetFullPath(root.Trim().Trim('"'));return Directory.Exists(System.IO.Path.Combine(root,"Data")) ? System.IO.Path.Combine(root,"Data") : root;}
        public static string Sha(string file){using(var f=File.OpenRead(file))using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(f)).Replace("-","");}
        public static bool OurFile(string path){return Regex.IsMatch(System.IO.Path.GetFileName(path),@"^ZZ_TrainStudio_204_Voice\d{2}\.vdf$",RegexOptions.IgnoreCase);}
        static Dictionary<string,Entry> Voices(string dir,string suffix, HashSet<string> dup) {
            var result=new Dictionary<string,Entry>(StringComparer.OrdinalIgnoreCase);
            for(int i=1;i<=6;i++) {
                string path=System.IO.Path.Combine(dir,"KM_Speech"+i+suffix+".mod");
                if(!File.Exists(path))throw new FileNotFoundException("Не найден обязательный голосовой архив: "+path);
                var a=Archive.Open(path);int count=0;
                foreach(var e in a.Entries) if(!e.Folder&&e.Name.EndsWith(".WAV",StringComparison.OrdinalIgnoreCase)) {
                    if(e.Size<12)throw new InvalidDataException("Пустая запись в "+path);
                    if(result.ContainsKey(e.Name))dup.Add(e.Name);else result.Add(e.Name,e);count++;
                }
                if(count<1000)throw new InvalidDataException("Слишком мало WAV в "+path);
            }
            return result;
        }
        public static Plan Analyze(string game,string source,Action<string> log) {
            var p=new Plan{GameData=Data(game),SourceData=Data(source)};
            if(String.Equals(p.GameData,p.SourceData,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Выберите отдельное старое депо с оригинальной озвучкой, не папку установленной игры.");
            if(!File.Exists(System.IO.Path.Combine(Directory.GetParent(p.GameData).FullName,"System","Gothic2.exe")))throw new InvalidOperationException("Не найдена установленная игра (System\\Gothic2.exe).");
            string target=System.IO.Path.Combine(p.GameData,"KM_ScriptsRU.mod"),old=System.IO.Path.Combine(p.SourceData,"KM_ScriptsRU.mod");
            if(!File.Exists(target)||!File.Exists(old))throw new FileNotFoundException("Нужен KM_ScriptsRU.mod и в игре, и в старом депо.");
            log("Проверка версии и архивов..."); p.TargetHash=Sha(target);p.SourceHash=Sha(old);
            if(p.TargetHash!=TargetSHA)throw new InvalidOperationException("Текстовые скрипты не совпадают с проверенной русской Steam-сборкой 2.0.4 (27744753). Установка остановлена: выберите именно эту версию игры с русским текстом.");
            if(p.TargetHash==p.SourceHash)throw new InvalidOperationException("Источник имеет скрипты версии 2.0.4, требуется оригинальная версия 1.2.11.");
#if !TEST_FIXTURE
            if(p.SourceHash!=SourceSHA)throw new InvalidDataException("Скрипты источника не совпадают с официальным депо Train Studio 1.2.11.");
            log("Проверка SHA-256 всех шести подлинных русских архивов Steam...");
            for(int i=1;i<=6;i++){string name="KM_Speech"+i+"RU.mod";if(Sha(System.IO.Path.Combine(p.SourceData,name))!=SourceSpeechSHA[i-1])throw new InvalidDataException("Архив не совпадает с оригиналом Steam: "+name);}
#endif
            var a=OuCatalog.Load(old);var b=OuCatalog.Load(target);var duplicateRU=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var duplicatePL=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ru=Voices(p.SourceData,"RU",duplicateRU);var pl=Voices(p.GameData,"PL",duplicatePL);
            p.TargetLines=b.Text.Count;p.OldLines=a.Text.Count;p.SourceVoices=ru.Count;p.PolishVoices=pl.Count;
            if(p.TargetLines!=60868 || p.PolishVoices!=60868 || p.OldLines<40000 || p.OldLines>=p.TargetLines || p.SourceVoices<40000)throw new InvalidDataException("Набор реплик не соответствует ожидаемым оригинальным архивам старой и новой версий.");
            log("Сравнение идентификаторов и текста реплик...");
            foreach(var pair in b.Text) {
                string id=pair.Key;string text;
                if(!pl.ContainsKey(id)){p.MissingPolish++;continue;}
                if(duplicatePL.Contains(id)||duplicateRU.Contains(id)||a.Conflicts.Contains(id)||b.Conflicts.Contains(id)){p.Ambiguous++;continue;}
                if(!a.Text.TryGetValue(id,out text)){p.New++;continue;}
                if(text!=pair.Value){p.Changed++;continue;}
                Entry e;if(!ru.TryGetValue(id,out e)){p.OldMissingVoice++;continue;}
                p.Selected.Add(e);
            }
            if(p.MissingPolish!=0||p.Selected.Count<10000)throw new InvalidDataException("Неверный комплект архивов: не все польские записи доступны или мало совпадений.");
            p.Conflicts=SpeechConflicts(p.GameData,pl);
            log(p.Summary());if(p.Conflicts.Count>0)log("Другие озвучки / субтитры в Data: "+String.Join(", ",p.Conflicts));return p;
        }
        static List<string> SpeechConflicts(string data,Dictionary<string,Entry> pl){
            var conflicts=new List<string>();
            foreach(string path in Directory.GetFiles(data)) {
                string name=System.IO.Path.GetFileName(path), ext=System.IO.Path.GetExtension(path);
                if(OurFile(path)||Regex.IsMatch(name,@"^KM_Speech[1-6]PL\.mod$",RegexOptions.IgnoreCase)||!(ext.Equals(".vdf",StringComparison.OrdinalIgnoreCase)||ext.Equals(".mod",StringComparison.OrdinalIgnoreCase)))continue;
                if(name.StartsWith("A2RU_",StringComparison.OrdinalIgnoreCase)){conflicts.Add(name);continue;}
                try {var ar=Archive.Open(path,true);if(name.Equals("Sounds.vdf",StringComparison.OrdinalIgnoreCase)&&(1980+(ar.Stamp>>25))<=2003)continue;
                    if(ar.Entries.Any(e=>!e.Folder&&pl.ContainsKey(e.Name)))conflicts.Add(name);} catch(InvalidDataException ex){throw new InvalidDataException("Не удалось проверить дополнительный архив "+name+": "+ex.Message);}
            }
            return conflicts;
        }

        // Pinned voice assets of release 1.0.2, licensed under GothicMOD.
        public const string VoiceMirror="https://github.com/Arlangein/archolos-trainstudio-hybrid/releases/download/1.0.2/";
        static readonly string[] PreparedSHA={
            "54B6860971127AF922CC1521C5B33C6C776102B5A57F44EEB2A2341AC3FA15DB",
            "896FBCD622B236741B9751EDAE37681A8CE0C2567B2EA2D7DE89FF11EEA85B7D",
            "D1DE478CA5F3FDAFA6BF4FB98F0C2124F1305715A1F8DF93A22EA6F014139DF1",
            "B2266E3B2127E821478CE06E6A6B8A10B6B8F2BBFB8E8C43BE12347D8F3952E9"
        };
        static readonly long[] PreparedSizes={1574029412L,1573947868L,1574455256L,20187292L};
        public static long PreparedBytes {get{return PreparedSizes.Sum();}}
        static string PreparedName(int index){return Prefix+(index+1).ToString("00")+".vdf";}
        public static bool VerifyPreparedFile(string path,int index){return index>=0&&index<PreparedSizes.Length&&File.Exists(path)&&new FileInfo(path).Length==PreparedSizes[index]&&Sha(path)==PreparedSHA[index];}

        // Compatibility verification before downloading any data. No writes to the game.
        public static void CheckPreparedTarget(string game,Action<string> log){
            if(String.IsNullOrWhiteSpace(game))throw new IOException("Сначала выберите папку игры.");
            string data=Data(game);ValidateRoot(data);
            string target=System.IO.Path.Combine(data,"KM_ScriptsRU.mod");
            if(Sha(target)!=TargetSHA)throw new InvalidOperationException("Скрипты не совпадают с проверенной русской сборкой 2.0.4. Установка остановлена.");
            var cat=OuCatalog.Load(target);var duplicates=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var pl=Voices(data,"PL",duplicates);
            if(cat.Text.Count!=60868||cat.Conflicts.Count!=0||pl.Count!=60868||duplicates.Count!=0||!cat.Text.Keys.All(pl.ContainsKey))throw new InvalidDataException("Набор польских реплик не соответствует проверенной сборке 2.0.4.");
            var conflicts=SpeechConflicts(data,pl);
            if(conflicts.Count!=0)throw new InvalidOperationException("Сначала отключите другие озвучки: "+String.Join(", ",conflicts)+". Оригинальные польские архивы удалять не нужно.");
            log("Версия игры, польские реплики и отсутствие конфликтов подтверждены.");
        }
        // Streams exact-length HTTPS assets to the staging directory and validates their pinned SHA-256.
        static void FetchPrepared(string url,string path,long expected,string hash,Action<string> log){
            ServicePointManager.SecurityProtocol=(SecurityProtocolType)3072;
            var req=(HttpWebRequest)WebRequest.Create(url);req.UserAgent="TrainStudioHybrid/1.0.3";req.Timeout=60000;req.ReadWriteTimeout=60000;
            using(var response=(HttpWebResponse)req.GetResponse())using(var stream=response.GetResponseStream())using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,1024*1024)){
                if(response.ResponseUri.Scheme!="https")throw new IOException("Перенаправление на незащищённое соединение.");
                if(response.ContentLength>=0&&response.ContentLength!=expected)throw new IOException("Размер ответа не совпал с ожидаемым размером архива.");
                long total=0,last=0;var buffer=new byte[1024*1024];int count;
                while((count=stream.Read(buffer,0,buffer.Length))>0){total+=count;if(total>expected)throw new IOException("Получен слишком большой архив.");output.Write(buffer,0,count);
                    if(total-last>=100L*1024*1024){log(String.Format("Загружено {0:F0} из {1:F0} МБ",total/1048576.0,expected/1048576.0));last=total;}}
                if(total!=expected)throw new IOException("Загрузка прервана.");
            }
            if(Sha(path)!=hash)throw new InvalidDataException("Контрольная сумма загруженного архива не совпадает.");
        }
        public static void InstallPrepared(string game,Action<string> log){
            Closed();string data=Data(game);ValidateRoot(data);NoOverwrite(data);CheckPreparedTarget(game,log);
            long free=new DriveInfo(System.IO.Path.GetPathRoot(data)).AvailableFreeSpace;
            if(free>1&&free<PreparedBytes+128L*1024*1024)throw new IOException("Недостаточно места для загрузки голосовых архивов (потребуется около 4,6 ГиБ).");
            string stage=System.IO.Path.Combine(GameRoot(data),".TrainStudioHybrid_"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(stage);
            bool keepStage=false;
            try{
                for(int i=0;i<PreparedSizes.Length;i++){
                    string name=PreparedName(i),path=System.IO.Path.Combine(stage,name);
                    log("Загрузка "+(i+1)+" из "+PreparedSizes.Length+": "+name);
                    for(int attempt=1;;attempt++){
                        try{FetchPrepared(VoiceMirror+name,path,PreparedSizes[i],PreparedSHA[i],log);break;}
                        catch(WebException ex){if(File.Exists(path))File.Delete(path);var http=ex.Response as HttpWebResponse;if(http!=null&&(http.StatusCode==HttpStatusCode.NotFound||http.StatusCode==HttpStatusCode.Forbidden))throw new IOException("Голосовой релиз GitHub пока недоступен. Используйте оригинальные локальные архивы или повторите позже.",ex);if(attempt>=3)throw;log("Сетевая ошибка, повтор "+attempt+" из 2.");}
                    }
                    log("Проверена SHA-256: "+name);
                }
                CheckPreparedTarget(game,log); // check the game again after the long network operation
                CommitStage(data,stage,log,ref keepStage);
            }finally{if(!keepStage)DeleteStage(stage,log);}
        }
        static void Closed(){if(Process.GetProcessesByName("Gothic2").Length!=0)throw new InvalidOperationException("Закройте Архолос перед установкой/удалением.");}
        static string GameRoot(string data){return Directory.GetParent(data).FullName;}
        static void ValidateRoot(string data){if(!File.Exists(System.IO.Path.Combine(GameRoot(data),"System","Gothic2.exe"))||!File.Exists(System.IO.Path.Combine(data,"KM_ScriptsRU.mod")))throw new IOException("Выберите папку установленного Архолоса.");}
        static string Record(string path){return Sha(path)+"\t"+System.IO.Path.GetFileName(path);}
        public enum InstallState { NotInstalled, Installed, Incomplete }
        public static InstallState Inspect(string game,Action<string> log) {
            if(String.IsNullOrWhiteSpace(game))throw new IOException("Сначала выберите папку игры.");
            string data=Data(game);ValidateRoot(data);
            string root=GameRoot(data), uninstall=System.IO.Path.Combine(root,Uninstaller), restore=System.IO.Path.Combine(root,RestoreFolder);
            var active=new HashSet<string>(Directory.GetFiles(data).Where(OurFile).Select(System.IO.Path.GetFileName),StringComparer.OrdinalIgnoreCase);
            bool any=active.Count!=0||File.Exists(uninstall)||Directory.Exists(uninstall)||Directory.Exists(restore)||File.Exists(restore);
            if(!any)return InstallState.NotInstalled;
            string manifest=System.IO.Path.Combine(restore,"manifest.tsv");
            if(!File.Exists(manifest)||!File.Exists(System.IO.Path.Combine(restore,"originals.tsv"))||!File.Exists(uninstall)){log("Не хватает журнала установки или деинсталлятора.");return InstallState.Incomplete;}
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(string line in File.ReadAllLines(manifest)){
                string[] fields=line.Split('\t');
                if(fields.Length!=2||!Regex.IsMatch(fields[0],@"^[0-9A-F]{64}$")||System.IO.Path.GetFileName(fields[1])!=fields[1]||!names.Add(fields[1])){log("Некорректный журнал установки.");return InstallState.Incomplete;}
                bool voice=OurFile(fields[1]);
                if(!voice&&!fields[1].Equals(Uninstaller,StringComparison.OrdinalIgnoreCase)){log("Неизвестный файл в журнале.");return InstallState.Incomplete;}
                string path=System.IO.Path.Combine(voice?data:root,fields[1]);
                if(!File.Exists(path)){log("Не найден файл: "+fields[1]);return InstallState.Incomplete;}
                log("Проверка SHA-256: "+fields[1]);
                if(Sha(path)!=fields[0]){log("Контрольная сумма не совпала: "+fields[1]);return InstallState.Incomplete;}
            }
            if(!names.Contains(Uninstaller)||active.Count==0||!active.SetEquals(names.Where(OurFile))){log("Состав голосовых архивов не совпал с журналом.");return InstallState.Incomplete;}
            return InstallState.Installed;
        }
        // An authorized release can contain the seven byte-identical source archives as individual assets.
        // No unofficial source URL is hardcoded; a user must supply an authorized GitHub release.
        public static string GitHubAssetBase(string input){
            string url=(input??"").Trim().TrimEnd('/');
            var m=Regex.Match(url,@"^https://github\.com/([A-Za-z0-9_.-]+)/([A-Za-z0-9_.-]+)/releases/(?:tag|download)/([A-Za-z0-9_.-]+)$",RegexOptions.CultureInvariant);
            if(!m.Success||m.Groups.Cast<Group>().Skip(1).Any(g=>g.Value=="."||g.Value==".."))throw new ArgumentException("Укажите URL релиза GitHub: https://github.com/OWNER/REPO/releases/tag/TAG");
            return "https://github.com/"+m.Groups[1].Value+"/"+m.Groups[2].Value+"/releases/download/"+m.Groups[3].Value+"/";
        }
        public static string DownloadAuthorizedSource(string release,Action<string> log){
            string assetBase=GitHubAssetBase(release);
            string cache=System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"TrainStudioHybrid","source-1.2.11");
            Directory.CreateDirectory(cache);
            ServicePointManager.SecurityProtocol=(SecurityProtocolType)3072;
            for(int i=0;i<7;i++){
                string name=i==0?"KM_ScriptsRU.mod":"KM_Speech"+i+"RU.mod";
                string hash=i==0?SourceSHA:SourceSpeechSHA[i-1];
                string file=System.IO.Path.Combine(cache,name);
                if(File.Exists(file)&&Sha(file)==hash){log("Уже загружен и проверен: "+name);continue;}
                string temp=file+"."+Guid.NewGuid().ToString("N")+".part";
                try{
                    log("Загрузка "+(i+1)+" из 7: "+name);
                    var req=(HttpWebRequest)WebRequest.Create(assetBase+name);
                    req.UserAgent="TrainStudioHybrid/1.0.3";req.Timeout=60000;req.ReadWriteTimeout=60000;
                    using(var response=(HttpWebResponse)req.GetResponse())using(var stream=response.GetResponseStream())using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                        if(response.ResponseUri.Scheme!="https")throw new IOException("Перенаправление на незащищённое соединение.");
                        long total=0;var buffer=new byte[1024*1024];int count;
                        while((count=stream.Read(buffer,0,buffer.Length))>0){total+=count;if(total>2L*1024*1024*1024)throw new IOException("Размер архива превышает допустимый предел.");output.Write(buffer,0,count);}
                        if(response.ContentLength>=0&&total!=response.ContentLength)throw new IOException("Загрузка прервана.");
                    }
                    if(Sha(temp)!=hash)throw new InvalidDataException("Скачанный файл не совпадает с оригиналом 1.2.11: "+name);
                    if(File.Exists(file))File.Delete(file);
                    File.Move(temp,file);log("SHA-256 совпала: "+name);
                } finally {if(File.Exists(temp))File.Delete(temp);}
            }
            return cache;
        }
        static void NoOverwrite(string data) {
            string root=GameRoot(data), uninstall=System.IO.Path.Combine(root,Uninstaller), restore=System.IO.Path.Combine(root,RestoreFolder);
            if(Directory.GetFiles(data).Any(OurFile)||File.Exists(uninstall)||Directory.Exists(uninstall)||Directory.Exists(restore)||File.Exists(restore))throw new IOException("Найдены файлы предыдущей установки. Сначала удалите её через "+Uninstaller+". Ни один существующий файл не будет перезаписан.");
        }
        static void DeleteStage(string stage,Action<string> log){try{if(Directory.Exists(stage))Directory.Delete(stage,true);}catch(Exception ex){log("Временная папка осталась: "+stage+" ("+ex.Message+")");}}
        static void EntryWrite(BinaryWriter b,string name,uint pos,uint len,uint flags){byte[] s=Encoding.ASCII.GetBytes(name);if(s.Length>64||s.Length==0)throw new InvalidDataException("Имя VDF слишком длинное.");var buf=Enumerable.Repeat((byte)32,64).ToArray();Buffer.BlockCopy(s,0,buf,0,s.Length);b.Write(buf);b.Write(pos);b.Write(len);b.Write(flags);b.Write(0u);}
        static void WriteVolume(string output,List<Entry> files,Action<string> log) {
            files=files.OrderBy(e=>e.Name,StringComparer.OrdinalIgnoreCase).ToList();long payload=296+80L*(files.Count+4),size=payload+files.Sum(x=>x.Size);
            if(size>Int32.MaxValue)throw new IOException("Том превышает ограничение движка 2 ГиБ.");
            using(var f=new FileStream(output,FileMode.CreateNew,FileAccess.Write,FileShare.None,1024*1024))using(var b=new BinaryWriter(f)) {
                byte[] label=Enumerable.Repeat((byte)26,256).ToArray();byte[] comment=Encoding.ASCII.GetBytes("Local Train Studio speech overlay, Archolos 2.0.4 - generated from verified source");Buffer.BlockCopy(comment,0,label,0,comment.Length);b.Write(label);b.Write(Encoding.ASCII.GetBytes("PSVDSC_V2.00\n\r\n\r"));b.Write((uint)(files.Count+4));b.Write((uint)files.Count);b.Write(((2100u-1980u)<<25)|(1u<<21)|(1u<<16));b.Write((uint)size);b.Write(296u);b.Write(80u);
                // _WORK/DATA/SOUND/SPEECH, same virtual location as the stock 2.0.4 speech.
                EntryWrite(b,"_WORK",1,0,0xC0000000);EntryWrite(b,"DATA",2,0,0xC0000000);EntryWrite(b,"SOUND",3,0,0xC0000000);EntryWrite(b,"SPEECH",4,0,0xC0000000);
                long off=payload;for(int i=0;i<files.Count;i++){Entry e=files[i];EntryWrite(b,e.Name.ToUpperInvariant(),(uint)off,(uint)e.Size,i==files.Count-1?0x40000000u:0u);off+=e.Size;}
                var streams=new Dictionary<string,FileStream>(StringComparer.OrdinalIgnoreCase);var buffer=new byte[512*1024];
                try {
                    foreach(var e in files) {FileStream src;if(!streams.TryGetValue(e.Archive,out src)){src=File.OpenRead(e.Archive);streams.Add(e.Archive,src);}src.Position=e.Offset;
                        long remain=e.Size;while(remain>0){int count=(int)Math.Min(remain,buffer.Length);Archive.ReadExact(src,buffer,0,count);b.Write(buffer,0,count);remain-=count;}
                    }
                }finally{foreach(var src in streams.Values)src.Dispose();}
                if(f.Position!=size)throw new IOException("Ошибка размера архива.");
            }
            var verify=Archive.Open(output);var valid=verify.Entries.Where(x=>!x.Folder).ToList();if(valid.Count!=files.Count||verify.Stamp<=((2098-1980u)<<25))throw new IOException("Проверка VDF не пройдена.");
            for(int i=0;i<valid.Count;i++)if(!String.Equals(valid[i].Name,files[i].Name,StringComparison.OrdinalIgnoreCase)||valid[i].Size!=files[i].Size)throw new IOException("Запись архива не совпала с исходником.");
            // Compare first, middle and last payloads byte for byte, using hashes.
            foreach(int i in new[]{0,valid.Count/2,valid.Count-1}.Distinct()) {
                using(var sha=SHA256.Create()) {byte[] x=sha.ComputeHash(verify.Read(valid[i]));byte[] y=sha.ComputeHash(verify.Read(files[i]));if(!x.SequenceEqual(y))throw new IOException("Проверка голосовой записи не пройдена.");}
            }
            log("Проверен том "+System.IO.Path.GetFileName(output)+" — "+files.Count+" записей.");
        }
        public static void Install(Plan p,Action<string> log) {
            Closed();if(p.Conflicts.Count>0)throw new InvalidOperationException("Сначала отключите другие озвучки: "+String.Join(", ",p.Conflicts)+". Оригинальные польские архивы удалять не нужно.");
            ValidateRoot(p.GameData);NoOverwrite(p.GameData);
            if(Sha(System.IO.Path.Combine(p.GameData,"KM_ScriptsRU.mod"))!=p.TargetHash||Sha(System.IO.Path.Combine(p.SourceData,"KM_ScriptsRU.mod"))!=p.SourceHash)throw new IOException("Архивы изменились после анализа.");
            var drive=new DriveInfo(System.IO.Path.GetPathRoot(p.GameData));long free=drive.AvailableFreeSpace;
            if(free>1&&free<p.Bytes+128L*1024*1024)throw new IOException("Недостаточно места для голосовых VDF.");
            if(free<=1)log("Windows не предоставила доступный остаток диска. Если места окажется недостаточно, временная сборка будет отменена без изменения исходных файлов.");
            var groups=new List<List<Entry>>();var current=new List<Entry>();long bytes=0;
            foreach(var e in p.Selected.OrderBy(x=>x.Name,StringComparer.OrdinalIgnoreCase)){if(current.Count>0&&bytes+e.Size>Limit){groups.Add(current);current=new List<Entry>();bytes=0;}current.Add(e);bytes+=e.Size;}
            if(current.Count>0)groups.Add(current);if(groups.Count==0||groups.Count>99)throw new IOException("Неверное количество архивов.");
            string stage=System.IO.Path.Combine(GameRoot(p.GameData),".TrainStudioHybrid_"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(stage);bool keepStage=false;
            try{
                for(int i=0;i<groups.Count;i++){string name=Prefix+(i+1).ToString("00")+".vdf";log("Создание тома "+(i+1)+" из "+groups.Count+"...");WriteVolume(System.IO.Path.Combine(stage,name),groups[i],log);}
                CommitStage(p.GameData,stage,log,ref keepStage);
            }finally{if(!keepStage)DeleteStage(stage,log);}
        }
        static void CommitStage(string data,string stage,Action<string> log,ref bool keepStage){
            string root=GameRoot(data);var movedNew=new List<string>();bool restoreMoved=false;
            string restore=System.IO.Path.Combine(stage,RestoreFolder), installedRestore=System.IO.Path.Combine(root,RestoreFolder), uninstall=System.IO.Path.Combine(root,Uninstaller);
            try{
                var volumes=Directory.GetFiles(stage).Where(OurFile).ToList();
                if(volumes.Count==0)throw new IOException("Нет подтверждённых голосовых томов.");
                Directory.CreateDirectory(restore);
                log("Создание точки восстановления и контрольных сумм. Оригинальные игровые файлы остаются на месте.");
                var originalFiles=new List<string>{System.IO.Path.Combine(data,"KM_ScriptsRU.mod")};
                for(int i=1;i<=6;i++)originalFiles.Add(System.IO.Path.Combine(data,"KM_Speech"+i+"PL.mod"));
                File.WriteAllLines(System.IO.Path.Combine(restore,"originals.tsv"),originalFiles.Select(Record),Encoding.UTF8);
                string stagedUninstall=System.IO.Path.Combine(stage,Uninstaller);
                File.Copy(Application.ExecutablePath,stagedUninstall);
                File.WriteAllLines(System.IO.Path.Combine(restore,"manifest.tsv"),volumes.Select(Record).Concat(new[]{Record(stagedUninstall)}),Encoding.UTF8);
                Closed();NoOverwrite(data);
                Directory.Move(restore,installedRestore);restoreMoved=true;
                foreach(string f in volumes){string to=System.IO.Path.Combine(data,System.IO.Path.GetFileName(f));File.Move(f,to);movedNew.Add(to);}
                File.Move(stagedUninstall,uninstall);movedNew.Add(uninstall);
                log("Установка завершена: "+volumes.Count+" VDF. Игровые скрипты, сохранения и польские архивы не изменены. Удаление: "+uninstall);
            }catch{
                try {foreach(string f in movedNew)if(File.Exists(f))File.Move(f,System.IO.Path.Combine(stage,System.IO.Path.GetFileName(f)));if(restoreMoved)Directory.Move(installedRestore,restore);}
                catch {keepStage=true;log("Не удалось полностью отменить установку. Резервные файлы оставлены в: "+stage);}
                throw;
            }
        }

        public static void Remove(string game,Action<string> log){
            Closed();string dir=Data(game);ValidateRoot(dir);string root=GameRoot(dir),restore=System.IO.Path.Combine(root,RestoreFolder),manifest=System.IO.Path.Combine(restore,"manifest.tsv");
            if(!File.Exists(manifest))throw new IOException("Нет журнала установки. Чужие файлы автоматически удаляться не будут.");
            if(Directory.GetDirectories(restore).Length!=0||Directory.GetFiles(restore).Any(f=>!new[]{"manifest.tsv","originals.tsv"}.Contains(System.IO.Path.GetFileName(f),StringComparer.OrdinalIgnoreCase)))throw new IOException("В папке восстановления найдены дополнительные файлы. Сохраните их отдельно перед удалением.");
            var files=new List<string>();var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(string line in File.ReadAllLines(manifest)){
                string[] fields=line.Split('\t');if(fields.Length!=2||!Regex.IsMatch(fields[0],@"^[0-9A-F]{64}$")||System.IO.Path.GetFileName(fields[1])!=fields[1]||!names.Add(fields[1]))throw new IOException("Повреждён журнал установки.");
                bool voice=OurFile(fields[1]);if(!voice&&!fields[1].Equals(Uninstaller,StringComparison.OrdinalIgnoreCase))throw new IOException("Неизвестный файл в журнале.");
                string path=System.IO.Path.Combine(voice?dir:root,fields[1]);if(!File.Exists(path))continue;
                if(Sha(path)!=fields[0])throw new IOException("Файл был изменён после установки: "+path+". Удаление остановлено.");
                files.Add(path);
            }
            if(!names.Contains(Uninstaller)||!names.Any(OurFile))throw new IOException("Неполный журнал установки.");
            Closed();string stage=System.IO.Path.Combine(root,".TrainStudioHybrid_remove_"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(stage);
            var moved=new List<string>();bool restoreMoved=false,keep=false;
            try{
                foreach(string path in files){string dest=System.IO.Path.Combine(stage,System.IO.Path.GetFileName(path));File.Move(path,dest);moved.Add(path);}
                Directory.Move(restore,System.IO.Path.Combine(stage,RestoreFolder));restoreMoved=true;
                log("Удалено голосовых томов: "+files.Count(OurFile)+". Оригинальная польская озвучка, скрипты и сохранения остались на месте.");
            }catch{
                try{if(restoreMoved)Directory.Move(System.IO.Path.Combine(stage,RestoreFolder),restore);foreach(string path in moved)File.Move(System.IO.Path.Combine(stage,System.IO.Path.GetFileName(path)),path);}catch{keep=true;log("Не удалось полностью отменить удаление. Файлы сохранены в "+stage);}
                throw;
            }finally{if(!keep)DeleteStage(stage,log);}
        }
        public static IEnumerable<string> SteamLibraries(){var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);try{using(var k=Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")){string p=k==null?null:k.GetValue("SteamPath") as string;if(!String.IsNullOrEmpty(p))paths.Add(p.Replace('/','\\'));}}catch{}paths.Add(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),"Steam"));foreach(string r in paths.ToArray()){string f=System.IO.Path.Combine(r,"steamapps","libraryfolders.vdf");if(File.Exists(f))foreach(Match m in Regex.Matches(File.ReadAllText(f),"\"path\"\\s+\"([^\"]+)\""))paths.Add(m.Groups[1].Value.Replace("\\\\","\\"));}return paths;}
        public static string AutoGame(){return SteamLibraries().Select(p=>System.IO.Path.Combine(p,"steamapps","common","TheChroniclesOfMyrtana")).FirstOrDefault(p=>File.Exists(System.IO.Path.Combine(p,"Data","KM_ScriptsRU.mod")))??"";}
        public static bool HasSourceFiles(string root){
            if(String.IsNullOrWhiteSpace(root))return false;
            string data=Data(root);return File.Exists(System.IO.Path.Combine(data,"KM_ScriptsRU.mod"))&&Enumerable.Range(1,6).All(i=>File.Exists(System.IO.Path.Combine(data,"KM_Speech"+i+"RU.mod")));
        }
        public static string AutoSource(){return SteamLibraries().Select(p=>System.IO.Path.Combine(p,"steamapps","content","app_1467450","depot_1467459")).FirstOrDefault(HasSourceFiles)??"";}
    }
    sealed class InstallerForm : Form {
        readonly TextBox game=new TextBox(),source=new TextBox(),log=new TextBox();
        readonly Button analyze=new Button(),install=new Button(),remove=new Button(),download=new Button(),finish=new Button();
        readonly Label status=new Label();readonly ContextMenuStrip sources=new ContextMenuStrip();bool busy;
        readonly List<Button> browse=new List<Button>();Plan plan;bool preparedReady;
        readonly Action<string,Action<string>> checkPrepared;
        static readonly Color Red=Color.DarkRed, Green=Color.DarkGreen, Warning=Color.DarkOrange, Neutral=Color.FromArgb(35,47,45);
        public InstallerForm():this(Hybrid.CheckPreparedTarget){}
        internal InstallerForm(Action<string,Action<string>> verifyTarget){checkPrepared=verifyTarget;Text="Архолос 2.0.4 — Train Studio Hybrid 1.0.3";StartPosition=FormStartPosition.CenterScreen;Size=new Size(880,650);MinimumSize=new Size(770,570);Font=new Font("Segoe UI",10f);BackColor=Color.FromArgb(245,245,242);
            var table=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(24),ColumnCount=3,RowCount=9};
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,190));table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,110));
            for(int i=0;i<7;i++)table.RowStyles.Add(new RowStyle(SizeType.AutoSize));table.RowStyles.Add(new RowStyle(SizeType.Percent,100));table.RowStyles.Add(new RowStyle(SizeType.AutoSize));Controls.Add(table);
            var headline=new Label{Text="Оригинальная озвучка Train Studio",AutoSize=true,Font=new Font("Segoe UI Semibold",19f),ForeColor=Neutral,Margin=new Padding(0,0,0,8)};table.Controls.Add(headline,0,0);table.SetColumnSpan(headline,3);
            var desc=new Label{Text="Старые неизменённые диалоги — на русском. Новые и изменённые — на польском. Без замены скриптов.",AutoSize=true,MaximumSize=new Size(760,0),Margin=new Padding(0,0,0,20)};table.Controls.Add(desc,0,1);table.SetColumnSpan(desc,3);
            AddPath(table,2,"Архолос 2.0.4",game);AddPath(table,3,"Локальные архивы (необязательно)",source);game.Text=Hybrid.AutoGame();
            download.Text="Скачать озвучку ▾";download.AutoSize=true;download.Click+=(s,e)=>ShowSources(download);table.Controls.Add(download,1,4);table.SetColumnSpan(download,2);
            sources.Items.Add("Steam — официальный пакет 1.2.11",null,async(s,e)=>await DownloadFromSteam());
            sources.Items.Add("GitHub — готовая гибридная озвучка (без Steam)",null,async(s,e)=>await DownloadFromGitHub());
            var row=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,Margin=new Padding(0,15,0,10)};analyze.Text="Проверить";install.Text="Установить";remove.Text="Удалить озвучку";
            foreach(Button b in new[]{analyze,install,remove}){b.AutoSize=true;b.Padding=new Padding(10,4,10,4);row.Controls.Add(b);}table.Controls.Add(row,0,5);table.SetColumnSpan(row,3);
            status.AutoSize=true;status.Font=new Font("Segoe UI Semibold",11f);SetStatus("Выберите игру и нажмите «Проверить».",Neutral);table.Controls.Add(status,0,6);table.SetColumnSpan(status,3);
            log.Multiline=true;log.ReadOnly=true;log.ScrollBars=ScrollBars.Vertical;log.Dock=DockStyle.Fill;log.BackColor=Color.White;log.Font=new Font("Segoe UI",10);table.Controls.Add(log,0,7);table.SetColumnSpan(log,3);
            finish.Text="Выйти";finish.Visible=false;finish.AutoSize=true;finish.Padding=new Padding(12,5,12,5);finish.Anchor=AnchorStyles.Right;finish.Margin=new Padding(0,12,0,0);finish.Click+=(s,e)=>Close();table.Controls.Add(finish,0,8);table.SetColumnSpan(finish,3);
            game.TextChanged+=(s,e)=>ResetPlan();source.TextChanged+=(s,e)=>ResetPlan();analyze.Click+=async(s,e)=>{RevealExit();await RunCheck(false);};install.Click+=async(s,e)=>{RevealExit();if(String.IsNullOrWhiteSpace(source.Text))ShowSources(install);else await RunCheck(true);};
            remove.Click+=async(s,e)=>{RevealExit();if(MessageBox.Show("Удалить только созданные этим установщиком голосовые VDF?",Text,MessageBoxButtons.YesNo,MessageBoxIcon.Question)==DialogResult.Yes){string path=game.Text;plan=null;preparedReady=false;await Run(()=>Hybrid.Remove(path,Log),()=>SetStatus("Мод не установлен — озвучка удалена.",Red));}};
            install.Enabled=false;remove.Enabled=false;
            FormClosing+=(s,e)=>{if(busy){e.Cancel=true;MessageBox.Show("Дождитесь завершения операции.");}};Disposed+=(s,e)=>sources.Dispose();
        }
        void AddPath(TableLayoutPanel t,int r,string title,TextBox box){t.Controls.Add(new Label{Text=title,AutoSize=true,Anchor=AnchorStyles.Left,Margin=new Padding(0,8,5,8)},0,r);box.Dock=DockStyle.Fill;box.Margin=new Padding(0,5,6,5);t.Controls.Add(box,1,r);var btn=new Button{Text="Обзор...",Dock=DockStyle.Fill,Margin=new Padding(0,5,0,5)};btn.Click+=(s,e)=>{RevealExit();using(var d=new FolderBrowserDialog()){if(Directory.Exists(box.Text))d.SelectedPath=box.Text;d.Description=title;if(d.ShowDialog()==DialogResult.OK)box.Text=d.SelectedPath;}};browse.Add(btn);t.Controls.Add(btn,2,r);}
        void RevealExit(){finish.Visible=true;}
        void ShowSources(Control anchor){RevealExit();if(!busy)sources.Show(anchor,new Point(0,anchor.Height));}
        void SetStatus(string text,Color color){status.Text=text;status.ForeColor=color;}
        void ResetPlan(){plan=null;preparedReady=false;if(!busy){install.Enabled=remove.Enabled=false;SetStatus("Пути изменены. Нажмите «Проверить».",Neutral);}}
        void Log(string text){if(InvokeRequired){Invoke(new Action<string>(Log),text);return;}log.AppendText(text.Replace("\n",Environment.NewLine)+Environment.NewLine+Environment.NewLine);}
        async Task Run(Action work,Action success){RevealExit();busy=true;analyze.Enabled=install.Enabled=remove.Enabled=download.Enabled=game.Enabled=source.Enabled=finish.Enabled=false;foreach(var b in browse)b.Enabled=false;SetStatus("Выполняется...",Neutral);try{await Task.Run(work);success();}catch(Exception ex){plan=null;preparedReady=false;SetStatus("Операция остановлена",Warning);Log("ОШИБКА: "+ex.Message);MessageBox.Show(ex.Message,Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);}finally{busy=false;analyze.Enabled=download.Enabled=game.Enabled=source.Enabled=finish.Enabled=true;foreach(var b in browse)b.Enabled=true;install.Enabled=preparedReady||(plan!=null&&plan.Conflicts.Count==0);}}
        async Task RunCheck(bool doInstall){
            RevealExit();
            if(String.IsNullOrWhiteSpace(game.Text)){MessageBox.Show("Укажите папку текущей игры.");return;}
            string g=game.Text,s=source.Text;bool preparedReadyForMessage=preparedReady;Plan candidate=null;Hybrid.InstallState state=Hybrid.InstallState.NotInstalled;log.Clear();plan=null;preparedReady=false;
            bool prepared=false;bool compatible=false;
            if(doInstall&&preparedReadyForMessage&&String.IsNullOrWhiteSpace(s)&&MessageBox.Show("Установщик скачает около 4,41 ГиБ голосовых архивов с GitHub. Продолжить?",Text,MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes){
                await RunCheck(false);return;
            }
            await Run(()=>{
                state=Hybrid.Inspect(g,Log);
                if(state!=Hybrid.InstallState.NotInstalled)return;
                if(String.IsNullOrWhiteSpace(s)){
                    prepared=true;
                    checkPrepared(g,Log);compatible=true;
                    if(doInstall){Hybrid.InstallPrepared(g,Log);state=Hybrid.Inspect(g,Log);compatible=false;}
                    else Log("Мод не установлен. Нажмите «Скачать озвучку» или «Установить» и выберите Steam либо GitHub.");
                    return;
                }
                candidate=Hybrid.Analyze(g,s,Log);
                if(doInstall){Hybrid.Install(candidate,Log);state=Hybrid.Inspect(g,Log);candidate=null;}
            },()=>{
                plan=candidate;preparedReady=prepared&&compatible;remove.Enabled=state!=Hybrid.InstallState.NotInstalled;
                if(state==Hybrid.InstallState.Installed){SetStatus("Мод уже установлен.",Green);Log("Все файлы установки совпадают с журналом.");}
                else if(state==Hybrid.InstallState.Incomplete){SetStatus("Мод установлен не полностью или повреждён.",Warning);Log("Повторная установка заблокирована. Проверьте журнал или удалите мод.");}
                else if(preparedReady||(candidate!=null&&candidate.Conflicts.Count==0))SetStatus("Мод не установлен — можно установить.",Red);
                else SetStatus("Мод не установлен.",Red);
            });
        }
        async Task DownloadFromGitHub(){
            RevealExit();if(busy)return;
            // Explicit source choice; an old local path must not override it.
            if(!String.IsNullOrWhiteSpace(source.Text))source.Clear();
            await RunCheck(false);
            if(preparedReady)await RunCheck(true);
        }
        async Task DownloadFromSteam(){
            RevealExit();if(busy)return;
            if(!String.IsNullOrWhiteSpace(source.Text))source.Clear();
            await RunCheck(false);
            if(!preparedReady)return; // installed, incomplete, incompatible or missing game
            string depot=Hybrid.AutoSource();
            if(String.IsNullOrEmpty(depot)){
                using(var dialog=new Form{Text="Скачать оригинальную озвучку из Steam",ClientSize=new Size(650,270),StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false,Font=new Font("Segoe UI",10f)}){
                    var layout=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(16),ColumnCount=1,RowCount=5};dialog.Controls.Add(layout);
                    layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                    layout.Controls.Add(new Label{Text="1. Откройте консоль Steam. Вставьте команду ниже и нажмите Enter.\n2. Дождитесь сообщения Depot download complete. Игра не обновляется.\n3. Вернитесь сюда и нажмите «Пакет скачан — установить».",AutoSize=true,MaximumSize=new Size(610,0)});
                    var command=new TextBox{ReadOnly=true,Text=Hybrid.DepotCommand,Dock=DockStyle.Fill};layout.Controls.Add(command);
                    var actions=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill};layout.Controls.Add(actions);
                    var copy=new Button{Text="Скопировать команду",AutoSize=true};actions.Controls.Add(copy);copy.Click+=(s,e)=>{try{Clipboard.SetText(Hybrid.DepotCommand);}catch(Exception ex){MessageBox.Show(ex.Message,dialog.Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);}};
                    var steam=new Button{Text="Открыть Steam",AutoSize=true};actions.Controls.Add(steam);steam.Click+=(s,e)=>{try{Process.Start(new ProcessStartInfo("steam://open/console"){UseShellExecute=true});}catch(Exception){MessageBox.Show("Не удалось открыть Steam. Запустите клиент вручную или выберите GitHub.",dialog.Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);}};
                    var info=new Label{Text="Пакет загружается Steam отдельно от установленной игры. Все исходные архивы будут проверены по SHA-256 перед созданием гибридной озвучки.",AutoSize=true,MaximumSize=new Size(610,0)};layout.Controls.Add(info);
                    var buttons=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill,FlowDirection=FlowDirection.RightToLeft};layout.Controls.Add(buttons);
                    var ok=new Button{Text="Пакет скачан — установить",AutoSize=true};buttons.Controls.Add(ok);ok.Click+=(s,e)=>{depot=Hybrid.AutoSource();if(String.IsNullOrEmpty(depot)){MessageBox.Show("Полный пакет пока не найден. Дождитесь окончания загрузки в Steam либо выберите папку депо вручную в основном окне.",dialog.Text,MessageBoxButtons.OK,MessageBoxIcon.Information);return;}dialog.DialogResult=DialogResult.OK;};
                    var cancel=new Button{Text="Отмена",AutoSize=true,DialogResult=DialogResult.Cancel};buttons.Controls.Add(cancel);dialog.CancelButton=cancel;
                    if(dialog.ShowDialog(this)!=DialogResult.OK)return;
                }
            }
            source.Text=depot;
            Log("Найден официальный пакет Steam. Проверяем архивы и создаём гибридную озвучку.");
            await RunCheck(true);
        }
    }
    static class Program {
        static int StartUninstaller(){
            string root=System.IO.Path.GetDirectoryName(Application.ExecutablePath);
            if(MessageBox.Show("Удалить гибридную русскую озвучку Train Studio? Оригинальная польская озвучка и сохранения останутся на месте.","Удаление Train Studio",MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes)return 0;
            string helper=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"TrainStudioHybrid_uninstall_"+Guid.NewGuid().ToString("N")+".exe");File.Copy(Application.ExecutablePath,helper);
            Process.Start(new ProcessStartInfo(helper,"--uninstall-worker \""+root+"\" "+Process.GetCurrentProcess().Id){UseShellExecute=false});return 0;
        }
        static int UninstallWorker(string root,string pid){
            try{try{using(var p=Process.GetProcessById(Int32.Parse(pid))){if(!p.WaitForExit(20000))throw new IOException("Не удалось закрыть деинсталлятор.");}}catch(ArgumentException){}
                var log=new StringBuilder();Hybrid.Remove(root,s=>log.AppendLine(s));MessageBox.Show(log.ToString(),"Train Studio удалён",MessageBoxButtons.OK,MessageBoxIcon.Information);return 0;
            }catch(Exception e){MessageBox.Show(e.Message,"Удаление остановлено",MessageBoxButtons.OK,MessageBoxIcon.Warning);return 1;}
        }
        [STAThread] static int Main(string[] args){try{if(args.Length>0){if(args[0]=="--analyze"&&args.Length==3){var p=Hybrid.Analyze(args[1],args[2],Console.WriteLine);return p.Conflicts.Count>0?2:0;}if(args[0]=="--install"&&args.Length==3){Hybrid.Install(Hybrid.Analyze(args[1],args[2],Console.WriteLine),Console.WriteLine);return 0;}if(args[0]=="--check-online"&&args.Length==2){Hybrid.CheckPreparedTarget(args[1],Console.WriteLine);return 0;}if(args[0]=="--install-online"&&args.Length==2){Hybrid.InstallPrepared(args[1],Console.WriteLine);return 0;}if(args[0]=="--status"&&args.Length==2){var state=Hybrid.Inspect(args[1],Console.WriteLine);Console.WriteLine(state);return state==Hybrid.InstallState.Incomplete?2:0;}if(args[0]=="--remove"&&args.Length==2){Hybrid.Remove(args[1],Console.WriteLine);return 0;}if(args[0]=="--uninstall-worker"&&args.Length==3)return UninstallWorker(args[1],args[2]);Console.Error.WriteLine("Usage: --analyze GAME SOURCE | --install GAME SOURCE | --check-online GAME | --install-online GAME | --status GAME | --remove GAME");return 2;}Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);if(System.IO.Path.GetFileName(Application.ExecutablePath).Equals(Hybrid.Uninstaller,StringComparison.OrdinalIgnoreCase))return StartUninstaller();Application.Run(new InstallerForm());return 0;}catch(Exception ex){Console.Error.WriteLine(ex.Message);if(args.Length==0)MessageBox.Show(ex.Message,"Train Studio",MessageBoxButtons.OK,MessageBoxIcon.Warning);return 1;}}
    }
}
