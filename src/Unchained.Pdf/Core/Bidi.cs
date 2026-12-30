using System.IO.Compression;
using System.Text;

namespace Unchained.Pdf.Core;

/// <summary>
///     The Unicode Bidirectional Algorithm (UAX #9) for one paragraph. Rule L4, the mirroring of characters, is left to
///     the text shaper, which gets every run with its direction.
/// </summary>
internal static class Bidi
{
    private const int MaxDepth = 125;
    private const int MaxOpenBrackets = 63;

    // The order of the classes in the resource.
    private enum Kind : byte { L, R, AL, EN, ES, ET, AN, CS, NSM, BN, B, S, WS, ON, LRE, LRO, RLE, RLO, PDF, LRI, RLI, FSI, PDI }

    private static readonly Lazy<Tables> Data = new(Read);

    private sealed record Tables(int[] Starts, Kind[] Kinds, Dictionary<int, (int Partner, bool Opens)> Brackets);

    /// <summary>A paragraph with the embedding level of each of its characters.</summary>
    internal sealed class Paragraph
    {
        private readonly Kind[] _kinds; // per UTF-16 unit
        private readonly byte[] _levels;

        internal Paragraph(string text, byte level, int[] kinds, byte[] levels)
        {
            Text = text;
            Level = level;
            _kinds = Array.ConvertAll(kinds, static k => (Kind)k);
            _levels = levels;
        }

        internal string Text { get; }

        /// <summary>0 for left to right, 1 for right to left.</summary>
        internal byte Level { get; }

        /// <summary>The runs of one line from left to right (rules L1 and L2). The text of a run is in logical order.</summary>
        internal byte[] LineLevels(int start, int length)
        {
            // L1: separators, and white space before them and at the end of the line, go back to the paragraph level.
            var levels = _levels.AsSpan(start, length).ToArray();
            var isTrailing = true;
            for (var i = length - 1; i >= 0; i--)
            {
                var kind = _kinds[start + i];
                if (kind is Kind.B or Kind.S)
                    (levels[i], isTrailing) = (Level, true);
                else if (isTrailing && (kind is Kind.WS or Kind.LRI or Kind.RLI or Kind.FSI or Kind.PDI || IsRemoved(kind)))
                    levels[i] = Level;
                else
                    isTrailing = false;
            }

            return levels;
        }

        internal List<(int Start, int Length, bool IsRightToLeft)> Runs(int start, int length)
        {
            var levels = LineLevels(start, length);
            var runs = new List<(int Start, int Length, int Level)>();
            for (var i = 0; i < length;)
            {
                var end = i + 1;
                while (end < length && levels[end] == levels[i])
                    end++;
                runs.Add((start + i, end - i, levels[i]));
                i = end;
            }

            // L2: from the highest level down to the lowest odd one, sequences at that level or higher are reversed.
            var (highest, lowest) = runs.Count == 0 ? (0, 1) : (runs.Max(static r => r.Level), runs.Min(static r => r.Level) | 1);
            for (var level = highest; level >= lowest; level--)
            {
                for (var i = 0; i < runs.Count; i++)
                {
                    var end = i;
                    while (end < runs.Count && runs[end].Level >= level)
                        end++;
                    if (end == i)
                        continue;
                    runs.Reverse(i, end - i);
                    i = end;
                }
            }

            return runs.ConvertAll(static r => (r.Start, r.Length, (r.Level & 1) != 0));
        }
    }

