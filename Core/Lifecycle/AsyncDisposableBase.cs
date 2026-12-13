#nullable enable

using System.Runtime.CompilerServices;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace BlackStarHydra360.Core.Lifecycle;

/// <summary>
/// Canonical <see cref="IDisposable"/> / <see cref="IAsyncDisposable"/> base for Hydra 360 services.
/// </summary>
/// <remarks>
/// <para><b>Guarantees:</b> (1) lock-free, monotonic idempotent disposal via <see cref="Interlocked.CompareExchange(ref int, int, int)"/>
/// state transitions (<c>Alive -> Disposing -> Disposed</c>),
/// (2) immediate rejection of new calls once disposal begins (<see cref="IsDisposed"/>),
/// (3) <see cref="GC.SuppressFinalize(object)"/> on both sync and async paths for subclasses that declare a finalizer,
/// and (4) zero static state so collectible <see cref="System.Runtime.Loader.AssemblyLoadContext"/> hosts unload cleanly.</para>
/// <para><b>GC & Heap Hygiene:</b> Does not declare a base finalizer—preventing every managed service
/// from being promoted to the CLR finalization queue. Derived classes that own raw unmanaged handles
/// should wrap them in a <see cref="System.Runtime.InteropServices.SafeHandle"/> or declare a finalizer
/// that calls <c>Dispose(disposing: false)</c>.</para>
/// </remarks>
public abstract class AsyncDisposableBase : IDisposable, IAsyncDisposable
{
    private const int StateAlive = 0;
    private const int StateDisposing = 1;
    private const int StateDisposed = 2;

    private int _disposeState;

    /// <summary>
    /// Gets a value indicating whether disposal has started or completed.
    /// </summary>
    protected bool IsDisposed => Volatile.Read(ref _disposeState) != StateAlive;

    /// <summary>
    /// Gets a value indicating whether teardown is currently in progress.
    /// </summary>
    protected bool IsDisposing => Volatile.Read(ref _disposeState) == StateDisposing;

    /// <summary>
    /// Gets a value indicating whether teardown has fully completed.
    /// </summary>
    protected bool IsDisposalCompleted => Volatile.Read(ref _disposeState) == StateDisposed;

    /// <summary>
    /// Throws <see cref="ObjectDisposedException"/> if disposal has started or completed.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.CompareExchange(ref _disposeState, StateDisposing, StateAlive) != StateAlive)
            return;

        try
        {
            Dispose(disposing: true);
        }
        finally
        {
            Volatile.Write(ref _disposeState, StateDisposed);
            GC.SuppressFinalize(this);
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.CompareExchange(ref _disposeState, StateDisposing, StateAlive) != StateAlive)
            return;

        try
        {
            await DisposeAsyncCore().ConfigureAwait(false);
        }
        finally
        {
            try
            {
                // Release unmanaged resources even if DisposeAsyncCore throws.
                Dispose(disposing: false);
            }
            finally
            {
                Volatile.Write(ref _disposeState, StateDisposed);
                GC.SuppressFinalize(this);
            }
        }
    }

    /// <summary>
    /// Releases managed resources when <paramref name="disposing"/> is <see langword="true"/>,
    /// and unmanaged resources on all paths.
    /// </summary>
    /// <param name="disposing">
    /// <see langword="true"/> when called deterministically from <see cref="Dispose()"/>;
    /// <see langword="false"/> when called from <see cref="DisposeAsync()"/> or a subclass finalizer.
    /// </param>
    protected virtual void Dispose(bool disposing)
    {
    }

    /// <summary>
    /// Releases managed resources asynchronously on the <see cref="DisposeAsync"/> path.
    /// <see cref="DisposeAsync"/> subsequently invokes <see cref="Dispose(bool)"/> with
    /// <see langword="false"/> for unmanaged cleanup.
    /// </summary>
    /// <returns>A <see cref="ValueTask"/> representing the asynchronous dispose operation.</returns>
    protected virtual ValueTask DisposeAsyncCore() => ValueTask.CompletedTask;
}