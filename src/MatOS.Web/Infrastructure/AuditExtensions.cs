using MatOS.Core.Logging;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Web.Infrastructure;

/// <summary>
/// The entries of the audit log from a page (docs/ARCHITECTURE.md "Logging"): <c>this.Audit("app.install", app.Name, app: app.Slug)</c>. A page that writes its own
/// entry spares the request the general one of <see cref="RequestLogMiddleware"/>.
/// </summary>
public static class AuditExtensions
{
    public static void Audit(this PageModel page, string action, string? target = null, string? detail = null, string? app = null)
        => page.HttpContext.Audit(action, target, detail, AuditOutcome.Succeeded, app);

    public static void AuditFailed(this PageModel page, string action, string? target, string? reason, string? app = null)
        => page.HttpContext.Audit(action, target, reason, AuditOutcome.Failed, app);

    public static void Audit(this HttpContext context, string action, string? target, string? detail, AuditOutcome outcome, string? app = null, AuditActor? actor = null)
        => context.RequestServices.GetRequiredService<AuditLog>().Record(action, target, detail, outcome, app, actor);
}
