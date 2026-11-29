using System.Text.Json.Nodes;
using MatOS.Core.Backups;
using MatOS.Core.Engines;

namespace MatOS.Tests;

/// <summary>
/// The backup targets: what the engine lists becomes a target in MatOS's words (never a secret), the form becomes the engine's body (a blank secret is
/// left out so the stored one stays), the form is checked before it is sent, and an engine error comes back as its plain reason.
/// </summary>
public class BackupTargetTests
{
    private static JsonObject Listed(string json) => JsonNode.Parse(json)!.AsObject();

    [Fact]
    public void An_sftp_target_is_read_with_its_address_and_without_secrets()
    {
        var target = BackupTargetService.Parse(Listed("""
            {"id":4,"name":"Box","type":"sftp","isDefault":true,"managedBy":"matos","sftpHost":"box.local","sftpPort":2222,"sftpDirectory":"/backups",
             "sftpUsername":"backup","hasSftpPassword":false,"hasSftpPrivateKey":true,"sftpHostKey":"SHA256:abc","backupCount":3,"schedules":["Nightly"]}
            """))!;

        Assert.Equal((4L, "Box", BackupTargetKind.Sftp, true, true), (target.Id, target.Name, target.Kind, target.IsDefault, target.Ours));
        Assert.Equal("sftp://backup@box.local:2222/backups", target.Address);
        Assert.Equal((false, true, "SHA256:abc", 3), (target.HasPassword, target.HasPrivateKey, target.HostKey, target.BackupCount));
        Assert.Equal(["Nightly"], target.Schedules);
    }

    [Fact]
    public void A_target_of_someone_else_is_not_ours_and_an_unknown_kind_is_left_out()
    {
        var share = BackupTargetService.Parse(Listed("""{"id":1,"name":"NAS","type":"smb","managedBy":null,"smbHost":"nas","smbShare":"backups","smbDirectory":"a/b","hasSmbPassword":true}"""))!;
        Assert.False(share.Ours);
        Assert.Equal(@"\\nas\backups\a\b", share.Address);
        Assert.True(share.HasPassword);

        Assert.True(BackupTargetService.Parse(Listed("""{"id":2,"name":"Old","type":"webdav","managedBy":"mattiverse","webDavUrl":"https://x/dav"}"""))!.Ours);
        Assert.Null(BackupTargetService.Parse(Listed("""{"id":3,"name":"x","type":"tape"}""")));
    }

    [Fact]
    public void The_body_has_only_the_fields_of_its_kind_and_no_blank_secret()
    {
        var body = BackupTargetService.ToBody(new BackupTargetInput
        {
            Name = " Box ", Kind = BackupTargetKind.Sftp, Host = " box ", Port = 22, Folder = "", Username = "u", Password = "", PrivateKey = "KEY", Url = "ignored",
        });

        Assert.Equal("Box", body["name"]!.GetValue<string>());
        Assert.Equal("sftp", body["type"]!.GetValue<string>());
        Assert.Equal("box", body["sftpHost"]!.GetValue<string>());
        Assert.Null(body["sftpDirectory"]);
        Assert.False(body.ContainsKey("sftpPassword"));
        Assert.Equal("KEY\n", body["sftpPrivateKey"]!.GetValue<string>());
        Assert.False(body.ContainsKey("webDavUrl"));

        var dav = BackupTargetService.ToBody(new BackupTargetInput { Name = "Dav", Kind = BackupTargetKind.WebDav, Url = "https://x/dav", Password = "pw" });
        Assert.Equal("pw", dav["webDavPassword"]!.GetValue<string>());
        Assert.False(dav.ContainsKey("sftpHost"));
    }

