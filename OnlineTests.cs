using System;
using System.IO;
using TrainStudioHybrid;

internal static class OnlineTests {
    public static int Main(string[] args){
        try{
            string game=args[0], data=Hybrid.Data(game);
            Hybrid.CheckPreparedTarget(game,Console.WriteLine);
            Console.WriteLine("PASS: verified target scripts, Polish catalog and conflict check");
            for(int i=0;i<4;i++){
                string name=Hybrid.Prefix+(i+1).ToString("00")+".vdf";
                if(!Hybrid.VerifyPreparedFile(Path.Combine(data,name),i))throw new IOException("Wrong prepared archive: "+name);
                Console.WriteLine("PASS: exact prepared archive "+name);
            }
            Console.WriteLine("PASS: total prepared payload "+Hybrid.PreparedBytes+" bytes");
            return 0;
        }catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
}
