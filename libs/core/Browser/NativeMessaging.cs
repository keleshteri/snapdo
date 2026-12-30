using System.Buffers.Binary;
using System.Text;

namespace SnapDo.Core.Browser;

/// <summary>
/// Chrome/Edge native messaging framing: each message is a 4-byte little-endian length, then that many bytes of UTF-8 JSON.
/// </summary>
public static class NativeMessaging
{
    /// <summary>Largest message SnapDo accepts from the browser. Captured text is capped far lower anyway.</summary>
    public const int MaxIncomingBytes = 1024 * 1024;

    /// <summary>Chrome refuses messages from the host over 1 MB.</summary>
    public const int MaxOutgoingBytes = 1024 * 1024;

    /// <returns>The message, or null at end of input.</returns>
    /// <exception cref="InvalidDataException">The length is out of range or the stream ends mid-message.</exception>
    public static string? Read(Stream input)
    {
        Span<byte> header = stackalloc byte[4];
        var read = ReadFully(input, header);
        if (read == 0)
        {
            return null;
        }
        if (read < 4)
        {
            throw new InvalidDataException("The browser closed the connection in the middle of a message.");
        }
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length < 0 || length > MaxIncomingBytes)
        {
            throw new InvalidDataException($"Message length {length} is out of range.");
        }
        var body = new byte[length];
        if (ReadFully(input, body) < length)
        {
            throw new InvalidDataException("The browser closed the connection in the middle of a message.");
        }
        return Encoding.UTF8.GetString(body);
    }

    public static void Write(Stream output, string json)
    {
        var body = Encoding.UTF8.GetBytes(json);
        if (body.Length > MaxOutgoingBytes)
        {
            throw new ArgumentException("Message is too long for the browser.", nameof(json));
        }
        Span<byte> header = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, body.Length);
        output.Write(header);
        output.Write(body);
        output.Flush();
    }

    private static int ReadFully(Stream input, Span<byte> buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var n = input.Read(buffer[total..]);
            if (n == 0)
            {
                break;
            }
            total += n;
        }
        return total;
    }
}
