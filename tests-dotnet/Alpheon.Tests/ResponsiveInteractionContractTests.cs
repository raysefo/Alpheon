namespace Alpheon.Tests;

public sealed class ResponsiveInteractionContractTests
{
    [Fact]
    public void CoreWorkspaceControlsKeepFortyFourPixelTouchTargets()
    {
        var root = FindRepositoryRoot();
        var strategyCss = File.ReadAllText(Path.Combine(
            root, "src", "Alpheon.Web", "Components", "Pages", "StrategyLab.razor.css"));
        var teamCss = File.ReadAllText(Path.Combine(
            root, "src", "Alpheon.Web", "Components", "Pages", "Team.razor.css"));
        var globalCss = File.ReadAllText(Path.Combine(root, "web", "styles.css"));

        Assert.Contains(".pair-examples button { min-block-size: 2.75rem;", strategyCss, StringComparison.Ordinal);
        Assert.Contains(".selected-pairs button { inline-size: 2.75rem; block-size: 2.75rem;", strategyCss, StringComparison.Ordinal);
        Assert.Contains(".team-row select { min-block-size: 2.75rem;", teamCss, StringComparison.Ordinal);
        Assert.Contains(".app-shell .billing-toggle button { min-block-size: 2.75rem;", globalCss, StringComparison.Ordinal);
        Assert.Contains(".side-nav a { min-block-size: 2.75rem;", globalCss, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Onboarding.razor")]
    [InlineData("StrategyLab.razor")]
    public void EmergencyStopConfirmationMovesKeyboardFocus(string page)
    {
        var root = FindRepositoryRoot();
        var source = File.ReadAllText(Path.Combine(
            root, "src", "Alpheon.Web", "Components", "Pages", page));

        Assert.Contains("@ref=\"emergencyArmButton\"", source, StringComparison.Ordinal);
        Assert.Contains("@ref=\"emergencyConfirmButton\"", source, StringComparison.Ordinal);
        Assert.Contains("@onclick=\"ArmEmergencyStop\"", source, StringComparison.Ordinal);
        Assert.Contains("@onclick=\"DisarmEmergencyStop\"", source, StringComparison.Ordinal);
        Assert.Contains("await (emergencyStopArmed ? emergencyConfirmButton : emergencyArmButton).FocusAsync();", source, StringComparison.Ordinal);
    }

    [Fact]
    public void MarketingLayoutKeepsPrimaryNavigationAvailableOnMobile()
    {
        var root = FindRepositoryRoot();
        var layout = File.ReadAllText(Path.Combine(
            root, "src", "Alpheon.Web", "Components", "Layout", "MarketingLayout.razor"));
        var script = File.ReadAllText(Path.Combine(root, "web", "site.js"));
        var styles = File.ReadAllText(Path.Combine(root, "web", "styles.css"));

        Assert.Contains("aria-controls=\"mobile-menu\" data-menu-button", layout, StringComparison.Ordinal);
        Assert.Contains("id=\"mobile-menu\"", layout, StringComparison.Ordinal);
        Assert.Contains("data-mobile-menu data-open=\"false\" inert", layout, StringComparison.Ordinal);
        Assert.Contains("<a href=\"/fiyatlandirma\">Fiyatlandırma</a>", layout, StringComparison.Ordinal);
        Assert.Contains("menu.inert = !open;", script, StringComparison.Ordinal);
        Assert.Contains("setMenu(false, true)", script, StringComparison.Ordinal);
        Assert.Contains("menu?.dataset.open === \"true\"", script, StringComparison.Ordinal);
        Assert.Contains("window.matchMedia(\"(min-width: 64rem)\")", script, StringComparison.Ordinal);
        Assert.Contains("if (event.matches) setMenu(false);", script, StringComparison.Ordinal);
        Assert.Contains(".menu-button, .mobile-menu { display: none; }", styles, StringComparison.Ordinal);
    }

    [Fact]
    public void TestnetResidualCloseConfirmationMovesKeyboardFocus()
    {
        var root = FindRepositoryRoot();
        var source = File.ReadAllText(Path.Combine(
            root, "src", "Alpheon.Web", "Components", "Pages", "ExchangeConnections.razor"));

        Assert.Contains("@ref=\"residualArmButton\"", source, StringComparison.Ordinal);
        Assert.Contains("@ref=\"residualConfirmButton\"", source, StringComparison.Ordinal);
        Assert.Contains("else if (residualReturnFocusId == order.Id)", source, StringComparison.Ordinal);
        Assert.Contains("@onclick=\"() => ArmResidualClose(order.Id)\"", source, StringComparison.Ordinal);
        Assert.Contains("@onclick=\"CancelResidualClose\"", source, StringComparison.Ordinal);
        Assert.Contains("await (pendingResidualCloseId is null ? residualArmButton : residualConfirmButton).FocusAsync();", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ReducedMotionPreferenceDisablesDecorativeMotionAcrossTheProduct()
    {
        var root = FindRepositoryRoot();
        var styles = File.ReadAllText(Path.Combine(root, "web", "styles.css"));
        var script = File.ReadAllText(Path.Combine(root, "web", "site.js"));
        var chartStyles = File.ReadAllText(Path.Combine(
            root, "src", "Alpheon.Web", "Components", "EquityChart.razor.css"));

        Assert.Contains("@media (prefers-reduced-motion: reduce)", styles, StringComparison.Ordinal);
        Assert.Contains("animation-duration: 0.01ms !important", styles, StringComparison.Ordinal);
        Assert.Contains("animation-iteration-count: 1 !important", styles, StringComparison.Ordinal);
        Assert.Contains("transition-duration: 0.01ms !important", styles, StringComparison.Ordinal);
        Assert.Contains("scroll-behavior: auto !important", styles, StringComparison.Ordinal);
        Assert.Contains("window.matchMedia(\"(prefers-reduced-motion: reduce)\").matches", script, StringComparison.Ordinal);
        Assert.Contains("if (reduced || !(\"IntersectionObserver\" in window))", script, StringComparison.Ordinal);
        Assert.Contains("@media (prefers-reduced-motion: no-preference)", chartStyles, StringComparison.Ordinal);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Alpheon.slnx")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException("Alpheon repo kökü bulunamadı.");
    }
}
