using MTool.App;

namespace MTool.Tests.Startup;

/// <summary>
/// Paths shown to the user name the folder through %AppData%: the profile folder holds the user name, which is
/// kept out of messages (the log has the full path).
/// </summary>
public class AppPathsTests
{
    [Fact]
    public void A_file_in_the_data_folder_is_shown_under_appdata()
    {
        var shown = AppPaths.Shown(Path.Combine(AppPaths.Root, "pre-mtool-state-wmi2.json"));

        shown.Should().Be(Path.Combine("%AppData%", "M-Tool", "pre-mtool-state-wmi2.json"));
    }

    [Fact]
    public void A_file_in_a_sub_folder_keeps_the_sub_folder()
    {
        var shown = AppPaths.Shown(Path.Combine(AppPaths.Reports, "report.zip"));

        shown.Should().Be(Path.Combine(AppPaths.ReportsShown, "report.zip"));
    }

    [Fact]
    public void The_data_folder_itself_is_shown_under_appdata()
    {
        AppPaths.Shown(AppPaths.Root).Should().Be(Path.Combine("%AppData%", "M-Tool"));
    }

    [Fact]
    public void A_path_that_differs_only_in_case_is_still_in_the_data_folder()
    {
        var shown = AppPaths.Shown(Path.Combine(AppPaths.Root.ToUpperInvariant(), "pre-mtool-state-wmi2.json"));

        shown.Should().Be(Path.Combine("%AppData%", "M-Tool", "pre-mtool-state-wmi2.json"));
    }

    [Theory]
    [InlineData(@"D:\Backup\pre-mtool-state-wmi2.json")]
    [InlineData(@"\\server\share\pre-mtool-state-wmi2.json")]
    [InlineData(@"C:\Users\someone\Desktop\pre-mtool-state-wmi2.json")]
    [InlineData(@"C:\Users\someone\AppData\Roaming\M-Tool-old\pre-mtool-state-wmi2.json")]
    public void A_file_elsewhere_is_shown_by_its_name_only(string path)
    {
        AppPaths.Shown(path).Should().Be("pre-mtool-state-wmi2.json");
    }

    [Fact]
    public void The_shown_path_never_holds_the_profile_folder()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        AppPaths.Shown(Path.Combine(AppPaths.Root, "pre-mtool-state-wmi2.json")).Should().NotContain(profile);
    }
}
