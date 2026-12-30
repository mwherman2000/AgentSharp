using AgentSharpLib.Context;

namespace AgentSharpLib;

/// <summary>What a Pando Intellectual said when called.</summary>
public sealed record CallResult(string Persona, string Reply);

/// <summary>
/// What a call's targets are kept from. <see cref="NoHistory"/>: they start with no conversation history, only the prompt. <see cref="NoMemory"/>: their system
/// prompt carries none of the earlier memory (shared or their own); they can still save new memories with the remember tool. <see cref="NoFiles"/>: their system prompt has no listing of the local files in the working folder. The three are independent; <c>--blind</c> is all three.
/// A restriction marked "First" (<c>--nohistory_first</c>, <c>--nomemory_first</c>, <c>--nofiles_first</c>, or <c>--blind_first</c> for all three) applies only to a persona that has
/// not yet answered anything in the conversation.
/// </summary>
public readonly record struct CallIsolation(bool NoHistory = false, bool NoMemory = false, bool NoFiles = false,
    bool NoHistoryFirst = false, bool NoMemoryFirst = false, bool NoFilesFirst = false)
{
    public bool Blind => NoHistory && NoMemory && NoFiles;

    /// <summary><c>--privatememory</c>: each persona of the call may read shared memory and its own private memory, and no other persona's.
    /// Off by default. It stands apart from the restrictions above: <c>--blind</c> does not turn it on, and it has no "first answer" form.</summary>
    public bool PrivateMemory { get; init; }

    /// <summary>What was asked for every time, together with what was asked for a first answer only; where both ask, every time wins. For the call tool, whose
    /// arguments have no order; the command line is read left to right instead.</summary>
    public static CallIsolation Combine(CallIsolation always, CallIsolation firstOnly) => new(
        always.NoHistory || firstOnly.NoHistory, always.NoMemory || firstOnly.NoMemory, always.NoFiles || firstOnly.NoFiles,
        firstOnly.NoHistory && !always.NoHistory, firstOnly.NoMemory && !always.NoMemory, firstOnly.NoFiles && !always.NoFiles)
        { PrivateMemory = always.PrivateMemory || firstOnly.PrivateMemory };

    /// <summary>What applies to one persona: a restriction for a first answer only is dropped if it has answered before.</summary>
    public CallIsolation For(bool answeredBefore) => answeredBefore
        ? new(NoHistory && !NoHistoryFirst, NoMemory && !NoMemoryFirst, NoFiles && !NoFilesFirst) { PrivateMemory = PrivateMemory }
        : this;

    /// <summary>The command-line words for it ("--nohistory", "--blind_first"), each followed by a space, or empty.</summary>
    public string Options => Restrictions + (PrivateMemory ? CallRequest.PrivateMemory + " " : "");

    private string Restrictions
    {
        get
        {
            if (Blind && !NoHistoryFirst && !NoMemoryFirst && !NoFilesFirst)
                return CallRequest.Blind + " ";
            if (NoHistoryFirst && NoMemoryFirst && NoFilesFirst)
                return CallRequest.BlindFirst + " ";
            return (NoHistory ? (NoHistoryFirst ? CallRequest.NoHistoryFirst : CallRequest.NoHistory) + " " : "")
                 + (NoMemory ? (NoMemoryFirst ? CallRequest.NoMemoryFirst : CallRequest.NoMemory) + " " : "")
                 + (NoFiles ? (NoFilesFirst ? CallRequest.NoFilesFirst : CallRequest.NoFiles) + " " : "");
        }
    }

    /// <summary>For the call record, for example ", no history, no memory (first answer only)", or empty.</summary>
    public string Describe()
    {
        static string Part(bool on, bool first, string what) => on ? $", {what}{(first ? " (first answer only)" : "")}" : "";
        return Part(NoHistory, NoHistoryFirst, "no history") + Part(NoMemory, NoMemoryFirst, "no memory") + Part(NoFiles, NoFilesFirst, "no file listing")
             + Part(PrivateMemory, false, "private memory");
    }
}

