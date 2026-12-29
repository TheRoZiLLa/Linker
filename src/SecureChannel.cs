using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace MouseBridge;

/// <summary>
/// Encrypted, authenticated frames over a stream. Ephemeral ECDH gives forward secrecy;
/// mixing in the pairing code authenticates both sides.
/// One thread may write while another reads.
/// </summary>
internal sealed class SecureChannel : IDisposable
{
    public const int MaxFrame = 4 * 1024 * 1024;
    private const int TagSize = 16;
    private const int PublicKeySize = 91; // P-256 SubjectPublicKeyInfo
    private const string CodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private const int CodeLength = 20; // 100 bits: too many to guess offline

    private readonly Stream _input;
    private readonly BufferedStream _output;
    private readonly AesGcm _sendKey, _receiveKey;
    private ulong _sent, _received;

    public SecureChannel(Stream stream, string code, bool initiator)
    {
        _input = stream;
        _output = new BufferedStream(stream, 64 * 1024);

        using var ecdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        byte[] mine = ecdh.ExportSubjectPublicKeyInfo();
        _output.Write(mine);
        _output.Flush();
        byte[] theirs = new byte[PublicKeySize];
        _input.ReadExactly(theirs);

        using var peer = ECDiffieHellman.Create();
        peer.ImportSubjectPublicKeyInfo(theirs, out _);
        byte[] secret = [.. Encoding.ASCII.GetBytes(NormalizeCode(code)), .. ecdh.DeriveRawSecretAgreement(peer.PublicKey)];
        byte[] salt = SHA256.HashData(initiator ? [.. mine, .. theirs] : [.. theirs, .. mine]);
        byte[] keys = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 64, salt, "MouseBridge v1"u8.ToArray());
        var first = new AesGcm(keys.AsSpan(0, 32), TagSize);
        var second = new AesGcm(keys.AsSpan(32, 32), TagSize);
        (_sendKey, _receiveKey) = initiator ? (first, second) : (second, first);

        // Decrypting the peer's empty frame proves that it knows the code.
        Write([]);
        Flush();
        Read(maxLength: 0);
    }

    public static string NewCode() =>
        string.Join('-', RandomNumberGenerator.GetString(CodeAlphabet, CodeLength).Chunk(4).Select(c => new string(c)));

    public static string NormalizeCode(string code) =>
        new(code.ToUpperInvariant().Where(char.IsAsciiLetterOrDigit).ToArray());

    public static bool IsValidCode(string code)
    {
        string normalized = NormalizeCode(code);
        return normalized.Length == CodeLength && normalized.All(c => CodeAlphabet.Contains(c));
    }

    public void Write(ReadOnlySpan<byte> data)
    {
        if (data.Length > MaxFrame) throw new ArgumentException("Frame too large.");
        byte[] frame = new byte[4 + data.Length + TagSize];
        BinaryPrimitives.WriteInt32LittleEndian(frame, data.Length);
        _sendKey.Encrypt(Nonce(_sent++), data, frame.AsSpan(4, data.Length), frame.AsSpan(4 + data.Length));
        _output.Write(frame);
    }

    public void Flush() => _output.Flush();

    public byte[] Read(int maxLength = MaxFrame)
    {
        Span<byte> header = stackalloc byte[4];
        _input.ReadExactly(header);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length < 0 || length > maxLength) throw new InvalidDataException("Bad frame length.");
        byte[] frame = new byte[length + TagSize];
        _input.ReadExactly(frame);
        byte[] data = new byte[length];
        _receiveKey.Decrypt(Nonce(_received++), frame.AsSpan(0, length), frame.AsSpan(length), data);
        return data;
    }

    private static byte[] Nonce(ulong counter)
    {
        byte[] nonce = new byte[12];
        BinaryPrimitives.WriteUInt64LittleEndian(nonce, counter);
        return nonce;
    }

    public void Dispose()
    {
        // Close the raw stream only: flushing the buffer could block on a dead peer.
        _input.Dispose();
        _sendKey.Dispose();
        _receiveKey.Dispose();
    }
}
