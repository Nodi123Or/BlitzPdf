#if !NET9_0_OR_GREATER
namespace System.Threading;

/// <summary>
/// Stand-in for <c>System.Threading.Lock</c> (.NET 9) on .NET 8: the <c>lock</c> statement recognises the type by its
/// name and calls <see cref="EnterScope"/>, which here uses a monitor.
/// </summary>
internal sealed class Lock
{
    private readonly object _monitor = new();

    public Scope EnterScope()
    {
        Monitor.Enter(_monitor);
        return new Scope(_monitor);
    }

    public ref struct Scope(object monitor)
    {
        public readonly void Dispose() => Monitor.Exit(monitor);
    }
}
#endif
