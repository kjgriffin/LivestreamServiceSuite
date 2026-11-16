using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using Xenon.AssetManagment;
using Xenon.SlideAssembly;

namespace LutheRun.ReImport
{
    /// <summary>
    /// Thrown when a pre-merge backup manifest (<c>backup.json</c>) cannot be read: malformed JSON
    /// or a <c>formatVersion</c> this build does not implement. Mirrors
    /// <see cref="ImportSnapshotFormatException"/> (plan §6.2: readers must refuse, with a clear
    /// message, versions they don't implement). The safe degradation is manual recovery — the old
    /// project file on disk is untouched by a re-import until the write step, and the backup zip
    /// (plan §10 decision 4) holds the replaced asset bytes.
    /// </summary>
    public class PreImportBackupFormatException : Exception
    {
        public PreImportBackupFormatException(string message) : base(message)
        {
        }

        public PreImportBackupFormatException(string message, Exception inner) : base(message, inner)
        {
        }
    }

    /// <summary>
    /// One <see cref="ProjectAsset"/>'s SETTABLE state, captured for the pre-merge backup
    /// (feature-implementation-plan.md §D6.5 step 4). The eight settable fields of
    /// <c>ProjectAsset</c> are copied verbatim; the computed properties (<c>CurrentPath</c>,
    /// <c>DisplayName</c>, <c>OriginalFilename</c>, <c>KindString</c>) are deliberately NOT
    /// serialized — they fall out of these fields on reconstruction, so a restored
    /// <c>ProjectAsset</c> compares identical to the original for every property the app reads.
    /// <para>
    /// <c>InternalDisplayName</c> is captured (not the computed <c>DisplayName</c>) because it is
    /// the source of truth: <c>DisplayName</c> derives from it and is meaningless to persist.
    /// </para>
    /// </summary>
    public class BackupAsset
    {
        public string Name { get; set; }
        public string OriginalPath { get; set; }
        public string LoadedTempPath { get; set; }
        public Guid Id { get; set; }
        public AssetType Type { get; set; }
        public string Extension { get; set; }
        public string Group { get; set; }
        public string InternalDisplayName { get; set; }

        /// <summary>
        /// The file that holds the asset's bytes (<see cref="ProjectAsset.CurrentPath"/>
        /// semantics: the temp copy when one exists, else the original). The backup zip's
        /// <c>assets/*</c> entry is written from this path (plan §10 decision 4: the zip is the
        /// only copy of a replaced image in v1).
        /// </summary>
        public string CurrentPath
        {
            get
            {
                if (LoadedTempPath != null)
                {
                    return LoadedTempPath;
                }
                return OriginalPath;
            }
        }

        /// <summary>Reconstructs the live <see cref="ProjectAsset"/> from this snapshot (all eight settable fields).</summary>
        public ProjectAsset ToProjectAsset()
        {
            return new ProjectAsset
            {
                Name = Name,
                OriginalPath = OriginalPath,
                LoadedTempPath = LoadedTempPath,
                Id = Id,
                Type = Type,
                Extension = Extension,
                Group = Group,
                InternalDisplayName = InternalDisplayName,
            };
        }
    }

    /// <summary>
    /// The pre-merge backup (feature-implementation-plan.md §D6.5 step 4; work item row :473) —
    /// the safety net the app has no undo stack for. Captured just before a re-import write:
    /// <list type="bullet">
    /// <item><c>TargetFile</c> — normalized via <see cref="ReImportTargets"/> (the same ordinal
    /// rule the write uses): <see cref="ReImportTargets.MainFile"/> for main targets, the exact
    /// key otherwise; <c>IsMain</c> records the classification.</item>
    /// <item><c>SourceCode</c> — the main file's text BEFORE the write (always captured, main or
    /// extra target — a restore re-applies it unconditionally).</item>
    /// <item><c>ExtraSourceFiles</c> — a full snapshot (COPY, so later mutations cannot corrupt
    /// the backup) of every extra file, so an extra-target restore also undoes any other state
    /// the session changed.</item>
    /// <item><c>Assets</c> — every <see cref="ProjectAsset"/>'s settable state (the "asset
    /// name→path list" of plan step 4), so the asset panel's list can be rebuilt after a
    /// replace/add merge (W4.5).</item>
    /// <item><c>CapturedAtUtc</c> — the capture time, for the post-merge report (plan step 6).</item>
    /// </list>
    /// <para>
    /// Deliberately NOT captured: the asset file BYTES. They live only in
    /// <c>&lt;project&gt;.prereimport-backup.zip</c> (plan §10 decision 4: backup-only for v1,
    /// no "restore previous image" action). The in-memory DTO is the restore input for project
    /// STATE; the zip is the manual-recovery input for image data.
    /// </para>
    /// </summary>
    public class PreImportBackup
    {
        /// <summary>The manifest version this build reads and writes (v1; the gate in <see cref="PreImportBackupCodec.Deserialize"/> refuses other versions).</summary>
        public const int CurrentFormatVersion = 1;

