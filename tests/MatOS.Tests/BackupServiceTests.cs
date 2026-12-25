using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using MatOS.Core;
using MatOS.Core.Apps;
using MatOS.Core.Backups;
using MatOS.Core.Configuration;
using MatOS.Core.Data;
using MatOS.Core.Docker;
using MatOS.Core.Entities;
using MatOS.Core.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MatOS.Tests;

/// <summary>
/// The backups of MatOS's own runner (<see cref="BackupService"/>): a damaged one is found before anything changes, a restore that fails half way goes back
/// (<see cref="VolumeSwap"/>), and one that MatOS was stopped in is settled at the next start.
/// </summary>
public class BackupServiceTests
{
    [Fact]
    public async Task A_backup_keeps_the_checksum_of_every_archive_and_a_restore_exchanges_every_volume_before_the_old_data_goes()
    {
        await using var h = await Harness.StartAsync();
        var backup = await h.BackUpAsync();
        Assert.Contains("\"sha256\"", await File.ReadAllTextAsync(Path.Combine(h.Backups.FolderOf(backup), BackupManifest.FileName)));

        await h.Backups.RestoreAsync(backup.Id, backupCurrentFirst: false, _ => { });

        Assert.Equal(["stage db", "stage files", "down", "swap db", "swap files", "finish db", "finish files", "up"], h.Cli.Steps);
        Assert.False(File.Exists(h.Marker));
        Assert.Equal(AppLifecycle.Installed, (await h.AppAsync()).Lifecycle);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task A_damaged_archive_is_found_before_anything_changes(bool cut, bool withChecksum)
    {
        await using var h = await Harness.StartAsync();
        var backup = await h.BackUpAsync();
        var folder = h.Backups.FolderOf(backup);
        var file = Path.Combine(folder, "volumes", "files.tar.gz");
        var bytes = await File.ReadAllBytesAsync(file);
        bytes[^12] ^= 1;
        await File.WriteAllBytesAsync(file, cut ? bytes[..^20] : bytes);
        if (!withChecksum)
        {
            // As an older MatOS wrote it: gzip's own checksum is what is left.
            var manifest = Path.Combine(folder, BackupManifest.FileName);
            await File.WriteAllTextAsync(manifest, System.Text.RegularExpressions.Regex.Replace(await File.ReadAllTextAsync(manifest), "\"(sha256|sizeBytes)\": [^,\\n]*,?", string.Empty).Replace("tar.gz\",", "tar.gz\""));
        }

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => h.Backups.RestoreAsync(backup.Id, backupCurrentFirst: false, _ => { }));

        Assert.Contains("is damaged", error.Message);
        Assert.Empty(h.Cli.Steps);
    }

    [Fact]
    public async Task A_restore_that_fails_at_the_second_volume_goes_back_and_the_app_runs_as_before()
    {
        await using var h = await Harness.StartAsync();
        var backup = await h.BackUpAsync();
        await h.Files.WriteAsync(new StackSpec(h.Project, "shop", "services: {today: {}}", "A=today"));
        h.Cli.Fail = "swap files";

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => h.Backups.RestoreAsync(backup.Id, backupCurrentFirst: false, _ => { }));

