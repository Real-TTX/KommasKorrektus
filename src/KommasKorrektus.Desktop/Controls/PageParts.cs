using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;

namespace KommasKorrektus.Desktop.Controls;

/// <summary>
/// The parts every page is built from, one code base for all of them: the title and the sentence under it, a labelled form field, a column of fields, a
/// badge, buttons with an icon, and the frame of a list (<see cref="ListFrame"/>). Colours and looks are MatDesktop's (<c>Mat.*</c> resources).
/// </summary>
internal static class PageParts
{
    /// <summary>The margin of a page in the main window.</summary>
    public static readonly Thickness PageMargin = new(28, 22, 28, 20);

    public static TextBlock Title(string text) => new TextBlock { Text = text, Margin = new Thickness(0, 0, 0, 4), TextTrimming = TextTrimming.CharacterEllipsis }.Themed("MatText.PageTitle");

    public static TextBlock Intro(string text) => new TextBlock
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 0, 0, 14),
        MaxWidth = 860,
        HorizontalAlignment = HorizontalAlignment.Left,
    }.Themed("MatText.Muted");

    public static TextBlock Section(string text) => new TextBlock { Text = text, Margin = new Thickness(0, 6, 0, 8) }.Themed("MatText.SectionTitle");

    /// <summary>A labelled field; <paramref name="field"/> is the name a BusinessException gives (the error shows here).</summary>
    public static MatFormField Field(string label, Control content, string? field = null, string? hint = null)
    {
        var formField = new MatFormField { Label = label, Hint = hint, Content = content };
        FormErrors.SetField(formField, field);
        AutomationProperties.SetName(content, label);
        return formField;
    }

    /// <summary>Fields one under the other, as wide as a form reads well.</summary>
    public static StackPanel Column(params Control[] children)
    {
        var panel = new StackPanel { MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 0) };
        panel.Children.AddRange(children);
        return panel;
    }

    /// <summary>A badge; its word stands in the middle. MatDesktop does both from 0.6.2 on (<c>MatBadge.CentresChild</c>, <c>MatBadge.Padding</c>): take them out here with that copy.</summary>
    public static Border Badge(string text, bool soft = true) => new Border
    {
        Padding = OperatingSystem.IsMacOS() ? new Thickness(6, 2, 6, 0) : OperatingSystem.IsWindows() ? new Thickness(6, 0, 6, 2) : new Thickness(6, 0),
        Child = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center },
    }.Themed(soft ? "MatBadge.Soft" : "MatBadge");

    /// <summary>A button with an icon and a text; <paramref name="theme"/> "MatButton.Primary", "MatButton.Danger" … or null for the plain one.</summary>
    public static Button Button(string icon, string text, string? theme = null, string? tip = null)
    {
        var button = new Button { Content = new IconLabel { Icon = icon, Text = text } };
        if (theme is not null)
        {
            button.Themed(theme);
        }

        if (tip is not null)
        {
            ToolTip.SetTip(button, tip);
        }

        AutomationProperties.SetName(button, text);
        return button;
    }

    /// <summary>A button with only an icon (its tool tip and its name say what it does).</summary>
    public static Button IconButton(string icon, string name)
    {
        var button = new Button { Content = new MatIcon { Icon = icon, Size = 16 } }.Themed("MatButton.Icon");
        ToolTip.SetTip(button, name);
        AutomationProperties.SetName(button, name);
        return button;
    }

    /// <summary>The delete button of a row of buttons: danger, with the gap before it.</summary>
    public static Button DeleteButton(string text = "Löschen")
    {
        var button = Button("trash", text, "MatButton.Danger");
        ActionBar.SetSeparated(button, true);
        return button;
    }

    /// <summary>A choice of texts (a ComboBox) with a name for screen readers.</summary>
    public static ComboBox Choice(string name, IEnumerable<string> items, double minWidth = 170)
    {
        var box = new ComboBox { MinWidth = minWidth, ItemsSource = items.ToList(), SelectedIndex = 0 };
        AutomationProperties.SetName(box, name);
        return box;
    }

    public static TextBox SearchBox(string watermark, double width = 240)
    {
        var box = new TextBox { Width = width, Watermark = watermark };
        box.Theme = Ui.Theme("MatSearchBox");
        AutomationProperties.SetName(box, watermark);
        return box;
    }

    /// <summary>A muted line of small text (details of a row).</summary>
    public static TextBlock Detail(string text) => new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = MatTokens.Type.FsSm }.Themed("MatText.Muted");

    /// <summary>A square with an icon at the left of a row (the kind of the thing).</summary>
    public static Border RowIcon(string icon, double size = 40)
    {
        var border = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(8),
            Child = new MatIcon { Icon = icon, Size = 18, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                .Use(MatIcon.ForegroundProperty, "Mat.AccentText"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        border.Use(Border.BackgroundProperty, "Mat.AccentSoft");
        return border;
    }

    /// <summary>A row of a list: an icon, the texts in the middle, something at the right.</summary>
    public static Grid Row(Control icon, Control middle, Control? right = null)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        grid.Children.Add(icon);
        middle.Margin = new Thickness(14, 0);
        middle.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(middle, 1);
        grid.Children.Add(middle);
        if (right is not null)
        {
            right.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(right, 2);
            grid.Children.Add(right);
        }

        return grid;
    }

    /// <summary>The tabs of a form or a panel.</summary>
    public static TabControl Tabs(params (string Header, Control Content)[] tabs)
    {
        var control = new TabControl { Margin = new Thickness(0, 8, 0, 0) };
        control.ItemsSource = tabs.Select(tab => new TabItem { Header = tab.Header, Content = tab.Content }).ToList();
        return control;
    }
}

