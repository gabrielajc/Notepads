// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2019-2024, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Notepads.Controls.Dialog
{
    using System;
    using System.Threading.Tasks;
    using Windows.UI.Xaml.Controls;

    /// <summary>
    /// Closes one tab without conflating the app's private autosave copy with Save As.
    /// Keep archives the private copy, while Delete removes only Notepads session data.
    /// </summary>
    public sealed class SetCloseAutosaveDialog : NotepadsDialog
    {
        public SetCloseAutosaveDialog(string fileNameOrPath, Func<Task<bool>> keepAction, Func<Task<bool>> deleteAction)
        {
            Title = ResourceLoader.GetString("SetCloseAutosaveDialog_Title");
            Content = string.Format(ResourceLoader.GetString("SetCloseAutosaveDialog_Content"), fileNameOrPath);
            PrimaryButtonText = ResourceLoader.GetString("SetCloseAutosaveDialog_PrimaryButtonText");
            SecondaryButtonText = ResourceLoader.GetString("SetCloseAutosaveDialog_SecondaryButtonText");
            CloseButtonText = ResourceLoader.GetString("SetCloseAutosaveDialog_CloseButtonText");
            DefaultButton = ContentDialogButton.Primary;

            PrimaryButtonClick += async (dialog, args) =>
            {
                ContentDialogButtonClickDeferral deferral = args.GetDeferral();
                try
                {
                    args.Cancel = !await keepAction();
                }
                finally
                {
                    deferral.Complete();
                }
            };

            SecondaryButtonClick += async (dialog, args) =>
            {
                ContentDialogButtonClickDeferral deferral = args.GetDeferral();
                try
                {
                    args.Cancel = !await deleteAction();
                }
                finally
                {
                    deferral.Complete();
                }
            };
        }
    }
}
