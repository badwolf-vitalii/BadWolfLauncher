using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BadWolfLauncher.Core;

namespace BadWolfLauncher.Controls;

public partial class DailyNotesPanel : UserControl, IDisposable
{
    private sealed record Editor(TextBox Text, TextBox Duration, TextBlock Validation, Border Card)
    {
        public DailyNote Value => new(Text.Text, Duration.Text);
        public bool WasEdited { get; set; }
    }

    private sealed record MonthOption(DateOnly? Month, string Label)
    {
        public override string ToString() => Label;
    }

    private const int PageSize = 10;
    private readonly List<Editor> _editors = new();
    private Dictionary<DateOnly, List<DailyNote>> _data = new();
    private DailyNotesStore? _store;
    private Func<string, bool> _confirm = _ => false;
    private DateOnly _today = Today;
    private DateOnly _day = Today;
    private DateOnly _month = FirstOfMonth(Today);
    private DispatcherTimer? _clock;
    private bool _ready;
    private bool _loaded;
    private bool _dirty;
    private bool _updatingArchive;
    private int _page;
    private double _editorScale = 1;

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Today);
    private static DateOnly FirstOfMonth(DateOnly day) => new(day.Year, day.Month, 1);

    public DailyNotesPanel()
    {
        InitializeComponent();
        var culture = CultureInfo.CurrentCulture;
        // Monday-first calendar (also consistent with Jira work weeks).
        for (var i = 0; i < 7; i++)
        {
            var label = new TextBlock
            {
                Text = culture.DateTimeFormat.GetAbbreviatedDayName((DayOfWeek)((i + 1) % 7)),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 3, 0, 5)
            };
            label.SetResourceReference(ForegroundProperty, "Muted");
            Weekdays.Children.Add(label);
        }
    }

    internal void Configure(string path, Func<string, bool> confirm)
    {
        _store = new DailyNotesStore(path);
        _confirm = confirm;
        _ready = true;
        LoadNotes();
        _clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _clock.Tick += Clock_Tick;
        IsVisibleChanged += Visibility_Changed;
        if (IsVisible) _clock.Start();
    }

    private void LoadNotes()
    {
        try
        {
            _data = _store!.Load();
            _loaded = true;
            SetStatus("Saved locally");
        }
        catch (Exception ex)
        {
            _loaded = false;
            SetStatus("Could not read notes. Your file has not been changed. " + ex.Message, true);
        }
        RenderDay();
    }

    private void SetStatus(string message, bool retry = false)
    {
        SaveStatus.Text = message;
        RetryButton.Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Visibility_Changed(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible) { CheckToday(); _clock?.Start(); }
        else { _clock?.Stop(); CloseOverlay(); SavePending(); }
    }

    private void Clock_Tick(object? sender, EventArgs e) => CheckToday();

    internal void CheckToday()
    {
        var now = Today;
        if (now == _today) return;
        var followingToday = _day == _today;
        _today = now;
        if (followingToday) SelectDay(now);
        else if (CalendarOverlay.Visibility == Visibility.Visible) RenderCalendar();
    }

    internal void FocusDay()
    {
        CheckToday();
        if (ArchiveOverlay.Visibility == Visibility.Visible) ArchiveSearch.Focus();
        else if (_editors.Count > 0)
        {
            if (Window.GetWindow(this) is Window window) FocusManager.SetFocusedElement(window, _editors[0].Text);
            _editors[0].Text.Focus();
        }
        else DateButton.Focus();
    }

    private void SelectDay(DateOnly day)
    {
        SavePending();
        CloseOverlay();
        if (day == _day) return;
        _day = day;
        _month = FirstOfMonth(day);
        RenderDay();
    }

    private void RenderDay()
    {
        DateLabel.Text = _day.ToString("ddd, dd MMM yyyy");
        PreviousDay.IsEnabled = _day > DateOnly.MinValue;
        NextDay.IsEnabled = _day < DateOnly.MaxValue;
        _editors.Clear();
        NoteCards.Children.Clear();
        if (_loaded)
        {
            if (_data.TryGetValue(_day, out var notes))
                foreach (var note in notes) CreateEditor(note);
            if (_editors.Count == 0) CreateEditor(new DailyNote("", ""));
        }
        RefreshAddButton();
        NotesScroll.ScrollToTop();
    }

    private void CreateEditor(DailyNote note)
    {
        var card = new Border
        {
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 8)
        };
        card.SetResourceReference(Border.BackgroundProperty, "InputSurface");
        card.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
        var stack = new StackPanel();
        card.Child = stack;
        var delete = MakeButton(FindResource("NoteIconDelete"), "Delete note", 0);
        delete.Style = (Style)FindResource("NoteIconButton");

        var text = new TextBox
        {
            Text = note.Text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            MinHeight = 96, MaxHeight = 310, VerticalContentAlignment = VerticalAlignment.Top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(8, 6, 8, 6)
        };
        System.Windows.Automation.AutomationProperties.SetName(text, "Note text");
        ApplyEditorZoom(text);
        stack.Children.Add(text);

        // Keep delete at the right of the timing row instead of dedicating
        // a separate header row to every note.
        var footer = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(delete, Dock.Right);
        footer.Children.Add(delete);
        var timing = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        var label = new TextBlock { Text = "Duration (optional)", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        label.SetResourceReference(ForegroundProperty, "Muted");
        timing.Children.Add(label);
        var duration = new TextBox
        {
            Text = note.Duration, Width = 145, MinHeight = 28, Padding = new Thickness(7, 3, 7, 3),
            ToolTip = "Jira duration: 15m, 4h, 2h 30m, 3d, 1w"
        };
        System.Windows.Automation.AutomationProperties.SetName(duration, "Jira duration");
        timing.Children.Add(duration);
        var validation = new TextBlock { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        timing.Children.Add(validation);
        footer.Children.Add(timing);
        stack.Children.Add(footer);

        var editor = new Editor(text, duration, validation, card);
        _editors.Add(editor);
        NoteCards.Children.Add(card);
        Validate(editor);
        text.TextChanged += (_, _) => EditorChanged(editor);
        duration.TextChanged += (_, _) => EditorChanged(editor);
        delete.Click += (_, _) =>
        {
            if ((editor.WasEdited || !editor.Value.IsEmpty) &&
                !_confirm("Delete this note? This cannot be undone.")) return;
            _editors.Remove(editor);
            NoteCards.Children.Remove(card);
            UpdateDay();
            if (_editors.Count == 0) CreateEditor(new DailyNote("", ""));
            RefreshAddButton();
        };
    }

    // WPF snaps the native caret's two edges to physical pixels. Scaling
    // the whole editor down can collapse that rectangle to zero width.
    // Cancel the ancestor transform locally and scale the editor's layout
    // metrics/font instead, leaving the genuine caret at its native width.
    internal void ApplyZoom(int percent)
    {
        _editorScale = percent / 100.0;
        foreach (var editor in _editors) ApplyEditorZoom(editor.Text);
    }

    private void ApplyEditorZoom(TextBox text)
    {
        var scale = _editorScale;
        text.LayoutTransform = scale == 1 ? Transform.Identity : new ScaleTransform(1 / scale, 1 / scale);
        text.FontSize = FontSize * scale;
        text.MinHeight = 96 * scale;
        text.MaxHeight = 310 * scale;
        text.Padding = new Thickness(8 * scale, 6 * scale, 8 * scale, 6 * scale);
        text.BorderThickness = new Thickness(scale);
    }

    private static void Validate(Editor editor)
    {
        var valid = JiraNoteDuration.IsValid(editor.Duration.Text);
        editor.Validation.Text = valid ? "e.g. 2h 30m" : "Use Jira units: w, d, h, m";
        editor.Validation.SetResourceReference(ForegroundProperty, valid ? "Muted" : "AccentInk");
        if (!valid) editor.Duration.BorderBrush = Brushes.IndianRed;
        else editor.Duration.ClearValue(BorderBrushProperty);
    }

    private void EditorChanged(Editor editor)
    {
        editor.WasEdited = true;
        Validate(editor);
        UpdateDay();
        RefreshAddButton();
    }

    private void UpdateDay()
    {
        if (!_loaded) return;
        var notes = _editors.Select(e => e.Value).Where(n => !n.IsEmpty).ToList();
        if (notes.Count == 0) _data.Remove(_day);
        else _data[_day] = notes;
        _dirty = true;
        SavePending();
        if (CalendarOverlay.Visibility == Visibility.Visible) RenderCalendar();
        if (ArchiveOverlay.Visibility == Visibility.Visible) RefreshArchiveMonths();
    }

    private void SavePending()
    {
        if (!_loaded || !_dirty) return;
        try
        {
            _store!.Save(_data);
            _dirty = false;
            SetStatus("Saved locally");
        }
        catch (Exception ex)
        {
            SetStatus("Not saved: " + ex.Message, true);
        }
    }

    private void RefreshAddButton()
    {
        AddButton.IsEnabled = _loaded && _editors.All(e => !e.Value.IsEmpty);
        AddButton.ToolTip = AddButton.IsEnabled ? "New note (Ctrl+Plus)" : !_loaded
            ? "Notes could not be loaded" : "Fill the empty note before adding another (Ctrl+Plus)";
    }

    internal void AddNote()
    {
        if (!_loaded) return;
        CloseOverlay();
        var empty = _editors.FirstOrDefault(e => e.Value.IsEmpty);
        if (empty is not null) { empty.Text.Focus(); empty.Card.BringIntoView(); return; }
        CreateEditor(new DailyNote("", ""));
        RefreshAddButton();
        _editors[^1].Text.Focus();
        _editors[^1].Card.BringIntoView();
    }

    private Button MakeButton(object content, string? tooltip = null, double rightMargin = 6)
    {
        var button = new Button { Content = content, Style = (Style)FindResource("NoteButton"), Margin = new Thickness(0, 0, rightMargin, 0), ToolTip = tooltip };
        if (tooltip is not null) System.Windows.Automation.AutomationProperties.SetName(button, tooltip);
        return button;
    }

    private void PreviousDay_Click(object sender, RoutedEventArgs e) { if (_day > DateOnly.MinValue) SelectDay(_day.AddDays(-1)); }
    private void NextDay_Click(object sender, RoutedEventArgs e) { if (_day < DateOnly.MaxValue) SelectDay(_day.AddDays(1)); }
    private void Today_Click(object sender, RoutedEventArgs e) { CheckToday(); SelectDay(Today); }
    private void Add_Click(object sender, RoutedEventArgs e) => AddNote();
    private void Retry_Click(object sender, RoutedEventArgs e) { if (_loaded) SavePending(); else LoadNotes(); }
    private void Close_Click(object sender, RoutedEventArgs e) { CloseOverlay(); DateButton.Focus(); }

    internal bool CloseOverlay()
    {
        var wasOpen = CalendarOverlay.Visibility == Visibility.Visible || ArchiveOverlay.Visibility == Visibility.Visible;
        CalendarOverlay.Visibility = Visibility.Collapsed;
        ArchiveOverlay.Visibility = Visibility.Collapsed;
        return wasOpen;
    }

    private List<DateOnly> NoteMonths() => _data.Keys.Select(FirstOfMonth).Distinct().OrderBy(x => x).ToList();

    private void Calendar_Click(object sender, RoutedEventArgs e)
    {
        if (CalendarOverlay.Visibility == Visibility.Visible) { CloseOverlay(); return; }
        CloseOverlay();
        _month = FirstOfMonth(_day);
        CalendarOverlay.Visibility = Visibility.Visible;
        RenderCalendar();
        OnlyNotes.Focus();
    }

    private void CalendarFilter_Changed(object sender, RoutedEventArgs e)
    {
        if (_ready && CalendarOverlay.Visibility == Visibility.Visible) RenderCalendar();
    }

    private DateOnly? AdjacentMonth(int direction)
    {
        if (OnlyNotes.IsChecked == true)
        {
            var months = NoteMonths().Where(m => direction < 0 ? m < _month : m > _month);
            return direction < 0 ? months.Select(m => (DateOnly?)m).LastOrDefault() : months.Select(m => (DateOnly?)m).FirstOrDefault();
        }
        if (direction < 0 && _month == DateOnly.MinValue || direction > 0 && _month.Year == 9999 && _month.Month == 12) return null;
        return _month.AddMonths(direction);
    }

    private void RenderCalendar()
    {
        var only = OnlyNotes.IsChecked == true;
        var months = NoteMonths();
        if (only && months.Count > 0 && !months.Contains(_month))
            _month = months.OrderBy(m => Math.Abs(m.DayNumber - _month.DayNumber)).First();
        CalendarDays.Children.Clear();
        PreviousMonth.IsEnabled = AdjacentMonth(-1) is not null;
        NextMonth.IsEnabled = AdjacentMonth(1) is not null;
        if (only && months.Count == 0)
        {
            MonthLabel.Text = "No notes yet";
            CalendarHint.Text = "Turn off the filter to select any date.";
            return;
        }
        MonthLabel.Text = _month.ToString("MMMM yyyy");
        CalendarHint.Text = "●  Notes saved on this date  •  Outlined: today";
        var offset = ((int)_month.DayOfWeek + 6) % 7;
        for (var cell = 0; cell < 42; cell++)
        {
            var number = cell - offset + 1;
            if (number < 1 || number > DateTime.DaysInMonth(_month.Year, _month.Month))
            { CalendarDays.Children.Add(new Border()); continue; }
            var date = new DateOnly(_month.Year, _month.Month, number);
            var hasNotes = _data.ContainsKey(date);
            if (only && !hasNotes) { CalendarDays.Children.Add(new Border()); continue; }
            var content = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            content.Children.Add(new TextBlock { Text = number.ToString(), HorizontalAlignment = HorizontalAlignment.Center, FontWeight = hasNotes ? FontWeights.Bold : FontWeights.Normal });
            if (hasNotes)
                content.Children.Add(new TextBlock { Text = "●", FontSize = 8, HorizontalAlignment = HorizontalAlignment.Center });
            var button = MakeButton(content, date.ToString("D") + (hasNotes ? " — has notes" : ""), 0);
            button.Height = 40;
            button.Padding = new Thickness(2);
            button.Margin = new Thickness(2);
            if (date == _day)
            {
                button.SetResourceReference(BackgroundProperty, "Accent");
                button.Foreground = Brushes.White;
            }
            else if (hasNotes) button.SetResourceReference(BackgroundProperty, "SelectedSurface");
            if (date == _today)
            {
                button.SetResourceReference(BorderBrushProperty, "Accent");
                button.BorderThickness = new Thickness(2);
            }
            button.Click += (_, _) => { SelectDay(date); FocusDay(); };
            CalendarDays.Children.Add(button);
        }
    }

    private void PreviousMonth_Click(object sender, RoutedEventArgs e) { if (AdjacentMonth(-1) is DateOnly month) { _month = month; RenderCalendar(); } }
    private void NextMonth_Click(object sender, RoutedEventArgs e) { if (AdjacentMonth(1) is DateOnly month) { _month = month; RenderCalendar(); } }

    private void Archive_Click(object sender, RoutedEventArgs e)
    {
        if (ArchiveOverlay.Visibility == Visibility.Visible) { CloseOverlay(); return; }
        OpenArchive();
    }

    internal void OpenArchive()
    {
        CloseOverlay();
        ArchiveOverlay.Visibility = Visibility.Visible;
        _page = 0;
        RefreshArchiveMonths();
        ArchiveSearch.Focus();
        ArchiveSearch.SelectAll();
    }

    private void RefreshArchiveMonths()
    {
        var selected = (ArchiveMonth.SelectedItem as MonthOption)?.Month;
        _updatingArchive = true;
        var options = new List<MonthOption> { new(null, "All months") };
        options.AddRange(NoteMonths().OrderByDescending(m => m).Select(m => new MonthOption(m, m.ToString("MMMM yyyy"))));
        ArchiveMonth.ItemsSource = options;
        ArchiveMonth.SelectedItem = options.FirstOrDefault(o => o.Month == selected) ?? options[0];
        _updatingArchive = false;
        RenderArchive();
    }

    private void ArchiveFilter_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready || _updatingArchive || ArchiveOverlay.Visibility != Visibility.Visible) return;
        _page = 0;
        RenderArchive();
    }

    private void RenderArchive()
    {
        var query = ArchiveSearch.Text.Trim();
        var month = (ArchiveMonth.SelectedItem as MonthOption)?.Month;
        var timed = TimedOnly.IsChecked == true;
        var matches = _data.Where(p => month is null || FirstOfMonth(p.Key) == month)
            .Select(p => (p.Key, Notes: p.Value.Where(n => (!timed || !string.IsNullOrWhiteSpace(n.Duration)) &&
                (n.Text.Contains(query, StringComparison.CurrentCultureIgnoreCase) || n.Duration.Contains(query, StringComparison.OrdinalIgnoreCase))).ToList()))
            .Where(p => p.Notes.Count > 0).OrderByDescending(p => p.Key).ToList();
        var pages = Math.Max(1, (matches.Count + PageSize - 1) / PageSize);
        _page = Math.Clamp(_page, 0, pages - 1);
        ArchiveResults.Children.Clear();
        foreach (var entry in matches.Skip(_page * PageSize).Take(PageSize))
        {
            var date = entry.Key;
            var content = new StackPanel();
            content.Children.Add(new TextBlock { Text = date.ToString("D") + $"  ·  {entry.Notes.Count} note(s)", FontWeight = FontWeights.SemiBold });
            var preview = string.Join("  •  ", entry.Notes.Select(n => (n.Text + " " + n.Duration).Trim().Replace('\r', ' ').Replace('\n', ' ')));
            content.Children.Add(new TextBlock { Text = preview, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4, 0, 0) });
            var button = MakeButton(content, date.ToString("D"), 0);
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Margin = new Thickness(0, 0, 0, 5);
            button.Padding = new Thickness(10, 7, 10, 7);
            button.Click += (_, _) => { SelectDay(date); FocusDay(); };
            ArchiveResults.Children.Add(button);
        }
        if (matches.Count == 0) ArchiveResults.Children.Add(new TextBlock { Text = "No matching dates.", Margin = new Thickness(8) });
        ArchivePage.Text = $"Page {_page + 1} of {pages}  ·  {matches.Count} dates";
        PreviousPage.IsEnabled = _page > 0;
        NextPage.IsEnabled = _page + 1 < pages;
        ArchiveScroll.ScrollToTop();
    }

    private void PreviousPage_Click(object sender, RoutedEventArgs e) { _page--; RenderArchive(); }
    private void NextPage_Click(object sender, RoutedEventArgs e) { _page++; RenderArchive(); }

    public void Dispose()
    {
        IsVisibleChanged -= Visibility_Changed;
        if (_clock is not null) { _clock.Stop(); _clock.Tick -= Clock_Tick; }
        SavePending();
    }
}
