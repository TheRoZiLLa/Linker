using System.Text;

namespace MouseBridge;

/// <summary>Copies files and folders over a channel. Never overwrites anything on the receiving side.</summary>
internal static class FileTransfer
{
    private const byte Directory_ = 1, File_ = 2, End = 3;
    private const int ChunkSize = 256 * 1024;

    public static void Send(SecureChannel channel, IEnumerable<string> paths)
    {
        foreach (string path in paths)
            SendEntry(channel, path, Path.GetFileName(Path.TrimEndingDirectorySeparator(path)));
        channel.Write([End]);
        channel.Flush();
        channel.Read(); // The receiver confirms that everything is on disk.
    }

    private static void SendEntry(SecureChannel channel, string path, string relative)
    {
        if (Directory.Exists(path))
        {
            channel.Write([Directory_, .. Encoding.UTF8.GetBytes(relative)]);
            foreach (var child in new DirectoryInfo(path).EnumerateFileSystemInfos())
            {
                // A junction can point back at its parent and never end.
                if (child is DirectoryInfo && child.LinkTarget != null) continue;
                SendEntry(channel, child.FullName, Path.Combine(relative, child.Name));
            }
            return;
        }

        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        long remaining = file.Length;
        channel.Write([File_, .. BitConverter.GetBytes(remaining), .. Encoding.UTF8.GetBytes(relative)]);
        byte[] buffer = new byte[ChunkSize];
        while (remaining > 0)
        {
            int read = file.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
            if (read == 0) throw new EndOfStreamException(path);
            channel.Write(buffer.AsSpan(0, read));
            remaining -= read;
        }
    }

    /// <returns>The top-level paths that were created.</returns>
    public static IReadOnlyCollection<string> Receive(SecureChannel channel, string target)
    {
        var roots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        while (true)
        {
            byte[] header = channel.Read();
            switch (header[0])
            {
                case Directory_:
                    Directory.CreateDirectory(Resolve(target, Encoding.UTF8.GetString(header, 1, header.Length - 1), roots));
                    break;
                case File_:
                    string path = Resolve(target, Encoding.UTF8.GetString(header, 9, header.Length - 9), roots);
                    ReceiveFile(channel, path, BitConverter.ToInt64(header, 1));
                    break;
                case End:
                    channel.Write([End]);
                    channel.Flush();
                    return roots.Values;
                default:
                    throw new InvalidDataException("Unknown file entry.");
            }
        }
    }

    private static void ReceiveFile(SecureChannel channel, string path, long remaining)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        try
        {
            while (remaining > 0)
            {
                byte[] chunk = channel.Read();
                if (chunk.Length == 0 || chunk.Length > remaining) throw new InvalidDataException("Bad file chunk.");
                file.Write(chunk);
                remaining -= chunk.Length;
            }
        }
        catch
        {
            file.Dispose();
            File.Delete(path); // Do not leave half a file that looks complete.
            throw;
        }
    }

    internal static string Resolve(string target, string relative, Dictionary<string, string> roots)
    {
        string[] parts = relative.Split('\\');
        foreach (string part in parts)
            if (part.Length == 0 || part.Trim(' ', '.').Length == 0 || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new InvalidDataException("Unsafe file name.");

        if (!roots.TryGetValue(parts[0], out string? root))
            roots[parts[0]] = root = Unused(Path.Combine(target, parts[0]));
        return Path.Combine([root, .. parts[1..]]);
    }

    private static string Unused(string path)
    {
        string candidate = path;
        for (int i = 2; Path.Exists(candidate); i++)
            candidate = Path.Combine(Path.GetDirectoryName(path)!,
                $"{Path.GetFileNameWithoutExtension(path)} ({i}){Path.GetExtension(path)}");
        return candidate;
    }
}
