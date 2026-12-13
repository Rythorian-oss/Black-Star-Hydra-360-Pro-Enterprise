#nullable enable

using System.Globalization;
using System;

namespace BlackStarHydra360.Core.Diagnostics;

/// <summary>
/// Invokes a multicast delegate handler by handler, isolating each failure.
/// </summary>
/// <remarks>
/// <para>Invoking a multicast delegate directly stops at the first handler that throws, and the
/// single surrounding catch in the caller then reports one generic warning. Every handler after
/// the failing one silently misses the event. For an audit pipeline that means a UI handler bound
/// to a disposed control prevents the report writer from receiving the finding.</para>
/// <para>This helper walks the invocation list, so observation can never change the observed
/// result.</para>
/// </remarks>
public static class SafeEventFanOut
{
    /// <summary>
    /// Invokes every handler in <paramref name="handlers"/> with <paramref name="argument"/>.
    /// </summary>
    /// <typeparam name="T">Event argument type.</typeparam>
    /// <param name="handlers">The multicast delegate, typically a field-backed event.</param>
    /// <param name="argument">The argument passed to each handler.</param>
    /// <param name="onError">Receives the failing handler and its exception. Optional.</param>
    /// <returns>The number of handlers that completed without throwing.</returns>
    public static int Invoke<T>(Action<T>? handlers, T argument, Action<Delegate, Exception>? onError = null)
    {
        if (handlers is null)
            return 0;

        Delegate[] invocationList = handlers.GetInvocationList();
        int delivered = 0;

        foreach (Delegate handler in invocationList)
        {
            if (handler is not Action<T> typed)
                continue;

            try
            {
                typed(argument);
                delivered++;
            }
            catch (Exception ex)
            {
                // Broad by design: one subscriber's failure must not become another's missing event.
                onError?.Invoke(handler, ex);
            }
        }

        return delivered;
    }

    /// <summary>
    /// Invokes every parameterless handler, isolating failures. Used for completion and
    /// cancellation notifications.
    /// </summary>
    public static int InvokeAll(Action? handlers, Action<Delegate, Exception>? onError = null)
    {
        if (handlers is null)
            return 0;

        Delegate[] invocationList = handlers.GetInvocationList();
        int delivered = 0;

        foreach (Delegate handler in invocationList)
        {
            if (handler is not Action typed)
                continue;

            try
            {
                typed();
                delivered++;
            }
            catch (Exception ex)
            {
                onError?.Invoke(handler, ex);
            }
        }

        return delivered;
    }

    /// <summary>Formats a stable description of a failing handler for a log line.</summary>
    public static string Describe(Delegate handler)
    {
        ArgumentNullException.ThrowIfNull(handler);

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{handler.Method.DeclaringType?.FullName ?? "<unknown>"}.{handler.Method.Name}");
    }
}