        /// <summary>Always <see cref="CurrentFormatVersion"/> on a captured backup; gated on read (not just defaulted) so a truncated manifest cannot masquerade as a valid v1.</summary>
        public int FormatVersion { get; set; } = CurrentFormatVersion;

        /// <summary>The target the re-import writes: <see cref="ReImportTargets.MainFile"/> for main targets, or the ExtraSourceFiles key exactly as given.</summary>
        public string TargetFile { get; set; } = ReImportTargets.MainFile;

        /// <summary>True when the target is the main project file (<see cref="ReImportTargets.IsMain"/>).</summary>
        public bool IsMain { get; set; } = true;

        /// <summary>The main file's text BEFORE the merge write (always captured — see class remarks).</summary>
        public string SourceCode { get; set; } = "";

        /// <summary>Snapshotted copy of the project's extra files BEFORE the merge write.</summary>
        public Dictionary<string, string> ExtraSourceFiles { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>Snapshotted settable state of every project asset BEFORE the merge write.</summary>
        public List<BackupAsset> Assets { get; set; } = new List<BackupAsset>();

        /// <summary>UTC capture time (for the post-merge report, plan §D6.5 step 6).</summary>
        public DateTime CapturedAtUtc { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// The outcome of one <see cref="PreImportBackupCodec.Restore"/> (plan §D6.5 step 4:
    /// "re-applies backup, MarkDirty()"). This class is never the source of an exception: every
    /// failure mode is a populated <see cref="Errors"/> list with <see cref="Succeeded"/> = false
    /// and NO mutation of the project (house style — cf. <see cref="ProjectWriteResult"/>).
    /// </summary>
    public class PreImportBackupRestoreResult
    {
        /// <summary>True when the project's state was re-applied from the backup.</summary>
        public bool Succeeded { get; set; }

        /// <summary>How many assets the restored project holds (the asset panel's new count).</summary>
        public int RestoredAssetCount { get; set; }

        /// <summary>Errors that prevented the restore (surface, never throw).</summary>
        public List<string> Errors { get; set; } = new List<string>();

        /// <summary>Non-fatal notes the UI may surface (kept for DTO symmetry with the other results).</summary>
        public List<string> Warnings { get; set; } = new List<string>();
    }

    /// <summary>
    /// The outcome of one <see cref="PreImportBackupCodec.WriteToZip"/> (plan §D6.5 step 4:
    /// backup "to a file beside the project"). Never the source of an exception — every failure
    /// mode is a populated <see cref="Errors"/> list with <see cref="Succeeded"/> = false and no
    /// file (or no new content) left behind (house style).
    /// </summary>
    public class PreImportBackupWriteResult
    {
        /// <summary>True when the zip (manifest + asset bytes) was written.</summary>
        public bool Succeeded { get; set; }

        /// <summary>The zip path that was written (empty on failure).</summary>
        public string Path { get; set; } = "";

        /// <summary>Non-fatal notes (e.g. an asset whose file was missing, so its bytes are absent — the manifest still names it).</summary>
        public List<string> Warnings { get; set; } = new List<string>();

        /// <summary>Errors that prevented the write (surface, never throw).</summary>
        public List<string> Errors { get; set; } = new List<string>();
    }

    /// <summary>
    /// The outcome of one <see cref="PreImportBackupCodec.ReadFromZip"/> — the
    /// backup-only / manual-recovery path (plan §10 decision 4): the manifest AND the asset
    /// bytes, so a user can pull a replaced image out of the zip after a botched merge. Never the
    /// source of an exception (house style).
    /// </summary>
    public class PreImportBackupReadResult
    {
        /// <summary>True when the manifest parsed (and the formatVersion gate passed).</summary>
        public bool Succeeded { get; set; }

        /// <summary>The manifest backup (null on failure).</summary>
        public PreImportBackup Backup { get; set; }

        /// <summary>
        /// The asset bytes, PARALLEL to <see cref="Backup"/>.Assets: <c>null</c> at index i means
        /// the zip has no <c>assets/*</c> entry for that asset (it was missing at backup time —
        /// see <see cref="Warnings"/>). Null overall on failure.
        /// </summary>
        public List<byte[]> AssetBytes { get; set; }

        /// <summary>Non-fatal notes (e.g. an asset with no bytes in the zip).</summary>
        public List<string> Warnings { get; set; } = new List<string>();

        /// <summary>Errors that prevented the read (surface, never throw).</summary>
        public List<string> Errors { get; set; } = new List<string>();
    }

    /// <summary>
    /// Writer/reader/restore for the pre-merge backup (feature-implementation-plan.md §D6.5 step
    /// 4; work item row :473). Two-tier contract, mirroring <see cref="ImportSnapshotCodec"/>:
    /// <para>
    /// <b>Result tier</b> — <see cref="Restore"/>, <see cref="WriteToZip"/>, <see cref="ReadFromZip"/>
    /// NEVER throw: null/blank input or any I/O failure degrades to a failed result DTO with
    /// populated <c>Errors</c> and NO mutation (restore) / no file (write). These run on the
    /// apply path, where the UI reads <c>Succeeded</c> instead of catching exceptions.
    /// </para>
    /// <para>
    /// <b>Codec tier</b> — <see cref="Capture"/>, <see cref="Serialize"/>, <see cref="Deserialize"/>,
    /// <see cref="BackupPathFor"/> THROW on bad input (<c>ArgumentNullException</c> /
    /// <see cref="PreImportBackupFormatException"/>): they are programmer-error territory, and a
    /// silent half-capture would be worse than an exception.
    /// </para>
    /// <para>
    /// The zip layout beside the project file (<c>&lt;project&gt;.prereimport-backup.zip</c>,
    /// <see cref="BackupPathFor"/>):
    /// <code>
    /// backup.json                          — the manifest (Serialize output: camelCase, indented)
    /// assets/{slot:0000}_{sanitizedName}   — one entry per asset, in Assets order; the bytes the
    ///                                        asset file held at write time (plan §10 decision 4)
    /// </code>
    /// The entry name is a deterministic function of the 1-based slot + the asset's
    /// <c>Name</c> (same sanitization on write and read), so the reader needs no extra manifest
    /// field. The engine takes the explicit zip path — path ownership is the glue's (MainWindow
    /// has no persistent project-file-path field; the capture helper passes it in).
    /// </para>
    /// </summary>
    public static class PreImportBackupCodec
    {
        /// <summary>
        /// JSON name of the version gate property. Checked explicitly (not just via the POCO
        /// default) so a truncated/corrupted manifest that deserializes to partial defaults can
        /// never masquerade as a valid v1 backup.
        /// </summary>
        const string FormatVersionJsonName = "formatVersion";

        /// <summary>Name of the manifest entry inside the zip.</summary>
        const string ManifestEntryName = "backup.json";

        /// <summary>Folder prefix of the asset-byte entries inside the zip.</summary>
        const string AssetsEntryFolder = "assets";

        /// <summary>
        /// Shared serializer settings: camelCase (matching the rest of the re-import JSON), nulls
        /// omitted on write, indented for inspection inside the zip. Unknown JSON properties are
        /// ignored on read (forward compatibility with future v1.x fields). Enumerations are
        /// written as their names so the manifest stays human-inspectable.
        /// </summary>
        static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() },
        };

        /// <summary>Characters that cannot appear in a zip entry's file-name part (invalid file-name chars + both separators).</summary>
        static readonly char[] InvalidEntryChars = BuildInvalidEntryChars();

        static char[] BuildInvalidEntryChars()
        {
            var set = new HashSet<char>(Path.GetInvalidFileNameChars());
            set.Add('/');
            set.Add('\\');
            return set.ToArray();
        }

        #region capture (codec tier — throws on bad input)

        /// <summary>
        /// Captures the pre-merge backup from the live project (plan §D6.5 step 4). The target
        /// classification uses the SAME ordinal rule as the write (<see cref="ReImportTargets"/>)
        /// — a case variant like "Main.xenon" is an extra-file target here, exactly as it is in
        /// <see cref="ProjectWriter.Write"/>.
        /// </summary>
        /// <param name="project">The live project. Must not be null.</param>
        /// <param name="targetFile">The re-import target (null/blank or "main.xenon" → main; otherwise an ExtraSourceFiles key).</param>
        /// <exception cref="ArgumentNullException"><paramref name="project"/> is null.</exception>
        public static PreImportBackup Capture(Project project, string targetFile)
        {
            if (project == null)
            {
                throw new ArgumentNullException(nameof(project));
            }

            bool isMain = ReImportTargets.IsMain(targetFile);
            var backup = new PreImportBackup
            {
                TargetFile = isMain ? ReImportTargets.MainFile : targetFile,
                IsMain = isMain,
                // Always captured (main OR extra target): a restore re-applies it unconditionally,
                // so an extra-target merge's restore also returns the main file to pre-merge text.
                SourceCode = project.SourceCode ?? "",
                CapturedAtUtc = DateTime.UtcNow,
            };

            // A COPY — later mutations of the project (the merge write itself) must not corrupt
            // the backup. null is an inconsistent state (TrustySave always initializes it); the
            // snapshot records it as "empty".
            backup.ExtraSourceFiles = project.ExtraSourceFiles == null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : new Dictionary<string, string>(project.ExtraSourceFiles, StringComparer.Ordinal);

            foreach (ProjectAsset asset in project.Assets ?? new List<ProjectAsset>())
            {
                if (asset == null)
                {
                    continue;
                }
                backup.Assets.Add(new BackupAsset
                {
                    Name = asset.Name,
                    OriginalPath = asset.OriginalPath,
                    LoadedTempPath = asset.LoadedTempPath,
                    Id = asset.Id,
                    Type = asset.Type,
                    Extension = asset.Extension,
                    Group = asset.Group,
                    InternalDisplayName = asset.InternalDisplayName,
                });
            }

            return backup;
        }

        #endregion

        #region restore (result tier — never throws, no mutation on failure)

        /// <summary>
        /// Re-applies a captured backup to the live project (plan §D6.5 step 4: "Restore
        /// pre-reimport state" — re-applies backup, then the glue calls <c>MarkDirty()</c>).
        /// Semantics: <c>SourceCode</c> is replaced; <c>ExtraSourceFiles</c> and <c>Assets</c>
        /// are mutated IN PLACE (Clear + refill; the dictionaries/lists are created only when
        /// null) so every other holder of the same instances sees the restored state. Asset BYTES
        /// are not restored (plan §10 decision 4 — the zip is the manual-recovery copy).
        /// Never throws — see <see cref="PreImportBackupRestoreResult"/>.
        /// </summary>
        public static PreImportBackupRestoreResult Restore(Project project, PreImportBackup backup)
        {
            var result = new PreImportBackupRestoreResult();

            // --- Input guards (never throw — the apply flow reads Succeeded, not exceptions). ---
            if (project == null)
            {
                result.Errors.Add(
                    "no project to restore into — the live project is missing (plan §D6.5 step 4); nothing was restored");
                return result;
            }

            if (backup == null)
            {
                result.Errors.Add(
                    "no backup to restore — the pre-merge backup was not captured (plan §D6.5 step 4); nothing was restored");
                return result;
            }

            try
            {
                project.SourceCode = backup.SourceCode ?? "";

                if (project.ExtraSourceFiles == null)
                {
                    project.ExtraSourceFiles = new Dictionary<string, string>(StringComparer.Ordinal);
                }
                project.ExtraSourceFiles.Clear();
                if (backup.ExtraSourceFiles != null)
                {
                    foreach (var entry in backup.ExtraSourceFiles)
                    {
                        project.ExtraSourceFiles[entry.Key] = entry.Value;
                    }
                }

                if (project.Assets == null)
                {
                    project.Assets = new List<ProjectAsset>();
                }
                project.Assets.Clear();
                if (backup.Assets != null)
                {
                    foreach (BackupAsset asset in backup.Assets)
                    {
                        if (asset == null)
                        {
                            continue;
                        }
                        project.Assets.Add(asset.ToProjectAsset());
                    }
                }

                result.RestoredAssetCount = project.Assets.Count;
                result.Succeeded = true;
            }
            catch (Exception ex)
            {
                // The assignments are plain POCO writes (they cannot realistically throw), but the
                // never-throw contract holds regardless: any escape becomes a failed result, not
                // an exception across the engine boundary (cf. ProjectWriter.Write's catch).
                result.Errors.Add(
                    "restore failed with " + ex.GetType().Name + " — " + ex.Message);
            }

            return result;
        }

        #endregion

        #region JSON (codec tier — throws on bad input)

        /// <summary>Serializes <paramref name="backup"/> to the v1 manifest (<c>backup.json</c> content).</summary>
        /// <exception cref="ArgumentNullException"><paramref name="backup"/> is null.</exception>
        public static string Serialize(PreImportBackup backup)
        {
            if (backup == null)
            {
                throw new ArgumentNullException(nameof(backup));
            }
            return JsonSerializer.Serialize(backup, JsonOptions);
        }

        /// <summary>
        /// Deserializes a v1 manifest and gates on <c>formatVersion</c> (mirroring
        /// <see cref="ImportSnapshotCodec.Deserialize"/>). Refuses — with a clear, user-facing
        /// message — malformed JSON, a missing/non-numeric version, and any version other than
        /// <see cref="PreImportBackup.CurrentFormatVersion"/>.
        /// </summary>
        /// <exception cref="ArgumentNullException"><paramref name="json"/> is null.</exception>
        /// <exception cref="PreImportBackupFormatException">The manifest is not valid v1 JSON.</exception>
        public static PreImportBackup Deserialize(string json)
        {
            if (json == null)
            {
                throw new ArgumentNullException(nameof(json));
            }

            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(json);
            }
            catch (JsonException ex)
            {
                throw new PreImportBackupFormatException("Pre-merge backup (backup.json) is not valid JSON: " + ex.Message, ex);
            }

            using (doc)
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    throw new PreImportBackupFormatException("Pre-merge backup (backup.json) is not a JSON object.");
                }

