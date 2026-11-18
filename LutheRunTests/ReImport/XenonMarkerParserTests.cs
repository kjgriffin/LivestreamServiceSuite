using System;
using System.Collections.Generic;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using LutheRun.ReImport;

namespace LutheRun.ReImport.Tests
{
    /// <summary>
    /// W1.2 / W1.4 (feature-implementation-plan.md §6.1, §7 R2): unit tests for
    /// <see cref="XenonMarkerParser"/> — chunk extraction from arbitrary (possibly user-edited)
    /// text, malformed-marker handling, and the writer→parser round-trip.
    ///
    /// The load-bearing invariant asserted in every parse: the spans, concatenated in order,
    /// reproduce the input exactly — the merge runner depends on this to keep unmarked text
    /// verbatim (plan §7 R2).
    /// </summary>
    [TestClass]
    public class XenonMarkerParserTests
    {
        #region test data

        /// <summary>A well-formed marker line for element <c>el-0001</c> with every known attribute.</summary>
        const string StartEl1 = "/// @lsb-import v1 id=\"el-0001\" type=\"LSBElementHymn\" block=\"HYMN\" order=\"12\" inf=\"false\" src=\"a1b2c3d4e5f60718\" gen=\"HymnParser; (E) => E has <Caption>\"";
        const string EndEl1 = "/// @lsb-import /v1 id=\"el-0001\"";

        /// <summary>A well-formed system-region marker pair (no type/block/order/inf/src/gen).</summary>
        const string StartSysHeader = "/// @lsb-import v1 id=\"sys:header\"";
        const string EndSysHeader = "/// @lsb-import /v1 id=\"sys:header\"";

        /// <summary>
        /// A full well-formed file: unmarked preamble, sys:header chunk, unmarked interlude,
        /// el-0001 chunk, unmarked trailer.
        /// </summary>
        static readonly string[] WellFormedLines = new[]
        {
            "#set(\"global.rendermode.alpha\", \"legacy\")",
            StartSysHeader,
            "// header comment",
            EndSysHeader,
            "",
            "/// </MANUAL_UPDATE name='compatibility upgrade'>",
            StartEl1,
            "image \"Hymn_491_O Lord_0_7\"",
            "#caption ...",
            EndEl1,
            "#scope(End)",
        };

        #endregion

        #region helpers

        static string JoinLines(IEnumerable<string> lines) => string.Join(Environment.NewLine, lines);

        /// <summary>
        /// The load-bearing reconstruction invariant (plan §7 R2): spans concatenate back to the
        /// input, in order, contiguously.
        /// </summary>
        static void AssertReconstruction(XenonMarkerParseResult r)
        {
            Assert.AreEqual(r.Input, string.Concat(r.Spans.Select(s => s.Text)), "span texts must concatenate back to the input exactly");

            for (int i = 1; i < r.Spans.Count; i++)
            {
                ParsedSpan prev = r.Spans[i - 1];
                ParsedSpan cur = r.Spans[i];
                Assert.IsLessThan(cur.StartLine, prev.EndLine, $"spans must be in document order (span {i} ends line {prev.EndLine}, span {i + 1} starts line {cur.StartLine})");
                Assert.AreEqual(prev.EndLine + 1, cur.StartLine, "spans must be contiguous (no dropped or duplicated lines)");
            }
        }

        static ImportChunk FindChunk(XenonMarkerParseResult r, string id)
        {
            ImportChunk? c = r.Chunks.Find(x => x.Id == id);
            Assert.IsNotNull(c, "chunk id=\"" + id + "\" must be present. Chunks: " + string.Join(",", r.Chunks.Select(x => x.Id)));
            return c!;
        }

        #endregion

        #region well-formed parsing