/// <summary>What happens when a called persona says the prompt is not its own and names another (a referral).</summary>
public enum ReferralMode
{
    /// <summary>The called persona itself calls the one it names (the default).</summary>
    Delegate,
    /// <summary>The called persona only says so; the caller makes the follow-up call once the targets have answered.</summary>
    Follow,
    /// <summary>A referral is shown and nothing is called.</summary>
    None
}

/// <summary>
/// The referral options of a call. <see cref="Total"/> is the most calls a referral may cause in the whole call (not counting the targets),
/// <see cref="Depth"/> the longest chain (the target is 1; Andy -> DevMan -> Ray is 2), <see cref="Assess"/> whether a delegating persona reads
/// the answer it gets and replies with its own (the default) or hands it back to the caller as it is (<c>--handback</c>).
/// </summary>
public sealed record CallReferral(ReferralMode Mode = ReferralMode.Delegate, int Total = CallReferral.DefaultDelegateTotal, int Depth = CallReferral.DefaultDepth, bool Assess = true)
{
    public const int DefaultDelegateTotal = 16;
    public const int DefaultFollowTotal = 16;
    public const int DefaultDepth = 2;
    public const int MaxDepth = 5;
    /// <summary>What <see cref="MaxTotal"/> is unless the app is told otherwise.</summary>
    public const int DefaultMaxTotal = 1000;

    private static int _maxTotal = DefaultMaxTotal;

    /// <summary>The hard maximum for N (<c>--delegate N</c>, <c>--follow N</c>): 1000 unless the app was started with
    /// <c>--max-referral-calls</c> (or AGENT_MAX_REFERRAL_CALLS, or max_referral_calls in config.json). A call that asks for more is refused;
    /// a default total above it is lowered to it.</summary>
    public static int MaxTotal
    {
        get => _maxTotal;
        set => _maxTotal = value >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), "The most referral calls must be at least 1.");
    }

    public static readonly CallReferral Default = new();

    public static CallReferral Follow(int total = DefaultFollowTotal) => new(ReferralMode.Follow, total, 0, false);
    public static CallReferral Off => new(ReferralMode.None, 0, 0, false);

    /// <summary>The command-line words that give this (empty for the default), each followed by a space.</summary>
    public string Options => Mode switch
    {
        ReferralMode.None => "--noreferral ",
        ReferralMode.Follow => Total == DefaultFollowTotal ? "--follow " : $"--follow {Total} ",
        _ => (Total != DefaultDelegateTotal ? $"--delegate {Total} " : "") + (Assess ? "" : "--handback ") + (Depth != DefaultDepth ? $"--depth {Depth} " : "")
    };

    /// <summary>For the call record, for example ", delegate up to 5, depth 3, handback"; empty for the default.</summary>
    public string Describe() => this == Default ? "" : Mode switch
    {
        ReferralMode.None => ", no referrals",
        ReferralMode.Follow => $", follow referrals (up to {Total})",
        _ => $", delegate (up to {Total}, depth {Depth}, {(Assess ? "assess" : "handback")})"
    };

    /// <summary>The words the model's call tool takes, checked the same way as the command line. Null error: fine.</summary>
    public static CallReferral? FromParts(string? mode, int? limit, int? depth, bool handback, bool assess, out string? error)
    {
        error = null;
        mode = string.IsNullOrWhiteSpace(mode) ? "delegate" : mode.Trim().ToLowerInvariant();
        if (mode is not ("delegate" or "follow" or "none")) { error = "referral must be delegate, follow or none."; return null; }
        if (limit is { } l && (l < 1 || l > MaxTotal)) { error = $"limit must be from 1 to {MaxTotal}."; return null; }
        if (depth is { } d && (d < 1 || d > MaxDepth)) { error = $"depth must be from 1 to {MaxDepth}."; return null; }
        if (handback && assess) { error = "handback and assess exclude each other."; return null; }
        if (mode != "delegate" && (depth is not null || handback || assess)) { error = "depth, handback and assess go with delegating, not with follow or none."; return null; }
        return mode switch
        {
            "none" => limit is not null ? Fail(out error, "limit goes with delegate or follow, not none.") : Off,
            "follow" => Follow(limit ?? DefaultFollowTotal),
            _ => new CallReferral(ReferralMode.Delegate, limit ?? DefaultDelegateTotal, depth ?? DefaultDepth, !handback)
        };

        static CallReferral? Fail(out string? e, string text) { e = text; return null; }
    }
}

