using MatOS.Services.Cloud;
using Microsoft.AspNetCore.Mvc;

namespace MatOS.Services.Pages.Account;

/// <summary>
/// Turns the second step on: a new secret (its QR code and the key in text), protected in the form until the first code of the app confirms it, then the
/// recovery codes once.
/// </summary>
public sealed class SecondStepModel(CloudAccounts accounts) : PortalPageModel
{
    public string Pending { get; private set; } = "";

    public string SecretText { get; private set; } = "";

    public string QrPath { get; private set; } = "";

    public int QrSize { get; private set; }

    public IReadOnlyList<string>? Codes { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await LoadAccountAsync(accounts))
        {
            return Challenge(PortalAuth.Scheme);
        }

        if (Me.HasSecondStep)
        {
            return Redirect("/account/settings?tab=security");
        }

        var (secret, pending) = accounts.NewSecondStep();
        Show(secret, pending);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string? pending, string? code)
    {
        if (!await LoadAccountAsync(accounts))
        {
            return Challenge(PortalAuth.Scheme);
        }

        if (Me.HasSecondStep)
        {
            return Redirect("/account/settings?tab=security");
        }

        if (accounts.UnprotectPending(pending) is not { } secret)
        {
            ModelState.AddModelError(string.Empty, "The page was open too long. Please add the account to your app again.");
            var (fresh, protectedFresh) = accounts.NewSecondStep();
            Show(fresh, protectedFresh);
            return Page();
        }

        var codes = await accounts.EnableSecondStepAsync(Me, secret, code, HttpContext.RequestAborted);
        if (codes is null)
        {
            ModelState.AddModelError("code", "The code is not right. Take the one your app shows now.");
            Show(secret, pending!);
            return Page();
        }

        Codes = codes;
        return Page();
    }

    private void Show(string secret, string pending)
    {
        Pending = pending;
        SecretText = string.Join(' ', secret.Chunk(4).Select(c => new string(c)));
        (QrPath, QrSize) = Totp.QrPath(Totp.Uri(secret, Me.Email));
    }
}
