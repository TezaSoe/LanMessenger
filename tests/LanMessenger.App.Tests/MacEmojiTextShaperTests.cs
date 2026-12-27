using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using LanMessenger.App.Services;
using Xunit;

namespace LanMessenger.App.Tests;

public class MacEmojiTextShaperTests
{
    [Theory]
    [InlineData(11, 1.25)]
    [InlineData(16, 1.25)]
    [InlineData(20, 1.125)]
    [InlineData(24, 1)]
    [InlineData(40, 1)]
    public void Only_small_emoji_get_more_room(double fontSize, double expected) =>
        Assert.Equal(expected, MacEmojiTextShaper.ScaleFor(fontSize), 6);

    /// <summary>Runs on every system, so an Avalonia update that breaks the replacement is noticed.</summary>
    [AvaloniaFact]
    public void The_replacement_shapes_ordinary_text_like_the_standard_shaper()
    {
        var options = new TextShaperOptions(Typeface.Default.GlyphTypeface, 14);
        using var standard = TextShaper.Current.ShapeText("Hello", options);
        using var replaced = new TextShaper(MacEmojiTextShaper.Create()).ShapeText("Hello", options);

        Assert.Equal(5, standard.Length);
        Assert.Equal(standard.ToArray(), replaced.ToArray());
        Assert.True(MacEmojiTextShaper.TryInstall());
    }

    [AvaloniaFact]
    public void Widening_changes_the_width_only()
    {
        var options = new TextShaperOptions(Typeface.Default.GlyphTypeface, 14);
        using var shaped = TextShaper.Current.ShapeText("ab", options);
        var before = shaped.ToArray();
        Assert.All(before, glyph => Assert.True(glyph.GlyphAdvance > 0));

        MacEmojiTextShaper.Widen(shaped, 1.25);

        for (var i = 0; i < before.Length; i++)
        {
            Assert.Equal(before[i].GlyphAdvance * 1.25, shaped[i].GlyphAdvance, 6);
            Assert.Equal(before[i].GlyphIndex, shaped[i].GlyphIndex);
            Assert.Equal(before[i].GlyphCluster, shaped[i].GlyphCluster);
        }
    }
}
