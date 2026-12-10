namespace Pad8Lab.Core.Ops;

/// <summary>Recipes kept in the code but never offered or shown by the app.</summary>
public static class Tweaks
{
    public static readonly IReadOnlySet<string> Hidden = new HashSet<string> { "ble_interval" };

    /// <summary>The Home ring level installed alongside a choice that needs its code.</summary>
    public const string RingBase = "ring_normal";

    /// <summary>The group of choices that say what the controller presents itself as: at most one of them.</summary>
    public const string Presentation = "presentation";

    /// <summary>The choices the setup offers, in the order the window shows them.</summary>
    public static readonly IReadOnlyList<Choice> Choices = new[]
    {
        new Choice("Xbox controller", "XInput + rumble over Bluetooth; pair the controller again after installing.",
            new[] { "bt_xbox", "bt_rumble" }, NeedsRing: false, DefaultOn: true, OneOf: Presentation),
        new Choice("Switch wired controller",
            "By cable a Switch or Switch 2 sees a wired pad. Hold X while plugging in for Xbox mode and this app.",
            new[] { "cable_switch" }, NeedsRing: false, DefaultOn: false, OneOf: Presentation),
        new Choice("Finer stick movement", "Improves stick precision with smaller input steps.",
            new[] { "stick_precision" }, NeedsRing: true, DefaultOn: false),
    };

    /// <summary>Whether a set of ticked choices is allowed: no two from the same group.</summary>
    public static bool Allowed(IEnumerable<Choice> ticked) =>
        ticked.Where(c => c.OneOf is not null).GroupBy(c => c.OneOf).All(g => g.Count() == 1);

    /// <summary>The keys worth naming in the log, without the ones the app keeps quiet.</summary>
    public static IReadOnlyList<string> Shown(IEnumerable<string> keys) =>
        keys.Where(k => !Hidden.Contains(k)).ToList();
}

/// <summary>One tweak choice: the keys it installs, whether it needs the Home ring code, and the group it excludes the rest of.</summary>
public sealed record Choice(string Title, string Hint, IReadOnlyList<string> Keys, bool NeedsRing, bool DefaultOn,
    string? OneOf = null);
