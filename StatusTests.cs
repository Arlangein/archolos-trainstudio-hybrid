using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using TrainStudioHybrid;

internal static class StatusTests {
    static void Check(bool success,string label){if(!success)throw new Exception("FAIL: "+label);Console.WriteLine("PASS: "+label);}
    static T Field<T>(InstallerForm f,string name){return (T)typeof(InstallerForm).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic).GetValue(f);}
    static void CheckForm(InstallerForm f,Color expected,string label){
        var task=(Task)typeof(InstallerForm).GetMethod("RunCheck",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(f,new object[]{false});
        var timeout=DateTime.UtcNow.AddSeconds(15);
        while(!task.IsCompleted&&DateTime.UtcNow<timeout){Application.DoEvents();Thread.Sleep(10);}
        if(!task.IsCompleted)throw new Exception("GUI check timed out");
        task.GetAwaiter().GetResult();
        var status=Field<Label>(f,"status");Check(status.ForeColor==expected&&status.Text==label,"GUI status: "+label);
    }
    [STAThread] static int Main(){
        string root=Path.Combine(Path.GetTempPath(),"TrainStudioHybrid_status_"+Guid.NewGuid().ToString("N"));
        try{
            string data=Path.Combine(root,"Data"),system=Path.Combine(root,"System"),backup=Path.Combine(root,Hybrid.RestoreFolder);
            Directory.CreateDirectory(data);Directory.CreateDirectory(system);
            File.WriteAllText(Path.Combine(system,"Gothic2.exe"),"synthetic");
            File.WriteAllText(Path.Combine(data,"KM_ScriptsRU.mod"),"synthetic");
            Action<string> log=s=>{};
            Check(Hybrid.Inspect(root,log)==Hybrid.InstallState.NotInstalled,"clean game: not installed");
            Application.EnableVisualStyles();
            using(var form=new InstallerForm((g,l)=>{})){
                Field<TextBox>(form,"game").Text=root;Field<TextBox>(form,"source").Text="";
                CheckForm(form,Color.DarkRed,"Мод не установлен — можно установить.");
                Check(Field<Button>(form,"install").Enabled,"GUI install enabled with automatic source");
                var finish=Field<Button>(form,"finish");Check(finish.Text=="Завершить"&&finish.Anchor==AnchorStyles.Right&&finish.Enabled,"GUI finish button");
            }
            string voice=Path.Combine(data,Hybrid.Prefix+"01.vdf"),uninstall=Path.Combine(root,Hybrid.Uninstaller);
            File.WriteAllText(voice,"synthetic");
            Check(Hybrid.Inspect(root,log)==Hybrid.InstallState.Incomplete,"orphan voice archive: incomplete");
            Directory.CreateDirectory(backup);File.WriteAllText(uninstall,"synthetic");File.WriteAllText(Path.Combine(backup,"originals.tsv"),"synthetic");
            string manifest=Path.Combine(backup,"manifest.tsv");
            File.WriteAllLines(manifest,new[]{Hybrid.Sha(voice)+"\t"+Path.GetFileName(voice),Hybrid.Sha(uninstall)+"\t"+Path.GetFileName(uninstall)});
            Check(Hybrid.Inspect(root,log)==Hybrid.InstallState.Installed,"valid manifest and exact hashes: installed");
            using(var form=new InstallerForm((g,l)=>{throw new Exception("Already-installed check must not request source or online validation");})){
                Field<TextBox>(form,"game").Text=root;Field<TextBox>(form,"source").Text="";
                CheckForm(form,Color.DarkGreen,"Мод уже установлен.");
                Check(!Field<Button>(form,"install").Enabled,"GUI install disabled when already installed");
            }
            File.AppendAllText(voice,"changed");
            Check(Hybrid.Inspect(root,log)==Hybrid.InstallState.Incomplete,"corrupted voice: incomplete");
            File.WriteAllText(voice,"synthetic");File.Delete(uninstall);
            Check(Hybrid.Inspect(root,log)==Hybrid.InstallState.Incomplete,"missing uninstaller: incomplete");
            Check(Hybrid.GitHubAssetBase("https://github.com/owner/repo/releases/tag/v1.0.0")=="https://github.com/owner/repo/releases/download/v1.0.0/","GitHub release URL");
            foreach(string url in new[]{"https://example.com/owner/repo/releases/tag/v1","http://github.com/owner/repo/releases/tag/v1","https://github.com/owner/repo/releases/tag/../","https://github.com/owner/repo/releases/tag/v1?x=y"}){
                try{Hybrid.GitHubAssetBase(url);throw new Exception("Accepted untrusted URL: "+url);}catch(ArgumentException){}
            }
            Check(true,"reject invalid and untrusted release URLs");
            return 0;
        }catch(Exception e){Console.Error.WriteLine(e);return 1;}finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }
}