        [TestMethod]
        public void WellFormed_File_Parses_To_Chunks_And_UnmarkedSpans()
        {
            string input = JoinLines(WellFormedLines);
            XenonMarkerParseResult r = XenonMarkerParser.Parse(input);

            AssertReconstruction(r);

            Assert.IsTrue(r.HasMarkers);
            Assert.IsFalse(r.AnyMalformed, "no chunk may be flagged malformed. Warnings: " + string.Join(" ; ", r.Warnings));
            Assert.IsEmpty(r.Warnings, "no warnings expected. Got: " + string.Join(" ; ", r.Warnings));

            // 5 regions: unmarked, sys:header, unmarked, el-0001, unmarked
            Assert.HasCount(5, r.Spans);
            Assert.IsFalse(r.Spans[0].Marked);
            Assert.IsTrue(r.Spans[1].Marked);
            Assert.IsFalse(r.Spans[2].Marked);
            Assert.IsTrue(r.Spans[3].Marked);
            Assert.IsFalse(r.Spans[4].Marked);

            Assert.HasCount(2, r.Chunks);
            Assert.AreEqual("sys:header", r.Chunks[0].Id);
            Assert.AreEqual("el-0001", r.Chunks[1].Id);
        }

        [TestMethod]
        public void StartMarker_Attributes_Map_To_Chunk_Properties()
        {
            string input = JoinLines(WellFormedLines);
            XenonMarkerParseResult r = XenonMarkerParser.Parse(input);

            ImportChunk c = FindChunk(r, "el-0001");
            Assert.AreEqual("LSBElementHymn", c.Type);
            Assert.AreEqual("HYMN", c.BlockType);
            Assert.AreEqual(12, c.ElementOrder);
            Assert.IsFalse(c.Inferred);
            Assert.AreEqual("a1b2c3d4e5f60718", c.SourceFingerprint);
            Assert.AreEqual("HymnParser; (E) => E has <Caption>", c.Generator);
            Assert.AreEqual("image \"Hymn_491_O Lord_0_7\"" + Environment.NewLine + "#caption ...", c.XenonCode);
            Assert.IsTrue(c.Marked);
            Assert.IsFalse(c.Malformed);
        }

        [TestMethod]
        public void System_Chunk_Has_No_Element_Attributes()
        {
            string input = JoinLines(WellFormedLines);
            XenonMarkerParseResult r = XenonMarkerParser.Parse(input);

            ImportChunk c = FindChunk(r, "sys:header");
            Assert.AreEqual("", c.Type);
            Assert.AreEqual("", c.BlockType);
            Assert.AreEqual(0, c.ElementOrder);
            Assert.IsFalse(c.Inferred);
            Assert.AreEqual("", c.SourceFingerprint);
            Assert.AreEqual("", c.Generator);
            Assert.AreEqual("// header comment", c.XenonCode);
        }

        [TestMethod]
        public void LineNumbers_Are_OneBased_And_Accurate()
        {
            string input = JoinLines(WellFormedLines);
            XenonMarkerParseResult r = XenonMarkerParser.Parse(input);

            ImportChunk header = FindChunk(r, "sys:header");
            Assert.AreEqual(2, header.LineStart); // 1-based line of the start marker
            Assert.AreEqual(4, header.LineEnd);   // 1-based line of the end marker

            ImportChunk el1 = FindChunk(r, "el-0001");
            Assert.AreEqual(7, el1.LineStart);
            Assert.AreEqual(10, el1.LineEnd);

            // the unmarked spans' lines must line up with the same text
            Assert.AreEqual(1, r.Spans[0].StartLine);
            Assert.AreEqual(1, r.Spans[0].EndLine);
            Assert.AreEqual(5, r.Spans[2].StartLine);
            Assert.AreEqual(6, r.Spans[2].EndLine);
        }

        [TestMethod]
        public void Empty_Chunk_Between_Adjacent_Markers_Parses_To_Empty_Content()
        {
            string input = StartSysHeader + Environment.NewLine + EndSysHeader;
            XenonMarkerParseResult r = XenonMarkerParser.Parse(input);

            AssertReconstruction(r);
            ImportChunk c = FindChunk(r, "sys:header");
            Assert.AreEqual(string.Empty, c.XenonCode);
            Assert.IsFalse(c.Malformed);
        }

        [TestMethod]
        public void Empty_File_Parses_To_Nothing()
        {
            XenonMarkerParseResult r = XenonMarkerParser.Parse(string.Empty);

            Assert.IsEmpty(r.Spans);
            Assert.IsEmpty(r.Chunks);
            Assert.IsEmpty(r.Warnings);
            Assert.IsFalse(r.HasMarkers);
            Assert.IsFalse(r.AnyMalformed);
        }

