using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace SteamDrmCheck.Gui;

/// <summary>
/// Minimal libmpv binding (the same player TrailerSaver uses), software-rendered into
/// a memory buffer: no GPU context needed. On Windows the DLL ships inside the exe
/// (resource libmpv-2.dll.gz, added by CI) and is unpacked once to %LOCALAPPDATA%.
/// </summary>
internal static unsafe class Mpv
{
    static bool _tried;
    static string? _error;

    public static delegate* unmanaged[Cdecl]<IntPtr> Create;
    public static delegate* unmanaged[Cdecl]<IntPtr, int> Initialize;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte*, byte*, int> SetOptionString;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte**, int> Command;
    public static delegate* unmanaged[Cdecl]<IntPtr, double, Event*> WaitEvent;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> TerminateDestroy;
    public static delegate* unmanaged[Cdecl]<IntPtr*, IntPtr, RenderParam*, int> RenderCreate;
    public static delegate* unmanaged[Cdecl]<IntPtr, delegate* unmanaged[Cdecl]<IntPtr, void>, IntPtr, void> RenderSetUpdateCallback;
    public static delegate* unmanaged[Cdecl]<IntPtr, ulong> RenderUpdate;
    public static delegate* unmanaged[Cdecl]<IntPtr, RenderParam*, int> Render;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> RenderFree;

    [StructLayout(LayoutKind.Sequential)]
    public struct RenderParam
    {
        public int Type;
        public IntPtr Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Event
    {
        public int Id;
        public int Error;
        public ulong ReplyUserdata;
        public IntPtr Data;
    }

    public const int EventNone = 0, EventEndFile = 7;
    public const int EndEof = 0, EndError = 4;
    public const int ParamInvalid = 0, ParamApiType = 1, ParamSwSize = 17, ParamSwFormat = 18, ParamSwStride = 19, ParamSwPointer = 20;
    public const ulong UpdateFrame = 1;

    /// <summary>Why the player isn't available (for the log/settings), or null.</summary>
    public static string? Error => _error;

    public static bool Available
    {
        get
        {
            if (!_tried)
            {
                _tried = true;
                try { _error = Load(); }
                catch (Exception e) { _error = e.Message; }
            }
            return _error == null;
        }
    }

    static string? Load()
    {
        var path = Environment.GetEnvironmentVariable("DRMCHECK_LIBMPV");
        if (path == null)
        {
            if (OperatingSystem.IsWindows()) path = Unpack();
            else if (OperatingSystem.IsLinux()) path = "libmpv.so.2";
        }
        if (path == null) return "the video player isn't included in this build";
        if (!NativeLibrary.TryLoad(path, out var lib)) return "couldn't load " + Path.GetFileName(path);

        IntPtr F(string name) => NativeLibrary.GetExport(lib, name);
        Create = (delegate* unmanaged[Cdecl]<IntPtr>)F("mpv_create");
        Initialize = (delegate* unmanaged[Cdecl]<IntPtr, int>)F("mpv_initialize");
        SetOptionString = (delegate* unmanaged[Cdecl]<IntPtr, byte*, byte*, int>)F("mpv_set_option_string");
        Command = (delegate* unmanaged[Cdecl]<IntPtr, byte**, int>)F("mpv_command");
        WaitEvent = (delegate* unmanaged[Cdecl]<IntPtr, double, Event*>)F("mpv_wait_event");
        TerminateDestroy = (delegate* unmanaged[Cdecl]<IntPtr, void>)F("mpv_terminate_destroy");
        RenderCreate = (delegate* unmanaged[Cdecl]<IntPtr*, IntPtr, RenderParam*, int>)F("mpv_render_context_create");
        RenderSetUpdateCallback = (delegate* unmanaged[Cdecl]<IntPtr, delegate* unmanaged[Cdecl]<IntPtr, void>, IntPtr, void>)F("mpv_render_context_set_update_callback");
        RenderUpdate = (delegate* unmanaged[Cdecl]<IntPtr, ulong>)F("mpv_render_context_update");
        Render = (delegate* unmanaged[Cdecl]<IntPtr, RenderParam*, int>)F("mpv_render_context_render");
        RenderFree = (delegate* unmanaged[Cdecl]<IntPtr, void>)F("mpv_render_context_free");
        return null;
    }

