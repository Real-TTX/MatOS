using System.Text.Json.Nodes;
using MatOS.Core.Engines;
using Microsoft.Extensions.Logging;

namespace MatOS.Core.Backups;

/// <summary>The kinds of place a backup can be kept besides this machine.</summary>
public enum BackupTargetKind
{
    /// <summary>A shared folder over SMB/CIFS (a NAS, Windows).</summary>
    Smb,

    /// <summary>A folder on a WebDAV server (Nextcloud, ownCloud, a NAS).</summary>
    WebDav,

    /// <summary>A folder on an SSH server over SFTP.</summary>
    Sftp,

    /// <summary>A restic repository (S3, B2, …) set up outside MatOS: it can be chosen but is not edited here.</summary>
    Restic,

    /// <summary>A folder on an FTP server, encrypted (FTPS) or not.</summary>
    Ftp,

    /// <summary>A bucket of an S3-compatible storage (AWS, MinIO, Wasabi, a NAS): the engine keeps it as a restic repository, encrypted with its password.</summary>
    S3,
}

/// <summary>How an FTP target talks to its server.</summary>
public static class FtpEncryption
{
    /// <summary>FTPS: the connection is encrypted after it started (AUTH TLS), the usual way.</summary>
    public const string Explicit = "explicit";

    /// <summary>FTPS on its own port (990), encrypted from the start.</summary>
    public const string Implicit = "implicit";

    /// <summary>Plain FTP: the password and the backups travel unencrypted.</summary>
    public const string None = "none";

    public static string Normalize(string? value) => value is Implicit or None ? value : Explicit;

    public static string Label(string? value) => Normalize(value) switch
    {
        Implicit => "FTPS (implicit, port 990)",
        None => "Plain FTP (not encrypted)",
        _ => "FTPS (explicit)",
    };
}

/// <summary>
/// A place backups are kept (docs/ARCHITECTURE.md "Backup targets"). The settings come without a password or key: only whether one is stored.
/// <see cref="Ours"/>: MatOS made it (it may change and delete it); others can only be chosen. <see cref="HostKey"/> is what the target pinned on its first
/// connection: the key of an SFTP server, the certificate of an FTPS server. An S3 target names its endpoint in <see cref="Url"/> and its bucket in <see cref="Share"/>.
/// </summary>
public sealed record BackupTarget(
    long Id,
    string Name,
    BackupTargetKind Kind,
    bool IsDefault,
    bool Ours,
    string? Host,
    int? Port,
    string? Share,
    string? Folder,
    string? Url,
    string? Username,
    string? Domain,
    bool HasPassword,
    bool HasPrivateKey,
    string? HostKey,
    int BackupCount,
    IReadOnlyList<string> Schedules,
    string? Encryption = null)
{
    /// <summary>Where it points, in one line (no secret in it).</summary>
    public string Address => Kind switch
    {
        BackupTargetKind.Smb => $@"\\{Host}\{Share}{(string.IsNullOrEmpty(Folder) ? "" : "\\" + Folder.Replace('/', '\\').Trim('\\'))}",
        BackupTargetKind.WebDav => Url ?? string.Empty,
        BackupTargetKind.Sftp => $"sftp://{(string.IsNullOrEmpty(Username) ? "" : Username + "@")}{Host}{(Port is null or 22 ? "" : ":" + Port)}/{(Folder ?? string.Empty).TrimStart('/')}",
        BackupTargetKind.Ftp => $"{(FtpEncryption.Normalize(Encryption) == FtpEncryption.None ? "ftp" : "ftps")}://{(string.IsNullOrEmpty(Username) ? "" : Username + "@")}{Host}{(Port is null ? "" : ":" + Port)}/{(Folder ?? string.Empty).TrimStart('/')}",
        BackupTargetKind.S3 => $"{(Url ?? string.Empty).TrimEnd('/')}/{Share}{(string.IsNullOrEmpty(Folder) ? "" : "/" + Folder.Trim('/'))}",
        _ => Url ?? string.Empty,
    };

    /// <summary>The kind as the pages name it.</summary>
    public string KindLabel => LabelOf(Kind);

    public static string LabelOf(BackupTargetKind kind) => kind switch
    {
        BackupTargetKind.Smb => "Network share (SMB)",
        BackupTargetKind.WebDav => "WebDAV",
        BackupTargetKind.Sftp => "SFTP",
        BackupTargetKind.Ftp => "FTP / FTPS",
        BackupTargetKind.S3 => "S3-compatible storage",
        _ => "restic repository",
    };
}

