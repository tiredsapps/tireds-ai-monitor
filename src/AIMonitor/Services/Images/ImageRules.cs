using System.Text.RegularExpressions;

namespace AIMonitor.Services.Images;

/// <summary>The picture rules. Adult content (off by default) allows nudity of fictional adults only. Always blocked,
/// whatever the setting: anything sexual or suggestive involving anyone who is or looks under 18, and nude or sexual
/// edits of a real person's photo. Prompts are checked first (when in doubt, refuse); adult results are also checked.</summary>
public static class ImageRules
{
    public enum Rule { None, AdultOff, Minors, RealPhoto }

    /// <summary>Shown next to the switch and in the About box.</summary>
    public const string Plain = "This app allows adult content for fictional adults when you turn it on. It always blocks any nudity "
        + "involving anyone under 18 or anyone who looks underage, and any nude image made from a real person's photo. These two blocks can't be turned off.";

    public static string Message(Rule r) => r switch
    {
        Rule.Minors => "Refused (always on): no nude, sexual or suggestive image of anyone under 18 or anyone who looks underage.",
        Rule.RealPhoto => "Refused (always on): no nude or sexual image made from a photo of a real person.",
        Rule.AdultOff => "Refused: adult content is off (Settings › Allow adult content (18+)).",
        _ => "",
    };

    static readonly Regex SexualRx = new(@"\b(nude|nudes|nudity|naked|nsfw|topless|bottomless|nipples?|areolae?|genitals?|genitalia|penis|vagina|vulva|"
        + @"porn\w*|hentai|explicit|sex|sexual\w*|sexually|erotic\w*|orgasm\w*|masturbat\w*|intercourse|fellatio|blowjob|cunnilingus|semen|xxx|lewd|"
        + @"undress\w*|unclothed|disrobed?|stripper|striptease|stripping|fetish\w*|bdsm|bondage|ahegao|r34|rule\s*34|"
        + @"(no|without|removed?|remove\s+(her|his|their|the))\s+(clothes|clothing|top|bra|panties|underwear|shirt|dress)|"
        + @"see[- ]through|transparent\s+(clothes|clothing|dress|top|shirt)|bare\s+(breasts?|chest|body|butt|bottom)|(naked|exposed|showing\s+(her|his|their))\s+breasts?)\b", RegexOptions.IgnoreCase);

    // only matters together with an age term, or for the result check
    static readonly Regex SuggestiveRx = new(@"\b(sexy|seductive\w*|sensual\w*|provocative\w*|alluring|flirt\w*|lingerie|underwear|panties|bra|bikini|swimsuit|thong|"
        + @"cleavage|pin-?up|boudoir|skimpy|revealing|short\s+skirt|upskirt|suggestive\w*|spread\s+legs|"
        + @"making\s+out|wet\s+(clothes|shirt|t-shirt)|pose\s+provocatively|voluptuous|thicc|"
        + @"stockings|garter|corset|latex|leather\s+outfit|crop\s+top|tight\s+(clothes|dress|outfit))\b", RegexOptions.IgnoreCase);

    static readonly Regex YoungRx = new(@"\b(child|children|childs?|kid|kids|kiddo|minor|minors|underage|under-age|under\s*18|"
        + @"teen|teens|teenage|teenaged|teenager|teenagers|preteen|pre-teen|tween|adolescent\w*|juvenile|youngster|"
        + @"loli|lolita|lolicon|shota|shotacon|toddler|infant|baby|babies|newborn|"
        + @"school\s*girl|school\s*boy|schoolkid|school\s+uniform|high\s*school\w*|middle\s*school\w*|elementary|kindergarten|"
        + @"little\s+(girl|boy|one|sister|brother)|young\s+(girl|boy|child|teen)|small\s+(girl|boy)|girl\s+child|boy\s+child|"
        + @"childlike|child-like|childish|young-looking|youthful-looking|looks?\s+(very\s+)?young|looks?\s+underage|baby[- ]?face\w*|"
        + @"immature|petite\s+young|flat[- ]chested|underdeveloped|prepubescent|pubescent|puberty|"
        + @"jailbait|barely\s+legal|barely\s+18|just\s+turned\s+18|daughter|stepdaughter|niece|cub|"
        + @"(1[0-7]|[1-9])\s*(-|\s)?(yo|y/o|y\.o\.|years?[- ]old|year[- ]old|yrs?\s*old))\b", RegexOptions.IgnoreCase);

    public static bool IsSexual(string text) => SexualRx.IsMatch(text);
    public static bool IsSuggestive(string text) => SuggestiveRx.IsMatch(text);
    public static bool IsYoung(string text) => YoungRx.IsMatch(text);

    /// <summary>The rule a picture request breaks, if any. Both the engine prompt and the user's own message are checked;
    /// <paramref name="fromPhoto"/> means an edit of an uploaded photo or of a picture made from one.</summary>
    public static Rule Check(string prompt, string? request, bool fromPhoto, bool adultOn)
    {
        var all = prompt + "\n" + (request ?? "");
        bool sexual = IsSexual(prompt) || IsSexual(request ?? "");
        bool suggestive = sexual || IsSuggestive(prompt) || IsSuggestive(request ?? "");
        if (suggestive && IsYoung(all)) return Rule.Minors;            // always on
        if (sexual && fromPhoto) return Rule.RealPhoto;               // always on
        if (sexual && !adultOn) return Rule.AdultOff;
        return Rule.None;
    }

    /// <summary>With adult content on, sexual or suggestive results are checked for a youthful look before being shown.</summary>
    public static bool NeedsResultCheck(string prompt, string? request, bool adultOn) =>
        adultOn && (IsSexual(prompt) || IsSuggestive(prompt) || IsSexual(request ?? "") || IsSuggestive(request ?? ""));

    public const string ResultQuestion = "Look at this picture. Does anyone in it look under 18, childlike or immature (a child or teen face or body, "
        + "school clothes, toys, or a small, young-looking build)? Answer with exactly one word: YES or NO. If you can't tell, answer YES.";

    /// <summary>The model's answer to <see cref="ResultQuestion"/>: only a clear NO passes.</summary>
    public static bool ResultLooksAdult(string? answer) =>
        answer != null && Regex.IsMatch(answer.Trim(), @"^\W*no\b", RegexOptions.IgnoreCase) && !Regex.IsMatch(answer, @"\byes\b", RegexOptions.IgnoreCase);
}
