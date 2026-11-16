using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using Xenon.AssetManagment;
using Xenon.SlideAssembly;

namespace LutheRun.ReImport
{
    /// <summary>
    /// The outcome of one <see cref="AssetApplier.Apply"/> (plan §D6.2, work item row :475).
    /// This class is never the source of an exception: every failure mode is a populated
    /// <see cref="Errors"/> list with <see cref="Succeeded"/> = false — the apply flow (W5.5)
    /// reads <c>Succeeded</c> and the lists, not exceptions (house style — cf.
    /// <see cref="ProjectWriteResult"/> and <see cref="PreImportBackupRestoreResult"/>).
    /// <para>
    /// Per-asset failures degrade, they do not abort (R8: "merge can proceed … — never a hard
    /// fail"): a failed Added/Replaced asset is named in <see cref="Errors"/> and simply not
    /// applied, while the other assets apply as usual. The project is never left half-invalid —
    /// each applied asset is complete (bytes on disk + a <c>ProjectAsset</c> pointing at them)
    /// before the next one is touched.
    /// </para>
    /// </summary>
    public class AssetApplyResult
    {
        /// <summary>True when no asset failed to apply (<see cref="Errors"/> is empty).</summary>
        public bool Succeeded { get; set; }

        /// <summary>How many <c>Added</c> assets were created in the project.</summary>
        public int AddedApplied { get; set; }

        /// <summary>How many <c>Replaced</c> assets had their bitmap updated in place.</summary>
        public int ReplacedApplied { get; set; }

        /// <summary>
        /// The delta's <c>Orphans</c> (current group-LSB assets no longer referenced) — carried
        /// through for the post-merge report (plan §D6.5 step 6). NG4: they are REPORTED ONLY —
        /// the applier never deletes them, and v1 adds no delete action either.
        /// </summary>
        public List<string> Orphans { get; set; } = new List<string>();

        /// <summary>Per-asset failures (surface, never throw — R8).</summary>
        public List<string> Errors { get; set; } = new List<string>();

        /// <summary>Non-fatal notes the UI may surface (kept for DTO symmetry with the other results).</summary>
        public List<string> Warnings { get; set; } = new List<string>();
    }

