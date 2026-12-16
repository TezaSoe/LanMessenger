using System.Globalization;
using System.Text;

namespace LanMessenger.Core.Emoji;

/// <summary>
/// The emoji the picker offers, grouped by category, plus text helpers that treat every emoji as one
/// unit. Emoji are plain strings so they can be drawn with the system's emoji font.
/// </summary>
public static class EmojiCatalog
{
    public static readonly IReadOnlyDictionary<string, string[]> Categories = new Dictionary<string, string[]>
    {
        ["Smileys"] =
        [
            "😀","😃","😄","😁","😆","😅","🤣","😂","🙂","🙃","🫠","😉","😊","😇",
            "🥰","😍","🤩","😘","😗","😚","😙","🥲","😋","😛","😜","🤪","😝","🤑",
            "🤗","🤭","🫢","🤫","🤔","🫡","🤐","🤨","😐","😑","😶","🫥","😏","😒",
            "🙄","😬","🤥","😌","😔","😪","🤤","😴","😷","🤒","🤕","🤢","🤮","🥵",
            "🥶","🥴","😵","🤯","🤠","🥳","🥸","😎","🤓","🧐","😕","🫤","😟","🙁",
            "😮","😯","😲","🥺","🥹","😦","😧","😨","😰","😥","😢","😭","😱","😖",
            "😣","😞","😓","😩","😫","🥱","😤","😡","😠","🤬","😈","👿","💀","☠️",
            "💩","🤡","👻","👽","🤖"
        ],
        ["Gestures"] =
        [
            "👋","🤚","🖐️","✋","🖖","🫱","🫲","🫳","🫴","👌","🤌","🤏","✌️","🤞",
            "🫰","🤟","🤘","🤙","👈","👉","👆","🖕","👇","☝️","🫵","👍","👎","✊",
            "👊","🤛","🤜","👏","🙌","🫶","👐","🤲","🤝","🙏","💅","🤳","💪","🦾",
            "🦿","🦵","🦶","👂","🫂","👶","🧑","👍🏽","👍🏿"
        ],
        ["Hearts"] =
        [
            "❤️","🧡","💛","💚","💙","💜","🖤","🤍","🤎","💔","❤️‍🔥","❤️‍🩹","💕","💞",
            "💓","💗","💖","💘","💝","💟","♥️","😍","🫶"
        ],
        ["Animals"] =
        [
            "🐶","🐱","🐭","🐹","🐰","🦊","🐻","🐼","🐨","🐯","🦁","🐮","🐷","🐸",
            "🐵","🙈","🙉","🙊","🐒","🐔","🐧","🐦","🐤","🦆","🦅","🦉","🦇","🐺",
            "🐗","🐴","🦄","🐝","🪱","🐛","🦋","🐌","🐞","🐜","🪰","🦗","🕷️","🦂",
            "🐢","🐍","🦎","🦖","🐙","🦑","🦐","🦞","🦀","🐡","🐠","🐟","🐬","🐳",
            "🐋","🦈","🐊","🐅","🐆","🦓","🦍","🐘","🦛","🐪","🦒","🦘","🐄","🐖",
            "🐏","🐑","🦙","🐐","🦌","🐕","🐩","🦮","🐈","🐈‍⬛","🐓","🦃","🦚","🦜",
            "🦢","🦩","🕊️","🐇","🦝","🦨","🦡","🦫","🦦","🦥","🐁","🐀","🐿️","🦔"
        ],
        ["Food"] =
        [
            "🍏","🍎","🍐","🍊","🍋","🍌","🍉","🍇","🍓","🫐","🍈","🍒","🍑","🥭",
            "🍍","🥥","🥝","🍅","🍆","🥑","🥦","🥬","🥒","🌶️","🫑","🌽","🥕","🫒",
            "🧄","🧅","🥔","🍠","🥐","🥯","🍞","🥖","🥨","🧀","🥚","🍳","🧈","🥞",
            "🧇","🥓","🥩","🍗","🍖","🌭","🍔","🍟","🍕","🫓","🥪","🥙","🧆","🌮",
            "🌯","🫔","🥗","🥘","🫕","🥫","🍝","🍜","🍲","🍛","🍣","🍱","🥟","🦪",
            "🍤","🍙","🍚","🍘","🍥","🥠","🥮","🍢","🍡","🍧","🍨","🍦","🥧","🧁",
            "🍰","🎂","🍮","🍭","🍬","🍫","🍿","🍩","🍪","🌰","🥜","🍯","🥛","☕",
            "🫖","🍵","🧃","🥤","🧋","🍻","🥂","🍷","🥃","🍸","🍹","🍺"
        ],
        ["Activities"] =
        [
            "⚽","🏀","🏈","⚾","🥎","🎾","🏐","🏉","🥏","🎱","🪀","🏓","🏸","🏒",
            "🥍","🏏","🪃","🥊","🥋","🎽","🛹","🛼","🛷","⛸️","🥌","🎿","⛷️","🏂",
            "🚴","🚵","🧗","🏇","🏊","🏄","🚣","🧘","🎪","🎭","🎨","🎬","🎤","🎧",
            "🎼","🎹","🥁","🎷","🎺","🎸","🪕","🎻","♟️","🎯","🎲","🎰","🎳","🎮",
            "🕹️","🧩","🏆","🥇","🥈","🥉","🏅","🎖️","🎗️"
        ],
        ["Objects"] =
        [
            "⌚","📱","💻","⌨️","🖥️","🖨️","🖱️","💡","🔦","🕯️","🧯","🛢️","💸","💵",
            "💰","💳","💎","⚖️","🧰","🔧","🔨","⚒️","🛠️","⛏️","🪚","🔩","⚙️","🧱",
            "⛓️","🧲","🔫","💣","🧨","🪓","🔪","🛡️","🚬","⚰️","🪦","🏺","🔮","📿",
            "🧿","💈","⚗️","🔭","🔬","🕳️","🩹","🩺","💊","💉","🩸","🧬","🦠","🧫",
            "🧪","🌡️","🧹","🪠","🧺","🧻","🚽","🚿","🛁","🪥","🪒","🧼","🪣","🧽",
            "🔑","🗝️","🚪","🪑","🛋️","🛏️","🧸","🪆","🖼️","🪞","🪟","🛍️","🎁","🎈",
            "🎏","🎀","🪄","🪅","🎊","🎉","🏮","📦","📪","📫","📬","📮","📝","✏️",
            "🖊️","🖋️","🖌️","🖍️","📓","📔","📒","📕","📗","📘","📙","📚","🔖","🧷"
        ],
        ["Symbols"] =
        [
            "✅","❌","❓","❗","💯","⚠️","🚫","♻️","🔒","🔓","🔑","⏰","⏳",
            "✨","⚡","🔥","🌙","☀️","⛅","🌈","❄️","💧","🌊","✔️","✖️","➕","➖",
            "➗","🟢","🟡","🔴","🔵","🟣","⚫","⚪","🟤","🔺","🔻","🔶","🔷","ℹ️",
            "🎵","🎶","💬","💭","🗯️","🔎","📌","📍","🔗","🆗","🆕","🆒","🆓","🆙",
            "🆚","🗺️","🗿","🚩","🏳️"
        ],
    };