        #endregion

        #region reader leniency (plan §6.1)

        [TestMethod]
        public void Leading_Indentation_And_Trailing_Whitespace_Are_Accepted()
        {
            string input = "    " + StartSysHeader + "   " + Environment.NewLine
                + "  // body  " + Environment.NewLine
                + "	" + EndSysHeader + "	" + Environment.NewLine;
            XenonMarkerParseResult r = XenonMarkerParser.Parse(input);

            AssertReconstruction(r);
            ImportChunk c = FindChunk(r, "sys:header");
            Assert.IsFalse(c.Malformed, "whitespace around markers must not flag the chunk. Warnings: " + string.Join(" ; ", r.Warnings));
            Assert.IsEmpty(r.Warnings);
            // Content is preserved verbatim (the merge runner and the writer round-trip rely on
            // exact bytes; only trailing line breaks are trimmed, per XenonMarkerWriter.WrapChunk).
            Assert.AreEqual("  // body  ", c.XenonCode);
        }

        [TestMethod]
        public void Lf_Endings_Parse_The_Same_As_Crlf()
        {
            string crlf = JoinLines(WellFormedLines);
            string lf = crlf.Replace(Environment.NewLine, "\n");

            XenonMarkerParseResult a = XenonMarkerParser.Parse(crlf);
            XenonMarkerParseResult b = XenonMarkerParser.Parse(lf);

            AssertReconstruction(b);
            Assert.HasCount(a.Chunks.Count, b.Chunks);
            for (int i = 0; i < a.Chunks.Count; i++)
            {
                Assert.AreEqual(a.Chunks[i].Id, b.Chunks[i].Id);
                // Content is verbatim, so internal line endings differ (CRLF vs LF); compare
                // after normalizing line endings — the point is that parsing behaves identically.
                Assert.AreEqual(
                    a.Chunks[i].XenonCode.Replace("\r\n", "\n"),
                    b.Chunks[i].XenonCode.Replace("\r\n", "\n"),
                    "chunk content must be identical across line-ending styles (modulo the endings themselves)");
                Assert.AreEqual(a.Chunks[i].LineStart, b.Chunks[i].LineStart);
                Assert.AreEqual(a.Chunks[i].LineEnd, b.Chunks[i].LineEnd);
            }
            Assert.HasCount(a.Warnings.Count, b.Warnings, "warnings must match: " + string.Join(" ; ", b.Warnings));
        }

        [TestMethod]
        public void Unknown_Attributes_Are_Ignored_Not_Failed()
        {
            string start = "/// @lsb-import v1 id=\"el-0002\" type=\"LSBElementCaption\" future=\"x\" another=\"y\" order=\"3\"";
            string input = start + Environment.NewLine + "#caption Greeting" + Environment.NewLine + "/// @lsb-import /v1 id=\"el-0002\"";
            XenonMarkerParseResult r = XenonMarkerParser.Parse(input);

            AssertReconstruction(r);
            ImportChunk c = FindChunk(r, "el-0002");
            Assert.AreEqual("LSBElementCaption", c.Type);
            Assert.AreEqual(3, c.ElementOrder);
            Assert.IsFalse(c.Malformed, "unknown attributes must be ignored, not flagged. Warnings: " + string.Join(" ; ", r.Warnings));
            Assert.IsEmpty(r.Warnings);
        }

        [TestMethod]
        public void Duplicate_Attribute_Key_Is_Not_A_Marker()
        {
            string start = "/// @lsb-import v1 id=\"el-0001\" id=\"el-0002\"";
            string input = start + Environment.NewLine + "#caption Greeting" + Environment.NewLine + "/// @lsb-import /v1 id=\"el-0001\"";
            XenonMarkerParseResult r = XenonMarkerParser.Parse(input);

            AssertReconstruction(r);
            Assert.IsEmpty(r.Chunks, "a start marker with a duplicate key must not open a chunk");
            Assert.IsGreaterThanOrEqualTo(1, r.Warnings.Count, "a marker-ish line that fails the grammar must produce a warning");
        }

