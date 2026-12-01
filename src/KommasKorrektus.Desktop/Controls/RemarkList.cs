using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using KommasKorrektus.Desktop.Core.Business;
using KommasKorrektus.Desktop.Core.Infrastructure;
using KommasKorrektus.Desktop.Core.Models;
using KommasKorrektus.Desktop.Dialogs;

namespace KommasKorrektus.Desktop.Controls;

/// <summary>
/// The remarks of a document (toolbar: search, open / done / all; actions: Erledigt or Wieder öffnen, Im Text zeigen … Löschen). The same control is a tab of
/// the form of a document and a tab of the panel of the editor (<paramref name="compact"/>, with its own "Neu" that the editor fills in).
/// </summary>
public sealed class RemarkList : UserControl
{
    private readonly bool _compact;
    private readonly TextBox _search;
    private readonly ComboBox _filter;
    private readonly ListFrame _frame;
    private readonly Button _doneButton = PageParts.Button("check", "Erledigt");
    private readonly Button _showButton = PageParts.Button("eye", "Im Text zeigen");
    private readonly Button _deleteButton = PageParts.DeleteButton();
    private Guid? _documentId;

    public RemarkList(bool compact)
    {
        _compact = compact;
        _search = PageParts.SearchBox("Anmerkungen durchsuchen", compact ? 170 : 240);
        _filter = PageParts.Choice("Anzeige", ["Offen", "Erledigt", "Alle"], compact ? 110 : 150);
        _frame = new ListFrame(margin: new Thickness(0, 12, 0, 0));
        _frame.AddTools(_search, _filter);
        _search.TextChanged += (_, _) => Refresh();
        _filter.SelectionChanged += (_, _) => Refresh();
        _frame.Rows<Remark>(Row);
        _frame.SetEmpty("message-square", "Keine Anmerkungen",
            compact ? "Markiere Wörter im Text und schreib dazu, was zu sagen ist (Strg+Alt+K)." : "Anmerkungen schreibst du im Editor zu einem Absatz oder zu markierten Wörtern.");
        Avalonia.Automation.AutomationProperties.SetName(_frame.List, "Anmerkungen");
        _frame.List.SelectionChanged += (_, _) => UpdateActions();
        _frame.List.DoubleTapped += (_, _) => ShowSelected();

        if (compact)
        {
            NewButton = PageParts.Button("plus", "Neu", "MatButton.Primary", "Anmerkung zum Absatz oder zu den markierten Wörtern (Strg+Alt+K)");
            _frame.Actions.Children.Add(NewButton);
        }

        _doneButton.Click += (_, _) =>
        {
            if (_frame.List.SelectedItem is Remark remark)
            {
                Run(() => RemarkService.SetDone(remark.Id, !remark.IsDone));
            }
        };
        _showButton.Click += (_, _) => ShowSelected();
        _deleteButton.Click += async (_, _) =>
        {
            if (_frame.List.SelectedItem is Remark remark
                && await ConfirmDialog.AskAsync(Ui.WindowOf(this), "Anmerkung löschen?", $"„{Texts.Short(remark.Text, 120)}“ wird gelöscht.", "Löschen", isDestructive: true))
            {
                Run(() => RemarkService.Delete(remark.Id));
            }
        };
        _frame.Actions.Children.AddRange([_doneButton, _showButton, _deleteButton]);
        Content = _frame;

        DataEvents.Changed += (_, change) =>
        {
            if (change.Kind == EntityKind.Remark && change.Id == _documentId)
            {
                Ui.Post(Refresh);
            }
        };
    }

    /// <summary>"Neu" of the editor's panel (null in the form of a document).</summary>
    public Button? NewButton { get; }

    /// <summary>A remark is to be shown in the text (the editor selects its words).</summary>
    public event EventHandler<Remark>? ShowRequested;

    public ListBox List => _frame.List;

    public InfoBar Message => _frame.Message;

    public void ShowDocument(Guid? documentId)
    {
        _documentId = documentId;
        _frame.Message.Hide();
        Refresh();
    }

    public void Refresh()
    {
        var all = _documentId is { } id && DocumentService.Get(id) is not null ? RemarkService.List(id) : [];
        var search = (_search.Text ?? "").Trim();
        var rows = all.Where(remark => _filter.SelectedIndex switch { 0 => !remark.IsDone, 1 => remark.IsDone, _ => true })
            .Where(remark => search.Length == 0 || remark.Text.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                                                || remark.Quote.Contains(search, StringComparison.CurrentCultureIgnoreCase))
            .ToList();
        _frame.Show(rows, remark => remark.Id);
        var open = all.Count(remark => !remark.IsDone);
        _frame.Count.Text = $"{open} offen · {all.Count - open} erledigt";
        UpdateActions();
    }

    private Control Row(Remark remark)
    {
        var text = new StackPanel { Spacing = 3 };
        if (remark.Quote.Length > 0)
        {
            text.Children.Add(new TextBlock { Text = $"„{Texts.Short(remark.Quote, _compact ? 40 : 90)}“", FontStyle = FontStyle.Italic, TextTrimming = TextTrimming.CharacterEllipsis }
                .Themed("MatText.Muted"));
        }

        text.Children.Add(new TextBlock
        {
            Text = remark.Text,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = _compact ? 64 : 44,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Opacity = remark.IsDone ? 0.6 : 1,
            TextDecorations = remark.IsDone ? TextDecorations.Strikethrough : null,
        });
        var source = remark.Source switch { "docx" => " · aus Word", "pdf" => " · aus dem PDF", _ => "" };
        text.Children.Add(PageParts.Detail($"{remark.Author} · Absatz {remark.Paragraph + 1} · Version {remark.Version} · {Ui.FormatTime(remark.Written ?? remark.CreateDate)}{source}"));
        if (_compact)
        {
            return text;
        }

        Control? right = remark.IsDone ? PageParts.Badge("Erledigt") : null;
        return PageParts.Row(PageParts.RowIcon("message-square", 36), text, right);
    }

    private void UpdateActions()
    {
        var remark = _frame.List.SelectedItem as Remark;
        var writable = _documentId is { } id && DocumentService.Get(id) is { } document && ProjectService.Get(document.ProjectId) is { IsArchived: false };
        _doneButton.IsEnabled = _deleteButton.IsEnabled = remark is not null && writable;
        _showButton.IsEnabled = remark is not null;
        _doneButton.Content = new IconLabel { Icon = remark?.IsDone == true ? "restore" : "check", Text = remark?.IsDone == true ? "Wieder öffnen" : "Erledigt" };
        if (NewButton is not null)
        {
            NewButton.IsEnabled = writable;
        }
    }

    private void ShowSelected()
    {
        if (_frame.List.SelectedItem is Remark remark)
        {
            ShowRequested?.Invoke(this, remark);
        }
    }

    private void Run(Action action)
    {
        try
        {
            action();
            _frame.Message.Hide();
        }
        catch (BusinessException exception)
        {
            _frame.Message.Show(exception.Message, InfoSeverity.Error);
        }
    }
}
