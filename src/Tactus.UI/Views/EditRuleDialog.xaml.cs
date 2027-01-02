using System.Collections.ObjectModel;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Tactus.Core;

namespace Tactus.UI.Views;

public partial class EditRuleDialog : Window
{
    private sealed class PresetChoice(string label, string? exeName)
    {
        public string Label { get; } = label;
        public string? ExeName { get; } = exeName;
        public override string ToString() => Label;
    }

    private sealed class RuleRowItem
    {
        public required GameRule Rule { get; init; }
        public required bool IsPrimary { get; init; }
        public required bool CanDelete { get; init; }

        public long Id => Rule.Id;
        public string HeaderLabel => Rule.MatchMode == RuleMatchMode.Folder
            ? Rule.ExeName
            : Rule.ExeName;
        public string DetailText => Rule.MatchMode switch
        {
            RuleMatchMode.Folder => Rule.ExePath ?? Rule.ExeName,
            RuleMatchMode.TitleRegex => $"/{Rule.TitleRegex}/",
            _ => !string.IsNullOrWhiteSpace(Rule.TitleRegex)
                ? $"/{Rule.TitleRegex}/"
                : Rule.ExePath ?? Rule.ExeName
        };
        public Visibility PrimaryBadgeVisibility => IsPrimary ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ModeBadgeVisibility => Rule.MatchMode is RuleMatchMode.Folder or RuleMatchMode.TitleRegex || !string.IsNullOrWhiteSpace(Rule.TitleRegex)
            ? Visibility.Visible
            : Visibility.Collapsed;
        public string ModeBadgeText => Rule.MatchMode == RuleMatchMode.Folder ? "FOLDER" : "TITLE";
        public string DeleteToolTip => CanDelete ? "Remove this rule" : "At least one rule is required";
    }

    private readonly TactusDb _db;
    private readonly long _gameId;
    private readonly ObservableCollection<RuleRowItem> _rules = [];
    private RuleMatchMode _editorMode = RuleMatchMode.Executable;
    private string? _lastPickedWindowTitle;
    private string? _preservedTitleExePath;
    private bool _isAddingNew;
    private bool _suppressSelectionChange;
    private bool _suppressPresetChange;

    public EditRuleDialog(TactusDb db, long gameId, string gameDisplayName)
    {
        InitializeComponent();
        _db = db;
        _gameId = gameId;
        HeaderTitleText.Text = $"TRACKING RULES — {gameDisplayName.ToUpperInvariant()}";
        RulesListBox.ItemsSource = _rules;
        PopulatePresets();
        ReloadRules(selectRuleId: null);
    }

    public bool HasChanges { get; private set; }

    private void PopulatePresets()
    {
        PresetComboBox.Items.Clear();
        PresetComboBox.Items.Add(new PresetChoice("Custom emulator / process...", null));
        foreach (var preset in EmulatorPresets.All)
            PresetComboBox.Items.Add(new PresetChoice($"{preset.Name} ({preset.ExeName})", preset.ExeName));
        PresetComboBox.SelectedIndex = 0;
    }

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
        _lastPickedWindowTitle = null;
        _preservedTitleExePath = null;

        if (_isAddingNew || rule is null)
        {
            ExePathBox.Text = string.Empty;
            ExeNameBox.Text = string.Empty;
            FolderPathBox.Text = string.Empty;
            TitleExeNameBox.Text = string.Empty;
            TitleRegexBox.Text = string.Empty;
            SelectPresetForExe(null);
            SetEditorMode(RuleMatchMode.Executable);
            UpdateRegexValidationPreview();
            return;
        }

        var mode = rule.MatchMode == RuleMatchMode.Folder
            ? RuleMatchMode.Folder
            : rule.MatchMode == RuleMatchMode.TitleRegex || !string.IsNullOrWhiteSpace(rule.TitleRegex)
                ? RuleMatchMode.TitleRegex
                : RuleMatchMode.Executable;

