using System.ComponentModel.DataAnnotations;
using MatOS.Services.Cloud;
using MatOS.Services.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Services.Pages.Admin;

/// <summary>
/// The System mail (docs/SERVICES.md "The System mail"): the owner's mail server for every mail of the service. Saving checks the connection first
/// (connect, TLS, sign-in) and saves only what works; the password is protected at rest and never shown again; a test mail goes to an address typed here.
/// </summary>
public sealed class MailModel(SystemMail mail) : PageModel
{
    [BindProperty]
    public InputModel Input { get; set; } = new();

    [BindProperty]
    public string? TestTo { get; set; }

    public MailSetting? Current { get; private set; }

    public bool PasswordSet => !string.IsNullOrEmpty(Current?.ProtectedPassword);

    public sealed class InputModel
    {
        [Required(ErrorMessage = "Please enter the host name of the mail server.")]
        [StringLength(253)]
        public string? Host { get; set; }

        [Range(1, 65535, ErrorMessage = "The port is a number from 1 to 65535.")]
        public int Port { get; set; } = 587;

        public MailSecurity Security { get; set; } = MailSecurity.StartTls;

        [StringLength(256)]
        public string? Username { get; set; }

        [StringLength(512)]
        [DataType(DataType.Password)]
        public string? Password { get; set; }

        public bool ForgetPassword { get; set; }

        [Required(ErrorMessage = "Please enter the sender address.")]
        [StringLength(256)]
        public string? FromAddress { get; set; }

        [StringLength(128)]
        public string? FromName { get; set; } = "Mattiverse Cloud";
    }

    public async Task OnGetAsync()
    {
        await LoadAsync();
        if (Current is { } c)
        {
            Input = new InputModel
            {
                Host = c.Host, Port = c.Port, Security = c.Security, Username = c.Username, FromAddress = c.FromAddress, FromName = c.FromName,
            };
        }
    }

    /// <summary>Checks the connection and saves it only when it works.</summary>
    public async Task<IActionResult> OnPostAsync()
    {
        await LoadAsync();
        if (!ModelState.IsValid)
        {
            return Page();
        }

        var problem = await mail.SaveAsync(new MailServerInput(Input.Host, Input.Port, Input.Security, Input.Username, Input.Password, Input.ForgetPassword,
            Input.FromAddress, Input.FromName), HttpContext.RequestAborted);
        if (problem is not null)
        {
            ModelState.AddModelError(string.Empty, "Not saved: " + problem);
            return Page();
        }

        TempData["StatusMessage"] = $"Saved. {Input.Host}:{Input.Port} answered, the TLS and the sign-in worked.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostTestAsync()
    {
        await LoadAsync();
        ModelState.Clear();
        if (!await mail.IsConfiguredAsync(HttpContext.RequestAborted))
        {
            return Done("Set up the System mail first.", error: true);
        }

        if (string.IsNullOrWhiteSpace(TestTo) || !MimeKit.MailboxAddress.TryParse(TestTo.Trim(), out var to) || !to.Address.Contains('@'))
        {
            return Done("Enter the address the test mail goes to.", error: true);
        }

        try
        {
            await mail.SendAsync(new CloudMessage(to.Address, "A test mail of the Mattiverse Cloud",
                "This is a test mail of the System mail of the Mattiverse Cloud. It arrived: the mails of the accounts go out the same way.\n\n-- \nMattiverse Cloud"),
                HttpContext.RequestAborted);
        }
        catch (InvalidOperationException ex)
        {
            return Done("The test mail was not sent: " + ex.Message, error: true);
        }

        return Done($"The mail server took the test mail to {to.Address}. Look whether it arrived (and not in the spam folder).");
    }

    public async Task<IActionResult> OnPostRemoveAsync()
    {
        await mail.RemoveAsync(HttpContext.RequestAborted);
        return Done("The System mail was removed. The sign-up is closed until one is set up again.");
    }

    private IActionResult Done(string message, bool error = false)
    {
        TempData["StatusMessage"] = message;
        TempData["IsError"] = error;
        return RedirectToPage();
    }

    private async Task LoadAsync() => Current = await mail.GetAsync(HttpContext.RequestAborted);
}
