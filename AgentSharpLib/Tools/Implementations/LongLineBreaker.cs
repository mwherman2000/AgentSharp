namespace AgentSharpLib.Tools.Implementations;

/// <summary>
/// Splits a very long line (minified CSS/JS, a one-line JSON or HTML blob) into verbatim segments that tile it exactly:
/// joining them reproduces the line character for character. Each segment ends just after a break character
/// (whitespace, or one of . ; } > ,) when one lies in the back half of the window, so segments end at a natural place;
/// otherwise at the window size. Used so a tool can return the part of a line that matters, labelled by character
/// offsets, instead of the whole line.
/// </summary>
internal static class LongLineBreaker
{
    /// <summary>A line up to this long is never broken.</summary>
    public const int DefaultSegmentLength = 400;

    public static List<(int Start, int End)> Break(string line, int max = DefaultSegmentLength)
    {
        var segments = new List<(int, int)>();
        var start = 0;
        while (start < line.Length)
        {
            if (line.Length - start <= max)
            {
                segments.Add((start, line.Length));
                break;
            }

            var limit = start + max;
            var cut = -1;
            for (var k = limit - 1; k >= start + max / 2; k--)
            {
                if (IsBreak(line[k])) { cut = k + 1; break; }
            }
            if (cut < 0) cut = limit;
            if (cut < line.Length && char.IsLowSurrogate(line[cut]) && cut - 1 > start) cut--; // never split a surrogate pair

            segments.Add((start, cut));
            start = cut;
        }
        return segments;
    }

    private static bool IsBreak(char c) => char.IsWhiteSpace(c) || c is '.' or ';' or '}' or '>' or ',';
}