    /// <summary>Unpacks the bundled libmpv to %LOCALAPPDATA%\SteamDrmCheck\libmpv (once per version).</summary>
    static string? Unpack()
    {
        using var res = Assembly.GetExecutingAssembly().GetManifestResourceStream("libmpv-2.dll.gz");
        if (res == null) return null;
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SteamDrmCheck", "libmpv", res.Length.ToString());
        var dll = Path.Combine(dir, "libmpv-2.dll");
        if (File.Exists(dll)) return dll;
        Directory.CreateDirectory(dir);
        var tmp = dll + ".part";
        using (var gz = new GZipStream(res, CompressionMode.Decompress))
        using (var f = File.Create(tmp))
            gz.CopyTo(f);
        File.Move(tmp, dll, true);
        return dll;
    }

    public static byte* Utf8(string s)
    {
        var bytes = Encoding.UTF8.GetBytes(s + "\0");
        var p = (byte*)NativeMemory.Alloc((nuint)bytes.Length);
        bytes.CopyTo(new Span<byte>(p, bytes.Length));
        return p;
    }
}

/// <summary>
/// Plays one video at a time, muted, rendered on a background thread into a
/// <see cref="Width"/>×<see cref="Height"/> BGRX buffer. <see cref="FrameReady"/> and
/// <see cref="Ended"/> are raised on that thread.
/// </summary>
internal sealed unsafe class MpvPlayer : IDisposable
{
    public int Width { get; }
    public int Height { get; }
    public int Stride => Width * 4;

    /// <summary>A new picture is in the buffer.</summary>
    public event Action? FrameReady;

    /// <summary>The video finished (true) or couldn't be played (false).</summary>
    public event Action<bool>? Ended;

    readonly IntPtr _mpv;
    readonly IntPtr _render;
    readonly byte* _buffer;
    readonly object _lock = new();
    readonly AutoResetEvent _wake = new(false);
    readonly Thread _thread;
    readonly GCHandle _self;
    volatile bool _stop;
    bool _disposed;

    public bool HasFrame { get; private set; }

    public static MpvPlayer? TryCreate(int width = 960, int height = 540)
    {
        if (!Mpv.Available) return null;
        try { return new MpvPlayer(width, height); }
        catch (Exception) { return null; }
    }

