using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace LutheRun.ReImport
{
    /// <summary>
    /// One ordered region of a parsed Xenon text: a marked import chunk, or a contiguous run of
    /// unmarked (user-owned) text. The <see cref="Text"/> of all spans of one parse, concatenated
    /// in order, reproduces the input exactly — the merge runner relies on this to preserve
    /// unmarked regions verbatim (plan §7 R2: "merge keeps unmarked text verbatim").
    /// </summary>
    public class ParsedSpan
    {
        /// <summary>True when the span is a chunk wrapped in <c>/// @lsb-import v1</c> markers; false for user-owned text.</summary>
        public bool Marked { get; set; }

        /// <summary>1-based line of the span's first line.</summary>
        public int StartLine { get; set; }

        /// <summary>1-based line of the span's last line.</summary>
        public int EndLine { get; set; }

        /// <summary>
        /// The exact slice of the input this span covers, including its line endings and — for a
        /// marked span — both marker lines.
        /// </summary>
        public string Text { get; set; } = "";

        /// <summary>The parsed chunk. Non-null only when <see cref="Marked"/> is true.</summary>
        public ImportChunk Chunk { get; set; }
    }

    /// <summary>
    /// The result of <see cref="XenonMarkerParser.Parse"/>.
    /// </summary>
    public class XenonMarkerParseResult
    {
        /// <summary>The text that was parsed.</summary>
        public string Input { get; set; } = "";

        /// <summary>
        /// The input split into ordered regions. Concatenating the <see cref="ParsedSpan.Text"/>
        /// of all spans in order reproduces <see cref="Input"/> exactly.
        /// </summary>
        public List<ParsedSpan> Spans { get; set; } = new List<ParsedSpan>();

        /// <summary>Marked chunks in document order (malformed ones included).</summary>
        public List<ImportChunk> Chunks { get; set; } = new List<ImportChunk>();

        /// <summary>Human-readable parse warnings (malformed markers, orphan ends, unknown versions).</summary>
        public List<string> Warnings { get; set; } = new List<string>();

        /// <summary>True when at least one chunk start marker was found (well-formed or malformed).</summary>
        public bool HasMarkers { get; set; }

        /// <summary>
        /// True when at least one chunk is <see cref="ImportChunk.Malformed"/> — such chunks must
        /// not be auto-merged (plan §6.1, §7 R2).
        /// </summary>
        public bool AnyMalformed { get; set; }
    }

    /// <summary>
    /// Parses <c>/// @lsb-import v1</c> / <c>/// @lsb-import /v1</c> provenance markers out of
    /// arbitrary (possibly user-edited) Xenon text and splits it into ordered
    /// <see cref="ParsedSpan"/>s (plan §D1, §6.1, §7 R2; W1.2).
    /// <para>
    /// The parser is a lenient reader where plan §6.1 allows leniency — it accepts leading and
    /// trailing whitespace around marker lines, CRLF or LF line endings, and ignores unknown
    /// attributes (forward compatibility) — and is conservative everywhere else: a line that does
    /// not fully match the v1 marker grammar is plain text, and a chunk whose end marker is missing
    /// or mismatched is flagged <see cref="ImportChunk.Malformed"/> so the merge never auto-applies
    /// it. Start markers with an unimplemented format version (e.g. <c>v2</c>) are skipped rather
    /// than interpreted (plan §D1: future versions are recognized and "skipped rather than
    /// corrupted").
    /// </para>
    /// <para>
    /// The parser is pure (no I/O, no DOM access) and never throws on mangled input — problems
    /// surface as <see cref="XenonMarkerParseResult.Warnings"/>.
    /// </para>
    /// </summary>
    public class XenonMarkerParser
    {
        /// <summary>
        /// The ABNF <c>id-value</c> shape (plan §6.1): <c>el-</c> + 1–4 hex digits, or <c>sys:</c>
        /// + 1–8 letters/dashes. A start marker whose id does not match this is still parsed as a
        /// chunk boundary (so the region can never be lost), but flagged
        /// <see cref="ImportChunk.Malformed"/> (graceful degradation, plan §7 R2).
        /// </summary>
        static readonly Regex AbnfIdValueRegex = new Regex("^(el-[0-9a-fA-F]{1,4}|sys:[A-Za-z-]{1,8})$");

        /// <summary>
        /// Splits <paramref name="text"/> into ordered spans. Never throws on mangled input;
        /// problems are reported in <see cref="XenonMarkerParseResult.Warnings"/>.
        /// </summary>
        public static XenonMarkerParseResult Parse(string text)
        {
            if (text == null) throw new ArgumentNullException(nameof(text));

            XenonMarkerParseResult result = new XenonMarkerParseResult { Input = text };

            int lineCount;
            int[] first;
            int[] term;
            BuildLineTable(text, out lineCount, out first, out term);

            int openStart = -1;
            ImportChunk openChunk = null;
            int lastConsumed = -1; // last line index covered by a closed chunk span

            for (int i = 0; i < lineCount; i++)
            {
                string trimmed = GetLineText(text, first, term, i).Trim();

                if (openChunk == null)
                {
                    ImportChunk candidate;
                    if (TryParseStartMarker(trimmed, out candidate))
                    {
                        openChunk = candidate;
                        openStart = i;
                        result.HasMarkers = true;
                        continue;
                    }
                    string orphanId;
                    if (TryParseEndMarker(trimmed, out orphanId))
                    {
                        AddWarning(result, i + 1, "end marker id=\"" + orphanId + "\" has no open start marker — treated as plain text");
                        continue;
                    }
                    if (LooksLikeMarker(trimmed))
                        AddWarning(result, i + 1, DescribeMarkerIssue(trimmed));
                    continue;
                }

                // A chunk is open: look for its end marker, the next start marker, or content.
                string endId;
                if (TryParseEndMarker(trimmed, out endId))
                {
                    if (endId == openChunk.Id)
                    {
                        CloseChunk(result, text, first, term, ref lastConsumed, openChunk, openStart, i, first[i], false);
                    }
                    else
                    {
                        // Closing at the line before this one keeps this line (and anything after)
                        // out of the malformed chunk, so the mismatched end marker is visible as
                        // plain text rather than swallowed content.
                        CloseChunk(result, text, first, term, ref lastConsumed, openChunk, openStart, i - 1, first[i], true);
                        AddWarning(result, i + 1, "end marker id=\"" + endId + "\" does not match open chunk id=\"" + openChunk.Id + "\" — chunk flagged malformed");
                        AddWarning(result, i + 1, "end marker id=\"" + endId + "\" has no open start marker — treated as plain text");
                    }
                    openChunk = null;
                    continue;
                }

                ImportChunk next;
                if (TryParseStartMarker(trimmed, out next))
                {
                    // Plan §6.1: a start marker without its matching end marker extends the chunk
                    // to the next start marker (exclusive) or EOF, flagged malformed.
                    CloseChunk(result, text, first, term, ref lastConsumed, openChunk, openStart, i - 1, first[i], true);
                    AddWarning(result, i + 1, "chunk id=\"" + openChunk.Id + "\" has no end marker before the next start marker — flagged malformed");
                    openChunk = next;
                    openStart = i;
                    result.HasMarkers = true;
                    continue;
                }

                if (LooksLikeMarker(trimmed))
                    AddWarning(result, i + 1, DescribeMarkerIssue(trimmed));
                // else: plain content line
            }

            if (openChunk != null)
            {
                CloseChunk(result, text, first, term, ref lastConsumed, openChunk, openStart, lineCount - 1, text.Length, true);
                AddWarning(result, openStart + 1, "chunk id=\"" + openChunk.Id + "\" has no end marker before EOF — flagged malformed");
            }

            // Trailing unmarked run, if any.
            if (lineCount > 0 && lineCount - 1 > lastConsumed)
                AddUnmarkedSpan(result, text, first, term, lastConsumed + 1, lineCount - 1);

            result.AnyMalformed = result.Chunks.Exists(c => c.Malformed);
            return result;
        }

        /// <summary>
        /// R2-4 (ui-improvement): locates the line span of the chunk with <paramref name="id"/>
        /// in <paramref name="text"/> by scanning for its marker pair — the start marker
        /// (<c>/// @lsb-import v1 … id="&lt;id&gt;"</c>) and the matching end marker
        /// (<c>/// @lsb-import /v1 id="&lt;id&gt;"</c>) — so a UI can highlight that chunk inside
        /// a whole file without splitting the entire text into spans first.
        /// <para>
        /// Marker lines are recognized with the exact <see cref="Parse"/> grammar (leading/trailing
        /// whitespace tolerated, plan §6.1) and the id is matched as a quoted attribute value, so
        /// searching for <c>el-1</c> never matches a chunk <c>el-12</c>. An end marker with a
        /// different id does not close the search (same rule as <see cref="Parse"/>).
        /// </para>
        /// <para>
        /// On success returns the 1-based inclusive line numbers in the <see cref="ParsedSpan"/>
        /// convention (start marker line through end marker line). Returns false when the text is
        /// null/empty, the id is empty, the start marker is absent, or no matching end marker
        /// follows it (a malformed chunk — the caller falls back to the stored
        /// <see cref="ImportChunk.LineStart"/>/<see cref="ImportChunk.LineEnd"/> hint). Never throws.
        /// </para>
        /// </summary>
        public static bool TryFindSpan(string text, string id, out int startLine, out int endLine)
        {
            startLine = 0;
            endLine = 0;

            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(id))
            {
                return false;
            }

            string[] lines = text.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None);

            int startIdx = -1;
            for (int i = 0; i < lines.Length; i++)
            {
                string trimmed = lines[i].Trim();
                ImportChunk candidate;
                if (TryParseStartMarker(trimmed, out candidate) && candidate.Id == id)
                {
                    startIdx = i;
                    break;
                }
            }

            if (startIdx < 0)
            {
                return false;
            }

            for (int i = startIdx + 1; i < lines.Length; i++)
            {
                string endId;
                if (TryParseEndMarker(lines[i].Trim(), out endId) && endId == id)
                {
                    startLine = startIdx + 1; // 1-based
                    endLine = i + 1;          // 1-based
                    return true;
                }
            }

            return false;
        }

        #region line table

        /// <summary>
        /// Builds the line index table: <c>first[k]</c> = offset of the first char of line k;
        /// <c>term[k]</c> = offset of the <c>\n</c> terminating line k, or -1 when line k is the
        /// final line and has no terminator. Lines are split on <c>\n</c> only; a trailing
        /// <c>\r</c> belongs to the line's ending (CRLF support) and is trimmed only for marker
        /// matching.
        /// </summary>
        static void BuildLineTable(string text, out int lineCount, out int[] first, out int[] term)
        {
            List<int> starts = new List<int>();
            List<int> terminators = new List<int>();
            int pos = 0;
            while (pos < text.Length)
            {
                starts.Add(pos);
                int nl = text.IndexOf('\n', pos);
                terminators.Add(nl < 0 ? -1 : nl);
                if (nl < 0) break;
                pos = nl + 1;
            }
            lineCount = starts.Count;
            first = starts.ToArray();
            term = terminators.ToArray();
        }

        /// <summary>Line k's text without its terminator (an empty line yields <c>""</c>).</summary>
        static string GetLineText(string text, int[] first, int[] term, int k)
        {
            int e = (term[k] >= 0) ? term[k] : text.Length;
            return text.Substring(first[k], e - first[k]);
        }

        /// <summary>
        /// Lines <c>a..b</c> inclusive, including line b's terminator when present. Used for span
        /// text so that concatenating all spans reproduces the input exactly.
        /// </summary>
        static string SliceSpan(string text, int[] first, int[] term, int a, int b)
        {
            if (a > b) return string.Empty;
            int s = first[a];
            int e = (term[b] >= 0) ? term[b] + 1 : text.Length;
            return text.Substring(s, e - s);
        }

        #endregion

        #region marker matching

        /// <summary>
        /// True when <paramref name="line"/> (whitespace-trimmed) starts with the marker prefix
        /// followed by whitespace (or ends exactly at the prefix). Used to surface warning messages
        /// for marker-ish lines that do not match the v1 grammar (typos, unknown versions).
        /// </summary>
        static bool LooksLikeMarker(string line)
        {
            int len = XenonMarkerWriter.MarkerPrefix.Length;
            if (line.Length < len) return false;
            if (!line.StartsWith(XenonMarkerWriter.MarkerPrefix, StringComparison.Ordinal)) return false;
            return line.Length == len || char.IsWhiteSpace(line[len]);
        }

        /// <summary>
        /// A short, report-friendly description of why a marker-ish line was not parsed as a v1
        /// marker. Distinguishes unimplemented format versions (plan §D1: skip, don't corrupt)
        /// from malformed v1 attempts.
        /// </summary>
        static string DescribeMarkerIssue(string line)
        {
            int p = XenonMarkerWriter.MarkerPrefix.Length;
            while (p < line.Length && char.IsWhiteSpace(line[p])) p++;
            int tokStart = p;
            while (p < line.Length && !char.IsWhiteSpace(line[p])) p++;
            string token = line.Substring(tokStart, p - tokStart);
            if (token.Length > 0 &&
                token != XenonMarkerWriter.StartToken &&
                token != XenonMarkerWriter.EndToken)
            {
                return "unimplemented format version \"" + token + "\" — line skipped (not parsed as a chunk, plan §D1)";
            }
            return "line starts with the marker prefix but does not match the v1 grammar — treated as plain text";
        }

        /// <summary>
        /// Checks that <paramref name="line"/> starts with the marker prefix, whitespace, and the
        /// given version token; on success <paramref name="pos"/> is set to the first char after
        /// the token.
        /// </summary>
        static bool TryReadVersionToken(string line, string token, out int pos)
        {
            pos = 0;
            int len = XenonMarkerWriter.MarkerPrefix.Length;
            if (line.Length <= len) return false;
            if (!line.StartsWith(XenonMarkerWriter.MarkerPrefix, StringComparison.Ordinal)) return false;
            int p = len + 1;
            while (p < line.Length && char.IsWhiteSpace(line[p])) p++;
            int tokStart = p;
            while (p < line.Length && !char.IsWhiteSpace(line[p])) p++;
            if (line.Substring(tokStart, p - tokStart) != token) return false;
            pos = p;
            return true;
        }

        /// <summary>
        /// Parses <c>key="value"</c> pairs starting at <paramref name="pos"/>. Every attribute
        /// must have the quoted form (unknown keys are kept — the caller ignores anything other
        /// than the known set, per plan §6.1 "ignore unknown attributes"); a duplicate key, a
        /// missing <c>=</c>, an unquoted value, or an unterminated quote fails the parse.
        /// Returns false when no attribute could be parsed at all.
        /// </summary>
        static bool TryParseAttributes(string line, int pos, out Dictionary<string, string> attrs)
        {
            attrs = new Dictionary<string, string>(StringComparer.Ordinal);
            int n = line.Length;
            bool parsedAny = false;

            while (pos < n)
            {
                while (pos < n && char.IsWhiteSpace(line[pos])) pos++;
                if (pos >= n) break;

                int keyStart = pos;
                while (pos < n && char.IsLetter(line[pos])) pos++;
                int keyLength = pos - keyStart;
                if (keyLength == 0) return false;
                if (pos >= n || line[pos] != '=') return false;
                pos++;
                if (pos >= n || line[pos] != '"') return false;
                pos++;

                int valueStart = pos;
                while (pos < n && line[pos] != '"') pos++;
                if (pos >= n) return false;
                string value = line.Substring(valueStart, pos - valueStart);
                pos++;

                if (attrs.ContainsKey(line.Substring(keyStart, keyLength))) return false;
                attrs[line.Substring(keyStart, keyLength)] = value;
                parsedAny = true;
            }

            return parsedAny;
        }

        /// <summary>
        /// If <paramref name="line"/> (whitespace-trimmed) is a start marker per plan §6.1
        /// (<c>/// @lsb-import v1</c> + <c>key="value"</c> attributes with a mandatory <c>id</c>),
        /// returns the chunk it declares. Unknown attributes are ignored (forward compatibility).
        /// Returns null for anything else — the line is plain text.
        /// </summary>
        static bool TryParseStartMarker(string line, out ImportChunk chunk)
        {
            chunk = null;

            int pos;
            if (!TryReadVersionToken(line, XenonMarkerWriter.StartToken, out pos)) return false;
            if (pos >= line.Length) return false; // no attributes — id is mandatory

            Dictionary<string, string> attrs;
            if (!TryParseAttributes(line, pos, out attrs)) return false;
            if (!attrs.TryGetValue("id", out string id) || id.Length == 0) return false;

            chunk = new ImportChunk
            {
                Id = id,
                Marked = true,
                // The ABNF id-value shape is normative for emitted markers (plan §6.1). A reader
                // that sees something else keeps the chunk boundary (so the region can never be
                // lost) but flags it malformed so the merge never auto-applies it (plan §7 R2).
                Malformed = !AbnfIdValueRegex.IsMatch(id),
            };

            if (attrs.TryGetValue("type", out string type)) chunk.Type = type;
            if (attrs.TryGetValue("block", out string block)) chunk.BlockType = block;
            if (attrs.TryGetValue("order", out string order))
            {
                if (int.TryParse(order, NumberStyles.Integer, CultureInfo.InvariantCulture, out int orderValue))
                    chunk.ElementOrder = orderValue;
                else
                    chunk.Malformed = true;
            }
            if (attrs.TryGetValue("inf", out string inf))
            {
                if (inf == "true") chunk.Inferred = true;
                else if (inf == "false") chunk.Inferred = false;
                else chunk.Malformed = true;
            }
            if (attrs.TryGetValue("src", out string src)) chunk.SourceFingerprint = src;
            if (attrs.TryGetValue("gen", out string gen)) chunk.Generator = gen;
            return true;
        }

        /// <summary>
        /// If <paramref name="line"/> (whitespace-trimmed) is an end marker per plan §D1
        /// (<c>/// @lsb-import /v1 id="…"</c>), returns its id. The end marker carries id only;
        /// extra attributes are ignored (forward compatibility). Returns false otherwise.
        /// </summary>
        static bool TryParseEndMarker(string line, out string id)
        {
            id = null;

            int pos;
            if (!TryReadVersionToken(line, XenonMarkerWriter.EndToken, out pos)) return false;
            if (pos >= line.Length) return false; // no attributes — id is mandatory

            Dictionary<string, string> attrs;
            if (!TryParseAttributes(line, pos, out attrs)) return false;
            if (!attrs.TryGetValue("id", out id) || id.Length == 0) return false;
            return true;
        }

        #endregion

        #region span assembly

        /// <summary>
        /// Closes the chunk opened at <paramref name="startLine"/> so its span covers
        /// <c>[startLine..spanEndLine]</c> (through the end marker line for a well-formed chunk;
        /// through the last content line for a malformed one), records any unmarked run before it,
        /// and appends the span and chunk to <paramref name="result"/> in document order.
        /// <paramref name="contentEndExclusive"/> is the char offset just past the chunk's content
        /// — the start of the terminating line (matching end marker, mismatched end marker, or next
        /// start marker) or <see cref="string.Length"/> when the chunk runs to EOF.
        /// </summary>
        static void CloseChunk(
            XenonMarkerParseResult result,
            string text,
            int[] first,
            int[] term,
            ref int lastConsumed,
            ImportChunk chunk,
            int startLine,
            int spanEndLine,
            int contentEndExclusive,
            bool malformed)
        {
            if (startLine > lastConsumed + 1)
                AddUnmarkedSpan(result, text, first, term, lastConsumed + 1, startLine - 1);

            chunk.Malformed = chunk.Malformed || malformed;
            chunk.LineStart = startLine + 1;
            chunk.LineEnd = spanEndLine + 1;

            int contentStart = (term[startLine] >= 0) ? term[startLine] + 1 : text.Length;
            string content = (contentEndExclusive > contentStart)
                ? text.Substring(contentStart, contentEndExclusive - contentStart)
                : string.Empty;
            // Strip exactly one trailing line ending: the writer (and any well-formed emission)
            // places a single line terminator between the chunk body and the terminating marker
            // line, and the body itself never ends in a line break
            // (<see cref="XenonMarkerWriter.WrapChunk"/> trims it). Stripping the separator — and
            // only it — keeps XenonCode byte-identical to the writer's body across CRLF and LF.
            if (content.EndsWith("\r\n", StringComparison.Ordinal)) content = content.Substring(0, content.Length - 2);
            else if (content.EndsWith("\n", StringComparison.Ordinal)) content = content.Substring(0, content.Length - 1);
            chunk.XenonCode = content;

            result.Spans.Add(new ParsedSpan
            {
                Marked = true,
                StartLine = startLine + 1,
                EndLine = spanEndLine + 1,
                Text = SliceSpan(text, first, term, startLine, spanEndLine),
                Chunk = chunk,
            });
            result.Chunks.Add(chunk);
            lastConsumed = spanEndLine;
        }

        /// <summary>Appends an unmarked (user-owned) span covering lines <c>a..b</c> (0-based inclusive).</summary>
        static void AddUnmarkedSpan(XenonMarkerParseResult result, string text, int[] first, int[] term, int a, int b)
        {
            if (a > b) return;
            result.Spans.Add(new ParsedSpan
            {
                Marked = false,
                StartLine = a + 1,
                EndLine = b + 1,
                Text = SliceSpan(text, first, term, a, b),
            });
        }

        /// <summary>Records a 1-based line-numbered warning in the result.</summary>
        static void AddWarning(XenonMarkerParseResult result, int lineNo, string message)
        {
            result.Warnings.Add("line " + lineNo + ": " + message);
        }

        #endregion
    }
}