/// <summary>
/// What the form of a target saves. A blank <see cref="Password"/>, <see cref="PrivateKey"/> or <see cref="RepositoryPassword"/> keeps the stored one. S3: the
/// endpoint is <see cref="Url"/>, the bucket <see cref="Share"/>, the access key <see cref="Username"/> and its secret <see cref="Password"/> (both or neither on a change).
/// </summary>
public sealed class BackupTargetInput
{
    public long? Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public BackupTargetKind Kind { get; set; } = BackupTargetKind.Sftp;
    public bool IsDefault { get; set; }
    public string? Host { get; set; }
    public int? Port { get; set; }
    public string? Share { get; set; }
    public string? Folder { get; set; }
    public string? Url { get; set; }
    public string? Username { get; set; }
    public string? Domain { get; set; }
    public string? Password { get; set; }
    public string? PrivateKey { get; set; }
    public bool ResetHostKey { get; set; }

    /// <summary>FTP: <see cref="FtpEncryption"/>.</summary>
    public string? Encryption { get; set; }

    /// <summary>S3: the password the backups are encrypted with (restic's); without it they cannot be read again.</summary>
    public string? RepositoryPassword { get; set; }
}

/// <summary>
/// The backup targets: kept by the engine that makes the backups (the stacks' engine; docs/ENGINES.md "backup-targets"), shown and changed here in
/// MatOS's words. A target MatOS did not make is listed and can be chosen, never changed or deleted. Errors come back as plain reasons.
/// </summary>
public sealed class BackupTargetService
{
    private readonly MatDockClient _client;
    private readonly MatDockEngine _engine;

    private readonly ILogger<BackupTargetService> _logger;

    public BackupTargetService(MatDockClient client, MatDockEngine engine, ILogger<BackupTargetService> logger)
    {
        _logger = logger;
        _client = client;
        _engine = engine;
    }

    /// <summary>Whether targets can be used now: the engine answers and has the API (null from the list = an older version).</summary>
    public async Task<bool> IsAvailableAsync(CancellationToken ct = default)
    {
        if (!await _engine.IsAvailableAsync(ct))
        {
            return false;
        }

        try
        {
            return await _client.ListTargetsAsync(ct) is not null;
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogDebug(ex, "MatDock did not say whether it has backup targets");
            return false;
        }
    }

    /// <summary>Whether the engine has FTP targets (the backup plans, apiVersion 10).</summary>
    public Task<bool> HasFtpAsync(CancellationToken ct = default) => _client.HasPlansAsync(ct);