    [Theory]
    [InlineData(BackupTargetKind.Sftp, null, null, "u", "p", null, false, "server's name")]
    [InlineData(BackupTargetKind.Sftp, "sftp://box", null, "u", "p", null, false, "without sftp://")]
    [InlineData(BackupTargetKind.Sftp, "box", null, "", "p", null, false, "user name")]
    [InlineData(BackupTargetKind.Sftp, "box", null, "u", null, null, false, "password or a private key")]
    [InlineData(BackupTargetKind.WebDav, null, "ftp://x", null, null, null, false, "WebDAV folder")]
    [InlineData(BackupTargetKind.WebDav, null, "https://me:pw@x/dav", null, null, null, false, "into their fields")]
    [InlineData(BackupTargetKind.Smb, "nas", null, null, null, null, false, "name of the share")]
    [InlineData(BackupTargetKind.Restic, null, null, null, null, null, false, "outside MatOS")]
    public void A_form_that_cannot_work_says_why(BackupTargetKind kind, string? host, string? url, string? user, string? password, string? share, bool isEdit, string expected)
    {
        var input = new BackupTargetInput { Name = "x", Kind = kind, Host = host, Url = url, Username = user, Password = password, Share = share };
        Assert.Contains(expected, BackupTargetService.Validate(input, hasStoredSecret: false, isEdit));
    }

    [Fact]
    public void An_edit_may_keep_the_stored_secret()
    {
        var input = new BackupTargetInput { Name = "x", Kind = BackupTargetKind.Sftp, Host = "box", Username = "u" };
        Assert.NotNull(BackupTargetService.Validate(input, hasStoredSecret: false, isEdit: false));
        Assert.Null(BackupTargetService.Validate(input, hasStoredSecret: false, isEdit: true));
        Assert.Null(BackupTargetService.Validate(new BackupTargetInput { Name = "x", Kind = BackupTargetKind.Smb, Host = "nas", Share = "b" }, false, false));
    }

    [Fact]
    public void An_engine_error_comes_back_as_its_reason()
    {
        Assert.Equal("Target is still used by 2 backup(s) - delete those first.",
            BackupTargetService.Reason(new InvalidOperationException("MatDock answered HTTP 409: Target is still used by 2 backup(s) - delete those first.")));
        Assert.Equal("The backup engine is not reachable: refused",
            BackupTargetService.Reason(new InvalidOperationException("MatDock is not reachable: refused")));
    }

    [Theory]
    [InlineData(null, null, true)]
    [InlineData("", null, true)]
    [InlineData("0", null, false)]
    [InlineData("7", 7L, false)]
    [InlineData("nonsense", null, false)]
    public void The_choice_of_a_form_is_where_the_backup_goes(string? value, long? id, bool useDefault)
        => Assert.Equal(new BackupDestination(id, useDefault), BackupDestination.Parse(value));

    [Fact]
    public void An_ftp_target_is_read_with_its_encryption_and_pinned_certificate()
    {
        var ftp = BackupTargetService.Parse(Listed("""
            {"id":6,"name":"Box","type":"ftp","managedBy":"matos","ftpHost":"nas","ftpPort":2121,"ftpDirectory":"/backups","ftpUsername":"b","hasFtpPassword":true,
             "ftpEncryption":"explicit","ftpCertificate":"SHA256:cert","backupCount":1}
            """))!;
        Assert.Equal((BackupTargetKind.Ftp, true, "SHA256:cert", "explicit"), (ftp.Kind, ftp.HasPassword, ftp.HostKey, ftp.Encryption));
        Assert.Equal("ftps://b@nas:2121/backups", ftp.Address);
        Assert.Equal("ftp://nas/", BackupTargetService.Parse(Listed("""{"id":7,"name":"Plain","type":"ftp","ftpHost":"nas","ftpEncryption":"none"}"""))!.Address);
    }

    [Fact]
    public void The_ftp_body_has_its_fields_and_keeps_a_blank_password()
    {
        var body = BackupTargetService.ToBody(new BackupTargetInput { Name = "F", Kind = BackupTargetKind.Ftp, Host = " nas ", Folder = "b", Username = "u", Encryption = "weird", ResetHostKey = true });
        Assert.Equal(("ftp", "nas", "explicit", true), (body["type"]!.GetValue<string>(), body["ftpHost"]!.GetValue<string>(), body["ftpEncryption"]!.GetValue<string>(), body["resetFtpCertificate"]!.GetValue<bool>()));
        Assert.False(body.ContainsKey("ftpPassword"));
        Assert.Equal("pw", BackupTargetService.ToBody(new BackupTargetInput { Name = "F", Kind = BackupTargetKind.Ftp, Host = "nas", Password = "pw" })["ftpPassword"]!.GetValue<string>());

        Assert.Null(BackupTargetService.Validate(new BackupTargetInput { Name = "F", Kind = BackupTargetKind.Ftp, Host = "nas" }, false, false)); // anonymous
        Assert.NotNull(BackupTargetService.Validate(new BackupTargetInput { Name = "F", Kind = BackupTargetKind.Ftp, Host = "ftp://nas" }, false, false));
        Assert.NotNull(BackupTargetService.Validate(new BackupTargetInput { Name = "F", Kind = BackupTargetKind.Ftp, Host = "nas", Username = "u" }, false, false));
        Assert.Null(BackupTargetService.Validate(new BackupTargetInput { Name = "F", Kind = BackupTargetKind.Ftp, Host = "nas", Username = "u" }, false, true));
    }