    /// <summary>The "Recent" row keeps this many of the last used emoji.</summary>
    public const int RecentLimit = 16;

    /// <summary>
    /// Shortens text to at most <paramref name="maxGraphemes"/> user-perceived characters without ever
    /// cutting an emoji apart: skin tones, flags and joined emoji (ZWJ sequences) each count as one
    /// grapheme, so a shortened preview never ends in half a smiley.
    /// </summary>
    public static string Truncate(string text, int maxGraphemes, string suffix = "…")
    {
        if (maxGraphemes < 0)
            throw new ArgumentOutOfRangeException(nameof(maxGraphemes));
        var boundaries = GraphemeBoundaries(text);
        if (boundaries.Count <= maxGraphemes)
            return text;
        var cut = boundaries[maxGraphemes];
        return string.Concat(text.AsSpan(0, cut), suffix);
    }

    /// <summary>The number of user-perceived characters, where every emoji counts as one.</summary>
    public static int GraphemeCount(string text) => GraphemeBoundaries(text).Count;

    /// <summary>
    /// Start offsets of user-perceived characters. The runtime's text-element enumerator splits a
    /// pair of regional indicators (a flag) into two on some platforms, so flags are joined here:
    /// each extended-pictographic symbol, including a following skin tone or ZWJ continuation, forms
    /// one unit, so a joined emoji is never split.
    /// </summary>
    private static System.Collections.Generic.List<int> GraphemeBoundaries(string text)
    {
        var elements = StringInfo.ParseCombiningCharacters(text);
        var starts = new System.Collections.Generic.List<int>();
        var i = 0;
        while (i < elements.Length)
        {
            var start = elements[i];
            var end = i + 1 < elements.Length ? elements[i + 1] : text.Length;
            i++;
            if (IsRegionalIndicator(text, start, end) && i < elements.Length)
            {
                var nextEnd = i + 1 < elements.Length ? elements[i + 1] : text.Length;
                if (IsRegionalIndicator(text, elements[i], nextEnd))
                {
                    end = nextEnd;
                    i++;
                }
            }
            while (i < elements.Length)
            {
                var nextStart = elements[i];
                var nextEnd = i + 1 < elements.Length ? elements[i + 1] : text.Length;
                var code = char.ConvertToUtf32(text, nextStart);
                var joins = text[end - 1] == '\u200D' || code == 0x200D || code is 0xFE0E or 0xFE0F ||
                            code is >= 0x1F3FB and <= 0x1F3FF;
                if (!joins)
                    break;
                end = nextEnd;
                i++;
            }
            starts.Add(start);
        }
        return starts;
    }

    private static bool IsRegionalIndicator(string text, int start, int end) =>
        end - start == 2 && char.ConvertToUtf32(text, start) is >= 0x1F1E6 and <= 0x1F1FF;
}
