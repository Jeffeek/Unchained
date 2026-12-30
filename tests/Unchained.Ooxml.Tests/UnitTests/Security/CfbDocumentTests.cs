using Shouldly;
using Unchained.Ooxml.Security;
using Xunit;

namespace Unchained.Ooxml.Tests.UnitTests.Security;

/// <summary>
///     Unit tests for <see cref="CfbDocument" /> — the minimal OLE Compound File Binary
///     reader/writer used by the OOXML encryption path. Exercises the class in isolation,
///     with no presentation document or processor involved.
/// </summary>
public sealed class CfbDocumentTests
{
    // A directory sector holds four entries and a mini FAT sector 128 mini sectors.
    [Theory]
    [InlineData(4, 100)]
    [InlineData(9, 100)]
    [InlineData(3, 4000)]
    [InlineData(40, 4000)]
    [InlineData(6, 100_000)]
    public void WriteRead_ManyStreams_RoundTrip(int count, int size)
    {
        var streams = Enumerable.Range(0, count)
            .Select(i =>
                {
                    var data = new byte[size + i];
                    new Random(i).NextBytes(data);
                    return (Name: $"Stream{i}", Data: data);
                }
            )
            .ToList();

        var read = CfbDocument.Read(CfbDocument.Write(streams));

        read.Count.ShouldBe(count);
        foreach (var (name, data) in streams)
            read[name].ShouldBe(data);
    }

    [Fact]
    public void WriteRead_SmallAndLargeStreams_RoundTrip()
    {
        var smallData = "<?xml version=\"1.0\"?><root>hello world</root>"u8.ToArray();
        var largeData = new byte[8192];
        new Random(42).NextBytes(largeData);

        var cfb = CfbDocument.Write(
            [
                (OoxmlTestConstants.EncryptionInfoStream, smallData),
                (OoxmlTestConstants.EncryptedPackageStream, largeData)
            ]
        );

        var streams = CfbDocument.Read(cfb);

        streams.ShouldContainKey(OoxmlTestConstants.EncryptionInfoStream);
        streams.ShouldContainKey(OoxmlTestConstants.EncryptedPackageStream);
        streams[OoxmlTestConstants.EncryptionInfoStream].ShouldBe(smallData);
        streams[OoxmlTestConstants.EncryptedPackageStream].ShouldBe(largeData);
    }

    [Fact]
    public void WriteRead_TwoSmallStreams_BothInMiniStream()
    {
        var data1 = "short"u8.ToArray();
        var data2 = "also short"u8.ToArray();

        var cfb = CfbDocument.Write([("A", data1), ("B", data2)]);
        var streams = CfbDocument.Read(cfb);

        streams.ShouldContainKey("A");
        streams.ShouldContainKey("B");
        streams["A"].ShouldBe(data1);
        streams["B"].ShouldBe(data2);
    }

    [Fact]
    public void WriteRead_SingleStream_RoundTrips()
    {
        var data = "single stream"u8.ToArray();
        var cfb = CfbDocument.Write([("OnlyOne", data)]);
        var streams = CfbDocument.Read(cfb);

        streams.ShouldContainKey("OnlyOne");
        streams["OnlyOne"].ShouldBe(data);
    }

    [Fact]
    public void WriteRead_EmptyStreamsList_RoundsTripWithNoEntries()
    {
        var cfb = CfbDocument.Write([]);
        var streams = CfbDocument.Read(cfb);
        streams.ShouldBeEmpty();
    }

    [Fact]
    public void WriteRead_VeryLargeStream_FullSectorPath()
    {
        // 8 KB — above 4096 cutoff, forces the full-sector code path, but small
        // enough to fit within a single FAT sector (the file size stays under 64 KB).
        var data = new byte[8192];
        new Random(42).NextBytes(data);

        var cfb = CfbDocument.Write([("BigStream", data)]);
        var streams = CfbDocument.Read(cfb);

        streams.ShouldContainKey("BigStream");
        streams["BigStream"].ShouldBe(data);
    }

    [Fact]
    public void WriteRead_StreamNameUnicode_RoundsTrip()
    {
        var data = "unicode"u8.ToArray();
        var cfb = CfbDocument.Write([("données", data)]);
        var streams = CfbDocument.Read(cfb);

        streams.ShouldContainKey("données");
        streams["données"].ShouldBe(data);
    }

    // 70 KB needs a second FAT sector; 8 MB needs more FAT sectors than the header can list.
    [Theory]
    [InlineData(70_000)]
    [InlineData(8_000_000)]
    public void WriteRead_StreamLargerThanOneFatSector_RoundTrips(int size)
    {
        var info = "info"u8.ToArray();
        var data = new byte[size];
        new Random(42).NextBytes(data);

        var streams = CfbDocument.Read(CfbDocument.Write([(OoxmlTestConstants.EncryptionInfoStream, info), (OoxmlTestConstants.EncryptedPackageStream, data)]));

        streams[OoxmlTestConstants.EncryptionInfoStream].ShouldBe(info);
        streams[OoxmlTestConstants.EncryptedPackageStream].ShouldBe(data);
    }

    // [MS-CFB] orders the names of a storage by length first; PowerPoint does not find a stream that is out of order.
    [Fact]
    public void Write_OrdersTheDirectoryByNameLength()
    {
        var cfb = CfbDocument.Write([(OoxmlTestConstants.EncryptedPackageStream, new byte[5000]), (OoxmlTestConstants.EncryptionInfoStream, [1])]);

        // The directory is in sector 2. The root's child is the first name in order, and the others are on its right.
        const int directory = 512 * 3;
        var first = BitConverter.ToInt32(cfb, directory + 76);
        var second = BitConverter.ToInt32(cfb, directory + (first * 128) + 72);
        Name(first).ShouldBe(OoxmlTestConstants.EncryptionInfoStream);
        Name(second).ShouldBe(OoxmlTestConstants.EncryptedPackageStream);

        string Name(int entry) => System.Text.Encoding.Unicode.GetString(cfb, directory + (entry * 128), BitConverter.ToUInt16(cfb, directory + (entry * 128) + 64) - 2);
    }
}
