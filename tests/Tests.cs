using System.Drawing;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using MouseBridge;
using Xunit;

public class GeometryTests
{
    private static readonly Rectangle Desk = new(-1920, 0, 3840, 1080);

    [Theory]
    [InlineData(0, 1), InlineData(1, 0), InlineData(2, 3), InlineData(3, 2)]
    public void OppositeSides(int side, int expected) => Assert.Equal((Side)expected, ((Side)side).Opposite());

    [Fact]
    public void BeyondIsOnlyPastTheEdge()
    {
        var screen = new Rectangle(0, 0, 100, 100);
        Assert.False(Geometry.Beyond(Side.Right, new(99, 50), screen));
        Assert.True(Geometry.Beyond(Side.Right, new(100, 50), screen));
        Assert.False(Geometry.Beyond(Side.Left, new(0, 50), screen));
        Assert.True(Geometry.Beyond(Side.Left, new(-1, 50), screen));
    }

    [Fact]
    public void RatioMapsBetweenDifferentResolutions()
    {
        int ratio = Geometry.Ratio(Side.Right, new(1920, 540), Desk);
        Assert.Equal(new Point(0, 719), Geometry.EdgePoint(Side.Left, ratio, new(0, 0, 2560, 1440)));
        Assert.Equal(new Point(2559, 1439), Geometry.EdgePoint(Side.Right, 65535, new(0, 0, 2560, 1440)));
    }
}

public class CarryTests
{
    [Fact]
    public void DescribesDraggedFiles()
    {
        Assert.Equal("", InputEngine.DescribeFiles([]));
        Assert.Equal("a.txt", InputEngine.DescribeFiles([@"C:\x\a.txt"]));
        Assert.Equal("a.txt และอีก 2 รายการ", InputEngine.DescribeFiles([@"C:\x\a.txt", @"C:\x\b", @"C:\x\c"]));
    }
}

public class ChannelTests
{
    internal static (SecureChannel A, SecureChannel B) Pair(string codeA, string codeB)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var client = new TcpClient();
        client.Connect((IPEndPoint)listener.LocalEndpoint);
        var server = listener.AcceptTcpClient();
        client.ReceiveTimeout = server.ReceiveTimeout = 5000;
        var a = Task.Run(() => new SecureChannel(client.GetStream(), codeA, true));
        var b = Task.Run(() => new SecureChannel(server.GetStream(), codeB, false));
        Task.WaitAll(a, b);
        return (a.Result, b.Result);
    }

    [Fact]
    public void RoundTripIgnoresCodeFormatting()
    {
        string code = SecureChannel.NewCode();
        var (a, b) = Pair(code, code.Replace("-", " ").ToLowerInvariant());
        for (byte i = 0; i < 3; i++)
        {
            a.Write([i, 2, 3]);
            a.Flush();
            Assert.Equal([i, 2, 3], b.Read());
        }
        b.Write([9]);
        b.Flush();
        Assert.Equal([9], a.Read());
    }

    [Fact]
    public void WrongCodeIsRejected()
    {
        var error = Assert.Throws<AggregateException>(() => Pair(SecureChannel.NewCode(), SecureChannel.NewCode()));
        Assert.All(error.InnerExceptions, e => Assert.IsAssignableFrom<CryptographicException>(e));
    }

    [Fact]
    public void CodeValidation()
    {
        Assert.True(SecureChannel.IsValidCode(SecureChannel.NewCode()));
        Assert.False(SecureChannel.IsValidCode("1234"));
    }
}

public sealed class FileTransferTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("MouseBridgeTests").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public async Task CopiesFoldersAndNeverOverwrites()
    {
        string source = Path.Combine(_root, "source"), target = Path.Combine(_root, "target");
        Directory.CreateDirectory(Path.Combine(source, "งาน", "empty"));
        Directory.CreateDirectory(target);
        byte[] big = RandomNumberGenerator.GetBytes(600_000);
        File.WriteAllBytes(Path.Combine(source, "งาน", "big.bin"), big);
        File.WriteAllText(Path.Combine(source, "note.txt"), "new");
        File.WriteAllText(Path.Combine(source, "zero.txt"), "");
        File.WriteAllText(Path.Combine(target, "note.txt"), "old");

        string code = SecureChannel.NewCode();
        var (a, b) = ChannelTests.Pair(code, code);
        var send = Task.Run(() => FileTransfer.Send(a, Directory.GetFileSystemEntries(source)));
        FileTransfer.Receive(b, target);
        await send;

        Assert.Equal(big, File.ReadAllBytes(Path.Combine(target, "งาน", "big.bin")));
        Assert.True(Directory.Exists(Path.Combine(target, "งาน", "empty")));
        Assert.Equal("", File.ReadAllText(Path.Combine(target, "zero.txt")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(target, "note.txt")));
        Assert.Equal("new", File.ReadAllText(Path.Combine(target, "note (2).txt")));
    }

    [Theory]
    [InlineData(@"..\evil.txt")]
    [InlineData(@"a\..\..\evil.txt")]
    [InlineData(@"C:\evil.txt")]
    [InlineData(@"\evil.txt")]
    [InlineData("a/../../evil.txt")]
    [InlineData("note.txt:stream")]
    [InlineData(".. ")]
    [InlineData("")]
    public void RejectsUnsafeNames(string name) =>
        Assert.Throws<InvalidDataException>(() => FileTransfer.Resolve(_root, name, []));
}
