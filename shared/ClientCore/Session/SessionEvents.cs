using System;
using PrecisionArena.Protocol;

namespace PrecisionArena.ClientCore;

/// <summary>How session clients raise their events: every subscriber on its own, contained.</summary>
internal static class SessionEvents
{
    /// <summary>
    /// Invokes each subscriber on its own, so one that throws neither skips the others nor escapes into the caller's
    /// frame; each exception goes to <paramref name="onFault"/>. Stops between subscribers once
    /// <paramref name="isDisposed"/> is true. Pass cached delegates: this runs every frame.
    /// </summary>
    public static void Raise<T>(Action<T>? handlers, T value, Func<bool> isDisposed, Action<Exception> onFault)
    {
        if (handlers is null)
        {
            return;
        }

        if (handlers.HasSingleTarget)
        {
            Invoke(handlers, value, onFault);
            return;
        }

        foreach (Delegate handler in handlers.GetInvocationList())
        {
            if (isDisposed())
            {
                return;
            }

            Invoke((Action<T>)handler, value, onFault);
        }
    }

    private static void Invoke<T>(Action<T> handler, T value, Action<Exception> onFault)
    {
        try
        {
            handler(value);
        }
        catch (Exception ex)
        {
            onFault(ex);
        }
    }
}

/// <summary>The errors and outbound checks session clients share.</summary>
internal static class SessionErrors
{
    /// <summary>An error whose message is cut to <see cref="PayloadLimits.MaxMessageLength"/>.</summary>
    public static SessionError Create(string code, string message) => new()
    {
        Code = code,
        Message = message.Length <= PayloadLimits.MaxMessageLength ? message : message[..PayloadLimits.MaxMessageLength],
    };

    /// <summary>The <c>internalError</c> reported for a subscriber that threw.</summary>
    public static SessionError HandlerFault(Exception ex) =>
        Create(SessionErrorCodes.InternalError, $"An event handler threw {ex.GetType().Name}.");

    /// <summary>The DTO when it passed its validator, otherwise an <see cref="InvalidOperationException"/>.</summary>
    public static T Checked<T>(T dto, string? problem) =>
        problem is null ? dto : throw new InvalidOperationException($"outbound {typeof(T).Name}: {problem}");
}