        [TestMethod]
        public void Id_Outside_Abnf_Shape_Is_Parsed_But_Flagged_Malformed()
        {
            string start = "/// @lsb-import v1 id=\"el-ABCDEF\""; // 6 hex digits — outside el-[0-9a-fA-F]{1,4}
            string input = start + Environment.NewLine + "#caption Greeting" + Environment.NewLine + "/// @lsb-import /v1 id=\"el-ABCDEF\"";
            XenonMarkerParseResult r = XenonMarkerParser.Parse(input);

            AssertReconstruction(r);
            ImportChunk c = FindChunk(r, "el-ABCDEF");
            Assert.IsTrue(c.Malformed, "a non-ABNF id must flag the chunk malformed (plan §7 R2)");
            Assert.IsTrue(r.AnyMalformed);
            Assert.AreEqual("#caption Greeting", c.XenonCode, "the chunk boundary must still be honored");
        }

        #endregion

        #region malformed handling (plan §6.1, §7 R2)

        [TestMethod]
        public void Unterminated_Start_At_Eof_Extends_To_Eof_And_Is_Flagged()
        {
            string input = "preamble" + Environment.NewLine
                + StartEl1 + Environment.NewLine
                + "image \"Hymn_491_O Lord_0_7\"" + Environment.NewLine
                + "#caption ...";
            XenonMarkerParseResult r = XenonMarkerParser.Parse(input);

            AssertReconstruction(r);
            Assert.IsTrue(r.AnyMalformed);
            Assert.HasCount(1, r.Warnings, "expected exactly one unterminated-chunk warning. Got: " + string.Join(" ; ", r.Warnings));

            ImportChunk c = FindChunk(r, "el-0001");
            Assert.IsTrue(c.Malformed);
            Assert.AreEqual("image \"Hymn_491_O Lord_0_7\"" + Environment.NewLine + "#caption ...", c.XenonCode, "content must extend to EOF");
            Assert.AreEqual(2, c.LineStart);
            Assert.AreEqual(4, c.LineEnd);

            Assert.HasCount(2, r.Spans, "unmarked preamble + malformed chunk");
            Assert.IsFalse(r.Spans[0].Marked);
            Assert.IsTrue(r.Spans[1].Marked);
        }

        [TestMethod]
        public void Unterminated_Start_Before_Next_Start_Extends_To_Next_Start_Only()
        {
            string input = "/// @lsb-import v1 id=\"el-0001\"" + Environment.NewLine
                + "c1" + Environment.NewLine
                + StartEl1 + Environment.NewLine
                + "c2" + Environment.NewLine
                + EndEl1;
            XenonMarkerParseResult r = XenonMarkerParser.Parse(input);

            AssertReconstruction(r);
            Assert.HasCount(2, r.Chunks);

            ImportChunk first = FindChunk(r, "el-0001");
            Assert.IsTrue(first.Malformed, "the first chunk has no end marker before the next start (plan §6.1)");
            Assert.AreEqual("c1", first.XenonCode);
            Assert.AreEqual(1, first.LineStart);
            Assert.AreEqual(2, first.LineEnd);

            ImportChunk second = FindChunk(r, "el-0001"); // same id, well-formed — FindChunk returns the first; verify by index
            second = r.Chunks[1];
            Assert.IsFalse(second.Malformed, "the second chunk is well-formed. Warnings: " + string.Join(" ; ", r.Warnings));
            Assert.AreEqual("c2", second.XenonCode);

            Assert.HasCount(1, r.Warnings, "exactly one unterminated warning. Got: " + string.Join(" ; ", r.Warnings));
        }

        [TestMethod]
        public void End_Marker_Id_Mismatch_Closes_Malformed_And_Keeps_End_Visible()
        {
            string input = StartSysHeader + Environment.NewLine
                + "body" + Environment.NewLine
                + "/// @lsb-import /v1 id=\"el-9999\"";
            XenonMarkerParseResult r = XenonMarkerParser.Parse(input);

            AssertReconstruction(r);
            ImportChunk c = FindChunk(r, "sys:header");
            Assert.IsTrue(c.Malformed);
            Assert.AreEqual("body", c.XenonCode);
            Assert.HasCount(2, r.Spans, "marked (malformed) chunk + unmarked span holding the mismatched end line");
            Assert.IsFalse(r.Spans[1].Marked);
            Assert.Contains("el-9999", r.Spans[1].Text, "the mismatched end marker must remain visible as plain text");
            Assert.IsGreaterThanOrEqualTo(2, r.Warnings.Count, "expected mismatch + orphan-end warnings. Got: " + string.Join(" ; ", r.Warnings));
        }