    /// <summary>Rules P1 to I2. Without a <paramref name="level" />, the first strong character sets the direction.</summary>
    internal static Paragraph Resolve(string text, byte? level = null)
    {
        var points = text.EnumerateRunes().ToArray();
        var original = Array.ConvertAll(points, static r => KindOf(r.Value));
        var match = MatchIsolates(original);
        var paragraph = level ?? FirstStrong(original, match, 0, original.Length);

        var kinds = (Kind[])original.Clone();
        var levels = ResolveExplicit(original, match, paragraph, kinds);
        var resolved = (byte[])levels.Clone();
        foreach (var (sequence, sos, eos) in Sequences(original, match, levels, paragraph))
        {
            var run = Array.ConvertAll(sequence, i => kinds[i]);
            var embedding = (levels[sequence[0]] & 1) == 0 ? Kind.L : Kind.R;
            ResolveWeak(original, sequence, run, sos);
            ResolveBrackets(points, original, sequence, run, sos, embedding);
            ResolveNeutral(run, sos, eos, embedding);
            for (var k = 0; k < run.Length; k++) // I1, I2
            {
                var i = sequence[k];
                resolved[i] = (byte)(levels[i] + ((levels[i] & 1) == 0 ? run[k] switch { Kind.R => 1, Kind.AN or Kind.EN => 2, _ => 0 } : run[k] is Kind.L or Kind.EN or Kind.AN ? 1 : 0));
            }
        }

        var unitKinds = new int[text.Length];
        var unitLevels = new byte[text.Length];
        for (int i = 0, at = 0; i < points.Length; at += points[i++].Utf16SequenceLength)
        {
            // X9: what is removed goes with the character before it.
            if (IsRemoved(original[i]))
                resolved[i] = i > 0 ? resolved[i - 1] : paragraph;
            for (var unit = at; unit < at + points[i].Utf16SequenceLength; unit++)
                (unitKinds[unit], unitLevels[unit]) = ((int)original[i], resolved[i]);
        }

        return new Paragraph(text, paragraph, unitKinds, unitLevels);
    }

    private static bool IsRemoved(Kind kind) => kind is Kind.BN or Kind.LRE or Kind.LRO or Kind.RLE or Kind.RLO or Kind.PDF;

    private static bool IsInitiator(Kind kind) => kind is Kind.LRI or Kind.RLI or Kind.FSI;

    // BD9: the PDI of each isolate initiator and back, or -1.
    private static int[] MatchIsolates(Kind[] kinds)
    {
        var match = new int[kinds.Length];
        Array.Fill(match, -1);
        var open = new Stack<int>();
        for (var i = 0; i < kinds.Length; i++)
        {
            if (IsInitiator(kinds[i]))
                open.Push(i);
            else if (kinds[i] == Kind.PDI && open.TryPop(out var initiator))
                (match[initiator], match[i]) = (i, initiator);
        }

        return match;
    }

    // P2, P3: isolates are skipped.
    private static byte FirstStrong(Kind[] kinds, int[] match, int from, int to)
    {
        for (var i = from; i < to; i++)
        {
            if (kinds[i] is Kind.L or Kind.R or Kind.AL)
                return kinds[i] == Kind.L ? (byte)0 : (byte)1;
            if (IsInitiator(kinds[i]))
                i = match[i] < 0 ? to : match[i];
        }

        return 0;
    }

    // X1 to X8: embeddings, overrides and isolates.
    private static byte[] ResolveExplicit(Kind[] original, int[] match, byte paragraph, Kind[] kinds)
    {
        var levels = new byte[original.Length];
        var stack = new Stack<(int Level, Kind? Override, bool IsIsolate)>();
        stack.Push((paragraph, null, false));
        var (overflowIsolates, overflowEmbeddings, validIsolates) = (0, 0, 0);
        for (var i = 0; i < original.Length; i++)
        {
            var kind = original[i];
            if (kind == Kind.PDI)
            {
                if (overflowIsolates > 0)
                    overflowIsolates--;
                else if (validIsolates > 0)
                {
                    overflowEmbeddings = 0;
                    while (!stack.Peek().IsIsolate)
                        _ = stack.Pop();
                    _ = stack.Pop();
                    validIsolates--;
                }
            }

            var (current, forced, isIsolate) = stack.Peek();
            levels[i] = kind == Kind.B ? paragraph : (byte)current;
            if (forced is { } direction && kind is not (Kind.B or Kind.BN))
                kinds[i] = direction;

            if (kind is Kind.RLE or Kind.LRE or Kind.RLO or Kind.LRO || IsInitiator(kind))
            {
                var isRightToLeft = kind is Kind.RLE or Kind.RLO or Kind.RLI ||
                                    (kind == Kind.FSI && FirstStrong(original, match, i + 1, match[i] < 0 ? original.Length : match[i]) == 1);
                var next = isRightToLeft ? (current + 1) | 1 : (current + 2) & ~1;
                if (next <= MaxDepth && overflowIsolates == 0 && overflowEmbeddings == 0)
                {
                    validIsolates += IsInitiator(kind) ? 1 : 0;
                    stack.Push((next, kind switch { Kind.RLO => Kind.R, Kind.LRO => Kind.L, _ => null }, IsInitiator(kind)));
                }
                else if (IsInitiator(kind))
                    overflowIsolates++;
                else if (overflowIsolates == 0)
                    overflowEmbeddings++;
            }
            else if (kind == Kind.PDF && overflowIsolates == 0)
            {
                if (overflowEmbeddings > 0)
                    overflowEmbeddings--;
                else if (!isIsolate && stack.Count > 1)
                    _ = stack.Pop();
            }
        }

        return levels;
    }

