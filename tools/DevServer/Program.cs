// Development server for the WebAssembly build.
//
//  - Serves static files from one or more roots (first match wins).
//  - Serves precompiled shaders from --shader-cache under /shader-cache/{filename} (base64 text).
//  - POST /__shader compiles a shader the page does not have yet, using osu.Framework's own ShaderCompilationStore
//    (so the cache format and file name match exactly), and saves it into --shader-cache for shipping.
//
// Usage: DevServer --port 5180 --shader-cache <dir> --root <dir> [--root <dir> ...] [--coi]
//   --coi  send COOP/COEP headers (cross-origin isolation, needed for multithreaded builds)

using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders;
using osu.Framework.Graphics.Shaders;
using osu.Framework.Platform;
using Veldrid.SPIRV;

int port = 5180;
bool crossOriginIsolated = args.Contains("--coi");
string shaderCacheDir = Path.GetFullPath("shader-cache");
var roots = new List<string>();

for (int i = 0; i < args.Length - 1; i++)
{
    switch (args[i])
    {
        case "--port": port = int.Parse(args[++i]); break;
        case "--shader-cache": shaderCacheDir = Path.GetFullPath(args[++i]); break;
        case "--root": roots.Add(Path.GetFullPath(args[++i])); break;
    }
}

Directory.CreateDirectory(shaderCacheDir);
string compileScratch = Path.Combine(Path.GetTempPath(), "osu-web-shader-compile");
Directory.CreateDirectory(compileScratch);

var builder = WebApplication.CreateBuilder();
builder.WebHost.UseUrls($"http://localhost:{port}");
builder.Logging.SetMinimumLevel(LogLevel.Warning);
var app = builder.Build();

app.Use(async (ctx, next) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    // Enables the JS Self-Profiling API (new Profiler(...)) for in-page profiling.
    ctx.Response.Headers["Document-Policy"] = "js-profiling";

    // Cross-origin isolation (SharedArrayBuffer), required by multithreaded WebAssembly builds.
    if (crossOriginIsolated)
    {
        ctx.Response.Headers["Cross-Origin-Opener-Policy"] = "same-origin";
        ctx.Response.Headers["Cross-Origin-Embedder-Policy"] = "require-corp";
    }
    await next();
});

var contentTypes = new FileExtensionContentTypeProvider();
contentTypes.Mappings[".wasm"] = "application/wasm";
contentTypes.Mappings[".dll"] = "application/octet-stream";
contentTypes.Mappings[".pdb"] = "application/octet-stream";
contentTypes.Mappings[".dat"] = "application/octet-stream";
contentTypes.Mappings[".blat"] = "application/octet-stream";

var provider = new CompositeFileProvider(roots.Where(Directory.Exists).Select(r => (IFileProvider)new PhysicalFileProvider(r)));
app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = provider });
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = provider,
    ContentTypeProvider = contentTypes,
    ServeUnknownFileTypes = true,
});

// Cache files are named "<filename with '#' -> '_'>.b64" so any static host can serve them (osu-web.js builds the same name).
static string cacheFileName(string filename) => filename.Replace('#', '_') + ".b64";

app.MapGet("/shader-cache/{name}", (string name) =>
{
    string path = Path.Combine(shaderCacheDir, Path.GetFileName(name));
    return File.Exists(path) ? Results.Text(File.ReadAllText(path), "text/plain") : Results.NotFound();
});

var compileLock = new object();

app.MapPost("/__shader", (ShaderRequest req) =>
{
    lock (compileLock)
    {
        var store = new ShaderCompilationStore { CacheStorage = new NativeStorage(compileScratch) };

        try
        {
            store.CompileVertexFragment(req.Vertex, req.Fragment, (CrossCompileTarget)req.Target);
        }
        catch (Exception e)
        {
            Console.WriteLine($"[shader] FAILED {req.Filename}: {e.Message}");
            return Results.Problem(e.Message);
        }

        string compiled = Path.Combine(compileScratch, req.Filename);

        if (!File.Exists(compiled))
        {
            Console.WriteLine($"[shader] cache key mismatch for {req.Filename}");
            return Results.Problem("cache key mismatch");
        }

        string base64 = Convert.ToBase64String(File.ReadAllBytes(compiled));
        File.WriteAllText(Path.Combine(shaderCacheDir, cacheFileName(req.Filename)), base64);
        Console.WriteLine($"[shader] compiled {req.Filename}");
        return Results.Text(base64, "text/plain");
    }
});

Console.WriteLine($"Serving {string.Join(", ", roots)} on http://localhost:{port} (shader cache: {shaderCacheDir})");
app.Run();

internal record ShaderRequest(string Filename, string Vertex, string Fragment, int Target);
