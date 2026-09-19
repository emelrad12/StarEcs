namespace StarEcs;

internal static class SlotPool<T> where T : struct
{
    internal static int Rent() => throw new NotImplementedException();

    internal static ref T Get(int index) => throw new NotImplementedException();

    internal static void Return(int index) => throw new NotImplementedException();
}
