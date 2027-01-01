using MTool.App.Resources;
using MTool.App.ViewModels;
using MTool.Core.Profiles;
using MTool.Tests.Fakes;

namespace MTool.Tests.ViewModels;

/// <summary>The curve window of experimental control (plan asama17, 17b): fixed temperatures, one or two fans, and "Factory".</summary>
public sealed class FanSpeedEditorViewModelTests
{
    private readonly FakeFanSpeedSource _source = new();
    private readonly FakeConfirm _confirm = new();

    private async Task<FanSpeedEditorViewModel> OpenAsync()
    {
        var editor = new FanSpeedEditorViewModel(_source, _confirm);
        await editor.LoadAsync();
        return editor;
    }

    [Fact]
    public async Task Opening_reads_once_and_writes_nothing()
    {
        var editor = await OpenAsync();

        _source.Calls.Should().Equal("read");
        editor.Rows.Select(r => r.Threshold).Should().Equal(Strings.FanSpeeds_Idle, "55", "64", "73", "76", "82", "88");
        editor.Rows.Select(r => r.Speed).Should().Equal("38", "43", "48", "54", "60", "70", "85");
        editor.StateText.Should().Be(Strings.FanSpeeds_Off);
        (editor.HasTwoFans, editor.IsReadOnly, editor.IsDirty, editor.HasErrors).Should().Be((true, false, false, false));
        editor.Message.Should().BeNull();
    }

    [Fact]
    public async Task A_drag_changes_the_speed_and_never_the_temperature()
    {
        var editor = await OpenAsync();

        editor.MovePoint(CurveFan.Cpu, 3, 99);

        editor.Points![3].Should().Match<PointViewModel>(p => p.UpC == 73 && p.SpeedPercent == 60, "the next point stops it");
        editor.Rows[3].Speed.Should().Be("60");
        editor.IsDirty.Should().BeTrue();
        _source.Calls.Should().Equal("read");
    }

    [Theory]
    [InlineData("58", "58", true)]
    [InlineData(" 5 ", "48", true)] // the point below stops it
    [InlineData("abc", "54", false)]
    [InlineData("054", "54", false)]
    [InlineData("", "54", false)]
    public async Task A_typed_speed_is_taken_or_the_old_one_comes_back(string typed, string shown, bool dirty)
    {
        var editor = await OpenAsync();
        var raised = false;
        editor.Rows[3].PropertyChanged += (_, _) => raised = true;

        editor.Rows[3].Speed = typed;

        (editor.Rows[3].Speed, editor.IsDirty).Should().Be((shown, dirty));
        raised.Should().BeTrue("the box must show the value again");
    }

    [Fact]
    public async Task Apply_sends_both_curves_and_shows_what_the_laptop_holds()
    {
        var editor = await OpenAsync();
        editor.MovePoint(CurveFan.Cpu, 6, 100);
        editor.SelectedFan = CurveFan.Gpu;
        editor.Rows[0].Speed = "10";

        await editor.ApplyCommand.ExecuteAsync(null);

        _source.Applied!.Cpu.Should().Equal(38, 43, 48, 54, 60, 70, 100);
        _source.Applied.Gpu.Should().Equal(10, 43, 48, 54, 60, 70, 85);
        _source.Calls.Should().Equal("read", "apply", "read");
        (editor.IsDirty, editor.StateText, editor.Message).Should().Be((false, Strings.FanSpeeds_On, "done"));
        editor.ApplyCommand.CanExecute(null).Should().BeFalse("nothing to change");
    }

    [Fact]
    public async Task The_laptops_own_curve_can_be_turned_on_without_a_change()
    {
        var editor = await OpenAsync();

        editor.ApplyCommand.CanExecute(null).Should().BeTrue();
    }

    [Fact]
    public async Task A_single_fan_laptop_shows_and_sends_one_curve()
    {
        _source.Table = FakeFanSpeedSource.OwnTable with { Gpu = null };
        var editor = await OpenAsync();
        editor.MovePoint(CurveFan.Cpu, 6, 90);

        editor.HasTwoFans.Should().BeFalse();
        editor.OtherCurve.Should().BeNull();
        await editor.ApplyCommand.ExecuteAsync(null);

        _source.Applied!.Gpu.Should().BeNull();
        _source.Applied.Cpu.Should().Equal(38, 43, 48, 54, 60, 70, 90);
    }

