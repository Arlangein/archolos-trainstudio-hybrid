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
    static void Await(Task task){
        var timeout=DateTime.UtcNow.AddSeconds(15);
        while(!task.IsCompleted&&DateTime.UtcNow<timeout){Application.DoEvents();Thread.Sleep(10);}
        if(!task.IsCompleted)throw new Exception("GUI check timed out");
        task.GetAwaiter().GetResult();
    }
    static void CheckForm(InstallerForm f,Color expected,string label){
        Await((Task)typeof(InstallerForm).GetMethod("RunCheck",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(f,new object[]{false}));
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
                form.Show();Application.DoEvents();
                var finish=Field<Button>(form,"finish");Check(!finish.Visible&&finish.Text=="Выйти","Exit hidden at start and renamed");
                Field<Button>(form,"download").PerformClick();Application.DoEvents();
                var menu=Field<ContextMenuStrip>(form,"sources");
                Check(menu.Visible&&menu.Items.Count==2&&menu.Items[0].Text.StartsWith("Steam")&&menu.Items[1].Text.StartsWith("GitHub"),"Download opens exact two source choices");
                Check(finish.Visible&&finish.Enabled,"Exit appears immediately after clicking Download");menu.Close();
                CheckForm(form,Color.DarkRed,"Мод не установлен — можно установить.");
                Check(Field<Button>(form,"install").Enabled,"GUI install enabled with automatic source");
                Check(finish.Text=="Выйти"&&finish.Anchor==AnchorStyles.Right&&finish.Enabled&&finish.Visible,"Exit button after check");
                Field<Button>(form,"install").PerformClick();Application.DoEvents();Check(menu.Visible,"Install also opens source menu when no local source");menu.Close();
                form.Close();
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
                foreach(string method in new[]{"DownloadFromSteam","DownloadFromGitHub"}){
                    Await((Task)typeof(InstallerForm).GetMethod(method,BindingFlags.Instance|BindingFlags.NonPublic).Invoke(form,null));
                    Check(Field<Label>(form,"status").ForeColor==Color.DarkGreen&&!Field<Button>(form,"install").Enabled,"Installed mod skips source route: "+method);
                }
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
            string depot=Path.Combine(root,"test_depot");Directory.CreateDirectory(depot);File.WriteAllText(Path.Combine(depot,"KM_ScriptsRU.mod"),"synthetic");for(int i=1;i<=5;i++)File.WriteAllText(Path.Combine(depot,"KM_Speech"+i+"RU.mod"),"synthetic");
            Check(!Hybrid.HasSourceFiles(depot),"partial Steam depot not accepted");File.WriteAllText(Path.Combine(depot,"KM_Speech6RU.mod"),"synthetic");Check(Hybrid.HasSourceFiles(depot),"complete Steam depot discovered (hash checks occur before use)");
            Check(Hybrid.VoiceMirror.EndsWith("/1.0.2/"),"GitHub route keeps existing pinned voice assets");
            return 0;
        }catch(Exception e){Console.Error.WriteLine(e);return 1;}finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }
}