    /// <summary>Every target, the default first; empty when the engine cannot be asked.</summary>
    public async Task<List<BackupTarget>> ListAsync(CancellationToken ct = default)
    {
        if (!await _engine.IsAvailableAsync(ct))
        {
            return [];
        }

        try
        {
            return ((await _client.ListTargetsAsync(ct)) ?? [])
                .OfType<JsonObject>()
                .Select(Parse)
                .Where(t => t is not null)
                .Select(t => t!)
                .OrderByDescending(t => t.IsDefault)
                .ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "The backup targets could not be listed");
            return [];
        }
    }

    public async Task<BackupTarget?> GetAsync(long id, CancellationToken ct = default)
        => await _client.GetTargetAsync(id, ct) is { } json ? Parse(json) : null;

    /// <summary>The target new backups go to when none is chosen: the default one, or null (this machine).</summary>
    public async Task<BackupTarget?> DefaultAsync(CancellationToken ct = default)
        => (await ListAsync(ct)).FirstOrDefault(t => t.IsDefault);

    /// <summary>Saves the form: creates a target with MatOS's mark, or changes one of MatOS's. Returns its id, or the reason it was refused.</summary>
    public async Task<(long? Id, string? Error)> SaveAsync(BackupTargetInput input, CancellationToken ct = default)
    {
        if (Validate(input, hasStoredSecret: false, isEdit: input.Id is not null) is { } problem)
        {
            return (null, problem);
        }

        try
        {
            if (input.Id is { } id)
            {
                var stored = await GetAsync(id, ct);
                if (stored is null)
                {
                    return (null, "The target does not exist any more.");
                }

                if (!stored.Ours)
                {
                    return (null, "This target was set up outside MatOS and is not changed here.");
                }

                // The kind stays: the backups there were written that way.
                input.Kind = stored.Kind;
                await _client.UpdateTargetAsync(id, ToBody(input), ct);
                _logger.LogInformation("Changed the backup target {Target} ({Kind})", input.Name, input.Kind);
                return (id, null);
            }

            var created = await _client.CreateTargetAsync(ToBody(input), ct);
            _logger.LogInformation("Added the backup target {Target} ({Kind})", input.Name, input.Kind);
            return (created["id"]?.GetValue<long>(), null);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "The backup target {Target} could not be saved", input.Name);
            return (null, Reason(ex));
        }
    }

    /// <summary>Tests the form as it is (blank secrets of a saved target are filled in by the engine).</summary>
    public async Task<(bool Ok, string Message)> TestAsync(BackupTargetInput input, CancellationToken ct = default)
    {
        if (Validate(input, hasStoredSecret: false, isEdit: input.Id is not null) is { } problem)
        {
            return (false, problem);
        }

        try
        {
            var body = ToBody(input);
            body["id"] = input.Id;
            return await _client.TestTargetInputAsync(body, ct);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "The test of the backup target {Target} failed", input.Name);
            return (false, Reason(ex));
        }
    }

    /// <summary>Tests a saved target (the first success of an SFTP or FTPS target remembers the server's key or certificate).</summary>
    public async Task<(bool Ok, string Message)> TestAsync(long id, CancellationToken ct = default)
    {
        try
        {
            return await _client.TestTargetAsync(id, ct);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "The test of the backup target {TargetId} failed", id);
            return (false, Reason(ex));
        }
    }

    /// <summary>Deletes one of MatOS's targets; refused (with the reason) while backups are kept there or a plan uses it.</summary>
    public async Task<string?> DeleteAsync(long id, CancellationToken ct = default)
    {
        try
        {
            var stored = await GetAsync(id, ct);
            if (stored is null)
            {
                return null;
            }

            if (!stored.Ours)
            {
                return "This target was set up outside MatOS and is not deleted here.";
            }

            await _client.DeleteTargetAsync(id, ct);
            _logger.LogInformation("Removed the backup target {Target}", stored.Name);
            return null;
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "The backup target {TargetId} could not be removed", id);
            return Reason(ex);
        }
    }

    /// <summary>What is wrong with the form, or null. A new target needs its password (or for SFTP a password or key); an edit may keep them.</summary>
    public static string? Validate(BackupTargetInput input, bool hasStoredSecret, bool isEdit)
    {
        if (string.IsNullOrWhiteSpace(input.Name))
        {
            return "Please enter a name.";
        }

        if (input.Name.Trim().Length > 200)
        {
            return "The name is longer than 200 characters.";
        }

        static bool BadHost(string? host) => string.IsNullOrWhiteSpace(host) || host.Contains("://", StringComparison.Ordinal) || host.Any(char.IsWhiteSpace);
        switch (input.Kind)
        {
            case BackupTargetKind.Smb:
                if (string.IsNullOrWhiteSpace(input.Host)) { return "Please enter the server of the share."; }
                if (string.IsNullOrWhiteSpace(input.Share)) { return "Please enter the name of the share."; }
                return null;

            case BackupTargetKind.WebDav:
                if (string.IsNullOrWhiteSpace(input.Url) || !Uri.TryCreate(input.Url.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
                {
                    return "Please enter the address of the WebDAV folder (https://…).";
                }

                return string.IsNullOrEmpty(uri.UserInfo) ? null : "Put the user name and password into their fields, not into the address.";

            case BackupTargetKind.Sftp:
                if (BadHost(input.Host)) { return "Please enter the server's name or IP address (without sftp://)."; }
                if (input.Port is < 1 or > 65535) { return "The port is a number from 1 to 65535."; }
                if (string.IsNullOrWhiteSpace(input.Username)) { return "Please enter the user name."; }
                if (!isEdit && !hasStoredSecret && string.IsNullOrEmpty(input.Password) && string.IsNullOrWhiteSpace(input.PrivateKey))
                {
                    return "Enter a password or a private key.";
                }

                return null;

            case BackupTargetKind.Ftp:
                if (BadHost(input.Host)) { return "Please enter the server's name or IP address (without ftp://)."; }
                if (input.Port is < 1 or > 65535) { return "The port is a number from 1 to 65535."; }
                if (!string.IsNullOrWhiteSpace(input.Username) && !isEdit && string.IsNullOrEmpty(input.Password))
                {
                    return "Enter the password of the user (or leave the user empty for an anonymous login).";
                }

                return null;

            case BackupTargetKind.S3:
                if (string.IsNullOrWhiteSpace(input.Url) || !Uri.TryCreate(input.Url.Trim(), UriKind.Absolute, out var endpoint) || endpoint.Scheme is not ("https" or "http")
                    || !string.IsNullOrEmpty(endpoint.UserInfo) || endpoint.AbsolutePath.Trim('/').Length > 0)
                {
                    return "Please enter the address of the storage, like https://s3.eu-central-1.amazonaws.com (without the bucket).";
                }

                if (string.IsNullOrWhiteSpace(input.Share) || input.Share.Trim().Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_')))
                {
                    return "Please enter the name of the bucket (letters, digits, - and .).";
                }

                if (string.IsNullOrWhiteSpace(input.Username) != string.IsNullOrEmpty(input.Password) || (!isEdit && string.IsNullOrWhiteSpace(input.Username)))
                {
                    return isEdit ? "Enter both the access key and its secret, or neither to keep them." : "Enter the access key and its secret.";
                }

                if (!isEdit && (input.RepositoryPassword ?? string.Empty).Length < 8)
                {
                    return "Choose a password of at least 8 characters for the encryption of the backups, and keep it somewhere safe.";
                }

                return null;

            default:
                return "Targets of this kind are set up outside MatOS.";
        }
    }

    /// <summary>The body of the engine's API for the form (only the fields of its kind; blank secrets are left out so the stored ones stay).</summary>
    public static JsonObject ToBody(BackupTargetInput input)
    {
        var body = new JsonObject
        {
            ["name"] = input.Name.Trim(),
            ["type"] = TypeName(input.Kind),
            ["isDefault"] = input.IsDefault,
        };

        static string? Trim(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        switch (input.Kind)
        {
            case BackupTargetKind.Smb:
                body["smbHost"] = Trim(input.Host);
                body["smbShare"] = Trim(input.Share);
                body["smbDirectory"] = Trim(input.Folder);
                body["smbUsername"] = Trim(input.Username);
                body["smbDomain"] = Trim(input.Domain);
                if (!string.IsNullOrEmpty(input.Password)) { body["smbPassword"] = input.Password; }
                break;

            case BackupTargetKind.WebDav:
                body["webDavUrl"] = Trim(input.Url);
                body["webDavUsername"] = Trim(input.Username);
                if (!string.IsNullOrEmpty(input.Password)) { body["webDavPassword"] = input.Password; }
                break;

            case BackupTargetKind.Sftp:
                body["sftpHost"] = Trim(input.Host);
                body["sftpPort"] = input.Port;
                body["sftpDirectory"] = Trim(input.Folder);
                body["sftpUsername"] = Trim(input.Username);
                if (!string.IsNullOrEmpty(input.Password)) { body["sftpPassword"] = input.Password; }
                if (!string.IsNullOrWhiteSpace(input.PrivateKey)) { body["sftpPrivateKey"] = input.PrivateKey.Trim() + "\n"; }
                body["resetSftpHostKey"] = input.ResetHostKey;
                break;

            case BackupTargetKind.Ftp:
                body["ftpHost"] = Trim(input.Host);
                body["ftpPort"] = input.Port;
                body["ftpDirectory"] = Trim(input.Folder);
                body["ftpUsername"] = Trim(input.Username);
                body["ftpEncryption"] = FtpEncryption.Normalize(input.Encryption);
                if (!string.IsNullOrEmpty(input.Password)) { body["ftpPassword"] = input.Password; }
                body["resetFtpCertificate"] = input.ResetHostKey;
                break;

            case BackupTargetKind.S3:
                body["resticRepository"] = S3Repository(input.Url, input.Share, input.Folder);
                if (!string.IsNullOrWhiteSpace(input.Username) && !string.IsNullOrEmpty(input.Password))
                {
                    body["resticEnv"] = $"AWS_ACCESS_KEY_ID={input.Username.Trim()}\nAWS_SECRET_ACCESS_KEY={input.Password}";
                }

                if (!string.IsNullOrEmpty(input.RepositoryPassword)) { body["resticPassword"] = input.RepositoryPassword; }
                break;
        }

        return body;
    }

    /// <summary>The restic repository of an S3 target: <c>s3:https://endpoint/bucket/folder</c>.</summary>
    public static string S3Repository(string? endpoint, string? bucket, string? folder)
        => $"s3:{(endpoint ?? string.Empty).Trim().TrimEnd('/')}/{(bucket ?? string.Empty).Trim()}{(string.IsNullOrWhiteSpace(folder) ? "" : "/" + folder.Trim().Trim('/'))}";

    /// <summary>The endpoint, bucket and folder of a restic repository on S3 (<c>s3:https://host/bucket/folder</c> or <c>s3:host/bucket</c>), or null for another.</summary>
    public static (string Endpoint, string Bucket, string? Folder)? ParseS3(string? repository)
    {
        if (repository is null || !repository.StartsWith("s3:", StringComparison.Ordinal))
        {
            return null;
        }

        var rest = repository[3..];
        var scheme = rest.StartsWith("http://", StringComparison.Ordinal) ? "http://" : "https://";
        rest = rest.StartsWith(scheme, StringComparison.Ordinal) ? rest[scheme.Length..] : rest;
        var parts = rest.Split('/', 3);
        return parts.Length < 2 || parts[1].Length == 0 ? null : (scheme + parts[0], parts[1], parts.Length > 2 && parts[2].Length > 0 ? parts[2] : null);
    }

    public static string TypeName(BackupTargetKind kind) => kind switch
    {
        BackupTargetKind.Smb => "smb",
        BackupTargetKind.WebDav => "webdav",
        BackupTargetKind.Sftp => "sftp",
        BackupTargetKind.Ftp => "ftp",
        _ => "restic",
    };

    /// <summary>A target as the engine lists it; null for a kind MatOS does not know. A restic repository on S3 that MatOS made is an S3 target.</summary>
    public static BackupTarget? Parse(JsonObject t)
    {
        BackupTargetKind? kind = t["type"]?.GetValue<string>() switch
        {
            "smb" => BackupTargetKind.Smb,
            "webdav" => BackupTargetKind.WebDav,
            "sftp" => BackupTargetKind.Sftp,
            "ftp" => BackupTargetKind.Ftp,
            "restic" => BackupTargetKind.Restic,
            _ => null,
        };
        if (kind is null || t["id"]?.GetValue<long>() is not { } id)
        {
            return null;
        }

        string? Text(string name) => t[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        bool Flag(string name) => t[name] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
        var ours = Owner.IsOurs(Text("managedBy"));
        var name = Text("name") ?? "";
        if (kind == BackupTargetKind.Restic && ours && ParseS3(Text("resticRepository")) is { } s3)
        {
            return new BackupTarget(id, name, BackupTargetKind.S3, Flag("isDefault"), ours, null, null, s3.Bucket, s3.Folder, s3.Endpoint, null, null,
                Flag("hasResticPassword"), false, null, Count(t), Schedules(t));
        }

        return kind switch
        {
            BackupTargetKind.Smb => new BackupTarget(id, name, kind.Value, Flag("isDefault"), ours,
                Text("smbHost"), null, Text("smbShare"), Text("smbDirectory"), null, Text("smbUsername"), Text("smbDomain"),
                Flag("hasSmbPassword"), false, null, Count(t), Schedules(t)),
            BackupTargetKind.WebDav => new BackupTarget(id, name, kind.Value, Flag("isDefault"), ours,
                null, null, null, null, Text("webDavUrl"), Text("webDavUsername"), null,
                Flag("hasWebDavPassword"), false, null, Count(t), Schedules(t)),
            BackupTargetKind.Sftp => new BackupTarget(id, name, kind.Value, Flag("isDefault"), ours,
                Text("sftpHost"), t["sftpPort"]?.GetValue<int>(), null, Text("sftpDirectory"), null, Text("sftpUsername"), null,
                Flag("hasSftpPassword"), Flag("hasSftpPrivateKey"), Text("sftpHostKey"), Count(t), Schedules(t)),
            BackupTargetKind.Ftp => new BackupTarget(id, name, kind.Value, Flag("isDefault"), ours,
                Text("ftpHost"), t["ftpPort"] is JsonValue p && p.TryGetValue<int>(out var port) ? port : null, null, Text("ftpDirectory"), null, Text("ftpUsername"), null,
                Flag("hasFtpPassword"), false, Text("ftpCertificate"), Count(t), Schedules(t), FtpEncryption.Normalize(Text("ftpEncryption"))),
            _ => new BackupTarget(id, name, kind.Value, Flag("isDefault"), ours,
                null, null, null, null, Text("resticRepository"), null, null,
                Flag("hasResticPassword"), false, null, Count(t), Schedules(t)),
        };
    }

    private static int Count(JsonObject t) => t["backupCount"]?.GetValue<int>() ?? 0;

    private static IReadOnlyList<string> Schedules(JsonObject t)
        => (t["schedules"] as JsonArray)?.Select(s => s?.GetValue<string>()).Where(s => !string.IsNullOrEmpty(s)).Select(s => s!).ToList() ?? [];

    /// <summary>The reason of an engine error without the engine's name and the HTTP status ("… answered HTTP 409: the reason").</summary>
    public static string Reason(InvalidOperationException ex)
    {
        var message = ex.Message;
        var marker = message.IndexOf("answered HTTP ", StringComparison.Ordinal);
        if (marker >= 0 && message.IndexOf(": ", marker, StringComparison.Ordinal) is var colon and > 0)
        {
            return message[(colon + 2)..].Trim();
        }

        return message.Replace("MatDock", "The backup engine", StringComparison.Ordinal);
    }
}