    [Fact]
    public async Task A_curve_too_slow_when_hot_names_the_fan_and_cannot_be_applied()
    {
        // Report #10's own GPU table: 57 % at the top. Not the user's fault until they change something.
        _source.Table = FakeFanSpeedSource.OwnTable with { Gpu = FanCurve.Of((0, 0), (55, 35), (61, 40), (67, 45), (73, 50), (79, 55), (85, 57)) };
        var editor = await OpenAsync();

        editor.Errors.Should().ContainSingle().Which.Should().StartWith("GPU: ").And.Contain("90");
        editor.ErrorsKind.Should().Be(MessageKind.Info);
        editor.ApplyCommand.CanExecute(null).Should().BeFalse();

        editor.MovePoint(CurveFan.Gpu, 6, 79);
        editor.ErrorsKind.Should().Be(MessageKind.Warning);
        editor.MovePoint(CurveFan.Gpu, 6, 80);
        editor.HasErrors.Should().BeFalse();
        editor.ApplyCommand.CanExecute(null).Should().BeTrue();
    }

    [Fact]
    public async Task On_a_single_fan_laptop_a_problem_names_no_fan()
    {
        _source.Table = FakeFanSpeedSource.OwnTable with { Gpu = null };
        var editor = await OpenAsync();

        editor.MovePoint(CurveFan.Cpu, 6, 75);

        editor.Errors.Should().ContainSingle().Which.Should().NotStartWith("CPU");
    }

    [Fact]
    public async Task Factory_is_off_until_m_tool_has_changed_something_and_then_goes_back()
    {
        var editor = await OpenAsync();
        editor.RestoreCommand.CanExecute(null).Should().BeFalse();
        editor.RestoreTip.Should().Be(Strings.FanSpeeds_FactoryNone);
        editor.MovePoint(CurveFan.Cpu, 6, 100);
        await editor.ApplyCommand.ExecuteAsync(null);

        editor.RestoreTip.Should().Be(Strings.FanSpeeds_FactoryTip);
        await editor.RestoreCommand.ExecuteAsync(null);

        _source.Calls.Should().Equal("read", "apply", "read", "restore", "read");
        editor.Rows[6].Speed.Should().Be("85");
        editor.StateText.Should().Be(Strings.FanSpeeds_Off);
    }

    [Fact]
    public async Task A_table_that_cannot_be_edited_says_so_but_can_still_go_back()
    {
        _source.Table = FakeFanSpeedSource.OwnTable with { IsEditable = false, CanRestore = true };
        var editor = await OpenAsync();
        editor.MovePoint(CurveFan.Cpu, 6, 100);

        (editor.IsReadOnly, editor.IsDirty, editor.StateText).Should().Be((true, false, Strings.FanSpeeds_NotEditable));
        editor.Errors.Should().BeEmpty();
        editor.ApplyCommand.CanExecute(null).Should().BeFalse();
        editor.RestoreCommand.CanExecute(null).Should().BeTrue("a curve cut off half-way is repaired this way");
    }

    [Fact]
    public async Task A_refused_write_keeps_the_draft_and_a_failed_one_shows_the_laptop()
    {
        var editor = await OpenAsync();
        editor.MovePoint(CurveFan.Cpu, 6, 100);

        _source.Answer = new("busy", MessageKind.Warning);
        await editor.ApplyCommand.ExecuteAsync(null);
        (editor.IsDirty, editor.Message, editor.MessageKind).Should().Be((true, "busy", MessageKind.Warning));

        _source.Answer = new("failed", MessageKind.Error);
        await editor.ApplyCommand.ExecuteAsync(null);
        (editor.IsDirty, editor.Message, editor.MessageKind).Should().Be((false, "failed", MessageKind.Error));
    }

    [Fact]
    public async Task A_failed_read_says_why_and_can_be_tried_again()
    {
        _source.Table = null;
        var editor = await OpenAsync();

        (editor.HasTable, editor.CanReload, editor.Message, editor.StateText).Should().Be((false, true, "unreadable", null));
        editor.ApplyCommand.CanExecute(null).Should().BeFalse();

        _source.Table = FakeFanSpeedSource.OwnTable;
        await editor.LoadCommand.ExecuteAsync(null);
        (editor.HasTable, editor.CanReload, editor.Message).Should().Be((true, false, null));
    }

