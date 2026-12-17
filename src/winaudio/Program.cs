// omh-winaudio.exe: the entry point that omh-winaudio.ps1 used to be, compiled ahead of time
// (build.cmd), so nothing compiles through PowerShell at startup.
// usage: omh-winaudio.exe [--port N] [--read-once]
using System;
using System.IO;

namespace OmhWinAudio
{
    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            int port = 47811;
            bool once = false;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--read-once") once = true;
                else if (args[i] == "--port" && i + 1 < args.Length) port = int.Parse(args[++i]);
            }
            if (once)
            {
                string json = Audio.Read().ToJson();
                File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "read-once.json"), json);
                Console.WriteLine(json);
                return 0;
            }
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            Server.Run(port, 200, Path.Combine(dir, "omh-winaudio.log"));
            return 0;
        }
    }
}
