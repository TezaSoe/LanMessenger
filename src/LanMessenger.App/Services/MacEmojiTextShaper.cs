using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Harfbuzz;
using Avalonia.Media.TextFormatting;
using Avalonia.Platform;

namespace LanMessenger.App.Services;

/// <summary>
/// Gives each emoji the room it is drawn in on macOS.
/// </summary>
/// <remarks>
/// macOS draws Apple Color Emoji up to a quarter larger at small text sizes, but the width stored in
/// the font does not say so, and Avalonia lays text out with the stored width. Neighbouring emoji
/// therefore cover each other. This widens the emoji after the normal shaping, so the text itself, the
/// caret and the selection stay right, in every text box, bubble and popup.
/// <para>
/// Avalonia does not let an application implement its shaper interface at compile time, so a runtime
/// proxy stands in. If a later Avalonia version changes the interface, the standard shaper stays in use.
/// </para>
/// </remarks>
internal class MacEmojiTextShaper : DispatchProxy
{
    private const double LargestScale = 1.25;
    private const double FullScaleUpTo = 16;
    private const double NoScaleFrom = 24;

    private readonly HarfBuzzTextShaper _shaper = new();

    public static ITextShaperImpl Create() => Create<ITextShaperImpl, MacEmojiTextShaper>();

    /// <summary>Replaces the registered shaper. Returns false, and changes nothing, if it cannot.</summary>
    public static bool TryInstall()
    {
        try
        {
            var locatorType = typeof(ITextShaperImpl).Assembly.GetType("Avalonia.AvaloniaLocator", true)!;
            var locator = locatorType.GetProperty("CurrentMutable")!.GetValue(null)!;
            var registration = locatorType.GetMethod("Bind")!
                .MakeGenericMethod(typeof(ITextShaperImpl)).Invoke(locator, null)!;
            registration.GetType().GetMethod("ToConstant")!
                .MakeGenericMethod(typeof(ITextShaperImpl)).Invoke(registration, [Create()]);
            return true;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"Emoji spacing is off, the standard text shaper stays in use: {ex.Message}");
            return false;
        }
    }

    /// <summary>How much wider than its stored width an emoji is drawn at a text size.</summary>
    public static double ScaleFor(double fontSize) => fontSize switch
    {
        <= FullScaleUpTo => LargestScale,
        >= NoScaleFrom => 1,
        _ => 1 + (LargestScale - 1) * (NoScaleFrom - fontSize) / (NoScaleFrom - FullScaleUpTo)
    };

    public static void Widen(ShapedBuffer buffer, double scale)
    {
        for (var i = 0; i < buffer.Length; i++)
        {
            var glyph = buffer[i];
            buffer[i] = new GlyphInfo(glyph.GlyphIndex, glyph.GlyphCluster, glyph.GlyphAdvance * scale,
                glyph.GlyphOffset);
        }
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod?.Name != nameof(HarfBuzzTextShaper.ShapeText))
            return targetMethod?.Invoke(_shaper, args);

        var options = (TextShaperOptions)args![1]!;
        var shaped = _shaper.ShapeText((ReadOnlyMemory<char>)args[0]!, options);
        if (options.GlyphTypeface.FamilyName.Contains("Apple Color Emoji", StringComparison.OrdinalIgnoreCase))
            Widen(shaped, ScaleFor(options.FontRenderingEmSize));
        return shaped;
    }
}

internal static class MacEmojiAppBuilderExtensions
{
    /// <summary>Call after <c>UsePlatformDetect</c>. Does nothing on Windows and Linux.</summary>
    public static AppBuilder UseMacEmojiSpacing(this AppBuilder builder)
    {
        if (!OperatingSystem.IsMacOS())
            return builder;

        var standard = builder.TextShapingSubsystemInitializer;
        return builder.UseTextShapingSubsystem(() =>
        {
            standard?.Invoke();
            MacEmojiTextShaper.TryInstall();
        }, builder.TextShapingSubsystemName ?? "");
    }
}