    MpvPlayer(int width, int height)
    {
        Width = width;
        Height = height;
        _mpv = Mpv.Create();
        if (_mpv == IntPtr.Zero) throw new InvalidOperationException("mpv_create failed");
        foreach (var (k, v) in new[]
        {
            ("vo", "libmpv"), ("hwdec", "auto-copy"), ("aid", "no"), ("mute", "yes"), ("sid", "no"),
            ("idle", "yes"), ("keep-open", "no"), ("terminal", "no"), ("input-default-bindings", "no"),
            ("osc", "no"), ("ytdl", "no"), ("load-scripts", "no"), ("config", "no"),
        })
            SetOption(k, v);
        if (Mpv.Initialize(_mpv) < 0)
        {
            Mpv.TerminateDestroy(_mpv);
            throw new InvalidOperationException("mpv_initialize failed");
        }

        var sw = Mpv.Utf8("sw");
        try
        {
            var p = stackalloc Mpv.RenderParam[2];
            p[0] = new Mpv.RenderParam { Type = Mpv.ParamApiType, Data = (IntPtr)sw };
            p[1] = new Mpv.RenderParam { Type = Mpv.ParamInvalid };
            IntPtr ctx;
            if (Mpv.RenderCreate(&ctx, _mpv, p) < 0)
            {
                Mpv.TerminateDestroy(_mpv);
                throw new InvalidOperationException("mpv_render_context_create failed");
            }
            _render = ctx;
        }
        finally { NativeMemory.Free(sw); }

        _buffer = (byte*)NativeMemory.AlignedAlloc((nuint)(Stride * Height), 64);
        new Span<byte>(_buffer, Stride * Height).Clear();
        _self = GCHandle.Alloc(this);
        Mpv.RenderSetUpdateCallback(_render, &OnUpdate, GCHandle.ToIntPtr(_self));
        _thread = new Thread(Loop) { IsBackground = true, Name = "mpv render" };
        _thread.Start();
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    static void OnUpdate(IntPtr ctx)
    {
        if (GCHandle.FromIntPtr(ctx).Target is MpvPlayer p) p._wake.Set();
    }

    void SetOption(string k, string v)
    {
        var a = Mpv.Utf8(k);
        var b = Mpv.Utf8(v);
        Mpv.SetOptionString(_mpv, a, b);
        NativeMemory.Free(a);
        NativeMemory.Free(b);
    }

    void Cmd(params string[] args)
    {
        if (_disposed) return;
        var ptrs = stackalloc byte*[args.Length + 1];
        for (int i = 0; i < args.Length; i++) ptrs[i] = Mpv.Utf8(args[i]);
        ptrs[args.Length] = null;
        Mpv.Command(_mpv, ptrs);
        for (int i = 0; i < args.Length; i++) NativeMemory.Free(ptrs[i]);
    }

    public void Play(string path) => Cmd("loadfile", path, "replace");

    public void SetPaused(bool paused) => Cmd("set", "pause", paused ? "yes" : "no");

    public void Stop()
    {
        Cmd("stop");
        HasFrame = false;
    }

    /// <summary>Copies the latest picture into <paramref name="dest"/> (BGRX rows of <paramref name="destStride"/> bytes).</summary>
    public void CopyFrame(IntPtr dest, int destStride)
    {
        lock (_lock)
        {
            for (int y = 0; y < Height; y++)
                Buffer.MemoryCopy(_buffer + y * Stride, (byte*)dest + y * destStride, destStride, Stride);
        }
    }

    void Loop()
    {
        var size = stackalloc int[2] { Width, Height };
        nuint stride = (nuint)Stride;
        var format = Mpv.Utf8("bgr0");
        var p = stackalloc Mpv.RenderParam[5];
        try
        {
            while (!_stop)
            {
                _wake.WaitOne(50);
                if (_stop) break;
                Events();
                if ((Mpv.RenderUpdate(_render) & Mpv.UpdateFrame) == 0) continue;
                p[0] = new Mpv.RenderParam { Type = Mpv.ParamSwSize, Data = (IntPtr)size };
                p[1] = new Mpv.RenderParam { Type = Mpv.ParamSwFormat, Data = (IntPtr)format };
                p[2] = new Mpv.RenderParam { Type = Mpv.ParamSwStride, Data = (IntPtr)(&stride) };
                p[3] = new Mpv.RenderParam { Type = Mpv.ParamSwPointer, Data = (IntPtr)_buffer };
                p[4] = new Mpv.RenderParam { Type = Mpv.ParamInvalid };
                int r;
                lock (_lock) r = Mpv.Render(_render, p);
                if (r >= 0)
                {
                    HasFrame = true;
                    FrameReady?.Invoke();
                }
            }
        }
        finally { NativeMemory.Free(format); }
    }

    void Events()
    {
        while (true)
        {
            var e = Mpv.WaitEvent(_mpv, 0);
            if (e == null || e->Id == Mpv.EventNone) return;
            if (e->Id == Mpv.EventEndFile && e->Data != IntPtr.Zero)
            {
                var reason = *(int*)e->Data;
                if (reason == Mpv.EndEof) Ended?.Invoke(true);
                else if (reason == Mpv.EndError) Ended?.Invoke(false);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stop = true;
        _wake.Set();
        _thread.Join(2000);
        Mpv.RenderFree(_render);
        Mpv.TerminateDestroy(_mpv);
        _self.Free();
        NativeMemory.AlignedFree(_buffer);
    }
}
