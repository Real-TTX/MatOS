using MatOS.Core.Data;
using MatOS.Core.Logging;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Web.Pages.Settings;

/// <summary>One line of the log (<c>?id=</c>) or one entry of the audit log (<c>?audit=</c>) in full, with its scope and the ways to the request, the job and the app.</summary>
public class LogEntryModel : PageModel
{
    private readonly LogStore _store;
    private readonly MatOSDbContext _db;

    public LogEntryModel(LogStore store, MatOSDbContext db)
    {
        _store = store;
        _db = db;
    }

    public LogRecord? Line { get; private set; }

    public AuditRecord? Entry { get; private set; }

    /// <summary>The id of the installed app the line or entry names, for the way to its page.</summary>
    public long? AppId { get; private set; }

    public async Task<IActionResult> OnGetAsync(long? id, long? audit)
    {
        if (id is { } lineId)
        {
            Line = _store.Get(lineId);
        }
        else if (audit is { } entryId)
        {
            Entry = _store.GetAudit(entryId);
        }

        if (Line is null && Entry is null)
        {
            return NotFound();
        }

        var slug = Line?.App ?? Entry?.App;
        if (!string.IsNullOrEmpty(slug))
        {
            AppId = await _db.InstalledApps.AsNoTracking().Where(a => a.Slug == slug).Select(a => (long?)a.Id).FirstOrDefaultAsync(HttpContext.RequestAborted);
        }

        return Page();
    }
}
