using System.Text;
using System.Text.Json;
using Notepads.Core;
using Notepads.Core.SessionDataModels;
using Notepads.Controls.TextEditor;
using Notepads.Utilities;
using Windows.Storage;

var scenarios = new (string Name, Func<Task> Run)[]
{
    ("Unsaved text, tab order and selection survive restart", async () =>
    {
        var core = new FakeCore { Offset = 31 };
        var first = new FakeEditor(); first.Edit("primeira ação");
        var second = new FakeEditor(); second.Edit("segunda ação");
        core.OpenTextEditors(new ITextEditor[] { first, second }, second.Id);
        using var manager = Manager(core);
        Check(await manager.SaveSessionAsync(), "save");
        var reopened = new FakeCore();
        using var recovered = Manager(reopened);
        Check(await recovered.LoadLastSessionAsync() == 2, "count");
        Check(reopened.Editors[0].GetText() == "primeira ação", "unicode and order");
        Check(reopened.Editors[1].GetText() == "segunda ação", "second text");
        Check(reopened.SelectedId == second.Id && reopened.Offset == 31, "selection and offset");
    }),
    ("An empty untitled tab survives restart", async () =>
    {
        var core = new FakeCore(); core.OpenTextEditors(new[] { new FakeEditor() });
        using var manager = Manager(core);
        Check(await manager.SaveSessionAsync(), "save");
        using var recovered = Manager(new FakeCore());
        Check(await recovered.LoadLastSessionAsync() == 1, "empty tab");
    }),
    ("Keep on last tab survives restart and reopens once", async () =>
    {
        var core = new FakeCore(); var editor = new FakeEditor(); editor.Edit("guardada");
        core.OpenTextEditors(new[] { editor });
        using var manager = Manager(core);
        Check(await manager.ArchiveTextEditorAsync(editor), "keep");
        core.Remove(editor);
        Check(await manager.SaveSessionAsync(), "empty session");
        var reopened = new FakeCore(); using var recovered = Manager(reopened);
        Check(await recovered.LoadLastSessionAsync() == 0, "no open tabs");
        Check(recovered.GetArchivedNotes().Count == 1, "archive retained");
        Check(await recovered.RestoreArchivedTextEditorAsync(editor.Id), "restore");
        Check(reopened.Editors.Single().GetText() == "guardada", "content");
        Check(recovered.GetArchivedNotes().Count == 0, "archive removed");
    }),
    ("Explicit deletion removes content and fallback references", async () =>
    {
        var core = new FakeCore(); var editor = new FakeEditor(); editor.Edit("delete test");
        core.OpenTextEditors(new[] { editor });
        using var manager = Manager(core);
        Check(await manager.ArchiveTextEditorAsync(editor), "keep"); core.Remove(editor);
        Check(await manager.PermanentlyDeleteArchivedTextEditorAsync(editor.Id), "delete");
        Check(Directory.GetFiles(BackupPath()).Length == 0, "content purged");
        await File.WriteAllTextAsync(IndexPath(), "{broken");
        using var recovered = Manager(new FakeCore()); await recovered.LoadLastSessionAsync();
        Check(recovered.GetArchivedNotes().Count == 0, "fallback cannot resurrect deletion");
    }),
    ("Index failure preserves previously committed text", async () =>
    {
        var core = new FakeCore(); var editor = new FakeEditor(); editor.Edit("committed");
        core.OpenTextEditors(new[] { editor }); using var manager = Manager(core);
        Check(await manager.SaveSessionAsync(), "initial save");
        editor.Edit("uncommitted"); FileSystemUtility.FailMetadataCommit = true;
        Check(!await manager.SaveSessionAsync(), "injected failure");
        FileSystemUtility.FailMetadataCommit = false;
        var reopened = new FakeCore(); using var recovered = Manager(reopened);
        await recovered.LoadLastSessionAsync();
        Check(reopened.Editors.Single().GetText() == "committed", "old content untouched");
        Check(await manager.SaveSessionAsync(), "retry acquires semaphore");
    }),
    ("Typing during disk write is saved by the next snapshot", async () =>
    {
        var core = new FakeCore(); var editor = new FakeEditor(); editor.Edit("before");
        core.OpenTextEditors(new[] { editor }); using var manager = Manager(core);
        FileSystemUtility.AfterContentWrite = () =>
        {
            FileSystemUtility.AfterContentWrite = null;
            editor.Edit("during write");
            return Task.CompletedTask;
        };
        Check(await manager.SaveSessionAsync(), "first save");
        Check(await manager.SaveSessionAsync(), "second save");
        var reopened = new FakeCore(); using var recovered = Manager(reopened); await recovered.LoadLastSessionAsync();
        Check(reopened.Editors.Single().GetText() == "during write", "fresh content");
    }),
    ("Corrupt current index loads previous content generation", async () =>
    {
        var core = new FakeCore(); var editor = new FakeEditor(); editor.Edit("old revision");
        core.OpenTextEditors(new[] { editor }); using var manager = Manager(core);
        Check(await manager.SaveSessionAsync(), "first");
        editor.Edit("new revision"); Check(await manager.SaveSessionAsync(), "second");
        await File.WriteAllTextAsync(IndexPath(), "invalid json");
        var reopened = new FakeCore(); using var recovered = Manager(reopened); await recovered.LoadLastSessionAsync();
        Check(reopened.Editors.Single().GetText() == "old revision", "matching content retained");
    }),
    ("Version 1 sessions migrate to version 2", async () =>
    {
        var core = new FakeCore(); var editor = new FakeEditor(); editor.Edit("legacy");
        core.OpenTextEditors(new[] { editor }); using var manager = Manager(core); await manager.SaveSessionAsync();
        var saved = JsonSerializer.Deserialize<NotepadsSessionDataV2>(await File.ReadAllTextAsync(IndexPath()));
        await File.WriteAllTextAsync(IndexPath(), JsonSerializer.Serialize(new NotepadsSessionDataV1 { TextEditors = saved.TextEditors }));
        var reopened = new FakeCore(); using var recovered = Manager(reopened); await recovered.LoadLastSessionAsync();
        Check(reopened.Editors.Single().GetText() == "legacy", "legacy recovered");
        Check(await recovered.SaveSessionAsync(), "migration save");
        Check(JsonDocument.Parse(await File.ReadAllTextAsync(IndexPath())).RootElement.GetProperty("Version").GetInt32() == 2, "version");
    }),
    ("Archiving a file preserves its original disk content", async () =>
    {
        string originalPath = Path.Combine(ApplicationData.Current.LocalFolder.Path, "original.txt");
        await File.WriteAllTextAsync(originalPath, "original");
        var core = new FakeCore();
        var editor = new FakeEditor { EditingFile = new StorageFile(originalPath), LastSavedSnapshot = new("original", Encoding.UTF8, LineEnding.Lf) };
        editor.Edit("pending");
        core.OpenTextEditors(new[] { editor }); using var manager = Manager(core);
        Check(await manager.ArchiveTextEditorAsync(editor), "archive"); core.Remove(editor);
        Check(await manager.RestoreArchivedTextEditorAsync(editor.Id), "restore");
        Check(core.Editors.Single().GetText() == "pending", "pending retained");
        Check(await File.ReadAllTextAsync(originalPath) == "original", "external file preserved");
    }),
    ("Disabled saves release the lock and retain archived data", async () =>
    {
        var core = new FakeCore(); var editor = new FakeEditor(); editor.Edit("kept");
        core.OpenTextEditors(new[] { editor }); using var manager = Manager(core);
        Check(await manager.ArchiveTextEditorAsync(editor), "archive"); core.Remove(editor);
        manager.IsBackupEnabled = false; Check(!await manager.SaveSessionAsync(), "disabled");
        manager.IsBackupEnabled = true; Check(await manager.SaveSessionAsync(), "reenabled");
        using var recovered = Manager(new FakeCore()); await recovered.LoadLastSessionAsync();
        Check(recovered.GetArchivedNotes().Count == 1, "retained");
    }),
    ("Concurrent save requests preserve latest text", async () =>
    {
        var core = new FakeCore(); var editor = new FakeEditor(); editor.Edit("latest");
        core.OpenTextEditors(new[] { editor }); using var manager = Manager(core);
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => manager.SaveSessionAsync()));
        Check(results.All(result => result), "all saves");
        var reopened = new FakeCore(); using var recovered = Manager(reopened); await recovered.LoadLastSessionAsync();
        Check(reopened.Editors.Single().GetText() == "latest", "latest retained");
    }),
    ("Disabling while a save waits still releases its semaphore", async () =>
    {
        var core = new FakeCore(); var editor = new FakeEditor(); editor.Edit("blocked write");
        core.OpenTextEditors(new[] { editor }); using var manager = Manager(core);
        var entered = new TaskCompletionSource<bool>();
        var release = new TaskCompletionSource<bool>();
        FileSystemUtility.AfterContentWrite = async () =>
        {
            FileSystemUtility.AfterContentWrite = null;
            entered.SetResult(true);
            await release.Task;
        };
        Task<bool> active = manager.SaveSessionAsync(); await entered.Task;
        Task<bool> waiting = manager.SaveSessionAsync();
        manager.IsBackupEnabled = false; release.SetResult(true);
        Check(await active, "active completed"); Check(!await waiting, "waiting disabled");
        manager.IsBackupEnabled = true;
        Check(await manager.SaveSessionAsync().WaitAsync(TimeSpan.FromSeconds(2)), "lock released");
    }),
    ("Debounce persists after a pause and periodic timer persists continuous edits", async () =>
    {
        var core = new FakeCore(); var editor = new FakeEditor();
        core.OpenTextEditors(new[] { editor }); using var manager = Manager(core);
        manager.StartSessionBackup(); editor.Edit("pause");
        await Task.Delay(2800);
        Check(File.Exists(IndexPath()), "debounce created index");
        for (int i = 0; i < 12; i++)
        {
            editor.Edit("continuous " + i);
            await Task.Delay(500);
        }
        var saved = JsonSerializer.Deserialize<NotepadsSessionDataV2>(await File.ReadAllTextAsync(IndexPath()));
        string content = await File.ReadAllTextAsync(saved.TextEditors.Single().PendingBackupFilePath);
        Check(content.StartsWith("continuous "), "periodic snapshot while debounce kept resetting");
        manager.StopSessionBackup();
    }),
    ("Failed restore retry creates a single tab", async () =>
    {
        var core = new FakeCore(); var editor = new FakeEditor(); editor.Edit("retry");
        core.OpenTextEditors(new[] { editor }); using var manager = Manager(core);
        Check(await manager.ArchiveTextEditorAsync(editor), "archive"); core.Remove(editor);
        FileSystemUtility.FailMetadataCommit = true;
        Check(!await manager.RestoreArchivedTextEditorAsync(editor.Id), "restore commit failed");
        FileSystemUtility.FailMetadataCommit = false;
        Check(await manager.RestoreArchivedTextEditorAsync(editor.Id), "retry");
        Check(core.Editors.Count == 1, "single tab");
    }),
};

int failed = 0;
foreach (var scenario in scenarios)
{
    string root = Path.Combine(Path.GetTempPath(), "Notepads.SessionTests", Guid.NewGuid().ToString("N"));
    ApplicationData.Current.LocalFolder = new StorageFolder(root);
    FileSystemUtility.FailMetadataCommit = false;
    FileSystemUtility.AfterContentWrite = null;
    try { await scenario.Run(); Console.WriteLine("PASS " + scenario.Name); }
    catch (Exception error) { failed++; Console.WriteLine("FAIL " + scenario.Name + "\n" + error); }
    finally { Directory.Delete(root, true); }
}
Console.WriteLine($"{scenarios.Length - failed}/{scenarios.Length} passed");
return failed == 0 ? 0 : 1;

static SessionManager Manager(FakeCore core) => new(core, "BackupFiles", "NotepadsSessionData.json") { IsBackupEnabled = true };
static string IndexPath() => Path.Combine(ApplicationData.Current.LocalFolder.Path, "NotepadsSessionData.json");
static string BackupPath() => Path.Combine(ApplicationData.Current.LocalFolder.Path, "BackupFiles");
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
