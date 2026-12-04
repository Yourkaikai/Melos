using System.Reflection;
using AFMediaBar.Classes.Models.Credits;
using AFMediaBar.Classes.Services.Credits;
using AFMediaBar.Classes.Services.Updates;
using AFMediaBar.Classes.Utils;

namespace AFMediaBar.ViewModels.Pages
{
    /// <summary>提供关于页显示的产品名、版本与开源许可证。 / Provides the product name, version, and open-source licenses shown on the About page.</summary>
    public partial class AboutViewModel : ObservableObject
    {
        public string ProductName { get; } =
            typeof(AboutViewModel).Assembly.GetCustomAttribute<AssemblyProductAttribute>()?.Product ?? "Melos";

        public string CurrentVersion { get; } =
            typeof(AboutViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? UpdateVersionPolicy.FormatDisplay(UpdateVersionPolicy.Format(typeof(AboutViewModel).Assembly.GetName().Version));

        public IReadOnlyList<LicenseEntry> Licenses => OpenSourceLicenseCatalog.All;

        [RelayCommand]
        private static void OpenUrl(string? url) => ExternalLinkLauncher.TryOpen(url);
    }
}
