using System;
using System.Runtime.InteropServices;

namespace BepInEx.Unity.IL2CPP.Hook.Dobby;

/// <summary>
///     Predicts whether Dobby finds memory near a function for the address its jump reads. When it finds none it writes
///     through a null pointer and the process dies, so hooks it would fail on have to go elsewhere before Dobby sees them
/// </summary>
internal static unsafe class DobbyNearSearch
{
    // Dobby searches 2 GB either side in steps of the allocation granularity, see NearMemoryArena.cc in BepInEx/Dobby 1.0.5
    private const ulong Range = 2UL * 1024 * 1024 * 1024;
    private const ulong Page = 0x10000;
    private const uint MemFree = 0x10000;

    /// <summary>
    ///     Replay search_near_blank_page without allocating
    /// </summary>
    /// <param name="function">Function about to be hooked</param>
    /// <returns>True when Dobby's search would find a page</returns>
    public static bool FindsPage(nint function)
    {
        var position = (ulong) function;
        var min = NextPage(position > position - Range ? position - Range : 0);
        var max = PrevPage(position < position + Range ? position + Range : ulong.MaxValue);
        if (!Query(min, out var first))
            return true;

        // Dobby compares with the end of the last region before the range. A free region starts at that end.
        var straddles = first.State != MemFree && (ulong) first.BaseAddress < min;
        var previousEnd = (ulong) first.BaseAddress;
        if (straddles)
            previousEnd += first.RegionSize;
        else if (first.State != MemFree && Query(min - 1, out var below) && below.State == MemFree)
            previousEnd = (ulong) below.BaseAddress;

        if (IsFree(min) && (previousEnd == 0 || NextRegion(max, out var above) && above.End > max))
            return true;

        var assume = min;
        var previousInRange = false;
        var address = straddles ? previousEnd : min;
        while (NextRegion(address, out var region))
        {
            if (previousInRange && previousEnd < region.Start)
            {
                assume = NextPage(previousEnd);
                if (IsFree(assume))
                    return true;
            }

            if (region.End >= max)
                return false;

            if (previousEnd != 0 && assume == min && region.Start > NextPage(previousEnd))
            {
                assume = Math.Max(min, NextPage(previousEnd));
                if (IsFree(assume))
                    return true;
            }

            previousEnd = region.End;
            previousInRange = true;
            address = region.End;
        }

        return false;
    }

    private static ulong NextPage(ulong address) => (address & ~(Page - 1)) + Page;

    private static ulong PrevPage(ulong address) => (address & ~(Page - 1)) - Page;

    /// <summary>
    ///     Whether VirtualAlloc of one allocation granule at the address would succeed
    /// </summary>
    private static bool IsFree(ulong address) =>
        Query(address, out var info) && info.State == MemFree && (ulong) info.BaseAddress + info.RegionSize >= address + Page;

    /// <summary>
    ///     Find the first committed or reserved region at or after an address
    /// </summary>
    private static bool NextRegion(ulong address, out Region region)
    {
        while (Query(address, out var info))
        {
            var start = (ulong) info.BaseAddress;
            region = new Region(start, start + info.RegionSize);
            if (info.State != MemFree)
                return true;

            address = region.End;
        }

        region = default;
        return false;
    }

    private static bool Query(ulong address, out MemoryBasicInformation info) =>
        VirtualQuery((nint) address, out info, (nuint) sizeof(MemoryBasicInformation)) != 0;

    private readonly record struct Region(ulong Start, ulong End);

    [DllImport("kernel32.dll")]
    private static extern nuint VirtualQuery(nint address, out MemoryBasicInformation buffer, nuint length);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryBasicInformation
    {
        public nint BaseAddress;
        public nint AllocationBase;
        public uint AllocationProtect;
        public ushort PartitionId;
        public ulong RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
    }
}
