// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2019-2024, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Notepads.Core
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Windows.Storage;
    using Windows.Storage.AccessCache;
    using Windows.UI.Core;
    using Windows.UI.Xaml;
    using Notepads.Controls.TextEditor;
    using Notepads.Core.SessionDataModels;
    using Notepads.Models;
    using Notepads.Services;
    using Notepads.Utilities;
    using Windows.System;

    public sealed class SessionDataCorruptedException : Exception
    {
        public SessionDataCorruptedException(string message) : base(message)
        {
        }
    }

    internal sealed class SessionManager : ISessionManager, IDisposable
    {
        private static readonly TimeSpan SaveInterval = TimeSpan.FromSeconds(7);
        private static readonly TimeSpan DebounceInterval = TimeSpan.FromSeconds(2);
        private readonly INotepadsCore _notepadsCore;
        private readonly SemaphoreSlim _semaphoreSlim;
        private readonly ConcurrentDictionary<Guid, TextEditorSessionDataV1> _sessionDataCache;
        private readonly ConcurrentDictionary<Guid, ArchivedTextEditorSessionDataV2> _archivedSessionData;
        private readonly ConcurrentDictionary<Guid, byte> _editorsPendingRemoval;
        private readonly ConcurrentDictionary<Guid, long> _editorRevisions = new ConcurrentDictionary<Guid, long>();
        private readonly CoreDispatcher _dispatcher;
        private string _lastSessionJsonStr;
        private long _lastSessionRevision;
        private bool _loaded;
        private Timer _timer;
        private Timer _debounceTimer;

        private readonly string _backupFolderName;
        private readonly string _sessionMetaDataFileName;

        /// <summary>
        /// Do not call this constructor directly. Use <see cref="SessionUtility.GetSessionManager(INotepadsCore)" instead./>
        /// </summary>
        public SessionManager(INotepadsCore notepadsCore, string backupFolderName, string sessionMetaDataFileName)
        {
            _notepadsCore = notepadsCore;
            _backupFolderName = backupFolderName;
            _sessionMetaDataFileName = sessionMetaDataFileName;
            _semaphoreSlim = new SemaphoreSlim(1, 1);
            _sessionDataCache = new ConcurrentDictionary<Guid, TextEditorSessionDataV1>();
            _archivedSessionData = new ConcurrentDictionary<Guid, ArchivedTextEditorSessionDataV2>();
            _editorsPendingRemoval = new ConcurrentDictionary<Guid, byte>();
            _dispatcher = Window.Current.Dispatcher;
            _loaded = false;

            foreach (var editor in _notepadsCore.GetAllTextEditors())
            {
                BindEditorContentStateChangeEvent(this, editor);
            }

            _notepadsCore.TextEditorLoaded += BindEditorContentStateChangeEvent;
            _notepadsCore.TextEditorUnloaded += UnbindEditorContentStateChangeEvent;
        }

        public bool IsBackupEnabled { get; set; }

        public async Task<int> LoadLastSessionAsync()
        {
            if (_loaded)
            {
                return 0; // Already loaded
            }

            bool sessionDataFileExists = await SessionUtility.IsSessionMetaDataFileExists(_sessionMetaDataFileName);

            if (!sessionDataFileExists)
            {
                return 0; // No session data found
            }

            NotepadsSessionDataV2 sessionData;
            string sessionDataContent;

            try
            {
                sessionDataContent = await SessionUtility.GetSerializedSessionMetaDataAsync(_sessionMetaDataFileName);
                sessionData = DeserializeSessionData(sessionDataContent);
            }
            catch (Exception currentException)
            {
                try
                {
                    sessionDataContent = await SessionUtility.GetPreviousSerializedSessionMetaDataAsync(_sessionMetaDataFileName);
                    sessionData = DeserializeSessionData(sessionDataContent);
                    LoggingService.LogError($"[{nameof(SessionManager)}] Current session metadata was invalid; the previous complete revision was loaded.");
                }
                catch (Exception previousException)
                {
                    throw new SessionDataCorruptedException($"Current metadata: {currentException.Message}; previous metadata: {previousException.Message}");
                }
            }

            _lastSessionRevision = sessionData.Revision;
            // Force a fresh commit after migration or recovery from the previous index.
            _lastSessionJsonStr = null;

            foreach (ArchivedTextEditorSessionDataV2 archivedTextEditor in sessionData.ArchivedTextEditors ?? new List<ArchivedTextEditorSessionDataV2>())
            {
                if (archivedTextEditor?.TextEditor != null)
                {
                    _archivedSessionData[archivedTextEditor.TextEditor.Id] = archivedTextEditor;
                }
            }

            IList<ITextEditor> recoveredEditor = new List<ITextEditor>();

            foreach (var textEditorData in sessionData.TextEditors ?? new List<TextEditorSessionDataV1>())
            {
                ITextEditor textEditor;

                try
                {
                    textEditor = await RecoverTextEditorAsync(textEditorData);
                }
                catch (Exception ex)
                {
                    LoggingService.LogError($"[{nameof(SessionManager)}] Failed to recover TextEditor: {ex.Message}");
                    AnalyticsService.TrackEvent("SessionManager_FailedToRecoverTextEditor", new Dictionary<string, string>() { { "Exception", ex.Message } });
                    continue;
                }

                if (textEditor != null)
                {
                    recoveredEditor.Add(textEditor);
                    _sessionDataCache.TryAdd(textEditor.Id, textEditorData);
                }
            }

            _notepadsCore.OpenTextEditors(recoveredEditor.ToArray(), sessionData.SelectedTextEditor);
            _notepadsCore.SetTabScrollViewerHorizontalOffset(sessionData.TabScrollViewerHorizontalOffset);

            _loaded = true;

            LoggingService.LogInfo($"[{nameof(SessionManager)}] {_sessionDataCache.Count} tab(s) restored from last session.");

            return _sessionDataCache.Count;
        }

        private static NotepadsSessionDataV2 DeserializeSessionData(string sessionDataContent)
        {
            using (JsonDocument json = JsonDocument.Parse(sessionDataContent))
            {
                int version = json.RootElement.GetProperty("Version").GetInt32();
                if (version == 2)
                {
                    return JsonSerializer.Deserialize<NotepadsSessionDataV2>(sessionDataContent)
                        ?? throw new Exception("Session metadata is empty.");
                }

                if (version == 1)
                {
                    NotepadsSessionDataV1 previousVersion = JsonSerializer.Deserialize<NotepadsSessionDataV1>(sessionDataContent)
                        ?? throw new Exception("Session metadata is empty.");

                    return new NotepadsSessionDataV2
                    {
                        SelectedTextEditor = previousVersion.SelectedTextEditor,
                        TabScrollViewerHorizontalOffset = previousVersion.TabScrollViewerHorizontalOffset,
                        TextEditors = previousVersion.TextEditors ?? new List<TextEditorSessionDataV1>(),
                    };
                }

                throw new Exception($"Invalid version found in session metadata: {version}");
            }
        }

        public async Task<int> RecoverBackupFilesAsync()
        {
            int numberOfRecoveredFiles = 0;

            // Rename all backup files to indicate they are corrupted with an extension of ".txt" to avoid being deleted
            foreach (StorageFile backupFile in await SessionUtility.GetAllFilesInBackupFolderAsync(_backupFolderName))
            {
                if (backupFile.Name.Contains(".")) continue; // Skip files with extension

                try
                {
                    await backupFile.RenameAsync(backupFile.Name + "-Corrupted.txt");
                    numberOfRecoveredFiles++;
                }
                catch (Exception)
                {
                    // Best effort
                }
            }

            return numberOfRecoveredFiles;
        }

        public async Task OpenSessionBackupFolderAsync()
        {
            await Launcher.LaunchFolderAsync(await SessionUtility.GetBackupFolderAsync(_backupFolderName));
        }

        public async Task<bool> SaveSessionAsync(Action actionAfterSaving = null)
        {
            if (!IsBackupEnabled)
            {
                LoggingService.LogInfo($"[{nameof(SessionManager)}] Session backup is disabled.");
                return false;
            }

            await _semaphoreSlim.WaitAsync();
            try
            {
                if (!IsBackupEnabled)
                {
                    return false;
                }

                bool result = await SaveSessionCoreAsync();
                if (result)
                {
                    actionAfterSaving?.Invoke();
                }

                return result;
            }
            finally
            {
                _semaphoreSlim.Release();
            }
        }

        private async Task<bool> SaveSessionCoreAsync(bool synchronizeRecoveryCopy = false)
        {
            Stopwatch stopwatch = Stopwatch.StartNew();
            ITextEditor[] textEditors = _notepadsCore.GetAllTextEditors() ?? Array.Empty<ITextEditor>();
            ITextEditor selectedTextEditor = _notepadsCore.GetSelectedTextEditor();

            var sessionData = new NotepadsSessionDataV2
            {
                Revision = _lastSessionRevision,
                TabScrollViewerHorizontalOffset = _notepadsCore.GetTabScrollViewerHorizontalOffset(),
            };

            var openEditorIds = new HashSet<Guid>();

            foreach (ITextEditor textEditor in textEditors)
            {
                if (_editorsPendingRemoval.ContainsKey(textEditor.Id))
                {
                    continue;
                }

                try
                {
                    TextEditorSessionDataV1 textEditorSessionData = await GetTextEditorSessionDataAsync(textEditor);
                    if (textEditorSessionData == null)
                    {
                        return false;
                    }

                    sessionData.TextEditors.Add(textEditorSessionData);
                    openEditorIds.Add(textEditor.Id);

                    if (textEditor == selectedTextEditor)
                    {
                        sessionData.SelectedTextEditor = textEditor.Id;
                    }
                }
                catch (Exception ex)
                {
                    LoggingService.LogError($"[{nameof(SessionManager)}] Failed to build TextEditor session data: {ex}");
                    AnalyticsService.TrackEvent("SessionManager_FailedToBuildTextEditorSessionData", new Dictionary<string, string>() { { "Exception", ex.Message } });
                    return false;
                }
            }

            sessionData.ArchivedTextEditors = _archivedSessionData.Values
                .Where(archived => archived?.TextEditor != null &&
                                   !openEditorIds.Contains(archived.TextEditor.Id))
                .OrderByDescending(archived => archived.ArchivedAtUtc)
                .ToList();

            try
            {
                string candidateJson = GetSessionFingerprint(sessionData);
                bool sessionDataChanged = _lastSessionJsonStr == null ||
                    !string.Equals(_lastSessionJsonStr, candidateJson, StringComparison.Ordinal);

                if (!sessionDataChanged)
                {
                    return true;
                }

                sessionData.Revision = ++_lastSessionRevision;
                sessionData.SavedAtUtc = DateTimeOffset.UtcNow;
                string sessionJson = JsonSerializer.Serialize(sessionData, new JsonSerializerOptions { WriteIndented = true });

                await SessionUtility.SaveSerializedSessionMetaDataAsync(sessionJson, _sessionMetaDataFileName);
                if (synchronizeRecoveryCopy)
                {
                    // Explicit deletion must also remove the note from the fallback index.
                    await SessionUtility.SaveSerializedSessionMetaDataAsync(sessionJson, _sessionMetaDataFileName);
                }
                _lastSessionJsonStr = candidateJson;

                await CleanupAfterSuccessfulSaveAsync(sessionData);

                stopwatch.Stop();
                LoggingService.LogInfo($"[{nameof(SessionManager)}] Successfully saved revision {sessionData.Revision}. Total time: {stopwatch.Elapsed.TotalMilliseconds} milliseconds.", consoleOnly: true);
                return true;
            }
            catch (Exception ex)
            {
                LoggingService.LogError($"[{nameof(SessionManager)}] Failed to save session metadata: {ex.Message}");
                AnalyticsService.TrackEvent("SessionManager_FailedToSaveSessionMetaData", new Dictionary<string, string>() { { "Exception", ex.Message } });
                return false;
            }
        }

        private async Task CleanupAfterSuccessfulSaveAsync(NotepadsSessionDataV2 sessionData)
        {
            try
            {
                await DeleteOrphanedBackupFilesAsync(sessionData);
            }
            catch (Exception ex)
            {
                AnalyticsService.TrackEvent("SessionManager_FailedToDeleteOrphanedBackupFiles",
                    new Dictionary<string, string>() { { "Exception", ex.Message } });
            }

            try
            {
                DeleteOrphanedTokensInFutureAccessList(sessionData);
            }
            catch (Exception ex)
            {
                AnalyticsService.TrackEvent("SessionManager_FailedToDeleteOrphanedTokensInFutureAccessList",
                    new Dictionary<string, string>() { { "Exception", ex.Message } });
            }
        }

        public IReadOnlyList<ArchivedNoteInfo> GetArchivedNotes()
        {
            return _archivedSessionData.Values
                .Where(archived => archived?.TextEditor != null)
                .OrderByDescending(archived => archived.ArchivedAtUtc)
                .Select(archived => new ArchivedNoteInfo
                {
                    Id = archived.TextEditor.Id,
                    DisplayName = archived.TextEditor.EditingFileName ??
                                  archived.TextEditor.StateMetaData?.FileNamePlaceholder ??
                                  "Untitled",
                    ArchivedAtUtc = archived.ArchivedAtUtc,
                })
                .ToList();
        }

        public async Task<bool> ArchiveTextEditorAsync(ITextEditor textEditor)
        {
            if (textEditor == null || !IsBackupEnabled)
            {
                return false;
            }

            await _semaphoreSlim.WaitAsync();
            try
            {
                TextEditorSessionDataV1 textEditorData = await BuildTextEditorSessionDataAsync(textEditor, forceContentBackup: true);
                if (textEditorData == null)
                {
                    return false;
                }

                var archivedData = new ArchivedTextEditorSessionDataV2
                {
                    ArchivedAtUtc = DateTimeOffset.UtcNow,
                    TextEditor = textEditorData,
                };

                _archivedSessionData[textEditor.Id] = archivedData;
                _editorsPendingRemoval[textEditor.Id] = 0;

                bool saved = await SaveSessionCoreAsync();
                if (!saved)
                {
                    _archivedSessionData.TryRemove(textEditor.Id, out _);
                    _editorsPendingRemoval.TryRemove(textEditor.Id, out _);
                }

                return saved;
            }
            catch (Exception ex)
            {
                _archivedSessionData.TryRemove(textEditor.Id, out _);
                _editorsPendingRemoval.TryRemove(textEditor.Id, out _);
                LoggingService.LogError($"[{nameof(SessionManager)}] Failed to keep note: {ex}");
                return false;
            }
            finally
            {
                _semaphoreSlim.Release();
            }
        }

        public async Task<bool> PermanentlyDeleteTextEditorAsync(ITextEditor textEditor)
        {
            if (textEditor == null || !IsBackupEnabled)
            {
                return false;
            }

            return await PermanentlyDeleteEditorCoreAsync(textEditor.Id);
        }

        public async Task<bool> PermanentlyDeleteArchivedTextEditorAsync(Guid textEditorId)
        {
            if (!IsBackupEnabled)
            {
                return false;
            }

            return await PermanentlyDeleteEditorCoreAsync(textEditorId);
        }

        private async Task<bool> PermanentlyDeleteEditorCoreAsync(Guid textEditorId)
        {
            await _semaphoreSlim.WaitAsync();
            try
            {
                _archivedSessionData.TryRemove(textEditorId, out ArchivedTextEditorSessionDataV2 archivedData);
                _sessionDataCache.TryRemove(textEditorId, out TextEditorSessionDataV1 cachedData);
                _editorsPendingRemoval[textEditorId] = 0;

                bool saved = await SaveSessionCoreAsync(synchronizeRecoveryCopy: true);
                if (!saved)
                {
                    if (archivedData != null)
                    {
                        _archivedSessionData[textEditorId] = archivedData;
                    }

                    if (cachedData != null)
                    {
                        _sessionDataCache[textEditorId] = cachedData;
                    }

                    _editorsPendingRemoval.TryRemove(textEditorId, out _);
                }

                return saved;
            }
            finally
            {
                _semaphoreSlim.Release();
            }
        }

        public async Task<bool> RestoreArchivedTextEditorAsync(Guid textEditorId)
        {
            if (!IsBackupEnabled || !_archivedSessionData.TryGetValue(textEditorId, out ArchivedTextEditorSessionDataV2 archivedData))
            {
                return false;
            }

            await _semaphoreSlim.WaitAsync();
            try
            {
                ITextEditor textEditor = _notepadsCore.GetAllTextEditors()
                    .FirstOrDefault(editor => editor.Id == textEditorId);
                bool alreadyOpen = textEditor != null;
                textEditor = textEditor ?? await RecoverTextEditorAsync(archivedData.TextEditor);
                if (textEditor == null)
                {
                    return false;
                }

                _archivedSessionData.TryRemove(textEditorId, out _);
                _editorsPendingRemoval.TryRemove(textEditorId, out _);
                _sessionDataCache[textEditorId] = archivedData.TextEditor;
                if (!alreadyOpen)
                {
                    _notepadsCore.OpenTextEditors(new[] { textEditor }, textEditorId);
                }

                bool saved = await SaveSessionCoreAsync();
                if (!saved)
                {
                    _archivedSessionData[textEditorId] = archivedData;
                }

                return saved;
            }
            catch (Exception ex)
            {
                _archivedSessionData[textEditorId] = archivedData;
                LoggingService.LogError($"[{nameof(SessionManager)}] Failed to reopen note: {ex}");
                return false;
            }
            finally
            {
                _semaphoreSlim.Release();
            }
        }

        private static string GetSessionFingerprint(NotepadsSessionDataV2 sessionData)
        {
            long revision = sessionData.Revision;
            DateTimeOffset savedAtUtc = sessionData.SavedAtUtc;
            sessionData.Revision = 0;
            sessionData.SavedAtUtc = default;
            string fingerprint = JsonSerializer.Serialize(sessionData, new JsonSerializerOptions { WriteIndented = true });
            sessionData.Revision = revision;
            sessionData.SavedAtUtc = savedAtUtc;
            return fingerprint;
        }

        private async Task<TextEditorSessionDataV1> GetTextEditorSessionDataAsync(ITextEditor textEditor)
        {
            if (_sessionDataCache.TryGetValue(textEditor.Id, out TextEditorSessionDataV1 textEditorSessionData))
            {
                // We will not create new backup files for this text editor unless it has content changes
                // But we should update latest TextEditor state meta data
                textEditorSessionData.StateMetaData = textEditor.GetTextEditorStateMetaData();
            }
            else // Text content has been changed or editor has not backed up yet
            {
                long revision = _editorRevisions.GetOrAdd(textEditor.Id, 0);
                textEditorSessionData = await BuildTextEditorSessionDataAsync(textEditor);

                if (textEditorSessionData == null)
                {
                    return null;
                }

                if (_editorRevisions.GetOrAdd(textEditor.Id, 0) == revision)
                {
                    _sessionDataCache.TryAdd(textEditor.Id, textEditorSessionData);
                }
            }

            return textEditorSessionData;
        }

        private async Task<TextEditorSessionDataV1> BuildTextEditorSessionDataAsync(ITextEditor textEditor, bool forceContentBackup = false)
        {
            TextEditorSessionDataV1 textEditorData = new TextEditorSessionDataV1
            {
                Id = textEditor.Id,
                StateMetaData = textEditor.GetTextEditorStateMetaData(),
            };
            // Capture one coherent editor revision before asynchronous disk work yields.
            string currentText = textEditor.GetText();
            TextFile lastSavedSnapshot = textEditor.LastSavedSnapshot;
            bool isModified = textEditor.IsModified;
            StorageFile editingFile = textEditor.EditingFile;
            string generation = Guid.NewGuid().ToString("N");

            if (textEditor.EditingFile != null)
            {
                // Add the opened file to FutureAccessList so we can access it next launch
                var futureAccessToken = ToToken(textEditor.Id);
                await FutureAccessListUtility.TryAddOrReplaceTokenInFutureAccessListAsync(futureAccessToken, textEditor.EditingFile);
                textEditorData.EditingFileFutureAccessToken = futureAccessToken;
                textEditorData.EditingFileName = textEditor.EditingFileName;
                textEditorData.EditingFilePath = textEditor.EditingFilePath;
            }

            if (isModified || forceContentBackup || editingFile == null)
            {
                if (textEditor.EditingFile != null)
                {
                    // Persist the last save known to the app, which might not be up-to-date (if the file was modified outside the app)
                    string lastSavedFileName = ToToken(textEditor.Id) + "-" + generation + "-LastSaved";
                    StorageFile lastSavedBackupFile = await BackupTextAtomicallyAsync(
                        lastSavedFileName,
                        lastSavedSnapshot.Content,
                        lastSavedSnapshot.Encoding,
                        lastSavedSnapshot.LineEnding);

                    if (lastSavedBackupFile == null)
                    {
                        return null; // Error: Failed to write backup text to file
                    }

                    textEditorData.LastSavedBackupFilePath = lastSavedBackupFile.Path;
                }

                if (forceContentBackup || editingFile == null ||
                    !string.Equals(lastSavedSnapshot.Content, currentText))
                {
                    // Persist pending changes relative to the last save
                    string pendingFileName = ToToken(textEditor.Id) + "-" + generation + "-Pending";
                    StorageFile pendingBackupFile = await BackupTextAtomicallyAsync(
                        pendingFileName,
                        currentText,
                        lastSavedSnapshot.Encoding,
                        lastSavedSnapshot.LineEnding);

                    if (pendingBackupFile == null)
                    {
                        return null; // Error: Failed to write backup text to file
                    }

                    textEditorData.PendingBackupFilePath = pendingBackupFile.Path;
                }
            }

            return textEditorData;
        }

        private async Task<StorageFile> BackupTextAtomicallyAsync(string fileName, string text, Encoding encoding, LineEnding lineEnding)
        {
            StorageFolder backupFolder = await SessionUtility.GetBackupFolderAsync(_backupFolderName);
            StorageFile temporaryFile = await backupFolder.CreateFileAsync(fileName + ".tmp", CreationCollisionOption.ReplaceExisting);

            if (!await BackupTextAsync(text, encoding, lineEnding, temporaryFile))
            {
                return null;
            }

            // Every content generation has a unique name. Committing the index later
            // makes it visible without overwriting the previous index's content.
            await temporaryFile.RenameAsync(fileName, NameCollisionOption.FailIfExists);
            return temporaryFile;
        }

        public void StartSessionBackup(bool startImmediately = false)
        {
            if (_timer == null)
            {
                LoggingService.LogInfo($"[{nameof(SessionManager)}] Session backup process started (StartImmediately = {startImmediately}).");

                Timer timer = new Timer(async (obj) => await SaveSessionFromTimerAsync());

                if (Interlocked.CompareExchange(ref _timer, timer, null) == null)
                {
                    var delay = startImmediately ? TimeSpan.Zero : SaveInterval;
                    timer.Change(delay, SaveInterval);

                    Timer debounceTimer = new Timer(async (obj) => await SaveSessionFromTimerAsync());
                    if (Interlocked.CompareExchange(ref _debounceTimer, debounceTimer, null) != null)
                    {
                        debounceTimer.Dispose();
                    }
                }
                else
                {
                    timer.Dispose();
                }
            }
        }

        private async Task SaveSessionFromTimerAsync()
        {
            try
            {
                var completion = new TaskCompletionSource<bool>();
                await _dispatcher.RunAsync(CoreDispatcherPriority.Low, async () =>
                {
                    try
                    {
                        await SaveSessionAsync();
                        completion.TrySetResult(true);
                    }
                    catch (Exception ex)
                    {
                        LoggingService.LogError($"[{nameof(SessionManager)}] Unhandled autosave error: {ex}");
                        completion.TrySetResult(false);
                    }
                });
                await completion.Task;
            }
            catch (Exception ex)
            {
                LoggingService.LogError($"[{nameof(SessionManager)}] Failed to dispatch autosave: {ex}");
            }
        }

        public void StopSessionBackup()
        {
            Timer timer = _timer;
            Timer debounceTimer = _debounceTimer;

            try
            {
                timer?.Dispose();
            }
            catch
            {
                // Best effort
            }
            finally
            {
                Interlocked.CompareExchange(ref _timer, null, timer);
                try
                {
                    debounceTimer?.Dispose();
                }
                catch
                {
                    // Best effort
                }
                finally
                {
                    Interlocked.CompareExchange(ref _debounceTimer, null, debounceTimer);
                }
            }
        }

        public async Task ClearSessionDataAsync()
        {
            _lastSessionJsonStr = null;
            _lastSessionRevision = 0;
            _archivedSessionData.Clear();
            _sessionDataCache.Clear();
            _editorsPendingRemoval.Clear();
            try
            {
                await SessionUtility.DeleteSerializedSessionMetaDataAsync(_sessionMetaDataFileName);
                LoggingService.LogInfo($"[{nameof(SessionManager)}] Successfully deleted session meta data.");
            }
            catch (Exception ex)
            {
                LoggingService.LogError($"[{nameof(SessionManager)}] Failed to delete session meta data: {ex.Message}");
                AnalyticsService.TrackEvent("SessionManager_FailedToDeleteSessionMetaData", new Dictionary<string, string>() { { "Exception", ex.Message } });
            }
        }

        private void BindEditorContentStateChangeEvent(object sender, ITextEditor textEditor)
        {
            // All text or file related events
            textEditor.TextChanging += RemoveTextEditorSessionData;
            textEditor.ChangeReverted += RemoveTextEditorSessionData;
            textEditor.FileSaved += RemoveTextEditorSessionData;
            textEditor.FileReloaded += RemoveTextEditorSessionData;
        }

        private void UnbindEditorContentStateChangeEvent(object sender, ITextEditor textEditor)
        {
            // All text or file related events
            textEditor.TextChanging -= RemoveTextEditorSessionData;
            textEditor.ChangeReverted -= RemoveTextEditorSessionData;
            textEditor.FileSaved -= RemoveTextEditorSessionData;
            textEditor.FileReloaded -= RemoveTextEditorSessionData;
        }

        private async Task<ITextEditor> RecoverTextEditorAsync(TextEditorSessionDataV1 editorSessionData)
        {
            StorageFile editingFile = null;

            if (editorSessionData.EditingFileFutureAccessToken != null)
            {
                editingFile = await FutureAccessListUtility.GetFileFromFutureAccessListAsync(editorSessionData.EditingFileFutureAccessToken);
            }

            string lastSavedFile = editorSessionData.LastSavedBackupFilePath;
            string pendingFile = editorSessionData.PendingBackupFilePath;
            bool hasLastSavedBackup = lastSavedFile != null || editorSessionData.PreviousLastSavedBackupFilePath != null;
            bool hasPendingBackup = pendingFile != null || editorSessionData.PreviousPendingBackupFilePath != null;

            ITextEditor textEditor;

            if (editingFile == null && !hasLastSavedBackup && !hasPendingBackup)
            {
                textEditor = null;
            }
            else if (editingFile != null && !hasLastSavedBackup && !hasPendingBackup) // File without pending changes
            {
                var encoding = EncodingUtility.GetEncodingByName(editorSessionData.StateMetaData.LastSavedEncoding);
                textEditor = await _notepadsCore.CreateTextEditorAsync(editorSessionData.Id, editingFile, encoding: encoding, ignoreFileSizeLimit: true);
                textEditor.ResetEditorState(editorSessionData.StateMetaData);
            }
            else // File with pending changes
            {
                string lastSavedText = string.Empty;
                string pendingText = null;

                if (hasLastSavedBackup)
                {
                    TextFile lastSavedTextFile = await ReadBackupFileWithFallbackAsync(
                        lastSavedFile,
                        editorSessionData.PreviousLastSavedBackupFilePath,
                        EncodingUtility.GetEncodingByName(editorSessionData.StateMetaData.LastSavedEncoding));
                    lastSavedText = lastSavedTextFile.Content;
                }

                var textFile = new TextFile(lastSavedText,
                    EncodingUtility.GetEncodingByName(editorSessionData.StateMetaData.LastSavedEncoding),
                    LineEndingUtility.GetLineEndingByName(editorSessionData.StateMetaData.LastSavedLineEnding),
                    editorSessionData.StateMetaData.DateModifiedFileTime);

                textEditor = _notepadsCore.CreateTextEditor(
                    editorSessionData.Id,
                    textFile,
                    editingFile,
                    editorSessionData.StateMetaData.FileNamePlaceholder,
                    editorSessionData.StateMetaData.IsModified);

                if (hasPendingBackup)
                {
                    TextFile pendingTextFile = await ReadBackupFileWithFallbackAsync(
                        pendingFile,
                        editorSessionData.PreviousPendingBackupFilePath,
                        EncodingUtility.GetEncodingByName(editorSessionData.StateMetaData.LastSavedEncoding));
                    pendingText = pendingTextFile.Content;
                }

                textEditor.ResetEditorState(editorSessionData.StateMetaData, pendingText);
            }

            return textEditor;
        }

        private static async Task<TextFile> ReadBackupFileWithFallbackAsync(string currentPath, string previousPath, Encoding encoding)
        {
            if (currentPath != null)
            {
                try
                {
                    return await FileSystemUtility.ReadFileAsync(currentPath, ignoreFileSizeLimit: true, encoding);
                }
                catch when (previousPath != null)
                {
                    LoggingService.LogError($"[{nameof(SessionManager)}] Current backup was unreadable; loading its previous complete revision.");
                }
            }

            if (previousPath != null)
            {
                return await FileSystemUtility.ReadFileAsync(previousPath, ignoreFileSizeLimit: true, encoding);
            }

            throw new Exception("No readable backup file was found.");
        }

        private static async Task<bool> BackupTextAsync(string text, Encoding encoding, LineEnding lineEnding, StorageFile file)
        {
            try
            {
                await FileSystemUtility.WriteTextToFileAsync(file, LineEndingUtility.ApplyLineEnding(text, lineEnding), encoding);
                return true;
            }
            catch (Exception ex)
            {
                LoggingService.LogError($"[{nameof(SessionManager)}] Failed to save backup file: {ex.Message}");
                AnalyticsService.TrackEvent("SessionManager_FailedToSaveBackupFile", new Dictionary<string, string>() { { "Exception", ex.Message } });
                return false;
            }
        }

        // Cleanup orphaned/dangling backup files
        private async Task DeleteOrphanedBackupFilesAsync(NotepadsSessionDataV2 sessionData)
        {
            IEnumerable<TextEditorSessionDataV1> allEditors = sessionData.TextEditors.Concat(
                sessionData.ArchivedTextEditors
                    .Where(archived => archived?.TextEditor != null)
                    .Select(archived => archived.TextEditor));

            try
            {
                var previousSession = DeserializeSessionData(
                    await SessionUtility.GetPreviousSerializedSessionMetaDataAsync(_sessionMetaDataFileName));
                allEditors = allEditors.Concat(previousSession.TextEditors)
                    .Concat(previousSession.ArchivedTextEditors.Select(archived => archived.TextEditor));
            }
            catch (System.IO.FileNotFoundException)
            {
                // The first committed session has no previous generation.
            }

            HashSet<string> backupPaths = allEditors
                .Where(editor => editor != null &&
                    (!_editorsPendingRemoval.ContainsKey(editor.Id) || _archivedSessionData.ContainsKey(editor.Id)))
                .SelectMany(editor => new[]
                {
                    editor.LastSavedBackupFilePath,
                    editor.PreviousLastSavedBackupFilePath,
                    editor.PendingBackupFilePath,
                    editor.PreviousPendingBackupFilePath,
                })
                .Where(path => path != null)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (StorageFile backupFile in await SessionUtility.GetAllFilesInBackupFolderAsync(_backupFolderName))
            {
                if (backupPaths.Contains(backupFile.Path)) continue; // Skip files that are known to be used

                // Only delete files with no extension (by contract, all backup files have no extension)
                if (backupFile.Name.Contains(".")) continue;

                try
                {
                    await backupFile.DeleteAsync();
                }
                catch (Exception ex)
                {
                    LoggingService.LogError($"[{nameof(SessionManager)}] Failed to delete orphaned backup file: {ex.Message}");
                }
            }
        }

        // Cleanup orphaned/dangling entries in FutureAccessList
        private void DeleteOrphanedTokensInFutureAccessList(NotepadsSessionDataV2 sessionData)
        {
            IEnumerable<TextEditorSessionDataV1> allEditors = sessionData.TextEditors.Concat(
                sessionData.ArchivedTextEditors
                    .Where(archived => archived?.TextEditor != null)
                    .Select(archived => archived.TextEditor));

            HashSet<string> tokens = allEditors
                .SelectMany(editor => new[] { editor.EditingFileFutureAccessToken })
                .Where(token => token != null)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var tokensToBeDeleted = new List<string>();

            foreach (var entry in StorageApplicationPermissions.FutureAccessList.Entries)
            {
                if (!tokens.Contains(entry.Token))
                {
                    tokensToBeDeleted.Add(entry.Token);
                }
            }

            foreach (var tokenToBeDel in tokensToBeDeleted)
            {
                try
                {
                    StorageApplicationPermissions.FutureAccessList.Remove(tokenToBeDel);
                }
                catch (Exception ex)
                {
                    LoggingService.LogError($"[{nameof(SessionManager)}] Failed to delete orphaned token in FutureAccessList: {ex.Message}");
                    AnalyticsService.TrackEvent("SessionManager_FailedToDeleteOrphanedTokenInFutureAccessList", new Dictionary<string, string>() { { "Exception", ex.Message } });
                }
            }
        }

        private static string ToToken(Guid textEditorId)
        {
            return textEditorId.ToString("N");
        }

        private void RemoveTextEditorSessionData(object sender, EventArgs e)
        {
            if (sender is ITextEditor textEditor)
            {
                _editorRevisions.AddOrUpdate(textEditor.Id, 1, (id, revision) => revision + 1);
                _sessionDataCache.TryRemove(textEditor.Id, out _);
                if (IsBackupEnabled)
                {
                    try
                    {
                        _debounceTimer?.Change(DebounceInterval, Timeout.InfiniteTimeSpan);
                    }
                    catch (ObjectDisposedException)
                    {
                        // The window was deactivated while this text event was being delivered.
                    }
                }
            }
        }

        public void Dispose()
        {
            if (_notepadsCore != null)
            {
                _notepadsCore.TextEditorLoaded -= BindEditorContentStateChangeEvent;
                _notepadsCore.TextEditorUnloaded -= UnbindEditorContentStateChangeEvent;
            }

            _semaphoreSlim?.Dispose();
            _timer?.Dispose();
            _debounceTimer?.Dispose();
        }
    }
}
