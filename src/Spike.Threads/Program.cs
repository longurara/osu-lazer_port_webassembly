using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using System.Threading;
using System.Threading.Tasks;

// Experiment: what works where with WasmEnableThreads (Main thread, JSImport/JSExport, WebGL P/Invokes, blocking).
public static partial class Program
{
    [DllImport("webgl_shim")] private static extern unsafe int web_gl_create(byte* selector);
    [DllImport("webgl_shim", EntryPoint = "glClearColor")] private static extern void glClearColor(float r, float g, float b, float a);
    [DllImport("webgl_shim", EntryPoint = "glClear")] private static extern void glClear(int mask);

    [JSImport("globalThis.spike.log")] private static partial void JsLog(string message);
    [JSImport("globalThis.spike.isWindow")] private static partial bool IsWindow();

    private static string where() => $"thread {Environment.CurrentManagedThreadId} (pool={Thread.CurrentThread.IsThreadPoolThread}, bg={Thread.CurrentThread.IsBackground})";

    private static void log(string s) => Console.WriteLine($"[spike] {s}");

    public static async Task Main()
    {
        log($"Main on {where()}, ProcessorCount={Environment.ProcessorCount}");
        try { log($"JSImport from Main: isWindow={IsWindow()}"); } catch (Exception e) { log($"JSImport from Main failed: {e.GetType().Name}: {e.Message}"); }

        createGl();

        await Task.Run(() =>
        {
            log($"Task.Run on {where()}");
            try { log($"JSImport from pool: isWindow={IsWindow()}"); } catch (Exception e) { log($"JSImport from pool failed: {e.GetType().Name}: {e.Message}"); }
        });

        var t = new Thread(() =>
        {
            log($"new Thread on {where()}");
            Thread.Sleep(50);
            log("Thread.Sleep on worker ok");
        });
        t.Start();

        try
        {
            var task = Task.Run(() => { Thread.Sleep(100); return 42; });
            log($"Blocking .Result on Main => {task.Result}");
        }
        catch (Exception e) { log($"Blocking on Main failed: {e.GetType().Name}: {e.Message}"); }

        log("Main done");
    }

    private static unsafe void createGl()
    {
        byte[] selector = "#canvas\0"u8.ToArray();

        fixed (byte* sel = selector)
        {
            try { log($"web_gl_create on {where()} => {web_gl_create(sel)}"); }
            catch (Exception e) { log($"GL create failed: {e.Message}"); }
        }
    }

    private static int frames;

    [JSExport]
    public static void Frame(double time)
    {
        if (frames++ == 0)
        {
            log($"JSExport Frame on {where()}");
            try { log($"JSImport inside Frame: isWindow={IsWindow()}"); } catch (Exception e) { log($"JSImport in Frame failed: {e.Message}"); }
        }

        try
        {
            glClearColor((float)(0.5 + 0.5 * Math.Sin(time / 500)), 0.3f, 0.6f, 1);
            glClear(0x4000);
            if (frames == 1) log("GL clear inside Frame ok");
        }
        catch (Exception e)
        {
            if (frames < 3) log($"GL in Frame failed: {e.Message}");
        }
    }
}
