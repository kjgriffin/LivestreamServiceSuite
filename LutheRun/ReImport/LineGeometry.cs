using System.Collections.Generic;

namespace LutheRun.ReImport
{
    /// <summary>
    /// One line of a text with its character offsets — the shared slicing convention for the
    /// element-tracking v2 index (element-tracking-v2.plan.md §D1): CRLF, LF, and CR each count
    /// as one line terminator; a trailing terminator does not start an extra line. The slice of
    /// lines <c>[startLine..endLine]</c> (1-based inclusive) is the exact character run from the
    /// first char of <c>startLine</c> through the end of <c>endLine</c>, including that line's
    /// terminator when present — the bytes a unit's <c>sha256</c> is computed over.
    /// </summary>
    public struct LineSpan
    {
        /// <summary>0-based character offset of the line's first character.</summary>
        public int Start;

        /// <summary>0-based character offset just past the line's last character (terminator included when present).</summary>
        public int End;

        /// <summary>The line content without its terminator.</summary>
        public string Text;
    }

    /// <summary>
    /// Pure line-geometry utilities shared by the snapshot codec's integrity check, the fresh-import
    /// index builder, the re-anchor engine and the post-merge index writer (element-tracking-v2.plan.md
    /// §D1/§D3). Same terminator semantics as <see cref="LineDiff"/>: CRLF/LF/CR each one line.
    /// Never throws; null/empty text is zero lines.
    /// </summary>
    public static class LineGeometry
    {
        /// <summary>Splits <paramref name="text"/> into its lines with character offsets (see the type summary).</summary>
        public static List<LineSpan> SplitLines(string text)
        {
            var lines = new List<LineSpan>();
            string s = text ?? "";
            int start = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c != '\n' && c != '\r')
                {
                    continue;
                }

                int next;
                if (c == '\r' && i + 1 < s.Length && s[i + 1] == '\n')
                {
                    next = i + 2; // CRLF is one terminator
                }
                else
                {
                    next = i + 1; // LF or lone CR
                }

                lines.Add(new LineSpan { Start = start, End = next, Text = s.Substring(start, i - start) });
                if (next == i + 2)
                {
                    i++; // skip the \n of the CRLF pair — the loop's increment lands past it
                }

                start = next;
            }

            if (start < s.Length)
            {
                lines.Add(new LineSpan { Start = start, End = s.Length, Text = s.Substring(start) });
            }

            return lines;
        }

        /// <summary>The line count of a text (a trailing terminator does not add an extra line); null/empty → 0.</summary>
        public static int CountLines(string text)
        {
            return SplitLines(text).Count;
        }

        /// <summary>
        /// The 1-based line number containing character offset <paramref name="offset"/> (a position in
        /// [0..text.Length]; an offset at the very end of the text maps to its last line, and a boundary
        /// offset maps to the line that STARTS there). An empty/null line list → 0.
        /// </summary>
        public static int LineOf(List<LineSpan> lines, int offset)
        {
            if (lines == null || lines.Count == 0)
            {
                return 0;
            }

            for (int i = 0; i < lines.Count; i++)
            {
                if (offset < lines[i].End)
                {
                    return i + 1;
                }
            }

            return lines.Count; // offset == text.Length → the last line
        }

        /// <summary>
        /// The exact slice of <paramref name="text"/> covering lines <c>[startLine..endLine]</c>
        /// (1-based inclusive), including the end line's terminator when present. Out-of-range or
        /// inverted ranges return "" — never throws.
        /// </summary>
        public static string Slice(string text, int startLine, int endLine)
        {
            if (startLine < 1 || endLine < startLine)
            {
                return "";
            }

            List<LineSpan> lines = SplitLines(text);
            if (startLine > lines.Count)
            {
                return "";
            }

            int last = System.Math.Min(endLine, lines.Count);
            LineSpan first = lines[startLine - 1];
            LineSpan final = lines[last - 1];
            return (text ?? "").Substring(first.Start, final.End - first.Start);
        }
    }
}
