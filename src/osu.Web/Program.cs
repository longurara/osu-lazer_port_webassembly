using System;
using System.IO;
using osu.Game.Database;
using System.Runtime.InteropServices.JavaScript;
using osu.Framework.Platform;
using osu.Game;
using osu.Game.Rulesets.Catch;
using osu.Game.Rulesets.Mania;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Taiko;

namespace osu.Web
{
    public static partial class Program
    {
        private static GameHost? host;
        private static OsuGame? game;

        public static void Main(string[] args)
        {
            // Rulesets are discovered from loaded assemblies (there is no disk to scan in the browser), so load them up front.
            _ = typeof(OsuRuleset).Assembly;
            _ = typeof(TaikoRuleset).Assembly;
            _ = typeof(CatchRuleset).Assembly;
            _ = typeof(ManiaRuleset).Assembly;

            try
            {
                host = new WebGameHost(@"osu");
                host.Run(game = new OsuGame(args));
            }
            catch (Exception e)
            {
                logException("startup", e);
                throw;
            }

            Console.WriteLine("osu! host started; frames are now driven by requestAnimationFrame.");
        }

        /// <summary>
        /// Imports a file handed over by the page (drag &amp; drop, file picker, or ?import=).
        /// </summary>
        [JSExport]
        public static void ImportFile(string filename, byte[] data)
        {
            if (game == null)
                return;

            Console.WriteLine($"Importing {filename} ({data.Length / 1024} KiB)");

            game.Import(new[] { new ImportTask(new MemoryStream(data), filename) }).ContinueWith(t =>
            {
                if (t.Exception != null)
                    logException("import", t.Exception);
                else
                    Console.WriteLine($"Imported {filename}");
            });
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
            string trace = string.Join(Environment.NewLine, lines[..Math.Min(20, lines.Length)]);

            Console.Error.WriteLine($"[{where}] {root.GetType().FullName}: {root.Message}{Environment.NewLine}{trace}");
        }
    }
}
