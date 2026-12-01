namespace KommasKorrektus.Desktop.Pages;

/// <summary>
/// A page that shows the open project or the open document (the documents of a project, the editor, the comparison, the export). The main window tells it
/// which ones are open – also null, when none is (then the page says how to open one) – every time it is shown and when another one is opened.
/// A page keeps no static state: several pages of a kind could live side by side.
/// </summary>
public interface IWorkPage
{
    void ShowWork(Guid? projectId, Guid? documentId);
}