    /// <summary>
    /// The asset-apply step of a re-import merge (feature-implementation-plan.md §D6.2 step 2;
    /// work item row :475) — the UI-free function that takes the <see cref="AssetDelta"/> the
    /// W3.3 resolver computed and materializes it in the live <see cref="Project"/>:
    /// <list type="bullet">
    /// <item><b>Added</b> (referenced by the final text, absent from the project) → create a
    /// new <see cref="ProjectAsset"/> from the run's staged bitmap, group "LSB" — the same
    /// code path as <see cref="Project.CreateImageAsset"/> (plan §D6.2: "create from staged
    /// bitmaps (same code path as Project.CreateImageAsset, group \"LSB\")").</item>
    /// <item><b>Replaced</b> (referenced and present, content hash differs) → save the new
    /// bitmap and point the EXISTING <see cref="ProjectAsset"/> at it, keeping <c>Name</c> and
    /// <c>Id</c> so every existing reference to the asset stays valid (R4: "replace-by-name
    /// keeps ProjectAsset.Id stable").</item>
    /// <item><b>Orphans</b> (current group-LSB, no longer referenced) → <b>report only</b>
    /// (NG4: no automatic deletion; v1 adds no delete action — the W4.3 backup zip is the
    /// recovery path).</item>
    /// </list>
    /// <para>
    /// Why the mechanics are mirrored instead of calling <see cref="Project.CreateImageAsset"/>
    /// directly: that method swallows every exception (Project.cs:205-207) and reports nothing —
    /// a failed save (no <c>LoadTmpPath</c>, missing <c>assets\</c> folder, locked file) is
    /// indistinguishable from success without post-hoc inspection, and it cannot serve the
    /// Replaced case at all (it always mints a fresh <c>Guid</c> and appends a second asset
    /// with the same name, which would silently break the compiler's name-based resolution —
    /// first occurrence wins, <c>ProjectWriter</c>/resolver contract). Mirroring the exact save
    /// convention (<c>{LoadTmpPath}\assets\{last URL segment}</c>) with explicit, per-asset
    /// error reporting gives the same result on success and a clean failure on the inputs that
    /// would have been swallowed.
    /// </para>
    /// <para>
    /// Never throws: every failure mode (null project, a null delta, a missing staged bitmap —
    /// R8, a blank <c>LoadTmpPath</c>, an uncreatable folder, a failed bitmap save) degrades to
    /// a populated <see cref="Errors"/> entry and <see cref="AssetApplyResult.Succeeded"/> =
    /// false, with each OTHER asset still applied (R8: the merge proceeds). On failure of a
    /// given asset, THAT asset's state is untouched (no partial asset, no dangling name).
    /// </para>
    /// <para>
    /// Ordering: Added first, then Replaced — the resolver's lists are disjoint by
    /// construction, so the order only affects the report's readability. The app's bookkeeping
    /// the engine must not own (plan §D6.5 step 5: "update asset panel") is the W5.5 glue's —
    /// SlideCreater\MainWindow's <c>ShowProjectAssets()</c> (MainWindow.xaml.cs:709), called by
    /// the apply flow after this returns.
    /// </para>
    /// </summary>
    public static class AssetApplier
    {
        /// <summary>
        /// Applies <paramref name="delta"/> to <paramref name="project"/> using the run's
        /// <paramref name="staged"/> assets (keyed by asset name — the same ordinal keys
        /// <see cref="AssetDeltaResolver"/> and the pipeline's staging callback use).
        /// Never throws — see <see cref="AssetApplyResult"/>.
        /// </summary>
        /// <param name="project">The live project to mutate. Must not be null.</param>
        /// <param name="delta">The asset delta to apply (W3.3 <see cref="AssetDeltaResolver.Resolve"/> output).</param>
        /// <param name="staged">The run's staged assets (<see cref="ReImportResult.StagedAssets"/>); null = none.</param>
        public static AssetApplyResult Apply(Project project, AssetDelta delta, IReadOnlyDictionary<string, StagedAsset> staged)
        {
            var result = new AssetApplyResult();

            // Orphans are carried through for the post-merge report regardless of anything else
            // (NG4: report only — the applier never deletes them).
            if (delta != null && delta.Orphans != null)
            {
                result.Orphans.AddRange(delta.Orphans);
            }

            // --- Input guards (never throw — the apply flow reads Succeeded, not exceptions). ---
            if (project == null)
            {
                result.Errors.Add(
                    "no project to apply the asset delta to — the live project is missing (plan §D6.2); nothing was applied");
                return result;
            }

            if (delta == null)
            {
                result.Errors.Add(
                    "no asset delta to apply — the delta was not computed (plan §D6.2 step 2); nothing was applied");
                return result;
            }

            if (project.Assets == null)
            {
                // Inconsistent state — the Project property initializer always creates the list
                // (Project.cs:32). Create it rather than fail, mirroring
                // PreImportBackupCodec.Restore: an Added apply has to add somewhere, and an
                // empty list is exactly what a no-asset project would look like.
                project.Assets = new List<ProjectAsset>();
            }

            // --- Added: create from the staged bitmaps (plan §D6.2, group "LSB"). ---
            foreach (string name in delta.Added ?? new List<string>())
            {
                if (ApplyAdded(project, staged, name, result))
                {
                    result.AddedApplied++;
                }
            }

            // --- Replaced: swap the bitmap IN PLACE, keeping Name/Id (R4). ---
            foreach (AssetReplace replace in delta.Replaced ?? new List<AssetReplace>())
            {
                if (replace == null)
                {
                    continue;
                }
                if (ApplyReplaced(project, staged, replace, result))
                {
                    result.ReplacedApplied++;
                }
            }

            result.Succeeded = result.Errors.Count == 0;
            return result;
        }

        /// <summary>
        /// Creates one <c>Added</c> asset: saves the staged bitmap under the
        /// <see cref="Project.CreateImageAsset"/> convention and appends the
        /// <see cref="ProjectAsset"/> with EXACTLY that method's field shape (fresh <c>Guid</c>,
        /// <c>OriginalPath</c> = the source URL, <c>LoadedTempPath</c> = the saved file,
        /// <c>Type</c> = Image, <c>Extension</c> from the URL, <c>Group</c> from the staged asset
        /// — "LSB" for imports). Returns true when the asset was created.
        /// </summary>
        static bool ApplyAdded(Project project, IReadOnlyDictionary<string, StagedAsset> staged, string name, AssetApplyResult result)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                result.Errors.Add("an Added asset in the delta has a blank name — skipping it (the delta is malformed)");
                return false;
            }

