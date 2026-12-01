using KommasKorrektus.Data.Entities;
using KommasKorrektus.Services.Desktop;
using Microsoft.AspNetCore.Mvc;

namespace KommasKorrektus.Pages.Account;

/// <summary>
/// "Desktop-App": the code a desktop app shows is confirmed here (<c>?code=</c>: Verbinden, Ablehnen), and the list of the editor's connected desktop apps with
/// "Trennen". Everything goes through <see cref="DesktopDeviceService"/>, which lets only the staff connect one.
/// </summary>
public sealed class DesktopModel(DesktopDeviceService devices) : PageModelBase
{
    [BindProperty(SupportsGet = true)]
    public string? Code { get; set; }

    /// <summary>The sign-in that waits for this page (null: no code, or not valid any more).</summary>
    public DesktopLink? Pending { get; private set; }

    public bool CodeUnknown { get; private set; }

    public List<DesktopDevice> Devices { get; private set; } = [];

    public string? Error { get; private set; }

    public async Task<IActionResult> OnGetAsync() => await ShowAsync();

    public async Task<IActionResult> OnPostApproveAsync()
    {
        try
        {
            var device = await devices.ApproveAsync(Code ?? "", HttpContext.RequestAborted);
            Flash($"„{device.Name}“ ist verbunden. Die Desktop-App gleicht jetzt die verknüpften Projekte ab.");
        }
        catch (DesktopApiException exception)
        {
            FlashError(exception.Message);
        }

        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRefuseAsync()
    {
        try
        {
            await devices.RefuseAsync(Code ?? "", HttpContext.RequestAborted);
            Flash("Die Anmeldung wurde abgelehnt.");
        }
        catch (DesktopApiException exception)
        {
            FlashError(exception.Message);
        }

        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRevokeAsync(long id)
    {
        try
        {
            Flash(await devices.RevokeAsync(id, HttpContext.RequestAborted) ? "Die Desktop-App ist getrennt." : "Diese Desktop-App gibt es nicht (mehr).");
        }
        catch (DesktopApiException exception)
        {
            FlashError(exception.Message);
        }

        return RedirectToPage();
    }

    private async Task<IActionResult> ShowAsync()
    {
        Head("Desktop-App", "Die Desktop-App von KommasKorrektus mit deinem Konto verbinden.", ("Mein Konto", "/Account/Profile"), ("Desktop-App", null));
        try
        {
            Devices = await devices.ListMineAsync(HttpContext.RequestAborted);
        }
        catch (DesktopApiException exception)
        {
            Error = exception.Message;
            return Page();
        }

        if (!string.IsNullOrWhiteSpace(Code))
        {
            Pending = await devices.FindPendingAsync(Code, HttpContext.RequestAborted);
            CodeUnknown = Pending is null;
        }

        return Page();
    }
}
