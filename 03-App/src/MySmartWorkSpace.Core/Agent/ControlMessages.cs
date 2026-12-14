using System.Collections.Concurrent;
using System.Security.Cryptography;
using MySmartWorkSpace.Core.Ports;

namespace MySmartWorkSpace.Core.Agent;

/// <summary>
/// Messages the app itself gives to the model as tool results ("DENIED", "BLOCKED"). They are never framed as untrusted content,
/// because the model has to obey them. Only text that equals a message the app issued counts, so an external text cannot pose as one.
/// </summary>
public static class ControlMessages
{
    private const int MaxRemembered = 512;
    private static readonly ConcurrentDictionary<string, byte> Known = new(StringComparer.Ordinal);
    private static readonly ConcurrentQueue<string> Order = new();

    static ControlMessages() => Known[CriticalActions.DeniedMessage] = 0;

    /// <summary>Remembers <paramref name="message"/> as issued by the app and returns it.</summary>
    public static string Mark(string message)
    {
        if (Known.TryAdd(message, 0))
        {
            Order.Enqueue(message);
            while (Order.Count > MaxRemembered && Order.TryDequeue(out var oldest))
            {
                Known.TryRemove(oldest, out _);
            }
        }

        return message;
    }

    /// <summary>True if <paramref name="result"/> (optionally with the "Error: " prefix the tools add) is exactly such a message.</summary>
    public static bool IsControl(string? result)
    {
        if (string.IsNullOrEmpty(result))
        {
            return false;
        }

        var text = result.StartsWith("Error: ", StringComparison.Ordinal) ? result[7..] : result;
        return Known.ContainsKey(text);
    }
}

/// <summary>
/// A secret of this app run. The model is told that only messages starting with <see cref="Header"/> come from the app,
/// so a web page cannot pose as the app (for example as the automatic skill review).
/// </summary>
public static class AppMessageToken
{
    public static string Value { get; } = RandomNumberGenerator.GetHexString(16, lowercase: true);

    public static string Header => $"[mySmartWorkSpace app message {Value}]";
}