        [TestMethod]
        public void Orphan_End_Marker_Is_Warned_And_Preserved()
        {
            string input = "plain code" + Environment.NewLine + EndEl1;
            XenonMarkerParseResult r = XenonMarkerParser.Parse(input);

            AssertReconstruction(r);
            Assert.IsEmpty(r.Chunks);
            Assert.HasCount(1, r.Spans);
            Assert.IsFalse(r.Spans[0].Marked);
            Assert.AreEqual(input, r.Spans[0].Text);
            Assert.IsGreaterThanOrEqualTo(1, r.Warnings.Count, "an orphan end marker must produce a warning");
            Assert.IsFalse(r.AnyMalformed);
        }

        [TestMethod]
        public void Unimplemented_Format_Version_Is_Skipped_Not_Parsed()
        {
            string v2Start = "/// @lsb-import v2 id=\"el-0001\"";
            string input = v2Start + Environment.NewLine + "future body" + Environment.NewLine + "/// @lsb-import /v2 id=\"el-0001\"";
            XenonMarkerParseResult r = XenonMarkerParser.Parse(input);

            AssertReconstruction(r);
            Assert.IsEmpty(r.Chunks, "an unimplemented version must be skipped, not parsed (plan §D1)");
            Assert.HasCount(1, r.Spans);
            Assert.IsFalse(r.Spans[0].Marked);
            Assert.AreEqual(input, r.Spans[0].Text);
            Assert.IsTrue(r.Warnings.Exists(w => w.Contains("v2")), "the warning must name the unimplemented version. Got: " + string.Join(" ; ", r.Warnings));
        }

        [TestMethod]
        public void Marker_Prefix_Almone_Is_Warned_Not_Failed()
        {
            string input = "/// @lsb-import" + Environment.NewLine + "code";
            XenonMarkerParseResult r = XenonMarkerParser.Parse(input);

            AssertReconstruction(r);
            Assert.IsEmpty(r.Chunks);
            Assert.IsGreaterThanOrEqualTo(1, r.Warnings.Count, "a marker-prefix-only line must produce a warning");
        }

        #endregion

        #region writer → parser round-trip (W1.4)

        [TestMethod]
        public void Writer_Output_RoundTrips_Through_Parser()
        {
            // Build a file exactly as XenonMarkerWriter would, then parse it back.
            string body1 = "// header comment";
            string body2 = "image \"Hymn_491_O Lord_0_7\"\r\n#caption ...";

            string file = XenonMarkerWriter.WrapChunk("sys:header", body1)
                + XenonMarkerWriter.WrapChunk("el-0001", body2, "LSBElementHymn", "HYMN", 12, false, "a1b2c3d4e5f60718", "HymnParser; (E) => E has <Caption>");

            XenonMarkerParseResult r = XenonMarkerParser.Parse(file);

            AssertReconstruction(r);
            Assert.HasCount(2, r.Chunks, "both chunks must parse back. Warnings: " + string.Join(" ; ", r.Warnings));
            Assert.IsEmpty(r.Warnings, string.Join(" ; ", r.Warnings));
            Assert.IsFalse(r.AnyMalformed);

            ImportChunk h = FindChunk(r, "sys:header");
            Assert.AreEqual(body1, h.XenonCode);

            ImportChunk e = FindChunk(r, "el-0001");
            Assert.AreEqual(body2, e.XenonCode, "chunk content must survive the round-trip byte-for-byte");
            Assert.AreEqual("LSBElementHymn", e.Type);
            Assert.AreEqual("HYMN", e.BlockType);
            Assert.AreEqual(12, e.ElementOrder);
            Assert.IsFalse(e.Inferred);
            Assert.AreEqual("a1b2c3d4e5f60718", e.SourceFingerprint);
            Assert.AreEqual("HymnParser; (E) => E has <Caption>", e.Generator);
        }