    [Fact]
    public async Task While_a_write_runs_nothing_can_be_changed_or_started()
    {
        var editor = await OpenAsync();
        editor.MovePoint(CurveFan.Cpu, 6, 100);
        _source.Hold = new TaskCompletionSource();
        var apply = editor.ApplyCommand.ExecuteAsync(null);

        editor.MovePoint(CurveFan.Cpu, 6, 90);
        editor.IsReadOnly.Should().BeTrue();
        editor.RevertCommand.CanExecute(null).Should().BeFalse();
        editor.Points![6].SpeedPercent.Should().Be(100);

        _source.Hold.SetResult();
        await apply;
        editor.IsReadOnly.Should().BeFalse();
    }

    [Fact]
    public async Task Nothing_can_be_written_while_the_main_window_cannot()
    {
        var editor = await OpenAsync();
        _source.CanWrite = false;
        _source.RaiseChanged();

        editor.ApplyCommand.CanExecute(null).Should().BeFalse();
        _source.Calls.Should().Equal("read");
    }

    [Fact]
    public async Task Turning_the_curve_off_in_the_main_window_is_followed_with_one_read()
    {
        _source.Table = FakeFanSpeedSource.OwnTable with { IsOn = true };
        _source.IsCurveOn = true;
        var editor = await OpenAsync();
        _source.RaiseChanged();
        _source.Calls.Should().Equal("read");

        (_source.IsCurveOn, _source.Table) = (false, FakeFanSpeedSource.OwnTable);
        _source.RaiseChanged();
        _source.RaiseChanged();

        _source.Calls.Should().Equal("read", "read");
        editor.StateText.Should().Be(Strings.FanSpeeds_Off);
    }

    [Fact]
    public async Task A_changed_draft_is_not_thrown_away_by_the_main_window()
    {
        _source.Table = FakeFanSpeedSource.OwnTable with { IsOn = true };
        _source.IsCurveOn = true;
        var editor = await OpenAsync();
        editor.MovePoint(CurveFan.Cpu, 6, 100);

        (_source.IsCurveOn, _source.Table) = (false, FakeFanSpeedSource.OwnTable);
        _source.RaiseChanged();

        _source.Calls.Should().Equal("read", "read");
        (editor.IsDirty, editor.StateText, editor.Rows[6].Speed).Should().Be((true, Strings.FanSpeeds_Off, "100"));
    }

    [Fact]
    public async Task Back_to_before_m_tool_in_the_main_window_shows_the_restored_speeds()
    {
        // The curve was off already, so nothing but the revert itself says that the speeds changed.
        _source.IsCurveOn = false;
        _source.Table = FakeFanSpeedSource.OwnTable with { Cpu = FanCurve.Of((0, 0), (55, 30), (64, 50), (73, 60), (76, 70), (82, 80), (88, 100)) };
        var editor = await OpenAsync();
        _source.Table = FakeFanSpeedSource.OwnTable;

        _source.RaiseReverted();

        editor.Rows[6].Speed.Should().Be("85");
        editor.IsDirty.Should().BeFalse();
    }

    [Fact]
    public async Task A_change_seen_while_the_laptop_is_busy_is_read_when_it_is_free_and_the_table_stays_until_then()
    {
        var editor = await OpenAsync();
        _source.CanWrite = false;
        _source.RaiseReverted();
        _source.RaiseChanged();
        (editor.HasTable, _source.Calls.Count).Should().Be((true, 1));

        _source.CanWrite = true;
        _source.RaiseChanged();
        _source.RaiseChanged();

        _source.Calls.Should().Equal("read", "read");
    }

    [Fact]
    public async Task Closing_while_the_speeds_are_written_asks_nothing()
    {
        var editor = await OpenAsync();
        editor.MovePoint(CurveFan.Cpu, 6, 100);
        _source.Hold = new TaskCompletionSource();
        var apply = editor.ApplyCommand.ExecuteAsync(null);

        editor.ConfirmClose().Should().BeTrue();
        editor.Dispose();
        _source.Hold.SetResult();
        await apply;

        _confirm.Questions.Should().BeEmpty();
        _source.Calls.Should().Equal("read", "apply");
    }

    [Fact]
    public async Task Closing_asks_only_about_speeds_that_were_not_applied()
    {
        var editor = await OpenAsync();
        editor.ConfirmClose().Should().BeTrue();
        _confirm.Questions.Should().BeEmpty();

        editor.MovePoint(CurveFan.Cpu, 6, 100);
        _confirm.Answer = false;
        editor.ConfirmClose().Should().BeFalse();
        _confirm.Questions.Should().Equal(Strings.FanSpeeds_DiscardQuestion);

        editor.RevertCommand.Execute(null);
        editor.ConfirmClose().Should().BeTrue();
        editor.Dispose();
        _source.HasListener.Should().BeFalse();
    }
}
