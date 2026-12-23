namespace ServerMonitor.App.Views;

/// <summary>
/// SVA-40: the pure height rule of the notices area in "Licenças de terceiros" (unit-tested). 324 in the design
/// (368:827); smaller when the window is short, so the title, the intro and "Fechar" stay on screen; never under
/// <see cref="MinHeight"/> (below that the dialog's own scroll takes over).
/// </summary>
internal static class ThirdPartyLicensesLayout
{
    internal const double DesignHeight = 324;
    internal const double MinHeight = 120;

    /// <summary>The window margins (16 + 16), the surface padding (28 + 28) and the three 16 gaps.</summary>
    internal const double FixedChrome = 32 + 56 + 48;

    /// <summary>The title line (31), the intro (up to two lines, 40) and "Fechar" (42) at 100 % text size.</summary>
    internal const double ScaledChrome = 31 + 40 + 42;

    internal static double NoticesAreaHeight(double rootHeight, double textScale)
    {
        if (double.IsNaN(rootHeight) || double.IsInfinity(rootHeight) || rootHeight <= 0)
        {
            return DesignHeight;
        }

        var scale = double.IsNaN(textScale) || textScale < 1 ? 1 : textScale;
        var available = rootHeight - FixedChrome - (ScaledChrome * scale);
        return Math.Clamp(available, MinHeight, DesignHeight);
    }
}