        [TestMethod]
        public void Writer_Empty_Body_RoundTrips()
        {
            string file = XenonMarkerWriter.WrapChunk("sys:pilot-a", string.Empty);
            XenonMarkerParseResult r = XenonMarkerParser.Parse(file);

            AssertReconstruction(r);
            ImportChunk c = FindChunk(r, "sys:pilot-a");
            Assert.AreEqual(string.Empty, c.XenonCode);
            Assert.IsFalse(c.Malformed);
        }

        [TestMethod]
        public void Writer_SpecialCharacter_Gen_RoundTrips()
        {
            string gen = "HymnParser; (E) => E has <Caption>; quotes become ' here; /* and */ neutralized";
            string file = XenonMarkerWriter.WrapChunk("el-0007", "body", "LSBElementHymn", "HYMN", 7, true, "deadbeefcafef00d", gen);
            XenonMarkerParseResult r = XenonMarkerParser.Parse(file);

            AssertReconstruction(r);
            ImportChunk c = FindChunk(r, "el-0007");
            Assert.IsTrue(c.Inferred, "inf=\"true\" must map to Inferred=true");
            Assert.AreEqual("deadbeefcafef00d", c.SourceFingerprint);
            // SanitizeValue replaces " with ' and neutralizes /* */ — the round-tripped value
            // must match what the writer actually emitted, not the raw input.
            Assert.AreEqual(XenonMarkerWriter.SanitizeValue(gen), c.Generator);
            Assert.IsFalse(c.Malformed, "a sanitized gen value is still a well-formed marker. Warnings: " + string.Join(" ; ", r.Warnings));
        }

        [TestMethod]
        public void Legacy_Unmarked_Text_Parses_To_A_Single_UserOwned_Span()
        {
            // EmitProvenance=false output has no markers at all — the R2 "sys:user" case.
            string legacy = "#set(\"global.rendermode.alpha\", \"legacy\")" + Environment.NewLine
                + "image \"Hymn_491_O Lord_0_7\"" + Environment.NewLine
                + "/// </MANUAL_UPDATE name='compatibility upgrade'>" + Environment.NewLine
                + "#caption ...";
            XenonMarkerParseResult r = XenonMarkerParser.Parse(legacy);

            AssertReconstruction(r);
            Assert.HasCount(1, r.Spans);
            Assert.IsFalse(r.Spans[0].Marked);
            Assert.AreEqual(legacy, r.Spans[0].Text);
            Assert.IsEmpty(r.Chunks);
            Assert.IsFalse(r.HasMarkers);
            Assert.IsEmpty(r.Warnings, "plain text with no marker attempts must not warn. Got: " + string.Join(" ; ", r.Warnings));
        }

        [TestMethod]
        public void User_Inserted_Text_Between_Chunks_Becomes_Its_Own_Span()
        {
            // R2: user pasted code between two chunks — it must survive as its own unmarked span.
            string file = XenonMarkerWriter.WrapChunk("sys:header", "h")
                + "#customdraw\r\n{\r\n    user code\r\n}\r\n"
                + XenonMarkerWriter.WrapChunk("sys:close", "c");

            XenonMarkerParseResult r = XenonMarkerParser.Parse(file);

            AssertReconstruction(r);
            Assert.HasCount(3, r.Spans, "header chunk + user span + close chunk");
            Assert.IsFalse(r.Spans[1].Marked);
            Assert.Contains("user code", r.Spans[1].Text);
            Assert.HasCount(2, r.Chunks);
        }

        #endregion

        #region TryFindSpan (R2-4: whole-file chunk span location)

