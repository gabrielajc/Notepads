// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2019-2024, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Notepads.Utilities
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using Microsoft.Toolkit.Uwp.Helpers;
    using Notepads.Core;
    using Windows.Storage;

    internal static class SessionUtility
    {
        private const string BackupFolderDefaultName = "BackupFiles";
        private const string SessionMetaDataFileDefaultName = "NotepadsSessionData.json";

        private static readonly ConcurrentDictionary<INotepadsCore, ISessionManager> SessionManagers = new ConcurrentDictionary<INotepadsCore, ISessionManager>();

        public static ISessionManager GetSessionManager(INotepadsCore notepadCore)
        {
            return GetSessionManager(notepadCore, null);
        }

        public static ISessionManager GetSessionManager(INotepadsCore notepadCore, string filePathPrefix)
        {
            if (!SessionManagers.TryGetValue(notepadCore, out ISessionManager sessionManager))
            {
                var backupFolderName = BackupFolderDefaultName;
                var sessionMetaDataFileName = SessionMetaDataFileDefaultName;

                if (filePathPrefix != null)
                {
                    backupFolderName = filePathPrefix + backupFolderName;
                    sessionMetaDataFileName = filePathPrefix + SessionMetaDataFileDefaultName;
                }

                sessionManager = new SessionManager(notepadCore,
                    backupFolderName,
                    sessionMetaDataFileName);

                if (!SessionManagers.TryAdd(notepadCore, sessionManager))
                {
                    sessionManager = SessionManagers[notepadCore];
                }
            }

            return sessionManager;
        }

        public static async Task<StorageFolder> GetBackupFolderAsync(string backupFolderName)
        {
            return await FileSystemUtility.GetOrCreateAppFolderAsync(backupFolderName);
        }

        public static async Task<IReadOnlyList<StorageFile>> GetAllFilesInBackupFolderAsync(string backupFolderName)
        {
            StorageFolder backupFolder = await GetBackupFolderAsync(backupFolderName);
            return await backupFolder.GetFilesAsync();
        }

        public static async Task<bool> IsSessionMetaDataFileExists(string sessionMetaDataFileName)
        {
            StorageFolder localFolder = ApplicationData.Current.LocalFolder;
            return await localFolder.FileExistsAsync(sessionMetaDataFileName) ||
                   await localFolder.FileExistsAsync(sessionMetaDataFileName + ".previous");
        }

        public static async Task<string> GetSerializedSessionMetaDataAsync(string sessionMetaDataFileName)
        {
            StorageFolder localFolder = ApplicationData.Current.LocalFolder;
            return await localFolder.ReadTextFromFileAsync(sessionMetaDataFileName);
        }

        public static async Task<string> GetPreviousSerializedSessionMetaDataAsync(string sessionMetaDataFileName)
        {
            StorageFolder localFolder = ApplicationData.Current.LocalFolder;
            return await localFolder.ReadTextFromFileAsync(sessionMetaDataFileName + ".previous");
        }

        public static async Task SaveSerializedSessionMetaDataAsync(string serializedData, string sessionMetaDataFileName)
        {
            StorageFolder localFolder = ApplicationData.Current.LocalFolder;
            string temporaryFileName = sessionMetaDataFileName + ".tmp";
            string previousFileName = sessionMetaDataFileName + ".previous";
            StorageFile temporaryFile = await localFolder.CreateFileAsync(temporaryFileName, CreationCollisionOption.ReplaceExisting);
            await FileSystemUtility.WriteTextToFileAsync(temporaryFile, serializedData);

            StorageFile currentFile = await TryGetFileAsync(localFolder, sessionMetaDataFileName);
            if (currentFile != null)
            {
                await currentFile.CopyAsync(localFolder, previousFileName, NameCollisionOption.ReplaceExisting);
                await temporaryFile.MoveAndReplaceAsync(currentFile);
            }
            else
            {
                await temporaryFile.RenameAsync(sessionMetaDataFileName, NameCollisionOption.ReplaceExisting);
            }
        }

        public static async Task DeleteSerializedSessionMetaDataAsync(string sessionMetaDataFileName)
        {
            StorageFolder localFolder = ApplicationData.Current.LocalFolder;

            StorageFile sessionDataFile = null;

            try
            {
                sessionDataFile = await localFolder.GetFileAsync(sessionMetaDataFileName);
            }
            catch (Exception)
            {
                // ignored
            }

            if (sessionDataFile != null)
            {
                await sessionDataFile.DeleteAsync();
            }

            StorageFile previousSessionDataFile = await TryGetFileAsync(localFolder, sessionMetaDataFileName + ".previous");
            if (previousSessionDataFile != null)
            {
                await previousSessionDataFile.DeleteAsync();
            }

            StorageFile temporarySessionDataFile = await TryGetFileAsync(localFolder, sessionMetaDataFileName + ".tmp");
            if (temporarySessionDataFile != null)
            {
                await temporarySessionDataFile.DeleteAsync();
            }
        }

        public static async Task<StorageFile> CreateNewFileInBackupFolderAsync(string fileName, CreationCollisionOption collisionOption, string backupFolderName)
        {
            StorageFolder backupFolder = await GetBackupFolderAsync(backupFolderName);
            return await backupFolder.CreateFileAsync(fileName, collisionOption);
        }

        private static async Task<StorageFile> TryGetFileAsync(StorageFolder folder, string fileName)
        {
            try
            {
                return await folder.GetFileAsync(fileName);
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