        Assert.Contains("Nothing was changed", error.Message);
        Assert.Equal(["stage db", "stage files", "down", "swap db", "swap files", "stop", "undo db", "undo files", "up"], h.Cli.Steps);
        Assert.Equal("A=today", (await h.Files.ReadAsync("shop", h.Project))!.Env);
        Assert.Equal(AppLifecycle.Installed, (await h.AppAsync()).Lifecycle);
        Assert.False(File.Exists(h.Marker));
    }

    [Fact]
    public async Task What_a_stopped_MatOS_left_is_settled_at_the_next_start()
    {
        await using var h = await Harness.StartAsync();
        var backup = await h.BackUpAsync();
        h.Cli.Fail = "swap files, undo files";
        await Assert.ThrowsAsync<InvalidOperationException>(() => h.Backups.RestoreAsync(backup.Id, backupCurrentFirst: false, _ => { }));
        Assert.True(File.Exists(h.Marker));
        Assert.Equal(AppLifecycle.Failed, (await h.AppAsync()).Lifecycle);
        h.Db.Backups.Add(new Backup { AppSlug = "shop", AppName = "Shop", CatalogId = "shop", Folder = "20261225-000000", Status = BackupStatus.Running });
        await h.Db.SaveChangesAsync();
        h.Cli.Fail = string.Empty;
        h.Cli.Steps.Clear();

        await h.Backups.SettleInterruptedAsync();

        Assert.Equal(["start", "stop", "undo db", "undo files", "up"], h.Cli.Steps);
        Assert.False(File.Exists(h.Marker));
        Assert.Equal(AppLifecycle.Installed, (await h.AppAsync()).Lifecycle);
        Assert.Contains("Interrupted", (await h.Db.Backups.SingleAsync(b => b.Status == BackupStatus.Failed)).Error);
    }

    /// <summary>Docker as far as a backup needs it: two volumes, an archive for each, and what it was asked to do in one word per step.</summary>
    private sealed class FakeDocker() : DockerCli(Options.Create(new MatOSOptions()), NullLogger<DockerCli>.Instance)
    {
        public List<string> Steps { get; } = [];

        public string Fail { get; set; } = string.Empty;

        public override Task<CliResult> RunAsync(IEnumerable<string> args, string? workingDirectory = null, string? stdin = null, CancellationToken ct = default)
        {
            var list = args.ToList();
            return Task.FromResult(list[0] switch
            {
                "volume" when list[1] == "ls" => new CliResult(0, $"{list[3].Split('=')[^1]}_db\n{list[3].Split('=')[^1]}_files\n", string.Empty),
                "run" => Step(list),
                "compose" => Note(list.First(a => a is "start" or "stop" or "up" or "down")),
                _ => new CliResult(0, string.Empty, string.Empty),
            });
        }

        public override Task<int> StreamAsync(IEnumerable<string> args, Action<string> onLine, string? workingDirectory = null, CancellationToken ct = default)
            => Task.FromResult(Note(args.First(a => a is "start" or "stop" or "up" or "down")).ExitCode);

        public override async Task<CliResult> PipeOutAsync(IEnumerable<string> args, Stream destination, CancellationToken ct = default)
        {
            await using var gzip = new GZipStream(destination, CompressionLevel.Fastest, leaveOpen: true);
            await using var tar = new TarWriter(gzip);
            await tar.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, "./n") { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(string.Join(' ', args))) }, ct);
            return new CliResult(0, string.Empty, string.Empty);
        }

        public override async Task<CliResult> PipeInAsync(IEnumerable<string> args, Stream source, CancellationToken ct = default)
        {
            await source.CopyToAsync(Stream.Null, ct);
            return Step(args.ToList());
        }

        private CliResult Step(List<string> args)
        {
            var script = args[^1];
            var what = script.Contains("tar xzf", StringComparison.Ordinal) ? "stage"
                : script.Contains("mkdir \"$O.part\"", StringComparison.Ordinal) ? "swap"
                : script.Contains("rmdir \"$O.part\"", StringComparison.Ordinal) ? "undo" : "finish";
            return Note(what + " " + args.First(a => a.EndsWith(":/to", StringComparison.Ordinal)).Split(':')[0].Split('_')[^1]);
        }

        private CliResult Note(string step)
        {
            Steps.Add(step);
            return Fail.Split(", ").Contains(step) ? new CliResult(1, string.Empty, "simulated failure") : new CliResult(0, string.Empty, string.Empty);
        }
    }

    private sealed class Harness : IAsyncDisposable
    {
        private readonly string _data = Path.Combine(Path.GetTempPath(), "matos-backup-" + Guid.NewGuid().ToString("N"));
        private readonly TestDatabase _database;
        private readonly ServiceProvider _services;
        private readonly AsyncServiceScope _scope;

        private Harness(TestDatabase database, FakeDocker cli)
        {
            _database = database;
            Cli = cli;
            var paths = new AppPaths(_data);
            paths.EnsureCreated();
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddDataProtection();
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
            services.AddSingleton(paths);
            services.AddOptions<MatOSOptions>();
            services.AddScoped<ICurrentUserAccessor, SystemCurrentUserAccessor>();
            services.AddScoped(_ => database.Db);
            services.AddMatOSCore();
            services.AddSingleton<DockerCli>(cli);
            _services = services.BuildServiceProvider();
            _scope = _services.CreateAsyncScope();
        }

        public FakeDocker Cli { get; }

        public MatOSDbContext Db => _database.Db;

        public BackupService Backups => _scope.ServiceProvider.GetRequiredService<BackupService>();

        public ComposeFiles Files => _scope.ServiceProvider.GetRequiredService<ComposeFiles>();

        public string Project => Files.ProjectName("shop");

        public string Marker => Path.Combine(_data, "backups", "shop", RestoreMarker.FileName);

        public static async Task<Harness> StartAsync()
        {
            var h = new Harness(await TestDatabase.CreateAsync(), new FakeDocker());
            h.Db.InstalledApps.Add(new InstalledApp { Slug = "shop", Name = "Shop", CatalogId = "shop", ProjectName = h.Project, Lifecycle = AppLifecycle.Installed });
            await h.Db.SaveChangesAsync();
            await h.Files.WriteAsync(new StackSpec(h.Project, "shop", "services: {}", "A=1"));
            return h;
        }

        public Task<InstalledApp> AppAsync() => Db.InstalledApps.SingleAsync();

        public async Task<Backup> BackUpAsync()
        {
            var backup = await Backups.RunBackupAsync(await AppAsync(), BackupKind.Manual, stopContainers: true, null, _ => { });
            Cli.Steps.Clear();
            return backup;
        }

        public async ValueTask DisposeAsync()
        {
            await _scope.DisposeAsync();
            await _services.DisposeAsync();
            await _database.DisposeAsync();
            Directory.Delete(_data, recursive: true);
        }
    }
}
