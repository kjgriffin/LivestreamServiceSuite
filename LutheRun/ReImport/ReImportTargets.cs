using System;

namespace LutheRun.ReImport
{
    /// <summary>
    /// The canonical main-target rule shared by the whole re-import pipeline (W4.2, plan §D6.5):
    /// a target file is the MAIN project file when it is null/blank or exactly
    /// <see cref="MainFile"/> — the name the app's machinery uses for the main file
    /// (SourceEditorTabManager.defaults, MainWindow.UpdateEditorTreeView, and
    /// <c>XenonCompiler.MultiCompile</c>'s main-file label, XenonCompiler.cs:192) — and
    /// everything else is an <see cref="Xenon.SlideAssembly.Project.ExtraSourceFiles"/> key.
    /// <para>
    /// <see cref="ProjectWriter"/> (the write) and <see cref="CompileGate"/>.BuildCandidate
    /// (the compile of the exact post-write state) MUST agree on this rule: the gate's contract
    /// is to compile the project the write would produce, and a disagreement means the gate
    /// checks a different project than the write creates.
    /// </para>
    /// <para>
    /// The name match is EXACT (ordinal), deliberately mirroring the app's own machinery, which
    /// compares file names ordinally (the <c>defaults</c> dictionary's default comparer is
    /// <c>StringComparer.Ordinal</c>; UpdateEditorTreeView's <c>!= "main.xenon"</c> test). A
    /// case variant such as "Main.xenon" is therefore an ExtraSourceFiles key in the app's eyes,
    /// and the write treats it as one — the text lands where the app would look for it.
    /// </para>
    /// </summary>
    public static class ReImportTargets
    {
        /// <summary>
        /// The app's canonical main-file name (SourceEditorTabManager.defaults,
        /// MainWindow.UpdateEditorTreeView, XenonCompiler.MultiCompile's "main.xenon" label).
        /// </summary>
        public const string MainFile = "main.xenon";

        /// <summary>
        /// True when <paramref name="targetFile"/> names the MAIN project file (null/blank or
        /// exactly <see cref="MainFile"/>), false when it names an ExtraSourceFiles entry.
        /// </summary>
        public static bool IsMain(string targetFile)
        {
            return string.IsNullOrWhiteSpace(targetFile)
                || string.Equals(targetFile, MainFile, StringComparison.Ordinal);
        }
    }
}
