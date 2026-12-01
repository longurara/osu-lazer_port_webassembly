using System;
using System.Runtime.InteropServices.JavaScript;
using osu.Framework.Platform;

namespace SampleGame.Web
{
    public static partial class Program
    {
        private static GameHost? host;

        public static void Main(string[] args)
        {
            int count = args.Length > 0 && int.TryParse(args[0], out int n) ? n : 1000;

            Console.WriteLine($"Starting SpikeGame with {count} boxes");

            try
            {
                host = new WebGameHost("SampleGame.Web");
                host.Run(new SpikeGame(count, args.Length > 1 ? args[1] : string.Empty, args.Length > 2 ? args[2] : "http://localhost/"));
            }
            catch (Exception e)
            {
                logException("startup", e);
                throw;
            }

            Console.WriteLine("Host started; frames are now driven by requestAnimationFrame.");
        }

        private static bool frameFailed;

        [JSExport]
        public static void Frame()
        {
            if (frameFailed)
                return;

            try
            {
                WebGameHost.RunFrame();
            }
            catch (Exception e)
            {
                // Log once and stop, rather than flooding the console every frame.
                frameFailed = true;
                logException("frame", e);
            }
        }

        private static void logException(string where, Exception e)
        {
            Exception root = e;
            while (root.InnerException != null)
                root = root.InnerException;

            string[] lines = (root.StackTrace ?? string.Empty).Split(Environment.NewLine);
            string trace = string.Join(Environment.NewLine, lines[..Math.Min(15, lines.Length)]);

            Console.Error.WriteLine($"[{where}] {root.GetType().FullName}: {root.Message}{Environment.NewLine}{trace}");
        }
    }
}