/// <summary>A parsed "/call &lt;persona list&gt; &lt;prompt&gt;".</summary>
public sealed record CallRequest(IReadOnlyList<string> Personas, string Prompt, bool Parallel = true, CallIsolation Isolation = default, CallReferral? Referral = null, bool Ordered = false)
{
    /// <summary>The option that shows the answers on the screen in the order the personas were given, instead of by who has something to show first.</summary>
    public const string OrderedOption = "--ordered";

    /// <summary>The referral options, the default when none were given.</summary>
    public CallReferral Referrals => Referral ?? CallReferral.Default;

    public const string Delegate = "--delegate";
    public const string Follow = "--follow";
    public const string NoReferral = "--noreferral";
    public const string Assess = "--assess";
    public const string Handback = "--handback";
    public const string Depth = "--depth";

    /// <summary>The option that starts the targets with no history (only the prompt).</summary>
    public const string NoHistory = "--nohistory";

    /// <summary>The option that keeps the earlier memories from the targets; they can still save new ones.</summary>
    public const string NoMemory = "--nomemory";

    /// <summary>The option that leaves the listing of the local files in the working folder out of the targets' system prompt (independent of the other two; <c>--blind</c> includes it).</summary>
    public const string NoFiles = "--nofiles";

    /// <summary>As <c>--nohistory</c>, <c>--nomemory</c>, <c>--nofiles</c> and <c>--blind</c>, but only for a persona's first answer in the conversation.</summary>
    public const string NoHistoryFirst = "--nohistory_first";
    public const string NoMemoryFirst = "--nomemory_first";
    public const string NoFilesFirst = "--nofiles_first";
    public const string BlindFirst = "--blind_first";

    /// <summary>The option that keeps each persona's private memory from the others.</summary>
    public const string PrivateMemory = "--privatememory";

    /// <summary><c>/call --resume</c>, alone: ask those an interrupted call did not hear from (see <see cref="AgentSession.ResumeCallAsync"/>).</summary>
    public const string Resume = "--resume";

    /// <summary>Both of the above.</summary>
    public const string Blind = "--blind";

    /// <summary>The option that runs the targets one after another instead of at the same time (mostly for testing).</summary>
    public const string NoParallel = "--noparallel";

    /// <summary>
    /// The persona list is the run of leading words that are nicknames or aliases (a trailing comma is ignored); the prompt is the rest,
    /// untouched (a group name stays a name in <see cref="Personas"/>). <c>world</c>, <c>men</c>, <c>women</c>, <c>canada</c>, <c>usa</c>, <c>europe</c>, <c>asia</c>, <c>africa</c>, <c>central-america</c>, <c>south-america</c>, <c>eu</c> and <c>eastern-europe</c> (see <see cref="PersonaGroups"/>) stand for all of their personas and, like any list, run in parallel up to <see cref="AgentSession.MaxParallelCalls"/> at a time. <c>--noparallel</c>, <c>--nohistory</c>, <c>--nomemory</c> and <c>--blind</c> (both of the last two) may stand among those leading words. False when there is no persona or no prompt. A prompt that itself starts with a persona's name needs another
    /// word in front, since the list ends at the first word that is not a persona.
    /// </summary>
    public static bool TryParse(string? argument, PersonaCatalog catalog, out CallRequest? request)
        => TryParse(argument, catalog, out request, out _);