        [TestMethod]
        public void TryFindSpan_WellFormed_File_Returns_Parsed_Spans()
        {
            string input = JoinLines(WellFormedLines);
            XenonMarkerParseResult r = XenonMarkerParser.Parse(input);

            // el-0001: start line 7 (WellFormedLines[6]), end line 10 (WellFormedLines[9]).
            int start, end;
            Assert.IsTrue(XenonMarkerParser.TryFindSpan(input, "el-0001", out start, out end));
            Assert.AreEqual(7, start);
            Assert.AreEqual(10, end);
            // Same span as the full parse would report (consistency with ParsedSpan).
            ParsedSpan parsed = r.Spans.Find(s => s.Marked && s.Chunk != null && s.Chunk.Id == "el-0001");
            Assert.IsNotNull(parsed);
            Assert.AreEqual(parsed.StartLine, start);
            Assert.AreEqual(parsed.EndLine, end);

            // sys:header: start line 2, end line 4.
            Assert.IsTrue(XenonMarkerParser.TryFindSpan(input, "sys:header", out start, out end));
            Assert.AreEqual(2, start);
            Assert.AreEqual(4, end);
        }

        [TestMethod]
        public void TryFindSpan_PrefixId_Never_Matches_LongerId()
        {
            // The id is matched as a quoted attribute value: id="el-0012" is not id="el-001".
            string input = "/// @lsb-import v1 id=\"el-0012\"" + Environment.NewLine
                + "body" + Environment.NewLine
                + "/// @lsb-import /v1 id=\"el-0012\"";

            int start, end;
            Assert.IsFalse(XenonMarkerParser.TryFindSpan(input, "el-001", out start, out end),
                "a shorter prefix id must not match a longer chunk id");
            Assert.AreEqual(0, start);
            Assert.AreEqual(0, end);

            Assert.IsTrue(XenonMarkerParser.TryFindSpan(input, "el-0012", out start, out end));
            Assert.AreEqual(1, start);
            Assert.AreEqual(3, end);
        }

        [TestMethod]
        public void TryFindSpan_MissingStartMarker_False()
        {
            string orphanEnd = "/// @lsb-import /v1 id=\"el-0001\"";
            int start, end;
            Assert.IsFalse(XenonMarkerParser.TryFindSpan(orphanEnd, "el-0001", out start, out end),
                "an end marker without its start marker is not a span");
            Assert.IsFalse(XenonMarkerParser.TryFindSpan("plain text", "el-0001", out start, out end));
            Assert.IsFalse(XenonMarkerParser.TryFindSpan(null, "el-0001", out start, out end));
            Assert.IsFalse(XenonMarkerParser.TryFindSpan("/// @lsb-import v1 id=\"el-0001\"", "", out start, out end),
                "an empty id never matches");
        }

        [TestMethod]
        public void TryFindSpan_UnterminatedChunk_False()
        {
            // A malformed (unterminated) chunk has no marker pair — the UI falls back to the
            // stored LineStart/LineEnd hint, so the locator must decline.
            string unterminated = "/// @lsb-import v1 id=\"el-0001\"" + Environment.NewLine
                + "body line one" + Environment.NewLine
                + "body line two";
            int start, end;
            Assert.IsFalse(XenonMarkerParser.TryFindSpan(unterminated, "el-0001", out start, out end));
        }

        [TestMethod]
        public void TryFindSpan_MismatchedEndMarker_Does_Not_Close()
        {
            // An end marker for a different chunk does not close the search (same rule as Parse).
            string input = "/// @lsb-import v1 id=\"el-0001\"" + Environment.NewLine
                + "body" + Environment.NewLine
                + "/// @lsb-import /v1 id=\"el-0002\"" + Environment.NewLine
                + "/// @lsb-import /v1 id=\"el-0001\"";
            int start, end;
            Assert.IsTrue(XenonMarkerParser.TryFindSpan(input, "el-0001", out start, out end));
            Assert.AreEqual(1, start);
            Assert.AreEqual(4, end, "the span must close at the matching end marker, not the mismatched one");
        }

        [TestMethod]
        public void TryFindSpan_Tolerates_Indentation_And_Mixed_Endings()
        {
            // Parse accepts leading/trailing whitespace on marker lines (plan §6.1); so must the locator.
            string input = "  /// @lsb-import v1 id=\"sys:header\"  \r\n"
                + "body\n"
                + "\t/// @lsb-import /v1 id=\"sys:header\"\r\n"
                + "trailer";
            int start, end;
            Assert.IsTrue(XenonMarkerParser.TryFindSpan(input, "sys:header", out start, out end));
            Assert.AreEqual(1, start);
            Assert.AreEqual(3, end);
        }

        #endregion
    }
}

