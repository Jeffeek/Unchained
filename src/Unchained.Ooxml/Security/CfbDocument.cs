using System.Buffers.Binary;
using System.Text;

namespace Unchained.Ooxml.Security;

/// <summary>
///     Minimal OLE Compound File Binary (CFB) reader/writer, tailored for the
///     OOXML encryption use-case where the file always contains exactly two streams:
///     <c>EncryptionInfo</c> and <c>EncryptedPackage</c>.
///     Implements the 512-byte-sector (version 3) CFB layout per [MS-CFB].
/// </summary>
public static class CfbDocument
{
    private const int SectorSize = 512;
    private const int MiniSectorSize = 64;
    private const int MiniStreamCutoff = 4096;
    private const int DirEntrySize = 128;
    private const int DirsPerSector = SectorSize / DirEntrySize; // 4
    private const int FatEntriesPerSector = SectorSize / 4;      // 128
    private const int HeaderDifatEntries = 109;
    private const int DifatEntriesPerSector = FatEntriesPerSector - 1; // the last one is the next DIFAT sector

    // Special sector/stream values (stored as signed int; these are unsigned sentinel values)
    private const int FreeSect = unchecked((int)0xFFFFFFFF);   // -1
    private const int EndOfChain = unchecked((int)0xFFFFFFFE); // -2
    private const int FatSect = unchecked((int)0xFFFFFFFD);    // -3
    private const int DifSect = unchecked((int)0xFFFFFFFC);    // -4
    private const int NoStream = unchecked((int)0xFFFFFFFF);   // -1 (same as FreeSect)
    // CFB magic bytes (8)
    internal static readonly byte[] Magic =
        [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

    // ── Read ──────────────────────────────────────────────────────────────────

    /// <summary>
    ///     Opens a CFB byte array and returns a dictionary of stream names → bytes.
    ///     Only streams in the root storage are returned.
    /// </summary>
    public static Dictionary<string, byte[]> Read(byte[] data)
    {
        if (data.Length < SectorSize)
            ThrowInvalid("File too small");
        for (var i = 0; i < Magic.Length; i++)
        {
            if (data[i] != Magic[i])
                ThrowInvalid("Missing CFB magic bytes");
        }

        var sectorSize = 1 << BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(30));
        var miniSectorSize = 1 << BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(32));
        var numFatSectors = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(44));
        var firstDirSector = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(48));
        var miniStreamCutoff = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(56));
        var firstMiniFatSector = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(60));

        // Build FAT from DIFAT
        var fat = BuildFat(data, numFatSectors, sectorSize);

        // Build mini-FAT
        var miniFat = BuildMiniFat(data, firstMiniFatSector, fat, sectorSize);

        // Read directory
        var dirEntries = ReadDirectory(data, firstDirSector, fat, sectorSize);

        if (dirEntries.Count == 0)
            ThrowInvalid("Empty directory");
        var rootEntry = dirEntries[0];

        // Read mini-stream container (from root entry)
        byte[]? miniStream = null;
        if (rootEntry.Size > 0 && rootEntry.StartSector != EndOfChain)
        {
            var chain = FollowChain(fat, rootEntry.StartSector);
            miniStream = ReadChain(data, chain, SectorSize, sectorSize, (int)rootEntry.Size);
        }

        var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

        // Extract each non-root stream
        for (var i = 1; i < dirEntries.Count; i++)
        {
            var entry = dirEntries[i];
            if (entry.ObjectType != 2 || string.IsNullOrEmpty(entry.Name))
                continue;

            byte[] streamBytes;
            if ((long)entry.Size < miniStreamCutoff && miniStream != null)
            {
                // Small stream in mini-stream
                var chain = FollowChain(miniFat, entry.StartSector);
                streamBytes = ReadChain(miniStream, chain, 0, miniSectorSize, (int)entry.Size);
            }
            else
            {
                // Large stream in full sectors
                var chain = FollowChain(fat, entry.StartSector);
                streamBytes = ReadChain(data, chain, SectorSize, sectorSize, (int)entry.Size);
            }

            result[entry.Name] = streamBytes;
        }

        return result;
    }

    private static int[] BuildFat(byte[] data, int numFatSectors, int sectorSize)
    {
        var fatSectors = new List<int>();

        // The DIFAT lists the FAT sectors: the first 109 in the header, the rest in a chain of DIFAT sectors.
        for (var i = 0; i < HeaderDifatEntries && i < numFatSectors; i++)
        {
            var s = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(76 + (i * 4)));
            if (s is FreeSect or EndOfChain or < 0)
                break;

            fatSectors.Add(s);
        }

        var next = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(68));
        var entriesPerSector = (sectorSize / 4) - 1;
        while (next >= 0 && fatSectors.Count < numFatSectors)
        {
            var offset = SectorOffset(next, sectorSize);
            for (var i = 0; i < entriesPerSector && fatSectors.Count < numFatSectors; i++)
                fatSectors.Add(BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset + (i * 4))));
            next = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset + (entriesPerSector * 4)));
        }

        return ReadSectorInts(data, fatSectors, sectorSize);
    }

    private static int[] BuildMiniFat(
        byte[] data,
        int firstMiniFatSector,
        IReadOnlyList<int> fat,
        int sectorSize
    )
    {
        if (firstMiniFatSector is FreeSect or EndOfChain or < 0)
            return [];

        return ReadSectorInts(data, FollowChain(fat, firstMiniFatSector), sectorSize);
    }

    /// <summary>Reads every 32-bit entry of the given sectors, in order.</summary>
    private static int[] ReadSectorInts(byte[] data, List<int> sectors, int sectorSize)
    {
        var entries = new List<int>();
        foreach (var offset in sectors.Select(sector => SectorOffset(sector, sectorSize)))
        {
            for (var i = 0; i < sectorSize / 4; i++)
                entries.Add(BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset + (i * 4))));
        }

        return [.. entries];
    }

    private static List<DirEntry> ReadDirectory(
        byte[] data,
        int firstDirSector,
        IReadOnlyList<int> fat,
        int sectorSize
    )
    {
        var entries = new List<DirEntry>();
        var chain = FollowChain(fat, firstDirSector);
        foreach (var offset in chain.Select(sector => SectorOffset(sector, sectorSize)))
        {
            for (var i = 0; i < DirsPerSector; i++)
            {
                var e = ParseDirEntry(data, offset + (i * DirEntrySize));
                entries.Add(e);
            }
        }

        return entries;
    }

    private static DirEntry ParseDirEntry(byte[] data, int offset)
    {
        var nameLen = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset + 64));
        var name = nameLen > 2
            ? Encoding.Unicode.GetString(data, offset, nameLen - 2).TrimEnd('\0')
            : string.Empty;
        return new DirEntry
        {
            Name = name,
            ObjectType = data[offset + 66],
            StartSector = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset + 116)),
            Size = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(offset + 120))
        };
    }

    private static List<int> FollowChain(IReadOnlyList<int> fat, int start)
    {
        var chain = new List<int>();
        var current = start;
        while (current >= 0 && current < fat.Count)
        {
            chain.Add(current);
            current = fat[current];
            if (chain.Count > fat.Count)
                break; // cycle guard
        }

        return chain;
    }

    // Regular sectors start after the 512-byte header (baseOffset = SectorSize); mini sectors at 0.
    private static byte[] ReadChain(
        byte[] source,
        List<int> chain,
        int baseOffset,
        int sectorSize,
        int size
    )
    {
        var result = new byte[size];
        var written = 0;
        foreach (var sector in chain)
        {
            var offset = baseOffset + (sector * sectorSize);
            var toCopy = Math.Min(sectorSize, size - written);
            Array.Copy(source, offset, result, written, toCopy);
            written += toCopy;
            if (written >= size)
                break;
        }

        return result;
    }

    private static int SectorOffset(int sector, int sectorSize) => SectorSize + (sector * sectorSize);

    // ── Write ─────────────────────────────────────────────────────────────────

    /// <summary>
    ///     Creates a CFB byte array containing the specified named streams.
    ///     Streams below <see cref="MiniStreamCutoff" /> bytes go into the mini-stream;
    ///     all others use full sectors.
    /// </summary>
    public static byte[] Write(IReadOnlyList<(string name, byte[] data)> streams)
    {
        // Separate mini-stream and large streams
        var miniEntries = new List<(string name, byte[] data)>();
        var largeEntries = new List<(string name, byte[] data)>();
        foreach (var (name, data) in streams)
        {
            if (data.Length < MiniStreamCutoff)
                miniEntries.Add((name, data));
            else
                largeEntries.Add((name, data));
        }

        // Calculate mini-stream layout
        var miniSectors = new List<(int startMiniSector, int size)>();
        var totalMiniBytes = 0;
        foreach (var (_, data) in miniEntries)
        {
            var start = totalMiniBytes / MiniSectorSize;
            miniSectors.Add((start, data.Length));
            totalMiniBytes += Pad(data.Length, MiniSectorSize);
        }

        // Sector layout: the first FAT sector, the mini FAT, the directory, the mini-stream container, the large
        // streams, and the further FAT and DIFAT sectors.
        var miniFatSectorCount = Sectors(totalMiniBytes / MiniSectorSize * sizeof(int));
        var firstDirSector = 1 + miniFatSectorCount;
        var firstMiniSector = firstDirSector + Sectors((streams.Count + 1) * DirEntrySize);
        var miniContainerSectors = Sectors(totalMiniBytes);

        // Large stream sector allocations
        var largeSectorStarts = new List<int>();
        var largeSectorCounts = new List<int>();

        var nextSector = firstMiniSector + miniContainerSectors;
        foreach (var (_, data) in largeEntries)
        {
            var n = Sectors(data.Length);
            largeSectorStarts.Add(nextSector);
            largeSectorCounts.Add(n);
            nextSector += n;
        }

        // Sector 0 is the first FAT sector; further FAT sectors and the DIFAT sectors follow the streams.
        // Both have to cover themselves, so their numbers are found by growing them until everything fits.
        var fatSectorCount = 1;
        var difatSectorCount = 0;
        while (true)
        {
            var total = nextSector + fatSectorCount - 1 + difatSectorCount;
            var fat = (total + FatEntriesPerSector - 1) / FatEntriesPerSector;
            var difat = (Math.Max(0, fat - HeaderDifatEntries) + DifatEntriesPerSector - 1) / DifatEntriesPerSector;
            if (fat == fatSectorCount && difat == difatSectorCount)
                break;

            (fatSectorCount, difatSectorCount) = (fat, difat);
        }

        var fatSectors = new int[fatSectorCount];
        for (var i = 1; i < fatSectorCount; i++)
            fatSectors[i] = nextSector + i - 1;
        var firstDifatSector = nextSector + fatSectorCount - 1;

        // Build the byte array
        var totalSectors = firstDifatSector + difatSectorCount;
        var totalFileSize = SectorSize + (totalSectors * SectorSize);
        var result = new byte[totalFileSize];

        WriteHeader(result, fatSectors, firstDifatSector, difatSectorCount, firstDirSector, miniFatSectorCount);
        WriteDifat(result, fatSectors, firstDifatSector, difatSectorCount);
        (int Start, int Count)[] chains =
        [
            (1, miniFatSectorCount),
            (firstDirSector, firstMiniSector - firstDirSector),
            (firstMiniSector, miniContainerSectors),
            .. largeSectorStarts.Zip(largeSectorCounts)
        ];
        WriteFat(result, fatSectors, firstDifatSector, difatSectorCount, chains);
        if (miniFatSectorCount > 0)
            WriteMiniFat(result.AsSpan(SectorOffset(1, SectorSize), miniFatSectorCount * SectorSize), miniEntries);
        WriteDirectory(
            result.AsSpan(SectorOffset(firstDirSector, SectorSize), (firstMiniSector - firstDirSector) * SectorSize),
            miniEntries,
            largeEntries,
            miniSectors,
            largeSectorStarts,
            totalMiniBytes > 0 ? firstMiniSector : EndOfChain,
            totalMiniBytes
        );
        WriteMiniStreamContainer(result.AsSpan(SectorOffset(firstMiniSector, SectorSize)), miniEntries);
        WriteLargeStreams(result, largeEntries, largeSectorStarts);

        return result;
    }

    private static void WriteHeader(byte[] buf, int[] fatSectors, int firstDifatSector, int difatSectorCount, int firstDirSector, int miniFatSectorCount)
    {
        Magic.CopyTo(buf, 0);
        // CLSID (16 zeros already)
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(24), 0x003E); // minor ver
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(26), 0x0003); // major ver (v3)
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(28), 0xFFFE); // byte order LE
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(30), 0x0009); // sector size = 2^9 = 512
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(32), 0x0006); // mini-sector = 2^6 = 64
        // reserved: 6 bytes zeros
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(40), 0); // num dir sectors (0 for v3)
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(44), fatSectors.Length);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(48), firstDirSector);
        // transaction sig: 0
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(56), MiniStreamCutoff);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(60), miniFatSectorCount > 0 ? 1 : EndOfChain); // first miniFAT sector
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(64), miniFatSectorCount);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(68), difatSectorCount > 0 ? firstDifatSector : EndOfChain);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(72), difatSectorCount);

        for (var i = 0; i < HeaderDifatEntries; i++)
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(76 + (i * 4)), i < fatSectors.Length ? fatSectors[i] : FreeSect);
    }

    private static void WriteDifat(byte[] buf, int[] fatSectors, int firstDifatSector, int difatSectorCount)
    {
        var index = HeaderDifatEntries;
        for (var sector = 0; sector < difatSectorCount; sector++)
        {
            var offset = SectorOffset(firstDifatSector + sector, SectorSize);
            for (var i = 0; i < DifatEntriesPerSector; i++, index++)
                BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(offset + (i * 4)), index < fatSectors.Length ? fatSectors[index] : FreeSect);
            BinaryPrimitives.WriteInt32LittleEndian(
                buf.AsSpan(offset + (DifatEntriesPerSector * 4)),
                sector == difatSectorCount - 1 ? EndOfChain : firstDifatSector + sector + 1
            );
        }
    }

    private static void WriteFat(
        byte[] buf,
        int[] fatSectors,
        int firstDifatSector,
        int difatSectorCount,
        IEnumerable<(int Start, int Count)> chains
    )
    {
        // Fill all entries with FREESECT
        foreach (var sector in fatSectors)
            buf.AsSpan(SectorOffset(sector, SectorSize), SectorSize).Fill(0xFF);

        foreach (var sector in fatSectors)
            WriteFatEntry(sector, FatSect);
        for (var i = 0; i < difatSectorCount; i++)
            WriteFatEntry(firstDifatSector + i, DifSect);

        foreach (var (start, count) in chains)
        {
            for (var i = 0; i < count; i++)
                WriteFatEntry(start + i, i == count - 1 ? EndOfChain : start + i + 1);
        }

        return;

        void WriteFatEntry(int sector, int value) =>
            BinaryPrimitives.WriteInt32LittleEndian(
                buf.AsSpan(SectorOffset(fatSectors[sector / FatEntriesPerSector], SectorSize) + (sector % FatEntriesPerSector * 4)),
                value
            );
    }

    private static void WriteMiniFat(Span<byte> miniFat, IEnumerable<(string name, byte[] data)> miniEntries)
    {
        miniFat.Fill(0xFF); // FREESECT

        var miniSectorIdx = 0;
        foreach (var (_, data) in miniEntries)
        {
            var count = Pad(data.Length, MiniSectorSize) / MiniSectorSize;
            for (var i = 0; i < count; i++)
            {
                var isLast = i == count - 1;
                BinaryPrimitives.WriteInt32LittleEndian(
                    miniFat[(miniSectorIdx * 4)..],
                    isLast ? EndOfChain : miniSectorIdx + 1
                );
                miniSectorIdx++;
            }
        }
    }

    private static void WriteDirectory(
        Span<byte> directory,
        IReadOnlyList<(string name, byte[] data)> miniEntries,
        IReadOnlyList<(string name, byte[] data)> largeEntries,
        IReadOnlyList<(int startMiniSector, int size)> miniSectors,
        IReadOnlyList<int> largeSectorStarts,
        int miniStreamStart,
        int totalMiniBytes
    )
    {
        // A free entry has no siblings or child.
        for (var offset = 0; offset < directory.Length; offset += DirEntrySize)
            directory.Slice(offset + 68, 12).Fill(0xFF);

        var all = new List<(string name, int start, int size)>();
        for (var i = 0; i < miniEntries.Count; i++)
        {
            var (name, data) = miniEntries[i];
            all.Add((name, miniSectors[i].startMiniSector, data.Length));
        }

        for (var i = 0; i < largeEntries.Count; i++)
        {
            var (name, data) = largeEntries[i];
            all.Add((name, largeSectorStarts[i], data.Length));
        }

        // The root's subtree is a chain of right siblings, ordered as [MS-CFB] §2.6.4 orders names:
        // the shorter one first, then by the upper-case characters.
        var sorted = all
            .Select(static (entry, idx) => (entry, idx: idx + 1)) // entry 0 = root
            .OrderBy(static x => x.entry.name.Length)
            .ThenBy(static x => x.entry.name.ToUpperInvariant(), StringComparer.Ordinal)
            .ToList();

        var rightSibling = new int[all.Count + 1];
        Array.Fill(rightSibling, NoStream);
        for (var i = 0; i < sorted.Count - 1; i++)
            rightSibling[sorted[i].idx] = sorted[i + 1].idx;

        // Root entry (entry 0)
        var rootChild = sorted.Count > 0 ? sorted[0].idx : NoStream;
        WriteDirEntry(
            directory,
            0,
            "Root Entry",
            5, // root storage
            1, // black
            NoStream,
            NoStream,
            rootChild,
            miniStreamStart,
            (ulong)Pad(totalMiniBytes, SectorSize)
        );

        // Stream entries
        for (var i = 0; i < all.Count; i++)
        {
            var (name, start, size) = all[i];
            WriteDirEntry(
                directory,
                i + 1,
                name,
                2, // stream
                1, // black
                NoStream,
                rightSibling[i + 1],
                NoStream,
                start,
                (ulong)size
            );
        }
    }

    private static void WriteDirEntry(
        Span<byte> directory,
        int index,
        string name,
        byte objectType,
        byte color,
        int left,
        int right,
        int child,
        int startSector,
        ulong size
    )
    {
        var entry = directory.Slice(index * DirEntrySize, DirEntrySize);

        if (name.Length > 0)
        {
            var nameBytes = Encoding.Unicode.GetBytes(name + '\0');
            var nameLen = Math.Min(nameBytes.Length, 64);
            nameBytes.AsSpan(0, nameLen).CopyTo(entry);
            BinaryPrimitives.WriteUInt16LittleEndian(entry[64..], (ushort)nameLen);
        }

        entry[66] = objectType;
        entry[67] = color;
        BinaryPrimitives.WriteInt32LittleEndian(entry[68..], left);
        BinaryPrimitives.WriteInt32LittleEndian(entry[72..], right);
        BinaryPrimitives.WriteInt32LittleEndian(entry[76..], child);
        // CLSID (16 bytes, zeros)
        BinaryPrimitives.WriteInt32LittleEndian(entry[116..], startSector);
        BinaryPrimitives.WriteUInt64LittleEndian(entry[120..], size);
    }

    private static void WriteMiniStreamContainer(
        Span<byte> container,
        IEnumerable<(string name, byte[] data)> miniEntries
    )
    {
        var writePos = 0;

        foreach (var (_, data) in miniEntries)
        {
            var paddedLen = Pad(data.Length, MiniSectorSize);
            data.CopyTo(container[writePos..]);
            writePos += paddedLen;
        }
    }

    private static void WriteLargeStreams(
        byte[] buf,
        IReadOnlyList<(string name, byte[] data)> largeEntries,
        IReadOnlyList<int> largeSectorStarts
    )
    {
        for (var i = 0; i < largeEntries.Count; i++)
        {
            var (_, data) = largeEntries[i];
            var startSector = largeSectorStarts[i];
            var destOffset = SectorSize + (startSector * SectorSize);
            data.CopyTo(buf, destOffset);
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static int Pad(int value, int boundary) =>
        value == 0 ? 0 : (value + boundary - 1) / boundary * boundary;

    private static int Sectors(int byteCount) =>
        (byteCount + SectorSize - 1) / SectorSize;

    private static void ThrowInvalid(string reason) =>
        throw new OoXmlException($"Invalid OLE Compound File: {reason}.");

    private sealed class DirEntry
    {
        public string Name { get; init; } = string.Empty;
        public byte ObjectType { get; init; }
        public int StartSector { get; init; }
        public ulong Size { get; init; }
    }
}
