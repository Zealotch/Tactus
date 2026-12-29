using System.Windows;
using Tactus.Core;

namespace Tactus.UI.Views;

public partial class MergeGameDialog : Window
{
    public MergeGameDialog(string sourceDisplayName, IReadOnlyList<Game> candidates)
    {
        InitializeComponent();
        PromptText.Text = $"Select the target game to receive all sessions and manual offset from '{sourceDisplayName}':";
        TargetCombo.ItemsSource = candidates;
        if (candidates.Count > 0)
            TargetCombo.SelectedIndex = 0;
    }

    public Game? SelectedTargetGame => TargetCombo.SelectedItem as Game;

    private void Merge_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedTargetGame is null)
            return;

        DialogResult = true;
    }
}
