namespace KommasKorrektus.Desktop.Core.Business;

/// <summary>
/// One writer at a time for the records of projects and documents: the editor saving on the UI thread, the sync with MatCloud and the sync with the website in
/// the background read a record and write it back changed (the website's link state, a new version), and must not overwrite each other's change. Every
/// changing function of the business layer takes the gate for its local work; nobody holds it while waiting for the network. The gate is reentrant.
/// </summary>
internal static class DataGate
{
    private static readonly Lock Gate = new();

    public static Lock.Scope Enter() => Gate.EnterScope();
}
