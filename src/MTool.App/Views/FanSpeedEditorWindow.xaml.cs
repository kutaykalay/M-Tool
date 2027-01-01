using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MTool.App.Theme;
using MTool.App.ViewModels;

namespace MTool.App.Views;

/// <summary>
/// The curve window of experimental control. No logic here: a drag, an arrow key and a typed number all go to
/// <see cref="FanSpeedEditorViewModel.MovePoint"/>. Closing asks about speeds that were not applied, except when the
/// window behind it closes or Windows ends the session.
/// </summary>
internal partial class FanSpeedEditorWindow : Window
{
    private readonly FanSpeedEditorViewModel _viewModel;
    private readonly ThemeManager _theme;
    private bool _exiting;
    private bool _closing;

    public FanSpeedEditorWindow(FanSpeedEditorViewModel viewModel, ThemeManager theme)
    {
        (_viewModel, _theme) = (viewModel, theme);
        DataContext = viewModel;
        InitializeComponent();
        SourceInitialized += (_, _) => ApplyTheme();
        Loaded += (_, _) => _ = viewModel.LoadAsync();
        theme.Changed += ApplyTheme;
        Application.Current.SessionEnding += OnSessionEnding;
    }

    /// <summary>Closes without asking; the changed speeds are lost.</summary>
    public void CloseForExit()
    {
        CloseQuestionForExit();
        if (!_closing) // otherwise the closed question returns to OnClosing, which finishes the close
        {
            Close();
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _closing = true;
        if (!_exiting)
        {
            CommitFocusedSpeed(); // a number still in its box counts as a change

            // _exiting again: the window behind may have closed while the question was open.
            if (!_viewModel.ConfirmClose() && !_exiting)
            {
                e.Cancel = true;
                _closing = false;
            }
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _theme.Changed -= ApplyTheme;
        Application.Current.SessionEnding -= OnSessionEnding;
        _viewModel.Dispose();
        base.OnClosed(e);
    }

    private void OnSessionEnding(object? sender, SessionEndingCancelEventArgs e) => CloseQuestionForExit();

    /// <summary>An open question is closed as "no": it must not keep the exit waiting.</summary>
    private void CloseQuestionForExit()
    {
        _exiting = true;
        foreach (var question in OwnedWindows.OfType<ConfirmDialog>().ToList())
        {
            question.Close();
        }
    }

    private void ApplyTheme() => TitleBar.ApplyTheme(this, _theme.IsDark);

    private void OnCpuClick(object sender, RoutedEventArgs e) => _viewModel.SelectedFan = CurveFan.Cpu;

    private void OnGpuClick(object sender, RoutedEventArgs e) => _viewModel.SelectedFan = CurveFan.Gpu;

    private void OnChartMoveRequested(object? sender, PointMove move) =>
        _viewModel.MovePoint(_viewModel.SelectedFan, move.Index, move.SpeedPercent);

    /// <summary>A click on a button that is still off (Apply before a change) takes no focus: the number is taken first, which turns it on.</summary>
    private void OnWindowPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox { IsMouseOver: false })
        {
            CommitFocusedSpeed();
        }
    }

    private void OnSpeedKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitFocusedSpeed();
            ((TextBox)sender).SelectAll();
            e.Handled = true;
        }
    }

    private static void CommitFocusedSpeed()
    {
        if (Keyboard.FocusedElement is TextBox { DataContext: FanSpeedRowViewModel, IsReadOnly: false } box)
        {
            box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        }
    }
}
