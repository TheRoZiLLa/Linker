using System.Buffers.Binary;
using System.Text;

namespace MouseBridge;

internal enum MessageType : byte
{
    Ping, Layout, Enter, Leave, Move, Button, Wheel, Key, ReleaseAll, Clipboard, FilesReady, Carry,
}

/// <summary>One type byte, then 32-bit integers or UTF-8 text.</summary>
internal static class Message
{
    public static byte[] Create(MessageType type, params ReadOnlySpan<int> args)
    {
        byte[] data = new byte[1 + args.Length * 4];
        data[0] = (byte)type;
        for (int i = 0; i < args.Length; i++)
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(1 + i * 4), args[i]);
        return data;
    }

    public static byte[] Create(MessageType type, string text) => [(byte)type, .. Encoding.UTF8.GetBytes(text)];

    public static MessageType Type(byte[] data) => (MessageType)data[0];
    public static int Arg(byte[] data, int index) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(1 + index * 4));
    public static string Text(byte[] data) => Encoding.UTF8.GetString(data, 1, data.Length - 1);
}
