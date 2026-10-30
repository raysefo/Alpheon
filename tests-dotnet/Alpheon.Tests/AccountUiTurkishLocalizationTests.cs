namespace Alpheon.Tests;

public sealed class AccountUiTurkishLocalizationTests
{
    [Fact]
    public void CustomerFacingAccountManagementCopyHasNoKnownEnglishScaffoldText()
    {
        var root = FindRepositoryRoot();
        var accountRoot = Path.Combine(root, "src", "Alpheon.Web", "Components", "Account");
        var files = Directory.EnumerateFiles(Path.Combine(accountRoot, "Pages", "Manage"), "*.razor", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(Path.Combine(accountRoot, "Shared"), "*.razor", SearchOption.AllDirectories))
            .Concat(Directory.EnumerateFiles(Path.Combine(root, "src", "Alpheon.Web", "Components", "Layout"), "*.razor", SearchOption.TopDirectoryOnly))
            .Concat([
                Path.Combine(root, "src", "Alpheon.Web", "Components", "Pages", "Error.razor"),
                Path.Combine(root, "src", "Alpheon.Web", "Components", "Pages", "NotFound.razor"),
                Path.Combine(root, "src", "Alpheon.Web", "Components", "Pages", "AcceptTeamInvitation.razor")
            ])
            .Concat([
                Path.Combine(accountRoot, "IdentityRedirectManager.cs"),
                Path.Combine(accountRoot, "IdentityNoOpEmailSender.cs"),
                Path.Combine(accountRoot, "IdentityComponentsEndpointRouteBuilderExtensions.cs")
            ]);
        var source = string.Join('\n', files.Select(File.ReadAllText));
        string[] forbidden =
        [
            "Manage your account", "Change your account settings", "Change password", "Delete Personal Data",
            "Manage email", "Manage your passkeys", "Personal Data", "Set your password", "Registered Logins",
            "No passkeys are registered", "Add a new passkey", "Enter the old password", "Enter the new password",
            "Enter your email", "Enter your phone number", "Error: The", "Error: Could", "Error: Unable",
            "Your password has", "Your profile has", "Your email is", "Please check your email",
            "Unable to load user", "Confirm your email", "Reset your password",
            "There are no external authentication services configured", "Rejoining the server", "Rejoin failed",
            "Failed to resume", "Not Found", "An error occurred while processing your request", "Development Mode",
            "Navigation menu", ">Home<", ">Counter<", ">Weather<", "Auth Required", ">Logout<", ">Register<", ">Login<"
        ];

        foreach (var phrase in forbidden)
            Assert.DoesNotContain(phrase, source, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Geçiş anahtarlarını yönet", source, StringComparison.Ordinal);
        Assert.Contains("Verilerimi indir", source, StringComparison.Ordinal);
        Assert.Contains("Hata: Kullanıcı hesabı yüklenemedi", source, StringComparison.Ordinal);
        Assert.Contains("Sunucu bağlantısı yeniden kuruluyor", source, StringComparison.Ordinal);
        Assert.Contains("İşleminiz tamamlanamadı", source, StringComparison.Ordinal);
        Assert.DoesNotContain("@layout MainLayout", File.ReadAllText(Path.Combine(root, "src", "Alpheon.Web", "Components", "Pages", "AcceptTeamInvitation.razor")), StringComparison.Ordinal);
        Assert.DoesNotContain("@layout MainLayout", File.ReadAllText(Path.Combine(root, "src", "Alpheon.Web", "Components", "Pages", "NotFound.razor")), StringComparison.Ordinal);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Alpheon.slnx")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException("Alpheon repo kökü bulunamadı.");
    }
}
