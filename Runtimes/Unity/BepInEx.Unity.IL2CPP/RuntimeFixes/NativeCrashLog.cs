extern alias IcedLib;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP.Hook;
using IcedLib::Iced.Intel;
using static IcedLib::Iced.Intel.AssemblerRegisters;

namespace BepInEx.IL2CPP.RuntimeFixes;

/// <summary>
///     Writes a native crash to the log before Windows ends the process.
///     A fault in il2cpp or engine code otherwise only reaches the Windows event log
/// </summary>
internal static unsafe class NativeCrashLog
{
    private const uint ExceptionAccessViolation = 0xC0000005;
    private const uint ExceptionBreakpoint = 0x80000003;
    private const uint ManagedException = 0xE0434352;
    private const uint GetModuleHandleFromAddress = 0x4;
    private const uint GetModuleHandleUnchangedRefcount = 0x2;
    private const int ExceptionContinueSearch = 0;

    private static nint previousFilter;
    private static string playerLogPath;
    private static bool logged;

    /// <summary>
    ///     Log unhandled managed exceptions and install the unhandled exception filter for native ones, chaining to the
    ///     one already in place
    /// </summary>
    public static void Apply()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, args) => Write($"Unhandled exception, the process is ending{Environment.NewLine}{args.ExceptionObject}");

        if (!OperatingSystem.IsWindows())
            return;

        playerLogPath = FindPlayerLog();
        previousFilter = SetUnhandledExceptionFilter((nint) (delegate* unmanaged<ExceptionPointers*, int>) &OnUnhandledException);
        CatchUnityBreakpoints();
    }

    // The runtime ends the process without calling the filter when Unity stops on a thread that managed code started
    private static void CatchUnityBreakpoints()
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64 || !NativeLibrary.TryLoad("UnityPlayer", out var unityPlayer))
            return;

        var imageSize = *(int*) (unityPlayer + *(int*) (unityPlayer + 0x3C) + 0x50);

        // Every managed null reference raises an exception too, and entering managed code from one kills the process
        var assembler = new Assembler(64);
        var ignore = assembler.CreateLabel();
        assembler.mov(rax, __qword_ptr[rcx]);
        assembler.cmp(__dword_ptr[rax], unchecked((int) ExceptionBreakpoint));
        assembler.jne(ignore);
        assembler.mov(rax, __qword_ptr[rax + 0x10]);
        assembler.mov(rdx, unityPlayer);
        assembler.sub(rax, rdx);
        assembler.cmp(rax, imageSize);
        assembler.jae(ignore);
        assembler.mov(rax, (nint) (delegate* unmanaged<ExceptionPointers*, int>) &OnUnityBreakpoint);
        assembler.jmp(rax);
        assembler.Label(ref ignore);
        assembler.xor(eax, eax);
        assembler.ret();

        var handler = X64CodeMemory.Write(0, 128, address =>
        {
            using var code = new MemoryStream();
            assembler.Assemble(new StreamCodeWriter(code), (ulong) address);
            Marshal.Copy(code.GetBuffer(), 0, address, (int) code.Length);
            return (int) code.Length;
        });
        if (handler != 0)
            AddVectoredExceptionHandler(0, handler);
    }

    private static void Write(string message)
    {
        try
        {
            Logger.Log(LogLevel.Fatal, message);
            foreach (var listener in Logger.Listeners.OfType<DiskLogListener>())
                listener.LogWriter?.Flush();
        }
        catch
        {
            // The process is ending either way
        }
    }

    [UnmanagedCallersOnly]
    private static int OnUnityBreakpoint(ExceptionPointers* pointers)
    {
        LogCrash(pointers->ExceptionRecord);
        return ExceptionContinueSearch;
    }

    [UnmanagedCallersOnly]
    private static int OnUnhandledException(ExceptionPointers* pointers)
    {
        // A managed exception was already logged by the UnhandledException handler
        if (pointers->ExceptionRecord->ExceptionCode != ManagedException)
            LogCrash(pointers->ExceptionRecord);

        return previousFilter != 0
            ? ((delegate* unmanaged<ExceptionPointers*, int>) previousFilter)(pointers)
            : ExceptionContinueSearch;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void LogCrash(ExceptionRecord* record)
    {
        if (logged)
            return;

        logged = true;
        try
        {
            var message = new StringBuilder();
            message.Append($"Native crash 0x{record->ExceptionCode:X8} at {Describe(record->ExceptionAddress)}");
            if (record->ExceptionCode == ExceptionAccessViolation && record->NumberParameters >= 2)
                message.Append($", {(record->ExceptionInformation[0] == 0 ? "reading" : "writing")} 0x{record->ExceptionInformation[1]:X}");

            // Unity logs a fatal error and then stops on a breakpoint, without telling its log callback
            if (record->ExceptionCode == ExceptionBreakpoint)
                message.AppendLine().Append($"Last line in Unity's log: {ReadLastPlayerLogLine()}");

            message.AppendLine().Append(new StackTrace(2, false));
            Write(message.ToString());
        }
        catch
        {
            // The process is ending, the previous filter still has to run
        }
    }

    private static string FindPlayerLog()
    {
        try
        {
            var arguments = Environment.GetCommandLineArgs();
            var index = Array.FindIndex(arguments, it => it.Equals("-logFile", StringComparison.OrdinalIgnoreCase));
            if (index >= 0 && index + 1 < arguments.Length)
                return Path.GetFullPath(arguments[index + 1]);

            // Company name on the first line, product name on the second
            var names = File.ReadAllLines(Path.Combine(Paths.GameDataPath, "app.info"));
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow", names[0], names[1], "Player.log");
        }
        catch
        {
            return null;
        }
    }

    private static string ReadLastPlayerLogLine()
    {
        try
        {
            using var stream = new FileStream(playerLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            stream.Seek(-Math.Min(stream.Length, 2048), SeekOrigin.End);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd().TrimEnd().Split('\n')[^1];
        }
        catch
        {
            return "none, the log could not be read";
        }
    }

    /// <summary>
    ///     Format an address as module plus offset
    /// </summary>
    /// <param name="address">Code address</param>
    /// <returns>Module name and offset, or the raw address outside any module</returns>
    private static string Describe(nint address)
    {
        if (!GetModuleHandleExW(GetModuleHandleFromAddress | GetModuleHandleUnchangedRefcount, address, out var module))
            return $"0x{address:X}";

        var name = new char[260];
        fixed (char* buffer = name)
        {
            var length = GetModuleFileNameW(module, buffer, (uint) name.Length);
            return $"{Path.GetFileName(new string(buffer, 0, (int) length))}+0x{address - module:X}";
        }
    }

    [DllImport("kernel32.dll")]
    private static extern nint SetUnhandledExceptionFilter(nint filter);

    [DllImport("kernel32.dll")]
    private static extern nint AddVectoredExceptionHandler(uint first, nint handler);

    [DllImport("kernel32.dll")]
    private static extern bool GetModuleHandleExW(uint flags, nint address, out nint module);

    [DllImport("kernel32.dll")]
    private static extern uint GetModuleFileNameW(nint module, char* fileName, uint size);

    [StructLayout(LayoutKind.Sequential)]
    private struct ExceptionPointers
    {
        public ExceptionRecord* ExceptionRecord;
        public nint ContextRecord;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExceptionRecord
    {
        public uint ExceptionCode;
        public uint ExceptionFlags;
        public ExceptionRecord* InnerRecord;
        public nint ExceptionAddress;
        public uint NumberParameters;
        public fixed ulong ExceptionInformation[15];
    }
}
