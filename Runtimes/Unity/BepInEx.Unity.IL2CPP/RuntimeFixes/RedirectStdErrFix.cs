using System.IO;
using System.Runtime.InteropServices;
using BepInEx.Logging;
using MonoMod.Utils;

namespace BepInEx.IL2CPP.RuntimeFixes;

internal static class RedirectStdErrFix
{
    private const int STD_ERROR_HANDLE = -12;
    private const int INVALID_HANDLE_VALUE = -1;
    private const int FILE_SHARE_READ = 1;
    private const int GENERIC_WRITE = 0x40000000;
    private const int CREATE_ALWAYS = 2;
    private const int FILE_ATTRIBUTE_NORMAL = 0x00000080;
    private const int STD_ERROR_STREAM = 2;

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern nint CreateFile(string fileName,
                                          uint desiredAccess,
                                          int shareMode,
                                          nint securityAttributes,
                                          int creationDisposition,
                                          int flagsAndAttributes,
                                          nint templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetStdHandle(int nStdHandle, nint hConsoleOutput);

    [DllImport("ucrtbase.dll", EntryPoint = "__acrt_iob_func", CallingConvention = CallingConvention.Cdecl)]
    private static extern nint GetStream(uint index);

    [DllImport("ucrtbase.dll", EntryPoint = "freopen", CallingConvention = CallingConvention.Cdecl)]
    private static extern nint ReopenStream(string fileName, string mode, nint stream);

    [DllImport("ucrtbase.dll", EntryPoint = "_fileno", CallingConvention = CallingConvention.Cdecl)]
    private static extern int GetDescriptor(nint stream);

    [DllImport("ucrtbase.dll", EntryPoint = "_open_osfhandle", CallingConvention = CallingConvention.Cdecl)]
    private static extern int OpenDescriptor(nint handle, int flags);

    [DllImport("ucrtbase.dll", EntryPoint = "_dup2", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ReplaceDescriptor(int source, int target);

    private static nint errorFile = INVALID_HANDLE_VALUE;

    // Opening a console points stderr at that console
    public static void Reapply()
    {
        if (errorFile != INVALID_HANDLE_VALUE)
            SetStdHandle(STD_ERROR_HANDLE, errorFile);
    }

    public static void Apply()
    {
        if (PlatformDetection.OS.Is(OSKind.Windows))
        {
            errorFile = CreateFile(Path.Combine(Paths.BepInExRootPath, "ErrorLog.log"), GENERIC_WRITE,
                                   FILE_SHARE_READ,
                                   0, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, 0);
            if (errorFile == INVALID_HANDLE_VALUE)
            {
                Logger.Log(LogLevel.Warning, "Failed to open error log file; skipping error redirection");
                return;
            }

            if (!SetStdHandle(STD_ERROR_HANDLE, errorFile))
                Logger.Log(LogLevel.Warning, "Failed to redirect stderr; skipping error redirection");

            if (!RedirectRuntimeErrors(errorFile))
                Logger.Log(LogLevel.Warning, "Failed to redirect the error output of the .NET runtime");
        }
        // On unix, we can generally redirect stderr to a file "normally" via piping
    }

    // The .NET runtime writes its crash messages through the C runtime, which keeps the handle it started with
    private static bool RedirectRuntimeErrors(nint errorFile)
    {
        // A game started without a console has no descriptor to replace until the stream is opened
        var stream = GetStream(STD_ERROR_STREAM);
        if (ReopenStream("NUL", "w", stream) == 0)
            return false;

        var descriptor = OpenDescriptor(errorFile, 0);
        return descriptor != -1 && ReplaceDescriptor(descriptor, GetDescriptor(stream)) != -1;
    }
}
