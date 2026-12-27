using AFMediaBar.Classes.Models.Credits;

namespace AFMediaBar.Classes.Services.Credits;

/// <summary>
/// 开源许可清单：本程序实际使用了哪些第三方包与哪些项目的代码。
/// The open-source license catalog: which third-party packages and which projects' code this program actually uses.
///
/// NuGet 包的版本与许可可对照项目的 <c>PackageReference</c> 和本地包的 <c>.nuspec</c>，
/// 衍生项目与字体可对照各自的许可证或源码声明。
/// NuGet versions and licenses can be checked against the project package references and local package manifests.
/// Derived-code and font entries can be checked against their license files or source notices.
/// </summary>
public static class OpenSourceLicenseCatalog
{
    /// <summary>
    /// 本程序使用的第三方 NuGet 包（按包名字母序）。
    /// The third-party NuGet packages this program uses, in package-name order.
    /// </summary>
    public static IReadOnlyList<LicenseEntry> Packages { get; } =
    [
        new("CommunityToolkit.Mvvm", "8.4.0", "MIT", "https://github.com/CommunityToolkit/dotnet"),
        new("Lyricify.Lyrics.Helper", "0.2.1", "Apache-2.0", "https://github.com/WXRIW/Lyricify-Lyrics-Helper"),
        new("Microsoft.Extensions.Hosting", "10.0.1", "MIT", "https://github.com/dotnet/runtime"),
        new("Microsoft.Web.WebView2", "1.0.4314.35", "BSD-3-Clause", "https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.4314.35/License"),
        new("TagLibSharp", "2.3.0", "LGPL-2.1-only", "https://github.com/mono/taglib-sharp"),
        new("Newtonsoft.Json", "13.0.3", "MIT", "https://github.com/JamesNK/Newtonsoft.Json"),
        new("SharpZipLib", "1.4.2", "MIT", "https://github.com/icsharpcode/SharpZipLib"),
        new("WPF-UI.Abstractions", "4.2.0", "MIT", "https://github.com/lepoco/wpfui"),
        new("WPF-UI", "4.2.0", "MIT", "https://github.com/lepoco/wpfui"),
        new("WPF-UI.DependencyInjection", "4.2.0", "MIT", "https://github.com/lepoco/wpfui")
    ];

    /// <summary>
    /// 本程序衍生代码的来源项目。
    /// Projects from which this program's code is derived.
    /// </summary>
    public static IReadOnlyList<LicenseEntry> DerivedCode { get; } =
    [
        new("AF Media Bar", string.Empty, "MIT", CreditLinks.RepositoryUrl + "/blob/" + CreditLinks.DefaultBranch + "/LICENSE",
            "Copyright (c) 2026 AmorFate"),
        new("GradFlow", "0.4.0 · 756e55df", "MIT", "https://github.com/meerbahadin/gradflow",
            "Copyright (c) Meer Bahadin"),
        new("PixiJS", "7.4.3", "MIT", "https://github.com/pixijs/pixijs"),
        new("Calm Ocean Water Reflection in Sunlight", string.Empty, "Pexels License",
            "https://www.pexels.com/video/calm-ocean-water-reflection-in-sunlight-33144669/", "Damir K"),
        new("FluentFlyout", string.Empty, "GPL-3.0-or-later", "https://github.com/unchihugo/FluentFlyout"),
        new("AMLL Core", "0.7.2 · ccca63ce", "AGPL-3.0-only", "https://github.com/amll-dev/applemusic-like-lyrics"),
        new("Atmosphere", "a94f0f51", "MIT", CreditLinks.RepositoryUrl + "/blob/" + CreditLinks.DefaultBranch +
            "/src/AFMediaBar/Assets/Focus/atmosphere/LICENSE.txt", "Copyright (c) 2026 cadu.design")
    ];

    /// <summary>
    /// 本程序**打包的字体**：子集化后放在 <c>Resources\Fonts</c> 里随程序集发布，OFL 文本同目录留作源码记录。
    /// The **fonts bundled** with this program: subset and shipped under <c>Resources\Fonts</c> with the assembly,
    /// with the OFL texts kept next to them as source records.
    /// </summary>
    public static IReadOnlyList<LicenseEntry> BundledFonts { get; } =
    [
        new("Noto Sans SC", "2.004", "OFL-1.1", "https://github.com/notofonts/noto-cjk"),
        new("Inter", "4.001", "OFL-1.1", "https://github.com/rsms/inter"),
        new("Twemoji", "Mozilla 0.7.0", "CC-BY-4.0", "https://github.com/twitter/twemoji",
            "Copyright (c) 2018 Twitter, Inc and other contributors")
    ];

    /// <summary>完整的许可清单：包、衍生代码、打包字体依次在后。/ The complete catalog: packages first, then derived code, then bundled fonts.</summary>
    public static IReadOnlyList<LicenseEntry> All { get; } =
        [.. Packages, .. DerivedCode, .. BundledFonts];

    /// <summary>
    /// 许可标识的展示文本。界面上不翻译 SPDX 标识本身（它是标识符），只在旁边补一句可读说明。
    /// The display text of a license identifier. The SPDX identifier itself is not translated on the interface — it is an
    /// identifier — and a readable note is added next to it instead.
    /// </summary>
    /// <param name="license">许可标识。/ License identifier.</param>
    /// <returns>展示文本。/ Display text.</returns>
    public static string DescribeLicense(string license) =>
        string.IsNullOrWhiteSpace(license) ? string.Empty : license.Trim();
}
