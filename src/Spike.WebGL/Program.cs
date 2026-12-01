using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using System.Text;
using osuTK.Graphics;
using osuTK.Graphics.ES30;

public static unsafe partial class Program
{
    [DllImport("webgl_shim")]
    private static extern int web_gl_create(byte* selector);

    [DllImport("webgl_shim")]
    private static extern IntPtr web_gl_get_proc_address(byte* name);

    private static int frame;

    public static void Main()
    {
        fixed (byte* sel = "#canvas\0"u8)
        {
            int r = web_gl_create(sel);
            Console.WriteLine($"web_gl_create => {r}");
            if (r != 0) return;
        }

        int loaded = loadEntryPoints(new GL());
        Console.WriteLine($"osuTK ES30 entry points loaded: {loaded}");
        Console.WriteLine($"GL_VERSION  = {GL.GetString(StringName.Version)}");
        Console.WriteLine($"GL_RENDERER = {GL.GetString(StringName.Renderer)}");
        Console.WriteLine($"GLSL        = {GL.GetString(StringName.ShadingLanguageVersion)}");
        Console.WriteLine($"MaxTexSize  = {GL.GetInteger(GetPName.MaxTextureSize)}");
    }

    // Same approach as SDL3GraphicsSurface.loadEntryPoints in osu-framework.
    private static int loadEntryPoints(GraphicsBindingsBase bindings)
    {
        var type = bindings.GetType();
        var pointsInfo = type.GetRuntimeFields().First(x => x.Name == "_EntryPointsInstance");
        var namesInfo = type.GetRuntimeFields().First(x => x.Name == "_EntryPointNamesInstance");
        var offsetsInfo = type.GetRuntimeFields().First(x => x.Name == "_EntryPointNameOffsetsInstance");

        var points = (IntPtr[])pointsInfo.GetValue(bindings)!;
        var names = (byte[])namesInfo.GetValue(bindings)!;
        var offsets = (int[])offsetsInfo.GetValue(bindings)!;

        int found = 0;
        fixed (byte* n = names)
        {
            for (int i = 0; i < points.Length; i++)
            {
                points[i] = web_gl_get_proc_address(n + offsets[i]);
                if (points[i] != IntPtr.Zero) found++;
            }
        }

        pointsInfo.SetValue(bindings, points);
        return found;
    }

    [JSExport]
    public static void Frame(double time)
    {
        float t = (float)(time / 1000.0);
        GL.ClearColor(0.5f + 0.5f * MathF.Sin(t), 0.2f, 0.5f + 0.5f * MathF.Cos(t), 1f);
        GL.Clear(ClearBufferMask.ColorBufferBit);

        if (++frame % 120 == 0)
            Console.WriteLine($"frame {frame}");
    }
}
