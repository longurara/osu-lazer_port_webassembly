#include <emscripten/html5.h>
#include <emscripten/html5_webgl.h>

static EMSCRIPTEN_WEBGL_CONTEXT_HANDLE ctx;

int web_gl_create(const char *selector)
{
    EmscriptenWebGLContextAttributes a;
    emscripten_webgl_init_context_attributes(&a);
    a.majorVersion = 2;
    a.minorVersion = 0;
    a.alpha = 0;
    a.depth = 1;
    a.stencil = 1;
    a.antialias = 0;
    a.powerPreference = EM_WEBGL_POWER_PREFERENCE_HIGH_PERFORMANCE;

    ctx = emscripten_webgl_create_context(selector, &a);
    if (ctx <= 0)
        return (int)ctx;

    return emscripten_webgl_make_context_current(ctx);
}

void *web_gl_get_proc_address(const char *name)
{
    void *p = emscripten_webgl2_get_proc_address(name);
    if (!p)
        p = emscripten_webgl_get_proc_address(name);
    return p;
}

#include <emscripten.h>

// Uploads the current frame of a page-side <video> (osuWeb.video, see osu-web.js) into an existing GL texture
// (by GL name, as used by osu.Framework's GLTexture). Runs inside the emscripten module so it can resolve GL names.
// GL state touched here (texture binding, unpack parameters) is restored so the renderer's state cache stays valid.
// Returns 1 if a frame was uploaded.
EM_JS(int, web_gl_upload_video, (int textureId, int videoId), {
    var tex = GL.textures[textureId];
    // An HTMLVideoElement or a WebCodecs VideoFrame, or null when no frame is ready yet.
    var video = globalThis.osuWeb && globalThis.osuWeb.video && globalThis.osuWeb.video.source(videoId);
    if (!tex || !video)
        return 0;

    // Unpack parameters are left at their defaults by the renderer on the web (only the desktop FFmpeg path changes
    // UNPACK_ROW_LENGTH), so only the texture binding needs saving. getParameter is a synchronous query; keep it to one.
    var gl = GLctx;
    var previous = gl.getParameter(gl.TEXTURE_BINDING_2D);

    gl.bindTexture(gl.TEXTURE_2D, tex);
    gl.texSubImage2D(gl.TEXTURE_2D, 0, 0, 0, gl.RGBA, gl.UNSIGNED_BYTE, video);
    gl.bindTexture(gl.TEXTURE_2D, previous);
    return 1;
});
