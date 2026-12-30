using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Tactus.Core;

namespace Tactus.UI.Views;

public partial class EditRuleDialog : Window
{
    private sealed class RuleRowItem
    {
        public required GameRule Rule { get; init; }
        public required bool IsPrimary { get; init; }
        public required bool CanDelete { get; init; }

        public long Id => Rule.Id;
        public string ExeName => Rule.ExeName;
        public string DetailText => !string.IsNullOrWhiteSpace(Rule.TitleRegex)
            ? $"/{Rule.TitleRegex}/"
            : Rule.ExePath ?? Rule.ExeName;
        public Visibility PrimaryBadgeVisibility => IsPrimary ? Visibility.Visible : Visibility.Collapsed;
        public Visibility RegexBadgeVisibility => !string.IsNullOrWhiteSpace(Rule.TitleRegex) ? Visibility.Visible : Visibility.Collapsed;
        public string DeleteToolTip => CanDelete ? "Remove this rule" : "At least one rule is required";
    }

    private readonly TactusDb _db;
    private readonly long _gameId;
    private readonly ObservableCollection<RuleRowItem> _rules = [];
    private bool _isAddingNew;
    private bool _suppressSelectionChange;

    public EditRuleDialog(TactusDb db, long gameId, string gameDisplayName)
    {
        InitializeComponent();
        _db = db;
        _gameId = gameId;
        HeaderTitleText.Text = $"TRACKING RULES — {gameDisplayName.ToUpperInvariant()}";
        RulesListBox.ItemsSource = _rules;
        ReloadRules(selectRuleId: null);
    }

    public bool HasChanges { get; private set; }

    private void ReloadRules(long? selectRuleId)
    {
        var dbRules = _db.GetRulesForGame(_gameId);
        var canDelete = dbRules.Count > 1;

        _suppressSelectionChange = true;
        try
        {
            _rules.Clear();
            for (int i = 0; i < dbRules.Count; i++)
            {
                _rules.Add(new RuleRowItem
                {
                    Rule = dbRules[i],
                    IsPrimary = i == 0,
                    CanDelete = canDelete
                });
            }

            RulesCountHeader.Text = $"CONFIGURED RULES ({_rules.Count})";

            var selected = selectRuleId.HasValue
                ? _rules.FirstOrDefault(r => r.Id == selectRuleId.Value) ?? _rules.FirstOrDefault()
                : _rules.FirstOrDefault();

            RulesListBox.SelectedItem = selected;
            _isAddingNew = false;
            LoadRuleIntoEditor(selected?.Rule);
        }
        finally
        {
            _suppressSelectionChange = false;
        }
    }

    private void LoadRuleIntoEditor(GameRule? rule)
    {
        EditorModeHeader.Text = _isAddingNew ? "ADD NEW RULE" : "EDIT SELECTED RULE";
        SaveRuleButton.Content = _isAddingNew ? "Add Rule" : "Save Rule";
        CancelNewButton.Visibility = _isAddingNew ? Visibility.Visible : Visibility.Collapsed;

        if (_isAddingNew || rule is null)
        {
            ExePathBox.Text = string.Empty;
            ExeNameBox.Text = string.Empty;
            TitleRegexBox.Text = string.Empty;
        }
        else
        {
            ExePathBox.Text = rule.ExePath ?? string.Empty;
            ExeNameBox.Text = rule.ExeName;
            TitleRegexBox.Text = rule.TitleRegex ?? string.Empty;
        }
    }

    private void RulesListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelectionChange)
            return;

        if (RulesListBox.SelectedItem is RuleRowItem item)
        {
            _isAddingNew = false;
            ClearFeedback();
            LoadRuleIntoEditor(item.Rule);
        }
    }

    private void StartAddRule_Click(object sender, RoutedEventArgs e)
    {
        _isAddingNew = true;
        _suppressSelectionChange = true;
        try
        {
            RulesListBox.SelectedItem = null;
        }
        finally
        {
            _suppressSelectionChange = false;
        }

        ClearFeedback();
        LoadRuleIntoEditor(null);
        ExePathBox.Focus();
    }

    private void CancelAddRule_Click(object sender, RoutedEventArgs e)
    {
        ClearFeedback();
        ReloadRules(selectRuleId: null);
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select Executable",
            Filter = "Executables (*.exe)|*.exe|All Files (*.*)|*.*"
        };

        if (dialog.ShowDialog(this) == true)
            ExePathBox.Text = dialog.FileName;
    }

    private void ExePathBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var path = ExePathBox.Text.Trim();
        if (!string.IsNullOrWhiteSpace(path))
        {
            var fileName = Path.GetFileName(path);
            if (!string.IsNullOrWhiteSpace(fileName))
                ExeNameBox.Text = fileName.ToLowerInvariant();
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var exePath = string.IsNullOrWhiteSpace(ExePathBox.Text) ? null : ExePathBox.Text.Trim();
        var exeName = ExeNameBox.Text.Trim();
        var titleRegex = string.IsNullOrWhiteSpace(TitleRegexBox.Text) ? null : TitleRegexBox.Text;

        if (exePath is null && titleRegex is null)
        {
            ShowError("Specify either an Executable Path or a Title Regex.");
            return;
        }

        if (titleRegex is not null)
        {
            if (string.IsNullOrWhiteSpace(exeName))
            {
                ShowError("Executable Name is required when using Title Regex.");
                return;
            }

            try
            {
                RegexValidator.Validate(titleRegex);
            }
            catch (ArgumentException ex)
            {
                ShowError($"Invalid regex: {ex.Message}");
                return;
            }
        }
        else if (string.IsNullOrWhiteSpace(exeName) && exePath is not null)
        {
            exeName = Path.GetFileName(exePath);
        }

        try
        {
            if (_isAddingNew)
            {
                var newRuleId = _db.AddRuleForGame(_gameId, exePath, exeName, titleRegex);
                HasChanges = true;
                ReloadRules(selectRuleId: newRuleId);
                ShowSuccess("Rule added.");
            }
            else if (RulesListBox.SelectedItem is RuleRowItem selected)
            {
                var updated = selected.Rule with
                {
                    ExePath = exePath,
                    ExeName = exeName,
                    TitleRegex = titleRegex
                };
                if (_db.UpdateRule(updated))
                {
                    HasChanges = true;
                    ReloadRules(selectRuleId: updated.Id);
                    ShowSuccess("Rule saved.");
                }
            }
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
    }

    private void DeleteRule_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: RuleRowItem item } || !item.CanDelete)
            return;

        try
        {
            if (_db.DeleteRule(item.Id))
            {
                HasChanges = true;
                ReloadRules(selectRuleId: null);
                ShowSuccess("Rule removed.");
            }
            else
            {
                ShowError("Cannot remove the last remaining rule.");
            }
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
    }

    private void ClearFeedback()
    {
        FeedbackText.Text = string.Empty;
        FeedbackText.Visibility = Visibility.Collapsed;
    }

    private void ShowError(string message)
    {
        FeedbackText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F38B8B"));
        FeedbackText.Text = message;
        FeedbackText.Visibility = Visibility.Visible;
    }

    private void ShowSuccess(string message)
    {
        FeedbackText.Foreground = (Brush)FindResource("SignalLiveBrush");
        FeedbackText.Text = message;
        FeedbackText.Visibility = Visibility.Visible;
    }
}
