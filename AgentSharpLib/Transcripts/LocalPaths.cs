using System.Text.RegularExpressions;

namespace AgentSharpLib.Transcripts;

/// <summary>Takes the folders off this device's full paths, so a transcript that is passed on does not show them.</summary>
internal static class LocalPaths
{
    // One word of a folder name. A folder may have up to five, as "Program Files (x86)" has three.
    private const string Word = @"[^\s\\/:*?""<>|`]+";

    // Where a full path starts (a drive, a Git Bash or WSL drive, a home or temporary folder, or a file: link to
    // one), then every folder up to the last name. The separator is whichever the path uses first, doubled in JSON.
    private static readonly Regex Folders = new(
        @"(?:file:///?)?(?:(?<![A-Za-z0-9])[A-Za-z]:(?=[\\/])|(?<![\w./\\:~-])(?:/(?:mnt/)?[c-h](?=/)|/(?:home|Users|tmp)(?=/)|~(?=[\\/])))" +
        @"(?<sep>\\{1,2}|/)" +
        $@"(?:{Word}(?: {Word}){{0,4}}\k<sep>(?=[^\s\\/""'`<>|]))*",
        RegexOptions.Compiled);

    /// <summary><paramref name="text"/> with each full path cut to "./" and its last name.</summary>
    public static string Shorten(string text) => Folders.Replace(text, "./");
}