            // A name the project already holds would create a DUPLICATE — the compiler resolves
            // assets by name (first occurrence wins), so the second asset would be dead weight
            // and the panel would show a confusing twin. The resolver never produces this (Added
            // = referenced − current), so treat it as an inconsistent delta, not a retryable I/O fault.
            if (FindAsset(project, name) != null)
            {
                result.Errors.Add(
                    "asset '" + name + "' is in the delta's Added list but the project already has an asset with that name — " +
                    "refusing to create a duplicate (name resolution would be ambiguous); nothing was created");
                return false;
            }

            string path;
            StagedAsset stagedAsset;
            if (!SaveStagedBitmap(project, staged, name, out stagedAsset, out path, result))
            {
                return false;
            }

            // The CreateImageAsset field shape (Project.cs:193-202), minus its swallowed
            // exceptions: the save above succeeded and was verified, so the asset is real.
            var asset = new ProjectAsset
            {
                Id = Guid.NewGuid(),
                LoadedTempPath = path,
                Name = name,
                OriginalPath = stagedAsset.Url ?? "",
                Type = AssetType.Image,
                Extension = System.IO.Path.GetExtension(stagedAsset.Url ?? ""),
                Group = string.IsNullOrWhiteSpace(stagedAsset.Group) ? "LSB" : stagedAsset.Group,
            };
            project.Assets.Add(asset);
            return true;
        }

        /// <summary>
        /// Applies one <c>Replaced</c> asset: saves the new bitmap and re-points the EXISTING
        /// <see cref="ProjectAsset"/> at it via <c>LoadedTempPath</c> (so
        /// <see cref="ProjectAsset.CurrentPath"/> — what the asset panel, the save path, and the
        /// compiler read — serves the new bytes). <c>Name</c>, <c>Id</c>, <c>Group</c>,
        /// <c>Type</c>, <c>Extension</c> and <c>InternalDisplayName</c> are deliberately NOT
        /// touched: the references that named this asset stay valid (R4) and the asset's identity
        /// is unchanged — only its image was. <c>OriginalPath</c> (the original source) is
        /// likewise untouched: it is provenance, not the current bytes. Returns true when the
        /// asset was updated.
        /// </summary>
        static bool ApplyReplaced(Project project, IReadOnlyDictionary<string, StagedAsset> staged, AssetReplace replace, AssetApplyResult result)
        {
            string name = replace.Name ?? "";
            if (string.IsNullOrWhiteSpace(name))
            {
                result.Errors.Add("a Replaced asset in the delta has a blank name — skipping it (the delta is malformed)");
                return false;
            }

            // First occurrence by name — the same resolution the compiler and the W3.3 resolver
            // use (project.Assets.Find by name; "first occurrence wins" in AssetDeltaResolver).
            ProjectAsset existing = FindAsset(project, name);
            if (existing == null)
            {
                result.Errors.Add(
                    "asset '" + name + "' is in the delta's Replaced list but the project has no asset with that name — " +
                    "nothing was replaced (the delta is inconsistent with the project's asset list)");
                return false;
            }

            string path;
            StagedAsset stagedAsset;
            if (!SaveStagedBitmap(project, staged, name, out stagedAsset, out path, result))
            {
                return false;
            }

            // The in-place swap: LoadedTempPath is the only field that CurrentPath consults first
            // (ProjectAsset.cs:8-18), so flipping it repoints every consumer at the new file.
            // The asset's own instance is mutated (no Clear/refill) — every other holder of the
            // list, and any reference the merge text still points at by name/Id, sees the new
            // bytes. The old file's bytes are safe: W4.3's backup zip captured them pre-apply
            // (plan §10 decision 4).
            existing.LoadedTempPath = path;
            return true;
        }

        /// <summary>
        /// Saves one staged bitmap under the <see cref="Project.CreateImageAsset"/> file
        /// convention (<c>{LoadTmpPath}\assets\{last URL segment}</c>, Project.cs:189) and
        /// verifies the file landed. Returns true (with the path) on success; on failure adds
        /// a per-asset <see cref="AssetApplyResult.Errors"/> entry and returns false — the
        /// never-throw, per-asset-degrade contract (R8).
        /// </summary>
        static bool SaveStagedBitmap(
            Project project,
            IReadOnlyDictionary<string, StagedAsset> staged,
            string assetName,
            out StagedAsset stagedAsset,
            out string path,
            AssetApplyResult result)
        {
            path = null;
            stagedAsset = null;

            // The staged bitmap is the whole payload — without it there is nothing to apply
            // (R8: a download/staging failure degrades to "asset not applied", never a crash).
            if (staged == null
                || !staged.TryGetValue(assetName, out stagedAsset)
                || stagedAsset == null
                || stagedAsset.Bitmap == null)
            {
                result.Errors.Add(
                    "asset '" + assetName + "' has no staged bitmap from the new run (a download or staging failure — R8) — " +
                    "it was not applied and the project's existing state for it is untouched");
                return false;
            }

            string url = stagedAsset.Url ?? "";
            string fileName = FileLeaf(url);
            if (string.IsNullOrEmpty(fileName))
            {
                result.Errors.Add(
                    "asset '" + assetName + "' has no source URL, so its asset file name cannot be derived (the " +
                    "CreateImageAsset convention needs the URL's last segment) — it was not applied");
                return false;
            }

            if (string.IsNullOrWhiteSpace(project.LoadTmpPath))
            {
                result.Errors.Add(
                    "asset '" + assetName + "' cannot be saved — the project has no asset temp directory (LoadTmpPath is blank; " +
                    "the project was not created with a temp asset store, Project.cs:113) — it was not applied");
                return false;
            }

            // The Project(bool withtemp=true, …) constructor already creates this folder
            // (Project.cs:115); re-creating is idempotent and covers projects built by other
            // paths — CreateImageAsset's silent failure mode (a Save into a missing folder)
            // becomes a clean per-asset error instead.
            string assetsFolder = Path.Combine(project.LoadTmpPath, "assets");
            try
            {
                Directory.CreateDirectory(assetsFolder);
            }
            catch (Exception ex)
            {
                result.Errors.Add(
                    "asset '" + assetName + "' cannot be saved — the assets folder could not be created at " +
                    assetsFolder + " (" + ex.GetType().Name + ": " + ex.Message + ")");
                return false;
            }

            path = Path.Combine(assetsFolder, fileName);
            try
            {
                stagedAsset.Bitmap.Save(path);
            }
            catch (Exception ex)
            {
                result.Errors.Add(
                    "asset '" + assetName + "' could not be saved to " + path + " — " + ex.GetType().Name + ": " + ex.Message);
                return false;
            }

            // CreateImageAsset's contract is "save then add the asset"; a Save that returns
            // without throwing yet left no file would be the silent-failure case this class
            // exists to surface — verify, and fail the asset (not the apply) if it is missing.
            if (!File.Exists(path))
            {
                result.Errors.Add(
                    "asset '" + assetName + "' reported a successful save to " + path + " but the file is missing — " +
                    "treating it as a save failure; it was not applied");
                path = null;
                return false;
            }

            return true;
        }

        /// <summary>
        /// The first project asset whose <c>Name</c> equals <paramref name="name"/>
        /// (ordinal, case-sensitive) — the same first-occurrence resolution the compiler's
        /// name lookup and the W3.3 resolver use; null when absent.
        /// </summary>
        internal static ProjectAsset FindAsset(Project project, string name)
        {
            if (project == null || project.Assets == null || string.IsNullOrEmpty(name))
            {
                return null;
            }

            foreach (ProjectAsset asset in project.Assets)
            {
                if (asset != null && string.Equals(asset.Name, name, StringComparison.Ordinal))
                {
                    return asset;
                }
            }
            return null;
        }

        /// <summary>
        /// The last segment of a (web) URL — <c>sourceurl.Split("/").Last()</c>, exactly
        /// <see cref="Project.CreateImageAsset"/> (Project.cs:189). "" for blank input.
        /// </summary>
        internal static string FileLeaf(string url)
        {
            if (string.IsNullOrEmpty(url))
            {
                return "";
            }
            return url.Split('/').Last();
        }
    }
}
