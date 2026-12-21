// Test-only adapters execute the production session manager and index writer against
// an isolated real directory. Windows controls and dispatching are simulated here.
using System.Text;
using Notepads.Controls.TextEditor;
using Notepads.Models;
using Notepads.Utilities;

namespace Windows.Storage
{
    public enum CreationCollisionOption { ReplaceExisting, OpenIfExists }
    public enum NameCollisionOption { ReplaceExisting, FailIfExists }
    public sealed class StorageFile
    {
        public string Path { get; private set; }
        public string Name => global::System.IO.Path.GetFileName(Path);
        public StorageFile(string path) { Path = path; }
        public Task RenameAsync(string name, NameCollisionOption option = NameCollisionOption.FailIfExists)
        {
            string destination = global::System.IO.Path.Combine(global::System.IO.Path.GetDirectoryName(Path), name);
            File.Move(Path, destination, option == NameCollisionOption.ReplaceExisting);
            Path = destination;
            return Task.CompletedTask;
        }
        public Task CopyAsync(StorageFolder folder, string name, NameCollisionOption option)
        {
            File.Copy(Path, global::System.IO.Path.Combine(folder.Path, name), option == NameCollisionOption.ReplaceExisting);
            return Task.CompletedTask;
        }
        public Task MoveAndReplaceAsync(StorageFile other)
        {
            if (FileSystemUtility.FailMetadataCommit && other.Name.EndsWith(".json"))
                throw new IOException("Injected index commit failure");
            File.Move(Path, other.Path, true);
            Path = other.Path;
            return Task.CompletedTask;
        }
        public Task DeleteAsync() { File.Delete(Path); return Task.CompletedTask; }
    }
    public sealed class StorageFolder
    {
        public string Path { get; }
        public StorageFolder(string path) { Path = path; Directory.CreateDirectory(path); }
        public Task<StorageFile> CreateFileAsync(string name, CreationCollisionOption option)
        {
            string path = global::System.IO.Path.Combine(Path, name);
            if (option == CreationCollisionOption.ReplaceExisting || !File.Exists(path))
                File.WriteAllText(path, "");
            return Task.FromResult(new StorageFile(path));
        }
        public Task<StorageFile> GetFileAsync(string name)
        {
            string path = global::System.IO.Path.Combine(Path, name);
            if (!File.Exists(path)) throw new FileNotFoundException(path);
            return Task.FromResult(new StorageFile(path));
        }
        public Task<IReadOnlyList<StorageFile>> GetFilesAsync() =>
            Task.FromResult<IReadOnlyList<StorageFile>>(Directory.GetFiles(Path).Select(path => new StorageFile(path)).ToList());
    }
    public sealed class ApplicationData
    {
        public static ApplicationData Current { get; } = new ApplicationData();
        public StorageFolder LocalFolder { get; set; }
    }
}
namespace Windows.Storage.AccessCache
{
    public sealed class AccessEntry { public string Token { get; set; } }
    public sealed class AccessList
    {
        public Dictionary<string, Windows.Storage.StorageFile> Files { get; } = new();
        public IEnumerable<AccessEntry> Entries => Files.Keys.Select(token => new AccessEntry { Token = token }).ToArray();
        public void Remove(string token) => Files.Remove(token);
    }
    public static class StorageApplicationPermissions { public static AccessList FutureAccessList { get; } = new(); }
}
namespace Windows.UI.Core
{
    public enum CoreDispatcherPriority { Low }
    public sealed class CoreDispatcher
    {
        public Task RunAsync(CoreDispatcherPriority priority, Action action) { action(); return Task.CompletedTask; }
    }
}
namespace Windows.UI.Xaml
{
    public sealed class Window
    {
        public static Window Current { get; } = new();
        public Windows.UI.Core.CoreDispatcher Dispatcher { get; } = new();
    }
}
namespace Windows.System
{
    public static class Launcher
    {
        public static Task<bool> LaunchFolderAsync(Windows.Storage.StorageFolder folder) => Task.FromResult(true);
    }
}
namespace Microsoft.Toolkit.Uwp.Helpers
{
    public static class FolderExtensions
    {
        public static Task<bool> FileExistsAsync(this Windows.Storage.StorageFolder folder, string name) =>
            Task.FromResult(File.Exists(Path.Combine(folder.Path, name)));
        public static Task<string> ReadTextFromFileAsync(this Windows.Storage.StorageFolder folder, string name) =>
            File.ReadAllTextAsync(Path.Combine(folder.Path, name));
    }
}
namespace Notepads.Services
{
    public static class LoggingService
    {
        public static void LogInfo(string message, bool consoleOnly = false) { }
        public static void LogError(string message) { }
    }
    public static class AnalyticsService
    {
        public static void TrackEvent(string name, Dictionary<string, string> values) { }
    }
}
namespace Notepads.Utilities
{
    public enum LineEnding { Lf }
    public static class EncodingUtility
    {
        public static Encoding GetEncodingByName(string name) => Encoding.GetEncoding(name ?? "utf-8");
    }
    public static class LineEndingUtility
    {
        public static string ApplyLineEnding(string text, LineEnding ending) => text;
        public static LineEnding GetLineEndingByName(string name) => LineEnding.Lf;
    }
    public static class FutureAccessListUtility
    {
        public static Task TryAddOrReplaceTokenInFutureAccessListAsync(string token, Windows.Storage.StorageFile file)
        {
            Windows.Storage.AccessCache.StorageApplicationPermissions.FutureAccessList.Files[token] = file;
            return Task.CompletedTask;
        }
        public static Task<Windows.Storage.StorageFile> GetFileFromFutureAccessListAsync(string token) =>
            Task.FromResult(Windows.Storage.AccessCache.StorageApplicationPermissions.FutureAccessList.Files.GetValueOrDefault(token));
    }
    public static class FileSystemUtility
    {
        public static bool FailMetadataCommit;
        public static Func<Task> AfterContentWrite;
        public static Task<Windows.Storage.StorageFolder> GetOrCreateAppFolderAsync(string name) =>
            Task.FromResult(new Windows.Storage.StorageFolder(Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, name)));
        public static async Task WriteTextToFileAsync(Windows.Storage.StorageFile file, string text, Encoding encoding = null)
        {
            await File.WriteAllTextAsync(file.Path, text, encoding ?? Encoding.UTF8);
            if (AfterContentWrite != null && !file.Name.EndsWith(".json.tmp"))
                await AfterContentWrite();
        }
        public static async Task<TextFile> ReadFileAsync(string path, bool ignoreFileSizeLimit = false, Encoding encoding = null) =>
            new TextFile(await File.ReadAllTextAsync(path, encoding ?? Encoding.UTF8), encoding ?? Encoding.UTF8, LineEnding.Lf);
    }
}
namespace Notepads.Controls.TextEditor
{
    public interface ITextEditor
    {
        Guid Id { get; }
        event EventHandler TextChanging;
        event EventHandler ChangeReverted;
        event EventHandler FileSaved;
        event EventHandler FileReloaded;
        Windows.Storage.StorageFile EditingFile { get; }
        string EditingFileName { get; }
        string EditingFilePath { get; }
        string FileNamePlaceholder { get; }
        bool IsModified { get; }
        TextFile LastSavedSnapshot { get; }
        string GetText();
        TextEditorStateMetaData GetTextEditorStateMetaData();
        void ResetEditorState(TextEditorStateMetaData metadata, string newText = null);
    }
    public sealed class FakeEditor : ITextEditor
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public event EventHandler TextChanging;
        public event EventHandler ChangeReverted;
        public event EventHandler FileSaved;
        public event EventHandler FileReloaded;
        public Windows.Storage.StorageFile EditingFile { get; set; }
        public string EditingFileName => EditingFile?.Name;
        public string EditingFilePath => EditingFile?.Path;
        public string FileNamePlaceholder => "Test note";
        public bool IsModified { get; set; }
        public TextFile LastSavedSnapshot { get; set; } = new("", Encoding.UTF8, LineEnding.Lf);
        public string Text { get; private set; } = "";
        public void Edit(string text) { Text = text; IsModified = true; TextChanging?.Invoke(this, EventArgs.Empty); }
        public string GetText() => Text;
        public TextEditorStateMetaData GetTextEditorStateMetaData() => new()
        {
            FileNamePlaceholder = FileNamePlaceholder,
            LastSavedEncoding = "utf-8",
            LastSavedLineEnding = "Lf",
            IsModified = IsModified,
        };
        public void ResetEditorState(TextEditorStateMetaData metadata, string newText = null)
        {
            Text = newText ?? LastSavedSnapshot.Content;
            IsModified = metadata.IsModified;
        }
    }
}
namespace Notepads.Core
{
    public interface INotepadsCore
    {
        event EventHandler<ITextEditor> TextEditorLoaded;
        event EventHandler<ITextEditor> TextEditorUnloaded;
        ITextEditor[] GetAllTextEditors();
        ITextEditor GetSelectedTextEditor();
        double GetTabScrollViewerHorizontalOffset();
        void SetTabScrollViewerHorizontalOffset(double value);
        void OpenTextEditors(ITextEditor[] editors, Guid? selectedEditorId = null);
        Task<ITextEditor> CreateTextEditorAsync(Guid id, Windows.Storage.StorageFile file, Encoding encoding, bool ignoreFileSizeLimit);
        ITextEditor CreateTextEditor(Guid id, TextFile file, Windows.Storage.StorageFile editingFile, string name, bool modified);
    }
    public sealed class FakeCore : INotepadsCore
    {
        public event EventHandler<ITextEditor> TextEditorLoaded;
        public event EventHandler<ITextEditor> TextEditorUnloaded;
        public List<ITextEditor> Editors { get; } = new();
        public Guid? SelectedId { get; set; }
        public double Offset { get; set; }
        public ITextEditor[] GetAllTextEditors() => Editors.ToArray();
        public ITextEditor GetSelectedTextEditor() => Editors.FirstOrDefault(e => e.Id == SelectedId) ?? Editors.FirstOrDefault();
        public double GetTabScrollViewerHorizontalOffset() => Offset;
        public void SetTabScrollViewerHorizontalOffset(double value) => Offset = value;
        public void OpenTextEditors(ITextEditor[] editors, Guid? selectedEditorId = null)
        {
            foreach (var editor in editors) { Editors.Add(editor); TextEditorLoaded?.Invoke(this, editor); }
            SelectedId = selectedEditorId;
        }
        public void Remove(ITextEditor editor) { Editors.Remove(editor); TextEditorUnloaded?.Invoke(this, editor); }
        public async Task<ITextEditor> CreateTextEditorAsync(Guid id, Windows.Storage.StorageFile file, Encoding encoding, bool ignoreFileSizeLimit)
        {
            var snapshot = await FileSystemUtility.ReadFileAsync(file.Path, true, encoding);
            return CreateTextEditor(id, snapshot, file, file.Name, false);
        }
        public ITextEditor CreateTextEditor(Guid id, TextFile file, Windows.Storage.StorageFile editingFile, string name, bool modified)
        {
            var editor = new FakeEditor { Id = id, LastSavedSnapshot = file, EditingFile = editingFile };
            editor.ResetEditorState(new TextEditorStateMetaData { IsModified = modified });
            return editor;
        }
    }
}
