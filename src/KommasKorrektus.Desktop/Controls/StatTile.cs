using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;

namespace KommasKorrektus.Desktop.Controls;

/// <summary>
/// A number as a card (the stat tile of the data-viz method): a label with its icon, the value large, a line that explains it (optionally
/// with an icon in a state colour: "Tagesziel erreicht") and room for one more control under it (a progress bar).
/// </summary>
public sealed class StatTile : Border
{
    private readonly TextBlock _label = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _value = new() { FontSize = 24, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _detail = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly MatIcon _detailIcon = new() { Size = 14, IsVisible = false, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 6, 0) };
    private readonly ContentControl _extra = new() { IsVisible = false, Margin = new Thickness(0, 6, 0, 0) };

    /// <summary>A tile with its icon and label; <paramref name="compact"/> is a smaller one (for a row of many numbers).</summary>
    public StatTile(string icon, string label, bool compact = false)
    {
        this.Themed("MatCard");
        Padding = compact ? new Thickness(14, 10) : new Thickness(MatTokens.Size.Space4, 14);
        _label.Text = label;
        _label.Themed("MatText.Muted");
        _value.FontSize = compact ? 20 : 24;
        _value.Use(TextBlock.ForegroundProperty, "Mat.Text");
        _detail.Themed("MatText.Muted");
        _detail.FontSize = MatTokens.Type.FsXs;
        var headerIcon = new MatIcon { Icon = icon, Size = 14, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 6, 0) }.Use(MatIcon.ForegroundProperty, "Mat.TextMuted");
        var header = new DockPanel { Children = { headerIcon, _label } };
        DockPanel.SetDock(headerIcon, Dock.Left);
        var detail = new DockPanel { Children = { _detailIcon, _detail } };
        DockPanel.SetDock(_detailIcon, Dock.Left);
        Child = new StackPanel { Spacing = compact ? 2 : 4, Children = { header, _value, detail, _extra } };
    }

    public string Label => _label.Text ?? "";

    public string Value
    {
        get => _value.Text ?? "";
        set
        {
            _value.Text = value;
            UpdateName();
        }
    }

    public string Detail
    {
        get => _detail.Text ?? "";
        set => SetDetail(value);
    }

    /// <summary>A control under the detail (a progress bar), or null.</summary>
    public Control? Extra
    {
        get => _extra.Content as Control;
        set
        {
            _extra.Content = value;
            _extra.IsVisible = value is not null;
        }
    }

    /// <summary>The line under the value; with an icon in a theme colour (<c>Mat.SuccessText</c>) when given.</summary>
    public void SetDetail(string text, string? icon = null, string? iconColor = null)
    {
        _detail.Text = text;
        _detail.IsVisible = text.Length > 0;
        _detailIcon.IsVisible = icon is not null;
        _detailIcon.Icon = icon;
        _detailIcon.Use(MatIcon.ForegroundProperty, iconColor ?? "Mat.TextMuted");
        UpdateName();
    }

    private void UpdateName() => AutomationProperties.SetName(this, string.Join(" ", new[] { Label, Value, Detail }.Where(part => part.Length > 0)));
}