                if (!doc.RootElement.TryGetProperty(FormatVersionJsonName, out JsonElement versionElement) ||
                    versionElement.ValueKind != JsonValueKind.Number)
                {
                    throw new PreImportBackupFormatException(
                        "Pre-merge backup (backup.json) is missing a numeric 'formatVersion' — refusing to read an unversioned backup.");
                }

                int version;
                try
                {
                    version = versionElement.GetInt32();
                }
                catch (Exception ex) when (ex is FormatException or OverflowException)
                {
                    throw new PreImportBackupFormatException("Pre-merge backup (backup.json) 'formatVersion' is not an integer.", ex);
                }

                if (version != PreImportBackup.CurrentFormatVersion)
                {
                    throw new PreImportBackupFormatException(
                        $"Unsupported pre-merge backup formatVersion {version}; this build implements {PreImportBackup.CurrentFormatVersion}.");
                }

                try
                {
                    PreImportBackup backup = JsonSerializer.Deserialize<PreImportBackup>(doc.RootElement, JsonOptions);
                    if (backup == null)
                    {
                        throw new PreImportBackupFormatException("Pre-merge backup (backup.json) deserialized to null.");
                    }
                    return backup;
                }
                catch (JsonException ex)
                {
                    throw new PreImportBackupFormatException("Pre-merge backup (backup.json) does not map to the v1 schema: " + ex.Message, ex);
                }
            }
        }

        #endregion

        #region zip (result tier — never throws)

        /// <summary>
        /// Derives the backup zip path beside the project file (plan §D6.5 step 4:
        /// "<c>&lt;project&gt;.prereimport-backup.zip</c>"). The engine takes the explicit path —
        /// path ownership is the glue's.
        /// </summary>
        /// <exception cref="ArgumentNullException"><paramref name="projectPath"/> is null.</exception>
        /// <exception cref="ArgumentException"><paramref name="projectPath"/> is blank.</exception>
        public static string BackupPathFor(string projectPath)
        {
            if (projectPath == null)
            {
                throw new ArgumentNullException(nameof(projectPath));
            }
            if (string.IsNullOrWhiteSpace(projectPath))
            {
                throw new ArgumentException("a project file path is required to derive the backup location (plan §D6.5 step 4).", nameof(projectPath));
            }
            return projectPath + ".prereimport-backup.zip";
        }

        /// <summary>
        /// Writes the backup to <paramref name="zipPath">: the <c>backup.json</c> manifest plus
        /// one <c>assets/{slot:0000}_{sanitizedName}</c> entry per asset, holding the bytes the
        /// asset's <see cref="BackupAsset.CurrentPath"/> file has (plan §10 decision 4: the zip is
        /// the only copy of a replaced image in v1). An asset whose file is missing or unreadable
        /// is a WARNING, not an error (the manifest still names it; the old project file on disk
        /// still has its own copy). An existing zip is overwritten. Never throws — see
        /// <see cref="PreImportBackupWriteResult"/>.
        /// </summary>
        public static PreImportBackupWriteResult WriteToZip(PreImportBackup backup, string zipPath)
        {
            var result = new PreImportBackupWriteResult();

            // --- Input guards (never throw — no file is created). ---
            if (backup == null)
            {
                result.Errors.Add(
                    "no backup to write — the pre-merge backup was not captured (plan §D6.5 step 4); no file was written");
                return result;
            }

            if (string.IsNullOrWhiteSpace(zipPath))
            {
                result.Errors.Add("no backup path — the zip location is missing; no file was written");
                return result;
            }

            try
            {
                string directory = Path.GetDirectoryName(Path.GetFullPath(zipPath));
                if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                // FileMode.Create truncates an existing zip — the backup is always the LATEST
                // pre-merge state (plan §10 decision 1: no multi-generation history for v1).
                using (FileStream stream = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None))
                using (ZipArchive archive = new ZipArchive(stream, ZipArchiveMode.Create))
                {
                    ZipArchiveEntry manifest = archive.CreateEntry(ManifestEntryName);
                    using (StreamWriter writer = new StreamWriter(manifest.Open(), new UTF8Encoding(false)))
                    {
                        writer.Write(Serialize(backup));
                    }

                    int slot = 0;
                    foreach (BackupAsset asset in backup.Assets ?? new List<BackupAsset>())
                    {
                        slot++;
                        if (asset == null)
                        {
                            continue;
                        }

                        string path = asset.CurrentPath;
                        if (string.IsNullOrEmpty(path) || !File.Exists(path))
                        {
                            result.Warnings.Add(
                                "asset " + asset.Name + " has no readable file at " + (path ?? "(no path)") +
                                " — its bytes were not backed up; the manifest still names it");
                            continue;
                        }

                        byte[] bytes;
                        try
                        {
                            bytes = File.ReadAllBytes(path);
                        }
                        catch (Exception ex)
                        {
                            result.Warnings.Add(
                                "asset " + asset.Name + " bytes could not be read (" + ex.GetType().Name +
                                " — " + ex.Message + ") — its bytes were not backed up");
                            continue;
                        }

                        string entryName = AssetsEntryFolder + "/" + slot.ToString("0000") + "_" + SanitizeEntryName(asset.Name);
                        using (Stream source = new MemoryStream(bytes))
                        using (Stream entryStream = archive.CreateEntry(entryName).Open())
                        {
                            source.CopyTo(entryStream);
                        }
                    }
                }

                result.Succeeded = true;
                result.Path = zipPath;
            }
            catch (Exception ex)
            {
                result.Errors.Add(
                    "could not write the pre-merge backup zip to " + zipPath + " — " + ex.GetType().Name + ": " + ex.Message);
            }

            return result;
        }

        /// <summary>
        /// Reads a backup zip (plan §10 decision 4 — the backup-only / manual-recovery path):
        /// returns the manifest AND the asset bytes (<see cref="PreImportBackupReadResult.AssetBytes"/>,
        /// parallel to <c>Backup.Assets</c>, null where an entry is absent). Never throws — see
        /// <see cref="PreImportBackupReadResult"/>.
        /// </summary>
        public static PreImportBackupReadResult ReadFromZip(string zipPath)
        {
            var result = new PreImportBackupReadResult();

            // --- Input guards (never throw — nothing is read). ---
            if (string.IsNullOrWhiteSpace(zipPath))
            {
                result.Errors.Add("no backup path — the zip location is missing; nothing was read");
                return result;
            }

            if (!File.Exists(zipPath))
            {
                result.Errors.Add("the pre-merge backup zip was not found at " + zipPath + " — nothing was read");
                return result;
            }

            try
            {
                using (FileStream stream = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (ZipArchive archive = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    ZipArchiveEntry manifest = archive.GetEntry(ManifestEntryName);
                    if (manifest == null)
                    {
                        result.Errors.Add(
                            "the zip at " + zipPath + " has no backup.json manifest — it is not a pre-merge backup (plan §D6.5 step 4)");
                        return result;
                    }

                    string json;
                    using (StreamReader reader = new StreamReader(manifest.Open(), new UTF8Encoding(false)))
                    {
                        json = reader.ReadToEnd();
                    }

                    PreImportBackup backup = Deserialize(json);
                    result.Backup = backup;

                    List<BackupAsset> assets = backup.Assets ?? new List<BackupAsset>();
                    result.AssetBytes = new List<byte[]>(assets.Count);
                    int slot = 0;
                    foreach (BackupAsset asset in assets)
                    {
                        slot++;
                        byte[] bytes = null;
                        if (asset != null)
                        {
                            string entryName = AssetsEntryFolder + "/" + slot.ToString("0000") + "_" + SanitizeEntryName(asset.Name);
                            ZipArchiveEntry entry = archive.GetEntry(entryName);
                            if (entry != null)
                            {
                                using (Stream entryStream = entry.Open())
                                using (MemoryStream memory = new MemoryStream())
                                {
                                    entryStream.CopyTo(memory);
                                    bytes = memory.ToArray();
                                }
                            }
                            else
                            {
                                result.Warnings.Add(
                                    "asset " + asset.Name + " has no bytes in the zip (its file was missing at backup time)");
                            }
                        }
                        result.AssetBytes.Add(bytes);
                    }

                    result.Succeeded = true;
                }
            }
            catch (PreImportBackupFormatException ex)
            {
                // The formatVersion gate / schema refusal — surface its user-facing message verbatim.
                result.Errors.Add(ex.Message);
            }
            catch (Exception ex)
            {
                result.Errors.Add(
                    "could not read the pre-merge backup zip at " + zipPath + " — " + ex.GetType().Name + ": " + ex.Message);
            }

            return result;
        }

        /// <summary>
        /// Maps an asset name to the file-name part of its zip entry: invalid file-name
        /// characters (and both zip separators) become '_'; a blank name becomes "unnamed".
        /// Deterministic, so write and read agree on the entry name from the manifest alone.
        /// </summary>
        static string SanitizeEntryName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return "unnamed";
            }

            var chars = new char[name.Length];
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                chars[i] = Array.IndexOf(InvalidEntryChars, c) >= 0 ? '_' : c;
            }
            return new string(chars);
        }

        #endregion
    }
}
