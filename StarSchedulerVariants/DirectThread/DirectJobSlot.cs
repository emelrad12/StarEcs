using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace StarEcs.StarSchedulerVariants.DirectThread;

[StructLayout(LayoutKind.Explicit, Size = 32)]
internal unsafe struct DirectJobSlot
{
    [FieldOffset(0)]
    private int _start;

    [FieldOffset(4)]
    private int _end;

    [FieldOffset(8)]
    private nint _execute;

    [FieldOffset(16)]
    private nint _context;

    [FieldOffset(24)]
    private int* _remainingJobs;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryPublish(DirectWorkItem item)
    {
        if (Volatile.Read(ref _execute) != 0)
        {
            return false;
        }

        _start = item.Start;
        _end = item.End;
        _context = item.Context;
        _remainingJobs = item.RemainingJobs;
        Volatile.Write(ref _execute, (nint)item.ExecutePointer);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryTake(out DirectWorkItem item)
    {
        var execute = Volatile.Read(ref _execute);
        if (execute == 0)
        {
            item = default;
            return false;
        }

        item = new(
            _start,
            _end,
            (delegate* managed<int, int, nint, void>)execute,
            _context,
            _remainingJobs);

        Volatile.Write(ref _execute, 0);
        return true;
    }
}
