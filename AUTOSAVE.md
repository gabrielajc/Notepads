# Autosave and stored notes

Autosave writes the current editor state to Notepads' private UWP `LocalState` storage. It never overwrites an original text file; **Save** and **Save As** remain the only operations that write to a user-selected file.

After a text change, Notepads waits for two seconds of inactivity before taking a snapshot. A seven-second periodic snapshot limits data loss while typing continuously. A snapshot is also forced when the window is deactivated, the app enters the background, or the window closes.

Closing the application preserves every open tab without a save prompt. Closing one non-empty tab asks whether to:

* **Keep**: move its private snapshot to **Stored notes**;
* **Delete**: permanently remove its private autosave data without deleting an original file from disk;
* **Cancel**: leave the tab open.

Stored notes are available from the main menu and can be reopened or deleted. Session format version 1 is migrated to version 2 when loaded.

## Data integrity

Each content snapshot gets a unique filename and is completed before the session index references it. The index is written to a temporary file and then replaces the current index. Cleanup retains content referenced by both the current and previous indexes. Explicit deletion updates both indexes before purging the note's content. Saves are serialized, and changes made during a write invalidate the cached snapshot for the next save.

Autosave is enabled by default for a new primary-window configuration. Existing preferences are respected. You can enable it under Settings > Advanced > Session Snapshot. Disabling it pauses future snapshots and preserves the stored index. Re-enable it before restarting to resume persistence, or enable it and restart to load a previously retained session. Additional windows use the existing explicit-save workflow.

The data survives app restarts and crashes, but Windows removes UWP `LocalState` when the package is reset or uninstalled. Use **Save As** for files that must survive package removal.

## Validation

The dependency-free regression runner requires .NET SDK 9 and links the production session manager, data models, and index writer. Test adapters simulate UWP controls and storage APIs while operating on isolated temporary directories. Run it from the repository root with the following command.

```cmd
dotnet run --project tests\Notepads.SessionTests
```

The 14 scenarios cover restart recovery, empty tabs, tab ordering and selection, archive/reopen, deletion and fallback recovery, injected index failures, edits during disk writes, version 1 migration, original-file preservation, concurrent saves, disabling during a pending save, both autosave timers, and retrying a failed restore. UI behavior and Windows package activation require separate functional checks on Windows.

An optional GitHub Actions workflow is provided at `tests/ci/autosave-tests.yml.example`. Enabling it requires placing it in `.github/workflows` using credentials with permission to update workflows. The inherited release workflow also checks `refs/heads/master`; change that check to `refs/heads/main` when enabling releases for this fork.

Build one architecture without creating a multi-architecture bundle:

```cmd
call "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\Common7\Tools\VsDevCmd.bat" -arch=amd64 -host_arch=amd64
msbuild src\Notepads\Notepads.csproj /restore /t:Build /m /p:Configuration=Release /p:Platform=x64 /p:AppxBundle=Never
```

Manual recovery checks:

1. Type in an untitled tab, wait two seconds, terminate the process, and reopen the app.
2. Close the window normally and verify that tab order, selected tab, text, and editor state return.
3. Close a non-empty tab with **Keep**, reopen it from **Stored notes**, and verify its content.
4. Delete a stored note, restart the app, and verify that it does not return.
5. Modify an existing file, close its tab with **Keep**, and verify that the original file on disk was not changed.

## Verified results

The Release x64 native build completed successfully. All 14 regression scenarios passed in Debug and Release configurations of the test runner. The build reports existing MSB3277 assembly-version conflict warnings for System.Security dependencies.

Windows functional checks confirmed that text reaches the private backup files, Keep removes a tab and retains its content, Stored notes reopens that content, closing the window restores both tabs on the next launch, and forcibly terminating the development process restores the saved text and selected tab on relaunch. The development application was left open for interactive verification. Physical power interruption has not been tested.