    private static readonly string[] KnownOptions =
        [NoParallel, OrderedOption, NoHistory, NoMemory, NoFiles, Blind, NoHistoryFirst, NoMemoryFirst, NoFilesFirst, BlindFirst, PrivateMemory, Delegate, Follow, NoReferral, Assess, Handback, Depth];

    /// <summary>A word that is meant as an option: a dash and a letter, or two dashes. "-5", "-" and an ordinary word are not.</summary>
    private static bool LooksLikeOption(string word) =>
        word.Length >= 2 && word[0] == '-' && (word[1] == '-' || char.IsLetter(word[1]));

    /// <summary>", did you mean --blind?" for the known option nearest <paramref name="word"/> (same letters without the dashes, or one or two letters off), or "".</summary>
    private static string Suggest(string word)
    {
        var bare = word.TrimStart('-').ToLowerInvariant();
        var best = KnownOptions
            .Select(o => (Option: o, Distance: Distance(bare, o.TrimStart('-'))))
            .OrderBy(x => x.Distance).First();
        return best.Distance <= 2 ? $", did you mean {best.Option}?" : "";
    }

    private static int Distance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var previous = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var kept = row[j];
                row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), previous + (a[i - 1] == b[j - 1] ? 0 : 1));
                previous = kept;
            }
        }
        return row[b.Length];
    }

    /// <summary>As above; when an option is wrong (a conflict, a number out of range) <paramref name="error"/> says what.</summary>
    public static bool TryParse(string? argument, PersonaCatalog catalog, out CallRequest? request, out string? error)
    {
        request = null;
        error = null;
        int? delegateTotal = null, followTotal = null, depth = null;
        var ordered = false;
        var delegateSeen = false; var followSeen = false; var none = false; var assess = false; var handback = false;
        var text = (argument ?? "").Trim();
        var keys = new List<string>();
        var parallel = true;
        var isolation = default(CallIsolation);
                while (text.Length > 0)
        {
            var end = text.IndexOfAny([' ', '\t', '\r', '\n']);
            var word = end < 0 ? text : text[..end];
            if (word.Equals(NoParallel, StringComparison.OrdinalIgnoreCase)) parallel = false;
            // Read left to right: each sets what it names, so a later one overrides an earlier one ("--blind --nomemory_first").
            else if (word.Equals(NoHistory, StringComparison.OrdinalIgnoreCase)) isolation = isolation with { NoHistory = true, NoHistoryFirst = false };
            else if (word.Equals(NoMemory, StringComparison.OrdinalIgnoreCase)) isolation = isolation with { NoMemory = true, NoMemoryFirst = false };
            else if (word.Equals(NoFiles, StringComparison.OrdinalIgnoreCase)) isolation = isolation with { NoFiles = true, NoFilesFirst = false };
            else if (word.Equals(Blind, StringComparison.OrdinalIgnoreCase)) isolation = new CallIsolation(true, true, true) { PrivateMemory = isolation.PrivateMemory };
            else if (word.Equals(NoHistoryFirst, StringComparison.OrdinalIgnoreCase)) isolation = isolation with { NoHistory = true, NoHistoryFirst = true };
            else if (word.Equals(NoMemoryFirst, StringComparison.OrdinalIgnoreCase)) isolation = isolation with { NoMemory = true, NoMemoryFirst = true };
            else if (word.Equals(NoFilesFirst, StringComparison.OrdinalIgnoreCase)) isolation = isolation with { NoFiles = true, NoFilesFirst = true };
            else if (word.Equals(BlindFirst, StringComparison.OrdinalIgnoreCase)) isolation = new CallIsolation(true, true, true, true, true, true) { PrivateMemory = isolation.PrivateMemory };
            else if (word.Equals(PrivateMemory, StringComparison.OrdinalIgnoreCase)) isolation = isolation with { PrivateMemory = true };
            else if (word.Equals(OrderedOption, StringComparison.OrdinalIgnoreCase)) ordered = true;
            else if (word.Equals(NoReferral, StringComparison.OrdinalIgnoreCase)) none = true;
            else if (word.Equals(Assess, StringComparison.OrdinalIgnoreCase)) assess = true;
            else if (word.Equals(Handback, StringComparison.OrdinalIgnoreCase)) handback = true;
            else if (word.Equals(Delegate, StringComparison.OrdinalIgnoreCase) || word.Equals(Follow, StringComparison.OrdinalIgnoreCase) || word.Equals(Depth, StringComparison.OrdinalIgnoreCase))
            {
                // A number after the option is its value (the total; for --depth, required). A prompt cannot follow an option directly, since the personas come first.
                var option = word.ToLowerInvariant();
                var rest = end < 0 ? "" : text[end..].TrimStart();
                var nextEnd = rest.IndexOfAny([' ', '\t', '\r', '\n']);
                var next = nextEnd < 0 ? rest : rest[..nextEnd];
                int? number = null;
                if (next.Length > 0 && next.All(char.IsAsciiDigit) && int.TryParse(next, out var parsed))
                {
                    number = parsed;
                    end = end < 0 ? -1 : text.Length - rest.Length + next.Length;
                }
                if (option == Depth && number is null) { error = "--depth needs a number."; return false; }
                if (option == Delegate) { delegateSeen = true; delegateTotal = number ?? delegateTotal; }
                else if (option == Follow) { followSeen = true; followTotal = number ?? followTotal; }
                else depth = number;
            }
            else if (PersonaGroups.IsGroup(word.TrimEnd(',', ';')))
            {
                // world, men, women, canada, usa, europe, asia, africa, central-america, south-america, eu, eastern-europe: kept as the group name, which the call tool expands (leaving out the caller).
                var group = word.TrimEnd(',', ';').ToLowerInvariant();
                if (!keys.Contains(group)) keys.Add(group);
            }
            else if (catalog.Find(word.TrimEnd(',', ';')) is { } persona) { if (!keys.Contains(persona.Id)) keys.Add(persona.Id); }
            else if (word.Equals(Resume, StringComparison.OrdinalIgnoreCase))
            {
                error = "--resume stands alone: /call --resume";
                return false;
            }
            else if (word == "--")
            {
                // "--" ends the options: everything after it is the prompt, even if it starts with a dash.
                text = end < 0 ? "" : text[end..].TrimStart();
                break;
            }
            else if (LooksLikeOption(word))
            {
                // An option nobody knows (a single dash, a typo): not the start of the prompt, which would send "-blind fart" to the persona.
                error = $"Unknown option '{word}'{Suggest(word)}. To start the prompt with a dash, put -- before it.";
                return false;
            }
            else break;
            text = end < 0 ? "" : text[end..].TrimStart();
        }
        if (keys.Count == 0 || text.Length == 0) return false;
        var delegating = delegateSeen || assess || handback || depth is not null;
        if ((followSeen || none) && delegating) { error = "--follow and --noreferral cannot be combined with --delegate, --assess, --handback or --depth."; return false; }
        if (followSeen && none) { error = "--follow and --noreferral cannot be combined."; return false; }
        if (assess && handback) { error = "--assess and --handback cannot be combined."; return false; }
        if ((delegateSeen && delegateTotal is 0) || (followSeen && followTotal is 0)) { error = "The number must be at least 1; --noreferral turns referrals off."; return false; }
        var referral = CallReferral.FromParts(none ? "none" : followSeen ? "follow" : "delegate", followSeen ? followTotal : delegateTotal, depth, handback, assess, out var referralError);
        if (referral is null) { error = referralError; return false; }
        request = new CallRequest(keys, text, parallel, isolation, referral == CallReferral.Default ? null : referral, ordered);
        return true;
    }
}