    // X10: the isolating run sequences, each with the direction before (sos) and after it (eos).
    private static IEnumerable<(int[] Sequence, Kind Sos, Kind Eos)> Sequences(Kind[] original, int[] match, byte[] levels, byte paragraph)
    {
        var kept = Enumerable.Range(0, original.Length).Where(i => !IsRemoved(original[i])).ToArray();
        var runs = new Dictionary<int, (int From, int To)>(); // by the first character, as indexes into kept
        for (var from = 0; from < kept.Length;)
        {
            var to = from + 1;
            while (to < kept.Length && levels[kept[to]] == levels[kept[from]])
                to++;
            runs[kept[from]] = (from, to);
            from = to;
        }

        foreach (var (first, run) in runs)
        {
            if (original[first] == Kind.PDI && match[first] >= 0)
                continue; // part of the sequence of its initiator

            var sequence = new List<int>(kept[run.From..run.To]);
            var end = run.To;
            while (IsInitiator(original[sequence[^1]]) && match[sequence[^1]] >= 0 && runs.TryGetValue(match[sequence[^1]], out var next))
            {
                sequence.AddRange(kept[next.From..next.To]);
                end = next.To;
            }

            var level = levels[first];
            var before = run.From > 0 ? levels[kept[run.From - 1]] : paragraph;
            var after = end < kept.Length && !IsInitiator(original[sequence[^1]]) ? levels[kept[end]] : paragraph;
            yield return ([.. sequence], (Math.Max(level, before) & 1) == 0 ? Kind.L : Kind.R, (Math.Max(level, after) & 1) == 0 ? Kind.L : Kind.R);
        }
    }

    // W1 to W7.
    private static void ResolveWeak(Kind[] original, int[] sequence, Kind[] run, Kind sos)
    {
        for (var k = 0; k < run.Length; k++)
        {
            if (run[k] == Kind.NSM)
                run[k] = k == 0 ? sos : IsInitiator(original[sequence[k - 1]]) || original[sequence[k - 1]] == Kind.PDI ? Kind.ON : run[k - 1];
        }

        var strong = sos;
        for (var k = 0; k < run.Length; k++)
        {
            if (run[k] is Kind.L or Kind.R or Kind.AL)
                strong = run[k];
            else if (run[k] == Kind.EN && strong == Kind.AL)
                run[k] = Kind.AN;
        }

        for (var k = 0; k < run.Length; k++)
        {
            if (run[k] == Kind.AL)
                run[k] = Kind.R;
        }

        for (var k = 1; k + 1 < run.Length; k++)
        {
            if (run[k] == Kind.ES && run[k - 1] == Kind.EN && run[k + 1] == Kind.EN)
                run[k] = Kind.EN;
            else if (run[k] == Kind.CS && run[k - 1] == run[k + 1] && run[k - 1] is Kind.EN or Kind.AN)
                run[k] = run[k - 1];
        }

        for (var k = 0; k < run.Length; k++)
        {
            if (run[k] != Kind.ET)
                continue;

            var end = k + 1;
            while (end < run.Length && run[end] == Kind.ET)
                end++;
            if ((k > 0 && run[k - 1] == Kind.EN) || (end < run.Length && run[end] == Kind.EN))
                run.AsSpan(k, end - k).Fill(Kind.EN);
            k = end - 1;
        }

        strong = sos;
        for (var k = 0; k < run.Length; k++)
        {
            if (run[k] is Kind.ES or Kind.ET or Kind.CS)
                run[k] = Kind.ON;
            else if (run[k] is Kind.L or Kind.R)
                strong = run[k];
            else if (run[k] == Kind.EN && strong == Kind.L)
                run[k] = Kind.L;
        }
    }

