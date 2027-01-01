#if DEBUG
using MTool.App.Hardware;
using MTool.Core.Ec;

namespace MTool.Tests.Hardware;

public class PawnIoFailurePreviewTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("0", false)]
    [InlineData("yes", false)]
    [InlineData(" 1 ", true)]
    public void Only_1_turns_it_on(string? value, bool expected) => PawnIoFailurePreview.Parse(value).Should().Be(expected);

    [Fact]
    public void While_on_the_driver_fails_like_a_real_one()
    {
        var open = () => PawnIoFailurePreview.ThrowIf(previewOn: true);

        open.Should().Throw<EcAccessException>();
    }

    [Fact]
    public void While_off_nothing_happens()
    {
        var open = () => PawnIoFailurePreview.ThrowIf(previewOn: false);

        open.Should().NotThrow();
    }
}
#endif
