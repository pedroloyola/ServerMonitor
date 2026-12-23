using Microsoft.Extensions.Logging;
using ServerMonitor.App.Views;

namespace ServerMonitor.App.Services;

/// <summary>SVA-40: opens "Licenças de terceiros" over the main window (About, in Definições › Dados e servidores).</summary>
public sealed class ThirdPartyLicensesDialogService(
    IWindowContext windowContext,
    ThirdPartyNoticesReader reader,
    ILogger<ThirdPartyLicensesDialogService> logger)
{
    private bool _isOpen;

    /// <summary>Shows the dialog and returns once it is closed. A second call while it is open does nothing; a failure
    /// to show it is logged (the exception type only) and never thrown to the page.</summary>
    public async Task ShowAsync()
    {
        if (_isOpen)
        {
            return;
        }

        _isOpen = true;
        try
        {
            var dialog = new ThirdPartyLicensesDialog(reader, logger)
            {
                XamlRoot = windowContext.XamlRoot,
                RequestedTheme = windowContext.ActualTheme
            };
            await dialog.ShowAsync();
        }
        catch (Exception exception)
        {
            logger.LogWarning("The third-party licences dialog could not be shown. Exception type: {ExceptionType}.", exception.GetType().Name);
        }
        finally
        {
            _isOpen = false;
        }
    }
}