    // Numbers count as right to left for the neutral characters around them.
    private static Kind? Strong(Kind kind) => kind switch { Kind.L => Kind.L, Kind.R or Kind.EN or Kind.AN => Kind.R, _ => null };

    // N0: a pair of brackets takes one direction (BD16).
    private static void ResolveBrackets(Rune[] points, Kind[] original, int[] sequence, Kind[] run, Kind sos, Kind embedding)
    {
        var brackets = Data.Value.Brackets;
        var open = new List<(int Closer, int At)>();
        var pairs = new List<(int Open, int Close)>();
        for (var k = 0; k < run.Length; k++)
        {
            var code = points[sequence[k]].Value;
            if (run[k] != Kind.ON || !brackets.TryGetValue(code, out var bracket))
                continue;

            if (bracket.Opens)
            {
                if (open.Count == MaxOpenBrackets)
                    break;
                open.Add((Canonical(bracket.Partner), k));
            }
            else if (open.FindLastIndex(o => o.Closer == Canonical(code)) is var index and >= 0)
            {
                pairs.Add((open[index].At, k));
                open.RemoveRange(index, open.Count - index);
            }
        }

        foreach (var (from, to) in pairs.OrderBy(static p => p.Open))
        {
            Kind? direction = null;
            for (var k = from + 1; k < to && direction != embedding; k++)
                direction = Strong(run[k]) ?? direction;
            if (direction is null)
                continue;

            if (direction != embedding)
            {
                // The other direction holds only when the text before the pair has it too.
                var context = sos;
                for (var k = from - 1; k >= 0; k--)
                {
                    if (Strong(run[k]) is not { } found)
                        continue;
                    context = found;
                    break;
                }

                direction = context == direction ? direction : embedding;
            }

            foreach (var bracket in (ReadOnlySpan<int>)[from, to])
            {
                run[bracket] = direction.Value;
                for (var k = bracket + 1; k < run.Length && original[sequence[k]] == Kind.NSM; k++)
                    run[k] = direction.Value;
            }
        }

        // U+232A and U+3009 are the same bracket.
        static int Canonical(int code) => code == 0x232A ? 0x3009 : code;
    }

    // N1, N2: neutral characters between two of one direction take it, the others the embedding direction.
    private static void ResolveNeutral(Kind[] run, Kind sos, Kind eos, Kind embedding)
    {
        for (var k = 0; k < run.Length; k++)
        {
            if (!IsNeutral(run[k]))
                continue;

            var end = k + 1;
            while (end < run.Length && IsNeutral(run[end]))
                end++;
            var before = k == 0 ? sos : Strong(run[k - 1]);
            var after = end == run.Length ? eos : Strong(run[end]);
            run.AsSpan(k, end - k).Fill(before == after && before is { } same ? same : embedding);
            k = end - 1;
        }

        static bool IsNeutral(Kind kind) => kind is Kind.B or Kind.S or Kind.WS or Kind.ON or Kind.LRI or Kind.RLI or Kind.FSI or Kind.PDI;
    }

    private static Kind KindOf(int code)
    {
        var index = Array.BinarySearch(Data.Value.Starts, code);
        return Data.Value.Kinds[index >= 0 ? index : ~index - 1];
    }

    // Ranges of one class and the brackets, as LEB128 numbers. The starts of the ranges are differences.
    private static Tables Read()
    {
        using var resource = typeof(Bidi).Assembly.GetManifestResourceStream("Unchained.Pdf.Resources.bidi.bin")!;
        using var reader = new BinaryReader(new DeflateStream(resource, CompressionMode.Decompress));

        var starts = new int[reader.Read7BitEncodedInt()];
        var kinds = new Kind[starts.Length];
        for (var i = 0; i < starts.Length; i++)
        {
            starts[i] = reader.Read7BitEncodedInt() + (i > 0 ? starts[i - 1] : 0);
            kinds[i] = (Kind)reader.Read7BitEncodedInt();
        }

        var brackets = new Dictionary<int, (int, bool)>();
        for (var count = reader.Read7BitEncodedInt(); count > 0; count--)
            brackets[reader.Read7BitEncodedInt()] = (reader.Read7BitEncodedInt(), reader.Read7BitEncodedInt() == 1);

        return new Tables(starts, kinds, brackets);
    }
}
