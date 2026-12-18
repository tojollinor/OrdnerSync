using System.Text.Json;
using KassenSync.Core.Models;
using KassenSync.Core.Services;

int passed = 0;
var failures = new List<string>();
await Test("Live sync: both directions, fast edits and three local versions", async () =>
{
    using var f = new Fixture();
    f.Job.Options!.LiveSync = true;
    f.Job.Options.BackupBeforeReplace = false;
    f.Job.AllowedExtensions = new() { ".layout" };
    const string file = "keyboard.layout";
    f.WriteA(file, "v1", 1);
    f.WriteB(file, "v0", 0);
    File.SetLastWriteTimeUtc(f.B(file), DateTime.UtcNow.Date);
    await f.Run();
    Check(File.ReadAllText(f.B(file)) == "v1");
    for (int version = 2; version <= 9; version++)
    {
        if (version % 2 == 0) f.WriteB(file, "v" + version, version);
        else f.WriteA(file, "v" + version, version);
        await f.Run();
        Check(File.ReadAllText(f.A(file)) == "v" + version);
        Check(File.ReadAllText(f.B(file)) == "v" + version);
    }
    f.Restart();
    await f.Run();
    Check((await f.Plan()).Count == 0);
    string[] Versions(string path)
    {
        var files = Directory.GetFiles(path);
        Check(files.All(file => file.EndsWith(".layout.bak", StringComparison.Ordinal)));
        return files.Select(File.ReadAllText).Order().ToArray();
    }
    Check(Versions(f.A(".ordnersync-versionen")).SequenceEqual(new[] { "v3", "v5", "v7" }));
    Check(Versions(f.B(".ordnersync-versionen")).SequenceEqual(new[] { "v4", "v6", "v8" }));
    var backup = (await f.Engine.GetOverviewAsync()).Backups.First(x => x.Side == SyncSide.A);
    var expected = File.ReadAllText(backup.StoragePath);
    await f.Engine.RestoreAsync(backup.Id, f.Settings);
    Check(File.ReadAllText(f.A(file)) == expected);
    Check(Versions(f.A(".ordnersync-versionen")).Length == 3);
});
await Test("Network: encrypted account bound to share and job", () =>
{
    using var rsa = System.Security.Cryptography.RSA.Create(3072);
    var job = new SyncJob { TargetFolder = @"\\server\share\folder", Options = new() };
    var user = @"server\user";
    job.Options.NetworkSecret = NetworkAccess.Encrypt(job, user, "Test-Passwort", Convert.ToBase64String(rsa.ExportSubjectPublicKeyInfo()));
    Check(!JsonSerializer.Serialize(job).Contains("Test-Passwort"));
    var clear = rsa.Decrypt(Convert.FromBase64String(job.Options.NetworkSecret), System.Security.Cryptography.RSAEncryptionPadding.OaepSHA256);
    Check(clear[..32].SequenceEqual(NetworkAccess.Binding(job,user)));
    Check(System.Text.Encoding.UTF8.GetString(clear[32..]) == "Test-Passwort");
    job.TargetFolder = @"\\other\share";
    Check(!clear[..32].SequenceEqual(NetworkAccess.Binding(job,user)));
    return Task.CompletedTask;
});
await Test("Network: interrupted session retries on next run", async () =>
{
    using var f = new Fixture();
    f.Engine.Dispose();
    int calls = 0;
    f.Engine = new SyncEngine(f.Data)
    {
        RunAsJob = (_, run) => ++calls == 1 ? throw new IOException("Offline") : run()
    };
    f.Auto();
    f.WriteA("x.txt", "retry");
    await f.Run();
    Check(!File.Exists(f.B("x.txt")));
    await f.Run();
    Check(File.ReadAllText(f.B("x.txt")) == "retry");
});
if (OperatingSystem.IsWindows())
{
    foreach (var target in new[] { @"Z:\", @"\\server\share", @"\\server\share\", @"\\server\share\folder" })
    {
        var job = new SyncJob { Name = "Root", SourceFolder = @"C:\Input", TargetFolder = target };
        var settings = new AppSettings { Jobs = new() { job } };
        AppSettingsValidator.Validate(settings);
        AppSettingsValidator.Validate(settings);
        Check(job.TargetFolder == Path.TrimEndingDirectorySeparator(target));
        Check(new TargetPathService().GetTargetRoot(job, SyncSide.A) == job.TargetFolder);
    }
}
async Task Test(string name, Func<Task> test)
{
    try { await test().WaitAsync(TimeSpan.FromSeconds(30)); passed++; Console.WriteLine("PASS " + name); }
    catch (Exception ex) { failures.Add(name + ": " + ex); Console.WriteLine("FAIL " + name + ": " + ex.Message); }
}
static void Check(bool condition, string message = "Assertion failed") { if (!condition) throw new Exception(message); }
static async Task Throws(Func<Task> work) { try { await work(); } catch { return; } throw new Exception("Expected failure"); }
FileSnapshot Snap(string hash, int seconds = 0) => new(10, DateTime.UtcNow.Date.AddSeconds(seconds).Ticks, hash);
SyncJob PolicyJob() => new() { Mode = SyncMode.Bidirectional, Options = new() { AskOnFirstSync = false } };
await Test("Policy: missing-only never replaces", () =>
{
    var j = PolicyJob(); j.Options!.Replacement = ReplacementMode.MissingOnly;
    Check(SyncPolicy.Decide(j,"x",Snap("a"),Snap("b"),Snap("old"),Snap("old")).Action == PlanAction.None); return Task.CompletedTask;
});
await Test("Policy: first sync asks independently", () =>
{
    var j = PolicyJob(); j.Options!.AskOnFirstSync = true;
    Check(SyncPolicy.Decide(j,"x",Snap("a"),Snap("b"),null,null).Action == PlanAction.Conflict); return Task.CompletedTask;
});
foreach (var (preference,expected) in new[] { (VersionPreference.Newer,PlanAction.CopyAToB),(VersionPreference.Older,PlanAction.CopyBToA),(VersionPreference.SideA,PlanAction.CopyAToB),(VersionPreference.SideB,PlanAction.CopyBToA),(VersionPreference.Both,PlanAction.KeepBoth) })
await Test("Policy: version " + preference, () =>
{
    var j = PolicyJob(); j.Options!.Version = preference;
    Check(SyncPolicy.Decide(j,"x",Snap("new",20),Snap("old",0),Snap("old",0),Snap("old",0)).Action == expected); return Task.CompletedTask;
});
await Test("Policy: same content does not copy", () =>
{
    var j = PolicyJob(); Check(SyncPolicy.Decide(j,"x",Snap("a",20),Snap("a",0),null,null).Action == PlanAction.None);
    j.Options!.Timestamps = TimestampHandling.Newer;
    Check(SyncPolicy.Decide(j,"x",Snap("a",20),Snap("a",0),null,null).Action == PlanAction.TimestampB); return Task.CompletedTask;
});
await Test("Policy: newer keeps both within tolerance", () =>
{
    var j = PolicyJob(); j.Options!.Conflict = ConflictHandling.Newer;
    Check(SyncPolicy.Decide(j,"x",Snap("a",1),Snap("b",0),Snap("old"),Snap("old")).Action == PlanAction.KeepBoth); return Task.CompletedTask;
});
await Test("Policy: edit survives deletion", () =>
{
    var j = PolicyJob(); j.PropagateDeletes = true;
    Check(SyncPolicy.Decide(j,"x",null,Snap("b"),Snap("a"),Snap("a")).Action == PlanAction.CopyBToA);
    Check(SyncPolicy.Decide(j,"x",Snap("b"),null,Snap("a"),Snap("a")).Action == PlanAction.CopyAToB);
    return Task.CompletedTask;
});
foreach (var mode in Enum.GetValues<ConflictCopyMode>())
await Test("Engine: default conflict copy " + mode, async () =>
{
    using var f = new Fixture();
    f.Auto();
    f.Job.Options!.ConflictCopy = mode;
    await f.Common();
    f.WriteA("x.txt","left");
    f.WriteB("x.txt","right");
    await f.Run();
    await f.Run();
    foreach (var root in new[] { f.Job.SourceFolder, f.Job.TargetFolder })
    {
        var original = Path.Combine(root,"x.txt");
        Check(File.ReadAllText(original) == "left");
        var copy = Directory.GetFiles(root,"*",SearchOption.AllDirectories).Single(path => path != original);
        Check(File.ReadAllText(copy) == "right");
        Check(mode switch
        {
            ConflictCopyMode.Subfolder => Path.GetRelativePath(root,copy).StartsWith(@"Konflikte\B-"),
            ConflictCopyMode.Extension => copy.EndsWith(".conflict"),
            _ => copy.Contains(".conflict-B-")
        });
    }
});
await Test("Policy: one-way never copies target back", () =>
{
    var j = PolicyJob(); j.Mode = SyncMode.OneWay; j.Options!.Version = VersionPreference.SideB;
    Check(SyncPolicy.Decide(j,"x",Snap("a"),Snap("b"),Snap("a"),Snap("b")).Action == PlanAction.None); return Task.CompletedTask;
});
await Test("Policy: longest subfolder rule wins", () =>
{
    var j = PolicyJob(); j.Options!.FolderRules = new() { new() { Folder="docs",Replacement=ReplacementMode.Replace,Mode=SyncMode.Bidirectional },new() { Folder="docs/archive",Replacement=ReplacementMode.MissingOnly } };
    Check(SyncPolicy.Decide(j,"docs/archive/x",Snap("a"),Snap("b"),Snap("a"),Snap("a")).Action == PlanAction.None); return Task.CompletedTask;
});
await Test("Engine: preview, approve and persist", async () =>
{
    using var f = new Fixture(); f.WriteA("x.txt","hello"); await f.Run(); Check(!File.Exists(f.B("x.txt")));
    var plan = await f.Plan(); Check(plan.Single().Action == PlanAction.CopyAToB);
    await f.Engine.ApproveAsync(plan.Select(x=>x.Token).ToArray()); f.Restart(); await f.Run();
    Check(File.ReadAllText(f.B("x.txt")) == "hello"); Check((await f.Engine.GetHistoryAsync()).Count == 1);
});
await Test("Engine: repeated sync does not duplicate", async () =>
{
    using var f = new Fixture(); f.Auto(); f.WriteA("x.txt","a"); await f.Run(); await f.Run(); Check((await f.Engine.GetHistoryAsync()).Count == 1);
});
await Test("Engine: both sides changed newer with backup", async () =>
{
    using var f = new Fixture(); f.Auto(); await f.Common();
    f.Job.Options!.Conflict = ConflictHandling.Newer;
    f.WriteA("x.txt","left",40); f.WriteB("x.txt","right",20); await f.Run();
    Check(File.ReadAllText(f.B("x.txt")) == "left"); var backups = (await f.Engine.GetOverviewAsync()).Backups;
    Check(backups.Count == 1 && File.ReadAllText(backups[0].StoragePath) == "right");
});
await Test("Engine: silent conflict saves both without replacement", async () =>
{
    using var f = new Fixture(); f.Auto(); await f.Common(); f.Job.Options!.Conflict = ConflictHandling.SilentBackup;
    f.WriteA("x.txt","left"); f.WriteB("x.txt","right"); await f.Run(); await f.Run();
    var view = await f.Engine.GetOverviewAsync(); Check(view.Backups.Count == 2); Check(view.Items.Single().Action == PlanAction.Conflict);
    Check(File.ReadAllText(f.A("x.txt")) == "left" && File.ReadAllText(f.B("x.txt")) == "right");
});
await Test("Engine: manual resolution and keep both", async () =>
{
    using var f = new Fixture(); f.Auto(); f.WriteA("x.txt","left"); f.WriteB("x.txt","right"); await f.Run();
    await f.Resolve(ConflictChoice.Both); await f.Run();
    Check(File.ReadAllText(f.A("x.txt")) == "left" && File.ReadAllText(f.B("x.txt")) == "left");
    Check(Directory.GetFiles(f.Job.SourceFolder,"*.conflict-B-*.txt").Length == 1);
    Check(Directory.GetFiles(f.Job.TargetFolder,"*.conflict-B-*.txt").Length == 1);
});
await Test("Engine: decision rejected after concurrent edit", async () =>
{
    using var f = new Fixture(); f.Auto(); f.WriteA("x.txt","left"); f.WriteB("x.txt","right"); await f.Run();
    var p = (await f.Plan()).Single(); f.WriteB("x.txt","changed-again");
    await Throws(()=>f.Engine.ResolveAsync(new(new[]{p.Token},ConflictChoice.SideA),f.Settings));
    Check(File.ReadAllText(f.B("x.txt")) == "changed-again");
});
await Test("Engine: stale approval cannot replace changed target", async () =>
{
    using var f = new Fixture(); f.Job.Options!.AskOnFirstSync=false; f.Job.Options.FirstSync=VersionPreference.SideA;
    f.WriteA("x.txt","left"); f.WriteB("x.txt","right"); await f.Run();
    await f.Engine.ApproveAsync((await f.Plan()).Select(x=>x.Token).ToArray()); f.WriteB("x.txt","changed"); await f.Run();
    Check(File.ReadAllText(f.B("x.txt")) == "changed");
});
await Test("Engine: identical content timestamp only", async () =>
{
    using var f = new Fixture(); f.Auto(); f.Job.Options!.Timestamps=TimestampHandling.Newer;
    f.WriteA("x.txt","same",50); f.WriteB("x.txt","same",0); await f.Run();
    Check(File.GetLastWriteTimeUtc(f.A("x.txt")) == File.GetLastWriteTimeUtc(f.B("x.txt")));
    Check((await f.Engine.GetOverviewAsync()).Backups.Count == 0);
});
await Test("Engine: backups cannot be synchronized", async () =>
{
    using var f = new Fixture(); f.Auto(); f.WriteA("x.txt.ordnersync-foo.part","unfinished"); f.WriteA(".ordnersync-root-id","marker"); f.WriteA("~$lock.docx","lock");
    await f.Run(); Check(Directory.GetFiles(f.Job.TargetFolder).Length == 0);
});
await Test("Engine: same filenames in different subfolders", async () =>
{
    using var f = new Fixture(); f.Auto(); f.WriteA("one/x.txt","same"); f.WriteA("two/x.txt","same"); await f.Run();
    Check(File.Exists(f.B("one/x.txt")) && File.Exists(f.B("two/x.txt")));
});
await Test("Engine: target offline never propagates deletes", async () =>
{
    using var f = new Fixture(); f.Auto(); await f.Common(); f.Job.PropagateDeletes=true;
    Directory.Move(f.Job.TargetFolder,f.Job.TargetFolder+"-offline"); await f.Run();
    Check(File.Exists(f.A("x.txt"))); Check((await f.Engine.GetOverviewAsync()).Problems.Count > 0);
});
await Test("Engine: deletion requires explicit approval and backup", async () =>
{
    using var f = new Fixture(); f.Auto(); await f.Common(); f.Job.PropagateDeletes=true; File.Delete(f.A("x.txt"));
    await f.Run(); Check(File.Exists(f.B("x.txt"))); var p=(await f.Plan()).Single(); Check(p.Action == PlanAction.DeleteB);
    await f.Engine.ApproveAsync(new[]{p.Token}); await f.Run(); Check(!File.Exists(f.B("x.txt")));
    Check((await f.Engine.GetOverviewAsync()).Backups.Count == 1);
});
await Test("Engine: rename detected without duplicate", async () =>
{
    using var f = new Fixture(); f.Auto(); await f.Common(); File.Move(f.A("x.txt"),f.A("new.txt")); await f.Run();
    Check(!File.Exists(f.B("x.txt")) && File.ReadAllText(f.B("new.txt"))=="common");
    Check((await f.Engine.GetHistoryAsync()).Last().CopyCount == 1);
});
await Test("Engine: mass changes wait for approval", async () =>
{
    using var f = new Fixture(); f.Auto(); f.Job.Options!.MassChangeCount=2; f.WriteA("one.txt","1"); f.WriteA("two.txt","2"); await f.Run();
    Check(Directory.GetFiles(f.Job.TargetFolder).Length == 0);
    await f.Engine.ApproveAsync((await f.Plan()).Select(x=>x.Token).ToArray()); await f.Run(); Check(Directory.GetFiles(f.Job.TargetFolder).Length == 2);
});
await Test("Engine: restore holds automatic replacements", async () =>
{
    using var f = new Fixture(); f.Auto(); await f.Common(); f.Job.Options!.Version=VersionPreference.SideA;
    f.WriteA("x.txt","next"); await f.Run(); var backup=(await f.Engine.GetOverviewAsync()).Backups.First();
    await f.Engine.RestoreAsync(backup.Id,f.Settings); await f.Run();
    Check(File.ReadAllText(f.B("x.txt")) == "common"); Check((await f.Plan()).Single().Action == PlanAction.Conflict);
    f.Restart(); await f.Run(); Check(File.ReadAllText(f.B("x.txt")) == "common");
});
await Test("Engine: backup retention", async () =>
{
    using var f = new Fixture(); f.Auto(); f.Job.Options!.BackupVersions=2; f.Job.Options.Version=VersionPreference.SideA; await f.Common();
    for (int i=0;i<4;i++) { f.WriteA("x.txt","v"+i); await f.Run(); }
    var backups=(await f.Engine.GetOverviewAsync()).Backups; Check(backups.Count==2); Check(backups.All(x=>File.Exists(x.StoragePath)));
});
await Test("Engine: wrong folder identity blocks", async () =>
{
    using var f = new Fixture(); f.Auto(); await f.Engine.BindFoldersAsync(f.Job); f.WriteA("x.txt","a");
    File.WriteAllText(f.B(".ordnersync-root-id"),Guid.NewGuid().ToString()); await f.Run();
    Check(!File.Exists(f.B("x.txt"))); Check((await f.Engine.GetOverviewAsync()).Problems.Count>0);
});
await Test("Engine: corrupt cache recomputes", async () =>
{
    using var f = new Fixture(); f.Auto(); f.WriteA("x.txt","a"); await f.Run(); f.Engine.Dispose();
    File.WriteAllText(Path.Combine(f.Data,"hash-cache.json"),"{bad"); f.Engine=new SyncEngine(f.Data); f.WriteA("y.txt","b"); await f.Run(); Check(File.Exists(f.B("y.txt")));
});
await Test("Engine: corrupt journal fails closed", async () =>
{
    using var f = new Fixture(); f.Auto(); f.WriteA("x.txt","a"); f.Engine.Dispose();
    File.WriteAllText(Path.Combine(f.Data,"sync-journal.json"),"{bad"); f.Engine=new SyncEngine(f.Data);
    await Throws(()=>f.Run()); Check(!File.Exists(f.B("x.txt")));
});
await Test("Engine: full verification detects same size and date changes", async () =>
{
    using var f = new Fixture(); f.Auto(); await f.Common();
    var old=File.GetLastWriteTimeUtc(f.A("x.txt")); File.WriteAllText(f.A("x.txt"),"UPDATE"); File.SetLastWriteTimeUtc(f.A("x.txt"),old);
    f.Job.Options!.Version=VersionPreference.SideA; await f.Engine.RunAsync(f.Settings,true,true);
    Check(File.ReadAllText(f.B("x.txt"))=="UPDATE");
});
await Test("Engine: locked file waits without replacement", async () =>
{
    using var f = new Fixture(); f.Auto(); await f.Common(); f.WriteA("x.txt","changed");
    using var held = new FileStream(f.A("x.txt"),FileMode.Open,FileAccess.Write,FileShare.None); await f.Run();
    Check(File.ReadAllText(f.B("x.txt"))=="common"); Check((await f.Engine.GetOverviewAsync()).Problems.Count>0);
});
await Test("Settings: overlapping jobs rejected", () =>
{
    using var f = new Fixture(); var other=DurableJson.Clone(f.Job); other.Id=Guid.NewGuid().ToString(); other.Name="Other";
    bool rejected=false; try { AppSettingsValidator.Validate(new(){Jobs=new(){f.Job,other}}); } catch { rejected=true; } Check(rejected); return Task.CompletedTask;
});
await Test("Settings: legacy migration retains replacement and filters", () =>
{
    var settings = new AppSettings { Jobs=new(){new SyncJob { Mode=SyncMode.OneWay, Options=null }} };
    SettingsMigration.Normalize(settings); var o=settings.Jobs[0].Options!;
    Check(!o.PreviewRequired && !o.BackupBeforeReplace && o.Version==VersionPreference.SideA && !o.AskOnFirstSync && o.ExcludePatterns==""); return Task.CompletedTask;
});
await Test("Migration: changed side and common baseline retained", async () =>
{
    using var f = new Fixture(); f.Job.Options=SyncOptions.Legacy(f.Job);
    f.WriteA("x.txt","common"); f.WriteB("x.txt","common");
    var hash = await new FileHashService().ComputeSha256Async(f.A("x.txt"));
    var database = new IndexDatabase(Path.Combine(f.Data,"legacy.db")); await database.InitializeAsync();
    await database.SetSyncBaselineAsync(f.Job.Id,"x.txt",hash);
    await f.Engine.ImportLegacyAsync(database,f.Settings);
    f.WriteB("x.txt","changed-on-B"); await f.Run();
    Check(File.ReadAllText(f.A("x.txt"))=="changed-on-B");
});
await Test("Migration: legacy missing counterpart stays missing", async () =>
{
    using var f = new Fixture(); f.Job.Options=SyncOptions.Legacy(f.Job);
    f.WriteA("x.txt","common"); f.WriteB("x.txt","common"); await f.Run();
    File.Delete(f.B("x.txt")); await f.Run(); Check(!File.Exists(f.B("x.txt")));
});
await Test("Engine: required backup failure prevents replacement", async () =>
{
    using var f = new Fixture(); f.Auto(); await f.Common(); f.Job.Options!.Version=VersionPreference.SideA;
    Directory.CreateDirectory(Path.Combine(f.Data,"Backups")); File.WriteAllText(Path.Combine(f.Data,"Backups",f.Job.Id),"blocked");
    f.WriteA("x.txt","new-version"); await f.Run(); Check(File.ReadAllText(f.B("x.txt"))=="common");
    Check((await f.Plan()).Single().Status.Contains("Versuch") || (await f.Plan()).Single().Status.Contains("Fehler"));
});
await Test("Engine: cancellation never installs partial content", async () =>
{
    using var f = new Fixture(); f.Auto(); f.Job.Options!.SpeedLimitKiB=16; f.WriteA("x.txt",new string('x',65536));
    using var cancel = new CancellationTokenSource(200); await Throws(()=>f.Engine.RunAsync(f.Settings,true,ct:cancel.Token));
    Check(!File.Exists(f.B("x.txt"))); Check(Directory.GetFiles(f.Job.TargetFolder,"*.part").Length==0);
    f.Job.Options.SpeedLimitKiB=0; f.Restart(); await f.Run(); Check(new FileInfo(f.B("x.txt")).Length==65536);
});
await Test("Engine: target edits during copying survive", async () =>
{
    using var f = new Fixture(); f.Auto(); await f.Common(); f.Job.Options!.Version=VersionPreference.SideA;
    f.Job.Options.SpeedLimitKiB=16; f.WriteA("x.txt",new string('x',32768));
    var running=f.Run(); await Task.Delay(300); f.WriteB("x.txt","manual-concurrent-edit"); await running;
    Check(File.ReadAllText(f.B("x.txt"))=="manual-concurrent-edit");
});
await Test("Engine: schedule defers automatic transfers", async () =>
{
    using var f = new Fixture(); f.Auto(); f.WriteA("x.txt","x");
    f.Job.Options!.StartHour=(DateTime.Now.Hour+2)%24; f.Job.Options.EndHour=(DateTime.Now.Hour+3)%24;
    await f.Run(); Check(!File.Exists(f.B("x.txt"))); Check((await f.Plan()).Single().Status.Contains("Zeitfenster"));
});
await Test("Engine: recovered staging file is removed before retry", async () =>
{
    using var f = new Fixture(); f.Auto(); f.WriteA("x.txt","x"); await f.Run(); f.Engine.Dispose();
    var path=f.B("x.txt.ordnersync-"+Guid.NewGuid().ToString("N")+".part"); File.WriteAllText(path,"partial");
    var journalPath=Path.Combine(f.Data,"sync-journal.json"); var journal=DurableJson.Load(journalPath,()=>new SyncJournal());
    journal.Staging.Add(path); DurableJson.Save(journalPath,journal); f.Engine=new(f.Data); await f.Run();
    Check(!File.Exists(path) && File.ReadAllText(f.B("x.txt"))=="x");
});
await Test("Engine: changed job rules invalidate conflict choice", async () =>
{
    using var f = new Fixture(); f.Auto(); f.WriteA("x.txt","left"); f.WriteB("x.txt","right"); await f.Run();
    var token=(await f.Plan()).Single().Token; f.Job.Options!.Replacement=ReplacementMode.MissingOnly;
    await Throws(()=>f.Engine.ResolveAsync(new(new[]{token},ConflictChoice.SideA),f.Settings));
});
await Test("Engine: damaged backup cannot be restored", async () =>
{
    using var f = new Fixture(); f.Auto(); await f.Common(); f.Job.Options!.Version=VersionPreference.SideA; f.WriteA("x.txt","next"); await f.Run();
    var backup=(await f.Engine.GetOverviewAsync()).Backups.First(); File.WriteAllText(backup.StoragePath,"corrupt");
    await Throws(()=>f.Engine.RestoreAsync(backup.Id,f.Settings)); Check(File.ReadAllText(f.B("x.txt"))=="next");
});
await Test("Recovery: interrupted rename commit restores original before planning", async () =>
{
    using var f = new Fixture(); f.Auto(); await f.Common(); f.Engine.Dispose();
    var journalPath=Path.Combine(f.Data,"sync-journal.json"); var journal=DurableJson.Load(journalPath,()=>new SyncJournal());
    var previous=journal.Jobs[f.Job.Id].BaselineB["x.txt"];
    var temp=f.B("x.txt.ordnersync-"+Guid.NewGuid().ToString("N")+".part");
    var recovery=f.B("x.txt.ordnersync-"+Guid.NewGuid().ToString("N")+".recovery");
    File.WriteAllText(temp,"replacement"); File.Move(f.B("x.txt"),recovery);
    var replacement=new FileSnapshot(11,File.GetLastWriteTimeUtc(temp).Ticks,await new FileHashService().ComputeSha256Async(temp));
    journal.PendingSwaps.Add(new(f.Job.Id,f.B("x.txt"),temp,recovery,previous,replacement)); journal.Staging.Add(temp); DurableJson.Save(journalPath,journal);
    f.Engine=new(f.Data); await f.Engine.RunAsync(f.Settings,false);
    Check(File.ReadAllText(f.B("x.txt"))=="common" && !File.Exists(recovery) && !File.Exists(temp));
});
await Test("Recovery: unknown concurrent version and old version both survive", async () =>
{
    using var f = new Fixture(); f.Auto(); await f.Common(); f.Engine.Dispose();
    var journalPath=Path.Combine(f.Data,"sync-journal.json"); var journal=DurableJson.Load(journalPath,()=>new SyncJournal());
    var previous=journal.Jobs[f.Job.Id].BaselineB["x.txt"];
    var temp=f.B("x.txt.ordnersync-"+Guid.NewGuid().ToString("N")+".part");
    var recovery=f.B("x.txt.ordnersync-"+Guid.NewGuid().ToString("N")+".recovery");
    File.Move(f.B("x.txt"),recovery); File.WriteAllText(f.B("x.txt"),"unexpected-concurrent-version");
    journal.PendingSwaps.Add(new(f.Job.Id,f.B("x.txt"),temp,recovery,previous,new(1,1,"different"))); DurableJson.Save(journalPath,journal);
    f.Engine=new(f.Data); await f.Run();
    Check(File.ReadAllText(f.B("x.txt"))=="unexpected-concurrent-version" && File.ReadAllText(recovery)=="common");
    Check((await f.Engine.GetOverviewAsync()).Problems.Count>0);
});
Console.WriteLine($"\n{passed} passed, {failures.Count} failed");
foreach (var failure in failures) Console.WriteLine(failure);
return failures.Count==0 ? 0 : 1;

sealed class Fixture : IDisposable
{
    public string Root { get; } = Path.Combine(Directory.GetCurrentDirectory(),".tools","test-data",Guid.NewGuid().ToString("N"));
    public string Data => Path.Combine(Root,"state");
    public SyncJob Job { get; }
    public AppSettings Settings => new(){Jobs=new(){Job}};
    public SyncEngine Engine { get; set; }
    public Fixture()
    {
        Job=new(){Name="Test",SourceFolder=Path.Combine(Root,"A"),TargetFolder=Path.Combine(Root,"B"),Mode=SyncMode.Bidirectional,Options=new()};
        Directory.CreateDirectory(Job.SourceFolder); Directory.CreateDirectory(Job.TargetFolder); Engine=new(Data);
    }
    public string A(string path)=>Path.Combine(Job.SourceFolder,path);
    public string B(string path)=>Path.Combine(Job.TargetFolder,path);
    public void WriteA(string path,string content,int seconds=0)=>Write(A(path),content,seconds);
    public void WriteB(string path,string content,int seconds=0)=>Write(B(path),content,seconds);
    private void Write(string path,string content,int seconds) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path,content); File.SetLastWriteTimeUtc(path,seconds == 0 ? DateTime.UtcNow : DateTime.UtcNow.Date.AddSeconds(seconds)); }
    public void Auto() { Job.Options!.PreviewRequired=false; }
    public Task Run()=>Engine.RunAsync(Settings,true);
    public async Task<IReadOnlyList<SyncPlanItem>> Plan()=>(await Engine.GetOverviewAsync()).Items;
    public async Task Common(){WriteA("x.txt","common"); await Run();}
    public async Task Resolve(ConflictChoice choice)=>await Engine.ResolveAsync(new((await Plan()).Select(x=>x.Token).ToArray(),choice),Settings);
    public void Restart(){Engine.Dispose();Engine=new(Data);}
    public void Dispose()=>Engine.Dispose();
}
