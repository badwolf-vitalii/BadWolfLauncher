using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Data;
using BadWolfLauncher.Services;

namespace BadWolfLauncher.Dialogs;

internal sealed class RecentFilesDialog : EditorWindow
{
    private readonly ListBox _list = new();
    private readonly Func<RecentDocument, bool, bool> _open;
    private RecentDocument? _lastClicked;
    private MouseButton? _lastButton;

    internal RecentFilesDialog(string applicationName, IReadOnlyList<RecentDocument> documents,
        Func<RecentDocument, bool, bool> open) : base("Recent — " + applicationName, 720)
    {
        _open = open;
        Fields.Children.Add(new TextBlock
        {
            Text = applicationName, FontSize = 21, FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        var caption = new TextBlock { Text = "Recent files", Margin = new Thickness(0, 4, 0, 12) };
        caption.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        Fields.Children.Add(caption);

        _list.Name = "RecentFiles";
        _list.MaxHeight = 440;
        _list.MinHeight = 70;
        _list.BorderThickness = new Thickness(0);
        _list.SetResourceReference(Control.BackgroundProperty, "Surface");
        _list.SetResourceReference(Control.ForegroundProperty, "Ink");
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        var itemStyle = new Style(typeof(ListBoxItem));
        itemStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        itemStyle.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0, 0, 0, 6)));
        itemStyle.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("Ink")));
        itemStyle.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("InputSurface")));
        itemStyle.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension("CardBorder")));
        itemStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        border.SetValue(Border.PaddingProperty, new Thickness(12, 9, 12, 9));
        border.SetBinding(Border.BackgroundProperty, TemplateBinding(Control.BackgroundProperty));
        border.SetBinding(Border.BorderBrushProperty, TemplateBinding(Control.BorderBrushProperty));
        border.SetBinding(Border.BorderThicknessProperty, TemplateBinding(Control.BorderThicknessProperty));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
        border.AppendChild(presenter);
        itemStyle.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(ListBoxItem)) { VisualTree = border }));
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("HoverSurface")));
        itemStyle.Triggers.Add(hover);
        var selected = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("SelectedSurface")));
        selected.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension("SelectedBorder")));
        itemStyle.Triggers.Add(selected);
        _list.ItemContainerStyle = itemStyle;

        var row = new FrameworkElementFactory(typeof(StackPanel));
        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new Binding(nameof(RecentDocument.Name)));
        name.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        name.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        row.AppendChild(name);
        var path = new FrameworkElementFactory(typeof(TextBlock));
        path.SetBinding(TextBlock.TextProperty, new Binding(nameof(RecentDocument.Path)));
        path.SetBinding(FrameworkElement.ToolTipProperty, new Binding(nameof(RecentDocument.Path)));
        path.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        path.SetValue(TextBlock.FontSizeProperty, 12d);
        path.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 3, 0, 0));
        path.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        row.AppendChild(path);
        _list.ItemTemplate = new DataTemplate { VisualTree = row };
        _list.ItemsSource = documents;
        _list.SelectedIndex = documents.Count > 0 ? 0 : -1;
        Fields.Children.Add(_list);
        var close = new Button { Content = "Close", IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right,
            MinWidth = 90, Margin = new Thickness(0, 8, 0, 0), ToolTip = "Close recent files (Esc)" };
        Fields.Children.Add(close);
        _list.ToolTip = "Double left-click or Enter to open; double right-click or Shift+Enter to open as administrator.";
        _list.PreviewMouseLeftButtonDown += ClickFile;
        _list.PreviewMouseRightButtonDown += ClickFile;
        PreviewKeyDown += (_, e) =>
        {
            if (TryHandleKey(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers, e.IsRepeat))
                e.Handled = true;
        };
        Loaded += (_, _) =>
        {
            _list.UpdateLayout();
            if (_list.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem first) first.Focus();
            else _list.Focus();
        };
    }

    private static Binding TemplateBinding(DependencyProperty property) =>
        new(property.Name) { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) };

    internal bool TryHandleKey(Key key, ModifierKeys modifiers, bool isRepeat)
    {
        if (key != Key.Enter || modifiers is not (ModifierKeys.None or ModifierKeys.Shift)) return false;
        if (!isRepeat && _list.SelectedItem is RecentDocument item)
        {
            _lastClicked = null;
            _lastButton = null;
            Open(item, modifiers == ModifierKeys.Shift);
        }
        return true;
    }

    private void ClickFile(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(_list, e.OriginalSource as DependencyObject) is not ListBoxItem row ||
            row.DataContext is not RecentDocument item) return;
        var activate = IsDoubleClick(_lastClicked, _lastButton, item, e.ChangedButton, e.ClickCount);
        _lastClicked = item;
        _lastButton = e.ChangedButton;
        row.IsSelected = true;
        row.Focus();
        e.Handled = true;
        if (activate)
        {
            _lastClicked = null;
            _lastButton = null;
            Open(item, e.ChangedButton == MouseButton.Right);
        }
    }

    internal static bool IsDoubleClick(RecentDocument? previous, MouseButton? previousButton,
        RecentDocument item, MouseButton button, int clickCount) =>
        clickCount == 2 && ReferenceEquals(previous, item) && previousButton == button &&
        button is MouseButton.Left or MouseButton.Right;

    private void Open(RecentDocument item, bool elevated)
    {
        try
        {
            if (_open(item, elevated)) DialogResult = true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
