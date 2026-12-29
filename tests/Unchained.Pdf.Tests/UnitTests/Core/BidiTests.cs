using System.Globalization;
using System.Text;
using Shouldly;
using Unchained.Pdf.Core;
using Xunit;

namespace Unchained.Pdf.Tests.UnitTests.Core;

/// <summary>The Unicode Bidirectional Algorithm (UAX #9), which orders the text of form fields.</summary>
public sealed class BidiTests
{
    // Lines of BidiCharacterTest.txt of Unicode 18: characters; direction (2 = first strong); paragraph level; levels; order.
    [Theory]
    [InlineData("05D0 05D1 0028 05D2 05D3 005B 0026 0065 0066 005D 002E 0029 0067 0068;0;0;1 1 0 1 1 0 0 0 0 0 0 0 0 0;1 0 2 4 3 5 6 7 8 9 10 11 12 13")]
    [InlineData("0028 05D0 0061 0029 2680 0029;0;0;0 1 0 0 0 0;0 1 2 3 4 5")]
    [InlineData("05D0 05D1 0028 05D2 05D3 005B 0026 0065 0066 005D 002E 0029 0067 0068;1;1;1 1 1 1 1 1 1 2 2 1 1 1 2 2;12 13 11 10 9 7 8 6 5 4 3 2 1 0")]
    [InlineData("05D0 0028 0061 0029 0029 0062;1;1;1 1 2 1 1 2;5 4 3 2 1 0")]
    [InlineData("0061 0020 2329 0062 002E 0031 232A;1;1;2 2 2 2 2 2 2;0 1 2 3 4 5 6")]
    [InlineData("062A 0031 002F 0032;2;1;1 2 2 2;1 2 3 0")]
    [InlineData("0028 05D0 0627 0029 0020 0031 002D 0032;0;0;0 1 1 0 0 2 1 2;0 2 1 3 4 7 6 5")]
    [InlineData("0627 0028 0661 0029;0;0;1 1 2 1;3 2 1 0")]
    [InlineData("202E 0061 202A 0062 202C 2066 0063 2069 202A 0064 202C 0065 202C;2;0;x 1 x 2 x 1 2 1 x 2 x 1 x;11 9 7 6 5 3 1")]
    [InlineData("0061 2067 202A 2069 0062;1;1;2 2 x 2 2;0 1 3 4")]
    [InlineData("202D 05D0 202B 05D1 202C 2068 05D2 2069 202B 05D3 202C 05D4 202C;2;1;x 2 x 3 x 2 3 2 x 3 x 2 x;1 3 5 6 7 9 11")]
    [InlineData("0061 0028 0062 005B 0063 2068 05D0 2069 0064 005D 0065 0029 0066;1;1;2 2 2 2 2 2 3 2 2 2 2 2 2;0 1 2 3 4 5 6 7 8 9 10 11 12")]
    [InlineData("202E 0061 202A 0062 202C 2066 0063 2069 202A 0064 202C 0065 202C;1;1;x 3 x 4 x 3 4 3 x 4 x 3 x;11 9 7 6 5 3 1")]
    [InlineData("05D0 202B 0062 202C 0020 0031 0020 0032;0;0;1 x 2 x 1 2 1 2;7 6 5 4 2 0")]
    [InlineData("202D 0661 202B 0662 202C 2068 0663 2069 202B 0664 202C 0665 202C;0;0;x 2 x 4 x 2 6 2 x 4 x 2 x;1 3 5 6 7 9 11")]
    [InlineData("202E 202D 05D0 202C 0028 202C 202B 0061 0029 0062;2;1;x x 4 x 3 x x 4 4 4;7 8 9 4 2")]
    [InlineData("202A 05D0 0028 05D1 202C 202D 0029;2;1;x 3 3 3 x x 2;3 2 1 6")]
    [InlineData("202D 0028 202C 202A 05D0 0029 05D1;2;1;x 2 x x 3 3 3;1 6 5 4")]
    public void Resolve_GivesLevelsAndOrderOfTheUnicodeTest(string line)
    {
        var fields = line.Split(';');
        var text = string.Concat(fields[0].Split(' ').Select(static h => new Rune(int.Parse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString()));
        var levels = fields[3].Split(' '); // x: a character that the algorithm removes

        var paragraph = Bidi.Resolve(text, fields[1] == "2" ? null : byte.Parse(fields[1], CultureInfo.InvariantCulture));

        paragraph.Level.ToString(CultureInfo.InvariantCulture).ShouldBe(fields[2]);
        paragraph.LineLevels(0, text.Length).Select((level, i) => levels[i] == "x" ? "x" : level.ToString(CultureInfo.InvariantCulture)).ShouldBe(levels);
        paragraph.Runs(0, text.Length)
            .SelectMany(static r => r.IsRightToLeft ? Enumerable.Range(r.Start, r.Length).Reverse() : Enumerable.Range(r.Start, r.Length))
            .Where(i => levels[i] != "x")
            .ShouldBe(fields[4].Split(' ').Select(static i => int.Parse(i, CultureInfo.InvariantCulture)));
    }
}
