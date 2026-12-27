using System;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using InformationBox.Config.Fixes;
using InformationBox.Services;
using MessageBox = System.Windows.MessageBox;

namespace InformationBox.UI.ViewModels;

/// <summary>
/// The Fix tab: choosing, running and cancelling actions.
/// </summary>
public sealed partial class MainViewModel
{
    private FixAction? _selectedFix;
    private bool _isFixRunning;
    private bool _isElevatedFixRunning;
    private string _fixOutput = string.Empty;
    private bool _fixSuccess;
    private CancellationTokenSource? _fixCancellation;
    private string _fixSearchText = string.Empty;
    private bool _fixFailed;
    private readonly bool _isProcessElevated;

    /// <summary>
    /// Gets a value indicating whether the Fix tab is shown.
    /// </summary>
    public bool ShowFixTab => Fixes.Count > 0;

    /// <summary>
    /// Gets or sets the search text for filtering actions.
    /// </summary>
    public string FixSearchText
    {
        get => _fixSearchText;
        set
        {
            if (_fixSearchText != value)
            {
                _fixSearchText = value;
                OnPropertyChanged();
                FixesView.Refresh();
                OnPropertyChanged(nameof(HasNoFixMatches));
            }
        }
    }

    /// <summary>
    /// Gets the actions grouped by category and filtered by <see cref="FixSearchText"/>.
    /// </summary>
    public ICollectionView FixesView { get; }

    /// <summary>
    /// Gets whether the search finds nothing.
    /// </summary>
    public bool HasNoFixMatches => FixesView.IsEmpty;

