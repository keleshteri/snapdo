using System.Reflection;
using System.Runtime.InteropServices;

namespace SnapDo.Core.Voice;

/// <summary>
/// The C API of tinyasr.dll (include/tinyasr.h and include/tinylid.h of https://github.com/dkaraush/tinyasr, library
/// version 10). Objects aren't thread-safe: one caller at a time per object. Returned strings are UTF-8 JSON owned
/// by the object, valid until its next call.
/// </summary>
internal static unsafe partial class TinyAsrNative
{
    private const string Dll = "tinyasr";
    public const uint ExpectedVersion = 10;

    [LibraryImport(Dll)] public static partial uint tinyasr_version();

    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint tinyasr_load_file(string asrPath, string vadPath, byte* err, nuint errLen);

    [LibraryImport(Dll)] public static partial void tinyasr_free(nint models);
    [LibraryImport(Dll)] public static partial void tinyasr_set_threads(nint models, uint threads);

    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint tinyasr_session_new(nint models, string lang, nint clock, uint beam, int lowCpu, byte* err, nuint errLen);

    [LibraryImport(Dll)] public static partial nint tinyasr_session_push(nint session, float* pcm, nuint n);
    [LibraryImport(Dll)] public static partial nint tinyasr_session_finish(nint session);
    [LibraryImport(Dll)] public static partial void tinyasr_session_free(nint session);

    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint tinyasr_file_new(nint models, string lang, uint beam, byte* err, nuint errLen);

    [LibraryImport(Dll)] public static partial void tinyasr_file_push(nint file, float* pcm, nuint n);
    [LibraryImport(Dll)] public static partial void tinyasr_file_finish(nint file);
    [LibraryImport(Dll)] public static partial nint tinyasr_file_next(nint file);
    [LibraryImport(Dll)] public static partial void tinyasr_file_free(nint file);

    [LibraryImport(Dll)] public static partial nint tinylid_load(byte* model, nuint len);
    [LibraryImport(Dll)] public static partial void tinylid_free(nint model);
    [LibraryImport(Dll)] public static partial int tinylid_set_vad(nint model, byte* vad, nuint len);

    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int tinylid_detect(nint model, float* audio, nuint n, string candidates, byte* langOut, nuint langLen, float* p);

    public static string? Utf8(nint p) => p == 0 ? null : Marshal.PtrToStringUTF8(p);

    public static string Utf8(byte* p) => Marshal.PtrToStringUTF8((nint)p) ?? string.Empty;
}

/// <summary>Where tinyasr.dll is loaded from. Set it once, before the first voice call.</summary>
public static class TinyAsrLibrary
{
    private static string? _path;
    private static int _resolverSet;

    /// <summary>Loads tinyasr.dll from this file (SnapDo unpacks its embedded copy there).</summary>
    public static void UsePath(string dllPath)
    {
        _path = dllPath;
        if (Interlocked.Exchange(ref _resolverSet, 1) == 0)
        {
            NativeLibrary.SetDllImportResolver(typeof(TinyAsrLibrary).Assembly, Resolve);
        }
    }

    public static bool IsConfigured => _path is not null;

    private static nint Resolve(string name, Assembly assembly, DllImportSearchPath? searchPath) =>
        name == "tinyasr" && _path is not null ? NativeLibrary.Load(_path) : 0;

    /// <summary>The library's API version; throws if the file can't be loaded.</summary>
    public static uint Version() => TinyAsrNative.tinyasr_version();
}
