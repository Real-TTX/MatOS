using System.Globalization;
using MatOS.Core.Configuration;
using MatOS.Core.Data;
using MatOS.Core.Entities;
using MatOS.Core.Notifications;
using MatOS.Web.Controls;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Web.Pages.Account;

/// <summary>
/// The rules of the notifications of the signed-in person (docs/ARCHITECTURE.md "Notifications"): which kinds and severities reach the list, the mail and the
/// push messages, the quiet hours, the address of the mail, the browsers with push, and a test of each.
/// </summary>
public class NotificationsModel : PageModel
{
    private readonly MatOSDbContext _db;
    private readonly SystemConfigService _config;
    private readonly MatOSMail _mail;
    private readonly NotificationHub _hub;

    public NotificationsModel(MatOSDbContext db, SystemConfigService config, MatOSMail mail, NotificationHub hub)
    {
        _db = db;
        _config = config;
        _mail = mail;
        _hub = hub;
    }

    public sealed class InputModel
    {
        public string CenterMin { get; set; } = "info";
        public bool MailOn { get; set; } = true;
        public string MailMin { get; set; } = "warning";
        public bool PushOn { get; set; } = true;
        public string PushMin { get; set; } = "warning";
        public List<string> CenterKinds { get; set; } = [];
        public List<string> MailKinds { get; set; } = [];
        public List<string> PushKinds { get; set; } = [];
        public bool QuietOn { get; set; }
        public string? QuietFrom { get; set; } = "22:00";
        public string? QuietTo { get; set; } = "07:00";
        public bool ErrorsBreakThrough { get; set; } = true;
        public string? Email { get; set; }
    }

    [BindProperty] public InputModel Input { get; set; } = new();

    public TabBarModel Tabs => AccountTabs.For(AccountTabs.Notifications);

    /// <summary>The kinds this person can get (a user only those of the apps).</summary>
    public IReadOnlyList<NotificationKind> Kinds { get; private set; } = [];

    /// <summary>Where the mail goes when no address is given here.</summary>
    public string? DefaultAddress { get; private set; }

    public bool MailInstalled { get; private set; }

    /// <summary>Push is offered: MatOS is opened on https.</summary>
    public bool PushOffered => Infrastructure.NotificationEndpoints.PushOffered(Request);

    public IReadOnlyList<PushSubscription> Browsers { get; private set; } = [];

    public static readonly IReadOnlyList<(string Value, string Label)> Severities =
        [("info", "Everything"), ("success", "Done and worse"), ("warning", "Warnings and errors"), ("error", "Errors only")];

    [TempData] public string? StatusMessage { get; set; }
    [TempData] public bool IsError { get; set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (await PersonAsync() is not { } person)
        {
            return Forbid();
        }

        var prefs = NotificationPreferences.Parse(person.NotificationSettings);
        await LoadAsync(person, prefs);
        Input = new InputModel
        {
            CenterMin = NotificationRules.WordOf(prefs.Center.MinSeverity),
            MailOn = prefs.Mail.Enabled,
            MailMin = NotificationRules.WordOf(prefs.Mail.MinSeverity),
            PushOn = prefs.Push.Enabled,
            PushMin = NotificationRules.WordOf(prefs.Push.MinSeverity),
            CenterKinds = KindsOf(prefs.Center),
            MailKinds = KindsOf(prefs.Mail),
            PushKinds = KindsOf(prefs.Push),
            QuietOn = prefs.Quiet.Enabled,
            QuietFrom = Clock(prefs.Quiet.FromMinute),
            QuietTo = Clock(prefs.Quiet.ToMinute),
            ErrorsBreakThrough = prefs.Quiet.ErrorsBreakThrough,
            Email = prefs.Email,
        };
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (await PersonAsync(tracked: true) is not { } person)
        {
            return Forbid();
        }

        var prefs = NotificationPreferences.Parse(person.NotificationSettings);
        var from = Minute(Input.QuietFrom);
        var to = Minute(Input.QuietTo);
        if (Input.QuietOn && from is null)
        {
            ModelState.AddModelError("Input.QuietFrom", "Please choose when the quiet hours begin.");
        }

        if (Input.QuietOn && to is null)
        {
            ModelState.AddModelError("Input.QuietTo", "Please choose when the quiet hours end.");
        }

        if (!string.IsNullOrWhiteSpace(Input.Email) && !MatOSMail.AccountLike(Input.Email))
        {
            ModelState.AddModelError("Input.Email", "Enter an e-mail address like anna@example.com, or leave it empty.");
        }

        foreach (var (field, word) in new[] { ("Input.CenterMin", Input.CenterMin), ("Input.MailMin", Input.MailMin), ("Input.PushMin", Input.PushMin) })
        {
            if (NotificationRules.ParseSeverity(word) is null)
            {
                ModelState.AddModelError(field, "Please choose a severity.");
            }
        }

        if (!ModelState.IsValid)
        {
            await LoadAsync(person, prefs);
            return Page();
        }

        var kinds = Visible(person.Role).Select(k => k.Id).ToList();
        prefs.Center = ChannelRule.From(true, Input.CenterMin, Input.CenterKinds, kinds);
        prefs.Mail = ChannelRule.From(Input.MailOn, Input.MailMin, Input.MailKinds, kinds);
        prefs.Push = ChannelRule.From(Input.PushOn, Input.PushMin, Input.PushKinds, kinds);
        prefs.Quiet = new QuietHours { Enabled = Input.QuietOn, FromMinute = from ?? 22 * 60, ToMinute = to ?? 7 * 60, ErrorsBreakThrough = Input.ErrorsBreakThrough };
        prefs.Email = string.IsNullOrWhiteSpace(Input.Email) ? null : Input.Email.Trim();
        person.NotificationSettings = prefs.Serialize();
        await _db.SaveChangesAsync(HttpContext.RequestAborted);
        StatusMessage = "Your notification rules are saved.";
        return RedirectToPage();
    }