    [Fact]
    public void An_s3_target_is_a_restic_repository_of_matos_on_s3()
    {
        var body = BackupTargetService.ToBody(new BackupTargetInput
        {
            Name = "S3", Kind = BackupTargetKind.S3, Url = "https://s3.example.com/", Share = "bucket", Folder = "/matos/", Username = "AKIA", Password = "secret", RepositoryPassword = "long password",
        });
        Assert.Equal(("restic", "s3:https://s3.example.com/bucket/matos"), (body["type"]!.GetValue<string>(), body["resticRepository"]!.GetValue<string>()));
        Assert.Equal("AWS_ACCESS_KEY_ID=AKIA\nAWS_SECRET_ACCESS_KEY=secret", body["resticEnv"]!.GetValue<string>());
        Assert.Equal("long password", body["resticPassword"]!.GetValue<string>());

        var kept = BackupTargetService.ToBody(new BackupTargetInput { Name = "S3", Kind = BackupTargetKind.S3, Url = "http://minio:9000", Share = "b" });
        Assert.False(kept.ContainsKey("resticEnv"));
        Assert.False(kept.ContainsKey("resticPassword"));

        var read = BackupTargetService.Parse(Listed("""{"id":8,"name":"S3","type":"restic","managedBy":"matos","resticRepository":"s3:http://minio:9000/b/x/y","hasResticPassword":true}"""))!;
        Assert.Equal((BackupTargetKind.S3, "http://minio:9000", "b", "x/y"), (read.Kind, read.Url, read.Share, read.Folder));
        Assert.Equal("http://minio:9000/b/x/y", read.Address);
        Assert.Equal(BackupTargetKind.Restic, BackupTargetService.Parse(Listed("""{"id":9,"name":"B2","type":"restic","managedBy":"matos","resticRepository":"b2:bucket:path"}"""))!.Kind);
        Assert.Equal(BackupTargetKind.Restic, BackupTargetService.Parse(Listed("""{"id":10,"name":"S3","type":"restic","managedBy":null,"resticRepository":"s3:host/b"}"""))!.Kind);
        Assert.Equal(("https://host", "b", (string?)null), BackupTargetService.ParseS3("s3:host/b")!.Value);
    }

    [Theory]
    [InlineData("https://s3.example.com", "bucket", "AKIA", "secret", "long password", false, true)]
    [InlineData("https://s3.example.com/bucket", "bucket", "AKIA", "secret", "long password", false, false)]
    [InlineData("https://s3.example.com", "my bucket", "AKIA", "secret", "long password", false, false)]
    [InlineData("https://s3.example.com", "bucket", "AKIA", "", "long password", false, false)]
    [InlineData("https://s3.example.com", "bucket", "AKIA", "secret", "short", false, false)]
    [InlineData("https://s3.example.com", "bucket", "", "", "", true, true)]
    [InlineData("https://s3.example.com", "bucket", "AKIA", "", "", true, false)]
    public void An_s3_target_needs_its_address_bucket_keys_and_password(string url, string bucket, string key, string secret, string password, bool isEdit, bool ok)
    {
        var input = new BackupTargetInput { Name = "S3", Kind = BackupTargetKind.S3, Url = url, Share = bucket, Username = key, Password = secret, RepositoryPassword = password };
        Assert.Equal(ok, BackupTargetService.Validate(input, false, isEdit) is null);
    }

    [Fact]
    public void A_schedule_keeps_its_target_when_it_is_written_back()
    {
        var body = MatDockClient.ScheduleBodyOf(Listed("""{"name":"n","stack":null,"frequency":"daily","time":"03:00","retention":7,"targetId":5}"""));
        Assert.Equal(5, body["targetId"]!.GetValue<long>());
    }
}
