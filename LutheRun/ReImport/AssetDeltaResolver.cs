using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Xenon.AssetManagment;

namespace LutheRun.ReImport
{
    /// <summary>
    /// The asset delta for a re-import (plan §D6.2, W3.3): which image assets the FINAL text
    /// references, what the project already has, and what changed. Pure with respect to the
    /// project — it reads current asset files only to hash them; it never mutates anything.
    ///
    /// Extraction is deliberately conservative: it targets the exact forms the LutheRun
    /// generator and its prefab blobs emit (verified against <c>LSBElementReadingComplex</c>,
    /// <c>LSBElementLiturgySung</c>, <c>LSBElementHymn</c> (bare <c>name;</c> lines inside
    /// <c>#stitchedimage</c> blocks), <c>Mk2CopyTitle-std</c> (<c>img[alias](name)</c>) and the
    /// creed/anthem prefab blobs (<c>asset=("name", "fg")</c>). Pilot lines (<c>run[…]@…;</c>)
    /// and arbitrary text never match because the name character set excludes Xenon syntax
    /// characters. Note the plan's <c>image "name"</c> form (Architecture.md :682) is stale —
    /// no generator or fixture emits it, so it is NOT matched.
    /// </summary>
    public static class AssetDeltaResolver
    {
        /// <summary>
        /// Regex character-class fragment for an asset name: letters, digits, underscore,
        /// dot, dash, space — everything except Xenon syntax characters. Spaces are required
        /// (hymn captions keep their spaces: <c>Hymn_Great Is Thy Faithfulness_1_5</c>);
        /// excluding syntax characters is what keeps <c>run[lectern](READING)@15:READING;</c>
        /// pilot lines and text lines from matching. Not a full regex — it is the body of a
        /// <c>[ … ]</c> character class, spliced into the patterns below.
        /// </summary>
        internal const string NameClass = "A-Za-z0-9_.\\- ";

        // #litimage(Name) / #fullimage(Name) / #fitimage(Name) / #filterimage(Name) — one asset
        // argument (generator: LSBElementReadingComplex.cs:123/127, LSBElementLiturgySung.cs:127).
        private static readonly Regex ImageCommandPattern = new Regex(
            "#(?:litimage|fullimage|fitimage|filterimage)\\s*\\(\\s*(" + "[" + NameClass + "]+?)\\s*\\)",
            RegexOptions.Compiled);

        // asset=("Name", "fg") — prefab blobs (ApostlesCreed.txt:6, AnthemTemplate.txt); also
        // matches the filter-chain form centerassetfill::asset=(Name); (XenonASTFilterImage).
        private static readonly Regex AssetArgPattern = new Regex(
            "asset\\s*=\\s*\\(\\s*\"?(" + "[" + NameClass + "]+?)\"?\\s*(?:,|\\))",
            RegexOptions.Compiled);

        // img[alias](Name) — Mk2CopyTitle-std.txt:21/22 (emitted with a "$>$>" prefix, which
        // the unanchored pattern tolerates).
        private static readonly Regex ImgAliasPattern = new Regex(
            "img\\s*\\[[^\\]]*\\]\\s*\\(\\s*(" + "[" + NameClass + "]+?)\\s*\\)",
            RegexOptions.Compiled);

        // The #stitchedimage command line itself (anchored: the word may otherwise appear in a
        // unit's generator string or body text and must not open a block).
        private static readonly Regex StitchedCommandLinePattern = new Regex(
            @"^\s*#stitchedimage\b",
            RegexOptions.Compiled);

        // Bare "Name;" line — ONLY valid inside a #stitchedimage block (LSBElementHymn.cs:434–442
        // emits exactly that shape), so this runs per-line within block tracking, not globally.
        private static readonly Regex StitchedNameLinePattern = new Regex(
            "^\\s*(" + "[" + NameClass + "]+?)\\s*;\\s*$",
            RegexOptions.Compiled | RegexOptions.Multiline);

        /// <summary>
        /// Extract the asset names referenced by <paramref name="text"/> (the final Xenon text),
        /// deduplicated in first-occurrence order. Pure and total — <c>null</c>/empty input
        /// yields an empty list (parser-side contract: never throws on bad input, W1.2 precedent).
        /// </summary>
        public static List<string> ExtractAssetNames(string text)
        {
            var names = new List<string>();
            if (string.IsNullOrEmpty(text))
            {
                return names;
            }

            void Add(MatchCollection matches)
            {
                foreach (Match match in matches)
                {
                    string name = match.Groups[1].Value.Trim();
                    if (name.Length > 0 && !names.Contains(name))
                    {
                        names.Add(name);
                    }
                }
            }

            Add(ImageCommandPattern.Matches(text));
            Add(AssetArgPattern.Matches(text));
            Add(ImgAliasPattern.Matches(text));
            Add(StitchedNameLinePattern.Matches(StitchedImageBlocks(text)));
            return names;
        }

