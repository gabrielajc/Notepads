// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2019-2024, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Notepads.Core
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using Notepads.Controls.TextEditor;
    using Notepads.Core.SessionDataModels;

    internal interface ISessionManager
    {
        bool IsBackupEnabled { get; set; }

        Task<int> LoadLastSessionAsync();

        Task<bool> SaveSessionAsync(Action actionAfterSaving = null);

        Task<bool> ArchiveTextEditorAsync(ITextEditor textEditor);

        Task<bool> PermanentlyDeleteTextEditorAsync(ITextEditor textEditor);

        Task<bool> PermanentlyDeleteArchivedTextEditorAsync(Guid textEditorId);

        Task<bool> RestoreArchivedTextEditorAsync(Guid textEditorId);

        IReadOnlyList<ArchivedNoteInfo> GetArchivedNotes();

        void StartSessionBackup(bool startImmediately = false);

        void StopSessionBackup();

        Task ClearSessionDataAsync();

        Task<int> RecoverBackupFilesAsync();

        Task OpenSessionBackupFolderAsync();
    }
}