    private ICollectionView CreateFixesView()
    {
        var view = new ListCollectionView(Fixes.OrderBy(f => f.Category).ThenBy(f => f.Order).ToList());
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(FixAction.Category), new CategoryNameConverter()));
        view.Filter = item => item is FixAction fix && (string.IsNullOrWhiteSpace(_fixSearchText) ||
            fix.Name.Contains(_fixSearchText, StringComparison.OrdinalIgnoreCase) ||
            fix.Description?.Contains(_fixSearchText, StringComparison.OrdinalIgnoreCase) == true);
        return view;
    }

    private sealed class CategoryNameConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
            value is FixCategory category ? GetCategoryDisplayName(category) : string.Empty;

        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
            throw new NotSupportedException();
    }

    /// <summary>
    /// Gets or sets the currently selected fix action.
    /// </summary>
    public FixAction? SelectedFix
    {
        get => _selectedFix;
        set
        {
            if (_selectedFix != value)
            {
                _selectedFix = value;
                if (!IsFixRunning)
                {
                    ClearOutput();
                }
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasSelectedFix));
                OnPropertyChanged(nameof(HasNoSelectedFix));
                OnPropertyChanged(nameof(SelectedFixAdminText));
                OnPropertyChanged(nameof(CanRunFix));
                OnPropertyChanged(nameof(ShowFixAdminIcon));
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    /// <summary>
    /// Gets whether a fix is currently selected.
    /// </summary>
    public bool HasSelectedFix => _selectedFix != null;

    /// <summary>
    /// Gets whether the hint to select an action is shown.
    /// </summary>
    public bool HasNoSelectedFix => _selectedFix == null;

    /// <summary>
    /// Gets whether another action can be selected. The list is locked while one is running,
    /// so the output always belongs to the action shown above it.
    /// </summary>
    public bool IsFixIdle => !_isFixRunning;

    /// <summary>
    /// Gets text indicating if the selected fix requires admin.
    /// </summary>
    public string SelectedFixAdminText => _selectedFix?.RequiresAdmin != true
        ? string.Empty
        : IsBlockedByElevation(_selectedFix)
            ? "Requires administrator rights, which aren't available here. Contact IT support."
            : "Requires administrator";

    private bool IsBlockedByElevation(FixAction fix) =>
        fix.RequiresAdmin && !_isProcessElevated && !Config.Security.AllowElevation;

    /// <summary>
    /// Gets whether a fix is currently running.
    /// </summary>
    public bool IsFixRunning
    {
        get => _isFixRunning;
        private set
        {
            if (_isFixRunning != value)
            {
                _isFixRunning = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsFixIdle));
                OnPropertyChanged(nameof(CanRunFix));
                OnPropertyChanged(nameof(FixButtonText));
                OnPropertyChanged(nameof(ShowFixAdminIcon));
            }
        }
    }

    /// <summary>
    /// Gets whether a fix can be run (selected and not running).
    /// </summary>
    public bool CanRunFix => _selectedFix != null && !_isFixRunning && !IsBlockedByElevation(_selectedFix);

    /// <summary>
    /// Gets the output from the last/current fix execution.
    /// </summary>
    public string FixOutput
    {
        get => _fixOutput;
        private set
        {
            _fixOutput = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasFixOutput));
        }
    }

    /// <summary>
    /// Gets whether there is any fix output to display.
    /// </summary>
    public bool HasFixOutput => !string.IsNullOrWhiteSpace(_fixOutput);

    /// <summary>
    /// Gets a value indicating whether the last fix failed or was cancelled.
    /// </summary>
    public bool FixFailed
    {
        get => _fixFailed;
        private set
        {
            _fixFailed = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// Gets whether the last fix execution was successful.
    /// </summary>
    public bool FixSuccess
    {
        get => _fixSuccess;
        private set
        {
            _fixSuccess = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// Command to run the currently selected fix.
    /// </summary>
    public ICommand RunSelectedFixCommand { get; }

    /// <summary>
    /// Command to cancel a running fix.
    /// </summary>
    public ICommand CancelFixCommand { get; }

    /// <summary>
    /// Command to toggle between run and cancel (single button).
    /// </summary>
    public ICommand ToggleFixCommand { get; }

    /// <summary>
    /// Gets the text for the toggle fix button based on current state.
    /// </summary>
    public string FixButtonText => IsFixRunning ? (_isElevatedFixRunning ? "Running" : "Cancel") : "Run";

    /// <summary>
    /// Gets whether to show the admin shield icon (only when not running and action requires admin).
    /// </summary>
    public bool ShowFixAdminIcon => !IsFixRunning && (_selectedFix?.RequiresAdmin ?? false);

    /// <summary>
    /// Command to clear the output panel.
    /// </summary>
    public ICommand ClearOutputCommand { get; }

    private static string GetCategoryDisplayName(FixCategory category) => category switch
    {
        FixCategory.OneDrive => "OneDrive",
        FixCategory.Teams => "Microsoft Teams",
        FixCategory.Browser => "Browser",
        FixCategory.Office => "Microsoft Office",
        FixCategory.Network => "Network",
        FixCategory.Printing => "Printing",
        FixCategory.Windows => "Windows",
        FixCategory.Support => "Support & Logs",
        FixCategory.Custom => "Other",
        _ => category.ToString()
    };

    private async Task RunSelectedFixAsync()
    {
        if (_selectedFix == null || !CanRunFix)
            return;

        var action = _selectedFix;

        // Show confirmation if needed
        if (!string.IsNullOrWhiteSpace(action.ConfirmText))
        {
            var confirmMessage = action.RequiresAdmin
                ? $"This action requires administrator privileges.\n\n{action.ConfirmText}"
                : action.ConfirmText;

            var icon = action.RequiresAdmin ? MessageBoxImage.Warning : MessageBoxImage.Question;
            var result = MessageBox.Show(confirmMessage, action.Name, MessageBoxButton.OKCancel, icon);
            if (result != MessageBoxResult.OK)
            {
                return;
            }
        }

        _isElevatedFixRunning = action.RequiresAdmin && !_isProcessElevated;
        IsFixRunning = true;
        CommandManager.InvalidateRequerySuggested();
        FixOutput = $"Running: {action.Name}...\n\n";
        FixSuccess = false;
        FixFailed = false;

        _fixCancellation = new CancellationTokenSource();
        var cancellation = _fixCancellation.Token;

        try
        {
            // Replace placeholders
            var command = FixCommandTemplate.Expand(action.Command, Config.Branding);

            CommandResult result;

            if (_isElevatedFixRunning)
            {
                FixOutput += "[Elevated] Requesting administrator privileges. Output appears in the PowerShell window. Press Enter there after completion, or close the window to stop the action.\n";
                result = await CommandRunner.RunAsAdminAsync(command).ConfigureAwait(false);
            }
            else
            {
                result = await CommandRunner.RunAsync(
                    command,
                    line => RunOnUiThread(() => FixOutput += line + "\n"),
                    _fixCancellation.Token,
                    action.Id is "sfc-scan" or "dism-repair" ? TimeSpan.FromMinutes(60) : null).ConfigureAwait(false);
            }

            var outcome = DescribeOutcome(result, cancellation.IsCancellationRequested);
            RunOnUiThread(() =>
            {
                RecordFix(action.Name, outcome);
                FixSuccess = result.Success;
                FixFailed = !result.Success;

                var output = new StringBuilder();
                output.AppendLine($"\n{new string('─', 50)}");
                output.AppendLine($"Status: {(result.Success ? "Success" : "Failed")}");
                output.AppendLine($"Exit code: {result.ExitCode}");
                output.AppendLine($"Duration: {result.Duration.TotalSeconds:F1}s");

                if (!string.IsNullOrWhiteSpace(result.Output) && !WasStreamed(result.Output))
                {
                    output.AppendLine($"\nOutput:\n{result.Output}");
                }

                if (!string.IsNullOrWhiteSpace(result.Error) && !WasStreamed(result.Error))
                {
                    output.AppendLine($"\nError:\n{result.Error}");
                }

                FixOutput += output.ToString();
                ScheduleHealthRefresh(force: true); // Shows whether the problem is gone.
            });

            Logger.Info($"Fix '{action.Name}' completed: success={result.Success}, exitCode={result.ExitCode}");
        }
        catch (Exception ex)
        {
            RunOnUiThread(() =>
            {
                RecordFix(action.Name, "failed");
                FixOutput += $"\n\nException: {ex.Message}";
                FixSuccess = false;
                FixFailed = true;
            });
            Logger.Error($"Fix '{action.Name}' failed", ex);
        }
        finally
        {
            RunOnUiThread(() =>
            {
                _isElevatedFixRunning = false;
                IsFixRunning = false;
                CommandManager.InvalidateRequerySuggested();
            });
            _fixCancellation?.Dispose();
            _fixCancellation = null;
        }
    }

    // Streamed lines end differently from the collected output.
    private bool WasStreamed(string text) =>
        _fixOutput.ReplaceLineEndings("\n").Contains(text.ReplaceLineEndings("\n").Trim(), StringComparison.Ordinal);

    private void CancelFix()
    {
        if (!_isElevatedFixRunning && _fixCancellation != null && !_fixCancellation.IsCancellationRequested)
        {
            _fixCancellation.Cancel();
            FixOutput += "\n\nCancelling...";
        }
    }

    private void ToggleFix()
    {
        if (IsFixRunning)
        {
            CancelFix();
        }
        else if (SelectedFix != null)
        {
            // Fire and forget with fault logging to avoid unobserved exceptions
            SafeFireAndForget(RunSelectedFixAsync());
        }
    }

    private void ClearOutput()
    {
        FixOutput = string.Empty;
        FixSuccess = false;
        FixFailed = false;
    }

    // Captures background task faults to log instead of crashing on unobserved exceptions.
    private static void SafeFireAndForget(Task task)
    {
        task.ContinueWith(
            t => Logger.Error("Background fix execution failed", t.Exception),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }
}
