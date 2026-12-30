using System.Windows;
using System.Windows.Controls;
using Tactus.Core;
using Tactus.UI.Services;
using Tactus.UI.ViewModels;

namespace Tactus.UI.Views;

public partial class MergeGameDialog : Window
{
    private readonly string _sourceDisplayName;
    private readonly int _sourceSessionCount;
    private readonly int _sourceRuleCount;
    private readonly long _sourceTotalSeconds;

    public MergeGameDialog(
        string sourceDisplayName,
        int sourceSessionCount,
        int sourceRuleCount,
        long sourceTotalSeconds,
        IReadOnlyList<MergeGameCandidateInfo> candidates)
    {
        InitializeComponent();
        _sourceDisplayName = sourceDisplayName;
        _sourceSessionCount = sourceSessionCount;
        _sourceRuleCount = sourceRuleCount;
        _sourceTotalSeconds = sourceTotalSeconds;

        PromptText.Text = $"Move all sessions, non-duplicate detection rules, tags, notes, and manual offset from '{sourceDisplayName}' into:";
        TargetCombo.ItemsSource = candidates;
        if (candidates.Count > 0)
            TargetCombo.SelectedIndex = 0;

        UpdateImpactPreview();
    }

    public Game? SelectedTargetGame => (TargetCombo.SelectedItem as MergeGameCandidateInfo)?.Game;

    private void TargetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateImpactPreview();
    }

    private void UpdateImpactPreview()
    {
        if (TargetCombo.SelectedItem is not MergeGameCandidateInfo target)
        {
            ImpactSessionsText.Text = "—";
            ImpactRulesText.Text = "—";
            ImpactTotalTimeText.Text = "—";
            MergeButton.IsEnabled = false;
            return;
        }

        ImpactSessionsText.Text = $"+{_sourceSessionCount}";
        ImpactRulesText.Text = $"+{_sourceRuleCount}";
        ImpactTotalTimeText.Text = Formatters.FormatDuration(_sourceTotalSeconds + target.TotalSeconds);

        if (target.IsCurrentlyPlaying)
        {
            WarningText.Text = $"'{target.Game.DisplayName}' has an active live session. Close or discard its session before merging.";
            MergeButton.IsEnabled = false;
        }
        else
        {
            WarningText.Text = $"'{_sourceDisplayName}' will be permanently deleted after merging into '{target.Game.DisplayName}'.";
            MergeButton.IsEnabled = true;
        }
    }

    private void Merge_Click(object sender, RoutedEventArgs e)
    {
        if (TargetCombo.SelectedItem is not MergeGameCandidateInfo target || target.IsCurrentlyPlaying)
            return;

        DialogResult = true;
    }
}