        ExePathBox.Text = mode == RuleMatchMode.Executable ? rule.ExePath ?? string.Empty : string.Empty;
        ExeNameBox.Text = mode == RuleMatchMode.Executable ? rule.ExeName : string.Empty;
        FolderPathBox.Text = mode == RuleMatchMode.Folder ? rule.ExePath ?? string.Empty : string.Empty;
        TitleExeNameBox.Text = mode == RuleMatchMode.TitleRegex ? rule.ExeName : string.Empty;
        TitleRegexBox.Text = mode == RuleMatchMode.TitleRegex ? rule.TitleRegex ?? string.Empty : string.Empty;
        _preservedTitleExePath = mode == RuleMatchMode.TitleRegex ? rule.ExePath : null;
        SelectPresetForExe(mode == RuleMatchMode.TitleRegex ? rule.ExeName : null);
        SetEditorMode(mode);
        UpdateRegexValidationPreview();
    }

    private void SelectPresetForExe(string? exeName)
    {
        _suppressPresetChange = true;
        try
        {
            if (!string.IsNullOrWhiteSpace(exeName))
            {
                for (int i = 1; i < PresetComboBox.Items.Count; i++)
                {
                    if (PresetComboBox.Items[i] is PresetChoice choice &&
                        string.Equals(choice.ExeName, exeName, StringComparison.OrdinalIgnoreCase))
                    {
                        PresetComboBox.SelectedIndex = i;
                        return;
                    }
                }
            }

            PresetComboBox.SelectedIndex = 0;
        }
        finally
        {
            _suppressPresetChange = false;
        }
    }

    private void SetEditorMode(RuleMatchMode mode)
    {
        _editorMode = mode;
        ExecutablePanel.Visibility = mode == RuleMatchMode.Executable ? Visibility.Visible : Visibility.Collapsed;
        FolderPanel.Visibility = mode == RuleMatchMode.Folder ? Visibility.Visible : Visibility.Collapsed;
        TitlePanel.Visibility = mode == RuleMatchMode.TitleRegex ? Visibility.Visible : Visibility.Collapsed;

        ApplyModeTabStyle(ModeExecutableButton, mode == RuleMatchMode.Executable);
        ApplyModeTabStyle(ModeFolderButton, mode == RuleMatchMode.Folder);
        ApplyModeTabStyle(ModeTitleButton, mode == RuleMatchMode.TitleRegex);
    }

    private void ApplyModeTabStyle(Button button, bool isActive)
    {
        if (isActive)
        {
            button.Background = (Brush)FindResource("AccentSoftBgBrush");
            button.Foreground = (Brush)FindResource("AccentPrimaryBrush");
            button.FontWeight = FontWeights.SemiBold;
        }
        else
        {
            button.ClearValue(BackgroundProperty);
            button.Foreground = (Brush)FindResource("TextSecondaryBrush");
            button.FontWeight = FontWeights.Normal;
        }
    }

    private void ModeExecutable_Click(object sender, RoutedEventArgs e)
    {
        ClearFeedback();
        SetEditorMode(RuleMatchMode.Executable);
    }

    private void ModeFolder_Click(object sender, RoutedEventArgs e)
    {
        ClearFeedback();
        SetEditorMode(RuleMatchMode.Folder);
    }

    private void ModeTitle_Click(object sender, RoutedEventArgs e)
    {
        ClearFeedback();
        SetEditorMode(RuleMatchMode.TitleRegex);
        UpdateRegexValidationPreview();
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

    private void QuickAddExecutable_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Add Executable Rule",
            Filter = "Executables (*.exe)|*.exe|All Files (*.*)|*.*"
        };

        if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FileName))
            return;

        try
        {
            var exePath = dialog.FileName.Trim();
            var exeName = Path.GetFileName(exePath);
            var newRuleId = _db.AddRuleForGame(_gameId, exePath, exeName, null, RuleMatchMode.Executable);
            HasChanges = true;
            ReloadRules(selectRuleId: newRuleId);
            ShowSuccess($"Added executable rule: {exeName.ToLowerInvariant()}");
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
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

    private void BrowseExe_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select Executable",
            Filter = "Executables (*.exe)|*.exe|All Files (*.*)|*.*"
        };

        if (dialog.ShowDialog(this) == true)
            ExePathBox.Text = dialog.FileName;
    }

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Select Game Folder to Track"
        };

        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
            FolderPathBox.Text = dialog.FolderName;
    }

    private void PresetComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressPresetChange)
            return;

        if (PresetComboBox.SelectedItem is PresetChoice { ExeName: { Length: > 0 } exeName })
            TitleExeNameBox.Text = exeName.ToLowerInvariant();
    }

    private void PickWindow_Click(object sender, RoutedEventArgs e)
    {
        var picker = new LiveWindowPickerDialog
        {
            Owner = this
        };

        if (picker.ShowDialog() == true && picker.SelectedWindow is { } chosen)
        {
            TitleExeNameBox.Text = chosen.ProcessName;
            _preservedTitleExePath = chosen.ExecutablePath;
            _lastPickedWindowTitle = chosen.WindowTitle;
            SelectPresetForExe(chosen.ProcessName);
            TitleRegexBox.Text = EmulatorPresets.BuildSafeTitleRegex(chosen.WindowTitle, chosen.ProcessName);
            UpdateRegexValidationPreview();
            ClearFeedback();
        }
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
        else
        {
            ExeNameBox.Text = string.Empty;
        }
    }

    private void TitleRegexBox_TextChanged(object sender, TextChangedEventArgs e) =>
        UpdateRegexValidationPreview();

    private void UpdateRegexValidationPreview()
    {
        var pattern = TitleRegexBox.Text;
        if (string.IsNullOrWhiteSpace(pattern))
        {
            RegexValidationText.Visibility = Visibility.Collapsed;
            return;
        }

        try
        {
            var regex = new Regex(pattern, RegexValidator.RuleOptions, RegexValidator.DefaultTimeout);
            if (!string.IsNullOrWhiteSpace(_lastPickedWindowTitle))
            {
                var matched = regex.IsMatch(_lastPickedWindowTitle);
                RegexValidationText.Foreground = matched
                    ? (Brush)FindResource("SignalLiveBrush")
                    : (Brush)FindResource("SignalWarnBrush");
                RegexValidationText.Text = matched
                    ? $"Valid regex • Matches \"{_lastPickedWindowTitle}\""
                    : $"Valid regex • Does not match picked title \"{_lastPickedWindowTitle}\"";
            }
            else
            {
                RegexValidationText.Foreground = (Brush)FindResource("SignalLiveBrush");
                RegexValidationText.Text = "Valid regex pattern.";
            }

            RegexValidationText.Visibility = Visibility.Visible;
        }
        catch (RegexMatchTimeoutException)
        {
            RegexValidationText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F38B8B"));
            RegexValidationText.Text = "Regex timed out (complex backtracking). Simplify the pattern.";
            RegexValidationText.Visibility = Visibility.Visible;
        }
        catch (ArgumentException ex)
        {
            RegexValidationText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F38B8B"));
            RegexValidationText.Text = $"Invalid regex: {ex.Message}";
            RegexValidationText.Visibility = Visibility.Visible;
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        string? exePath;
        string exeName;
        string? titleRegex;
        var mode = _editorMode;

        if (mode == RuleMatchMode.Folder)
        {
            var folderPath = FolderPathBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(folderPath))
            {
                ShowError("Select or enter a game folder path.");
                return;
            }

            exePath = folderPath;
            exeName = PathNormalizer.NormalizeFolderDisplayName(folderPath);
            titleRegex = null;
        }
        else if (mode == RuleMatchMode.TitleRegex)
        {
            exeName = TitleExeNameBox.Text.Trim();
            titleRegex = string.IsNullOrWhiteSpace(TitleRegexBox.Text) ? null : TitleRegexBox.Text;
            exePath = _preservedTitleExePath;

            if (string.IsNullOrWhiteSpace(exeName))
            {
                ShowError("Emulator Executable Name is required.");
                return;
            }

            if (titleRegex is null)
            {
                ShowError("Window Title Regex is required.");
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
        else
        {
            exePath = string.IsNullOrWhiteSpace(ExePathBox.Text) ? null : ExePathBox.Text.Trim();
            titleRegex = null;

            if (exePath is null)
            {
                ShowError("Select or enter an Executable Path (.exe).");
                return;
            }

            exeName = Path.GetFileName(exePath);
            if (string.IsNullOrWhiteSpace(exeName))
            {
                ShowError("Invalid executable path.");
                return;
            }
        }

        try
        {
            if (_isAddingNew)
            {
                var newRuleId = _db.AddRuleForGame(_gameId, exePath, exeName, titleRegex, mode);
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
                    TitleRegex = titleRegex,
                    MatchMode = mode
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