        /// <summary>
        /// The asset delta for <paramref name="finalText"/> (plan §D6.2):
        /// <list type="bullet">
        /// <item><c>Added</c> — referenced by the final text but absent from
        /// <paramref name="currentAssets"/> (create from staged bitmaps, group "LSB").</item>
        /// <item><c>Replaced</c> — referenced and present, but the staged bytes' hash differs
        /// from the current asset file's hash (replace the bitmap, keep <c>Name</c>/<c>Id</c>).
        /// A name with no staged bytes is NOT replaced — the new run did not stage it, so the
        /// current file is by definition unchanged.</item>
        /// <item><c>Orphans</c> — current group-<c>LSB</c> assets no longer referenced (report
        /// only; NG4).</item>
        /// </list>
        /// </summary>
        /// <param name="finalText">The final (post-decisions) target text to extract from.</param>
        /// <param name="currentAssets">The project's asset list (<c>project.Assets</c>); <c>null</c> = none.</param>
        /// <param name="stagedBytes">
        /// New-run asset bytes keyed by asset name (the exact bytes the merge would save, e.g.
        /// the PNG encoding of the staged bitmap); <c>null</c> = none staged.
        /// </param>
        public static AssetDelta Resolve(
            string finalText,
            IEnumerable<ProjectAsset> currentAssets,
            IReadOnlyDictionary<string, byte[]> stagedBytes)
        {
            if (finalText == null)
            {
                throw new ArgumentNullException(nameof(finalText));
            }

            List<string> referenced = ExtractAssetNames(finalText);

            // First occurrence wins — matches the compiler's resolution (project.Assets.Find by name).
            var currentByName = new Dictionary<string, ProjectAsset>(StringComparer.Ordinal);
            if (currentAssets != null)
            {
                foreach (ProjectAsset asset in currentAssets)
                {
                    if (asset != null && !string.IsNullOrEmpty(asset.Name) && !currentByName.ContainsKey(asset.Name))
                    {
                        currentByName[asset.Name] = asset;
                    }
                }
            }

            var delta = new AssetDelta();
            var orphanNames = new HashSet<string>(referenced, StringComparer.Ordinal);

            foreach (string name in referenced)
            {
                if (!currentByName.TryGetValue(name, out ProjectAsset current))
                {
                    delta.Added.Add(name);
                    continue;
                }

                if (stagedBytes == null || !stagedBytes.TryGetValue(name, out byte[] staged))
                {
                    // Not re-staged this run → current file unchanged → no replace.
                    continue;
                }

                string newHash = Sha256Hex(staged);
                string currentHash = HashAssetFile(current);
                if (newHash != currentHash)
                {
                    delta.Replaced.Add(new AssetReplace
                    {
                        Name = name,
                        CurrentSha256 = currentHash,
                        NewSha256 = newHash,
                    });
                }
            }

            if (currentAssets != null)
            {
                var reported = new HashSet<string>(StringComparer.Ordinal);
                foreach (ProjectAsset asset in currentAssets)
                {
                    if (asset != null
                        && asset.Group == "LSB"
                        && !string.IsNullOrEmpty(asset.Name)
                        && !orphanNames.Contains(asset.Name)
                        && reported.Add(asset.Name))
                    {
                        delta.Orphans.Add(asset.Name);
                    }
                }
            }

            return delta;
        }

        /// <summary>SHA-256 (lowercase hex) of the asset file at <see cref="ProjectAsset.CurrentPath"/>; <c>""</c> when missing/unreadable.</summary>
        internal static string HashAssetFile(ProjectAsset asset)
        {
            if (asset == null || string.IsNullOrEmpty(asset.CurrentPath))
            {
                return "";
            }

            try
            {
                return Sha256Hex(File.ReadAllBytes(asset.CurrentPath));
            }
            catch
            {
                return "";
            }
        }

        /// <summary>SHA-256 (lowercase hex) of the bytes.</summary>
        public static string Sha256Hex(byte[] bytes)
        {
            if (bytes == null)
            {
                throw new ArgumentNullException(nameof(bytes));
            }

            using (SHA256 sha = SHA256.Create())
            {
                byte[] digest = sha.ComputeHash(bytes);
                return Convert.ToHexString(digest).ToLowerInvariant();
            }
        }

        /// <summary>
        /// The concatenation of the line-ranges that form <c>#stitchedimage</c> blocks: from the
        /// line after the <c>#stitchedimage(…)</c> command through its closing brace (brace
        /// counting, so nested braces inside the block don't end it early). Only these ranges
        /// are eligible for the bare <c>Name;</c> line match.
        /// </summary>
        private static string StitchedImageBlocks(string text)
        {
            var blocks = new List<string>();
            string[] lines = text.Split('\n');

            bool commandSeen = false;  // saw a #stitchedimage(…) command line, expecting its block
            bool inBlock = false;      // inside the block's { … }
            int depth = 0;             // brace depth inside the current block
            var current = new List<string>();

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].TrimEnd('\r');

                if (inBlock)
                {
                    current.Add(line);
                    depth += BraceDelta(line);
                    if (depth <= 0)
                    {
                        // Block closed.
                        inBlock = false;
                        commandSeen = false;
                        depth = 0;
                        blocks.Add(string.Join("\n", current));
                        current.Clear();
                    }
                    continue;
                }

                if (commandSeen)
                {
                    // Expecting the block's opening brace (generated form puts it on its own line).
                    if (line.Contains('{'))
                    {
                        inBlock = true;
                        depth = BraceDelta(line);
                        if (depth <= 0)
                        {
                            // Degenerate "{}" on one line — an empty block; nothing to extract.
                            inBlock = false;
                            depth = 0;
                        }
                    }
                    else if (!string.IsNullOrWhiteSpace(line))
                    {
                        // A non-blank line that is not the opening brace: the block never started
                        // (or is malformed) — abandon this command (degrade gracefully, W1.2).
                        commandSeen = false;
                    }
                    continue;
                }

                if (StitchedCommandLinePattern.IsMatch(line))
                {
                    commandSeen = true;
                }
            }

            // Unclosed block: still extract what we saw (degrade gracefully, W1.2 precedent).
            if (current.Count > 0)
            {
                blocks.Add(string.Join("\n", current));
            }

            return string.Join("\n", blocks);
        }

        /// <summary>Net brace delta of a line (opens minus closes).</summary>
        private static int BraceDelta(string line)
        {
            int delta = 0;
            foreach (char ch in line)
            {
                if (ch == '{')
                {
                    delta++;
                }
                else if (ch == '}')
                {
                    delta--;
                }
            }
            return delta;
        }
    }
}