/// <summary>
/// The frame of every list (UI rule): the title and its sentence, the toolbar above the list (search, filter, sort), a message, the list, and below it the
/// actions, left-aligned from positive to negative with the delete button apart, and the count at the right. Several frames can live on one page (a tab
/// of a form holds one).
/// </summary>
internal sealed class ListFrame : Grid
{
    private readonly ContentControl _empty = new() { IsVisible = false, Margin = new Thickness(0, 24) };

    public ListFrame(string? title = null, string? intro = null, Thickness? margin = null)
    {
        RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,*,Auto");
        Margin = margin ?? PageParts.PageMargin;
        if (title is not null)
        {
            Children.Add(PageParts.Title(title));
        }

        if (intro is not null)
        {
            var text = PageParts.Intro(intro);
            SetRow(text, 1);
            Children.Add(text);
        }

        Toolbar.Margin = new Thickness(0, 0, 0, 12);
        SetRow(Toolbar, 2);
        Children.Add(Toolbar);
        SetRow(Message, 3);
        Children.Add(Message);

        List.Theme = Ui.Theme("MatList");
        List.ItemContainerTheme = Ui.Theme("MatCardRow");
        var listArea = new Panel { Children = { List, _empty } };
        SetRow(listArea, 4);
        Children.Add(listArea);

        Count.Themed("MatText.Muted");
        Count.VerticalAlignment = VerticalAlignment.Center;
        Count.HorizontalAlignment = HorizontalAlignment.Right;
        var bottom = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 12, 0, 0) };
        bottom.Children.Add(Actions);
        SetColumn(Count, 1);
        bottom.Children.Add(Count);
        SetRow(bottom, 5);
        Children.Add(bottom);
    }

    public WrapPanel Toolbar { get; } = new() { Orientation = Orientation.Horizontal };

    public InfoBar Message { get; } = new();

    public ListBox List { get; } = new();

    public ActionBar Actions { get; } = new();

    public TextBlock Count { get; } = new();

    /// <summary>Adds the controls of the toolbar (each keeps a gap to the next).</summary>
    public void AddTools(params Control[] tools)
    {
        foreach (var tool in tools)
        {
            tool.Margin = new Thickness(0, 0, 10, 6);
            Toolbar.Children.Add(tool);
        }
    }

    /// <summary>The template of the rows.</summary>
    public void Rows<T>(Func<T, Control> build) where T : class =>
        List.ItemTemplate = new FuncDataTemplate<T>((row, _) => row is null ? new Panel() : build(row), supportsRecycling: false);

    /// <summary>What the list says when it is empty (an icon, a sentence; hidden while it has rows).</summary>
    public void SetEmpty(string icon, string title, string text)
    {
        _empty.Content = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            MaxWidth = 440,
            Spacing = 8,
            Children =
            {
                new MatIcon { Icon = icon, Size = 32, HorizontalAlignment = HorizontalAlignment.Center }.Use(MatIcon.ForegroundProperty, "Mat.TextFaint"),
                new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
                new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center }.Themed("MatText.Muted"),
            },
        };
    }

    /// <summary>Shows the rows (and the empty text when there are none); keeps the chosen row when it is still there.</summary>
    public void Show<T>(IReadOnlyList<T> rows, Func<T, object>? key = null, object? select = null) where T : class
    {
        var selectedKey = select ?? (List.SelectedItem is T selected && key is not null ? key(selected) : null);
        List.ItemsSource = rows;
        List.SelectedItem = selectedKey is not null && key is not null ? rows.FirstOrDefault(row => Equals(key(row), selectedKey)) ?? rows.FirstOrDefault() : rows.FirstOrDefault();
        _empty.IsVisible = rows.Count == 0 && _empty.Content is not null;
        List.IsVisible = rows.Count > 0 || _empty.Content is null;
    }
}