    /// <summary>A test notification for the person: in the list, and by mail and push as the rules say.</summary>
    public async Task<IActionResult> OnPostTestAsync()
    {
        if (await PersonAsync() is not { } person)
        {
            return Forbid();
        }

        var result = await _hub.RaiseAsync(new NotificationInput(NotificationKinds.Test, NotificationSeverity.Info, "A test of your notifications",
            "You sent this yourself. It shows here, and by mail and push as your rules say.", "/Notifications", null, NotificationAudience.Person, person.Username),
            HttpContext.RequestAborted);
        (StatusMessage, IsError) = result.People > 0
            ? ("The test is in your notifications. Mail and push follow your rules (not in the quiet hours).", false)
            : ("Your rules keep everything from the list: let it take at least the information.", true);
        return RedirectToPage();
    }

    /// <summary>A test mail handed to MatSMTP now: the page says what MatSMTP answered.</summary>
    public async Task<IActionResult> OnPostTestMailAsync()
    {
        if (await PersonAsync() is not { } person)
        {
            return Forbid();
        }

        var to = NotificationHub.AddressOf(person, NotificationPreferences.Parse(person.NotificationSettings), await _config.GetAsync(HttpContext.RequestAborted));
        var sent = to is null
            ? new MailOutcome(false, "There is no e-mail address for you yet: enter one below and save.")
            : await _mail.SendAsync(to, "[MatOS] A test of your notifications", "This is the test you sent yourself from Account, Notifications. The mail of MatOS arrives.", HttpContext.RequestAborted);
        (StatusMessage, IsError) = (sent.Message, !sent.Ok);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRemoveBrowserAsync(string token)
    {
        if (User.GetUserId() is not { } userId)
        {
            return Forbid();
        }

        var rows = await _db.PushSubscriptions.Where(p => p.UserId == userId && p.Token == token).ToListAsync(HttpContext.RequestAborted);
        _db.PushSubscriptions.RemoveRange(rows);
        await _db.SaveChangesAsync(HttpContext.RequestAborted);
        StatusMessage = rows.Count > 0 ? "That browser gets no push messages any more." : "That browser was removed already.";
        return RedirectToPage();
    }

    /// <summary>The kinds a person of the role can get.</summary>
    public static IReadOnlyList<NotificationKind> Visible(UserRole role)
        => NotificationKinds.All.Where(k => role == UserRole.Admin || !k.AdminOnly).ToList();

    private List<string> KindsOf(ChannelRule rule) => Kinds.Where(k => rule.Kinds is null || rule.Kinds.Contains(k.Id)).Select(k => k.Id).ToList();

    private async Task LoadAsync(User person, NotificationPreferences prefs)
    {
        var ct = HttpContext.RequestAborted;
        Kinds = Visible(person.Role);
        DefaultAddress = NotificationHub.AddressOf(person, new NotificationPreferences(), await _config.GetAsync(ct));
        MailInstalled = await _mail.AvailableAsync(ct);
        Browsers = await _db.PushSubscriptions.AsNoTracking().Where(p => p.UserId == person.Id).OrderByDescending(p => p.CreateDate).ToListAsync(ct);
    }

    private async Task<User?> PersonAsync(bool tracked = false)
    {
        if (User.GetUserId() is not { } userId)
        {
            return null;
        }

        var query = tracked ? _db.Users : _db.Users.AsNoTracking();
        return await query.FirstOrDefaultAsync(u => u.Id == userId, HttpContext.RequestAborted);
    }

    public static string Clock(int minute) => $"{Math.Clamp(minute, 0, 1439) / 60:00}:{Math.Clamp(minute, 0, 1439) % 60:00}";

    public static int? Minute(string? clock)
        => TimeOnly.TryParseExact(clock?.Trim(), ["HH:mm", "H:mm", "HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time.Hour * 60 + time.Minute : null;
}
