using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StarterNG.Application;
using StarterNG.Domain.Settings;
using StarterNG.Infrastructure;
using StarterNG.Views;

namespace StarterNG;

/// <summary>
/// Sending crash reports: asked after a crash the starter watched, and at the start of the starter for the reports
/// of runs it didn't watch; sent in the background, again at a later start when the server couldn't be reached.
/// Nothing of it shows while there is no server (none set in the settings, no EU07_CRASH_SERVER).
/// </summary>
public partial class MainWindow
{
    private bool _askingAboutReports;

    /// <summary>At the start of the starter: the reports nobody answered for, then whatever waits to go.</summary>
    private async Task OfferCrashReportsAtStartAsync()
    {
        var services = AppServices.Current;
        if (services.CrashTransport() is null)
            return;
        services.CrashReports.Apply(services.Settings.CrashReports);
        var unanswered = services.CrashReports.Unanswered();
        if (unanswered.Count > 0)
            await AskAboutReportsAsync(unanswered);
        SendCrashReportsInBackground();
    }

    /// <summary>After a crash the starter watched: the report of that crash.</summary>
    private async Task OfferCrashReportAsync(string? dump)
    {
        var services = AppServices.Current;
        if (dump is null || services.CrashTransport() is null || services.CrashReports.ReportOf(dump) is not { } folder)
            return;
        switch (services.Settings.CrashReports)
        {
            case CrashReportConsent.Always:
                services.CrashReports.Queue(folder, CrashReportConsent.Always);
                break;
            case CrashReportConsent.Never:
                services.CrashReports.Decline(folder);
                break;
            default:
                if (services.CrashReports.State(folder) is null)
                    await AskAboutReportsAsync(new[] { folder });
                break;
        }
        SendCrashReportsInBackground();
    }

    private async Task AskAboutReportsAsync(IReadOnlyList<string> folders)
    {
        if (_askingAboutReports)
            return;
        _askingAboutReports = true;
        try
        {
            var outbox = AppServices.Current.CrashReports;
            var ids = folders.Select(folder => SimulatorAftermath.CrashIdOf(AppServices.Current.Files, Path.Combine(folder, "crash.dmp")))
                             .Where(id => id is not null)
                             .ToList();
            string which = ids.Count > 0 ? string.Join(", ", ids) : folders.Count.ToString(System.Globalization.CultureInfo.CurrentCulture);
            string message = string.Format(App.Loc["CrashSendQuestion"], which, outbox.Folder);
            bool? answer = await MessageBox.Choose(this, message, App.Loc["CrashSendTitle"], App.Loc["CrashSendYes"], App.Loc["CrashSendNo"]);
            // closed without an answer: asked again at the next start, for two weeks at most
            if (answer is null)
                return;
            foreach (string folder in folders)
            {
                if (answer.Value)
                    outbox.Queue(folder, CrashReportConsent.Ask);
                else
                    outbox.Decline(folder);
            }
        }
        finally
        {
            _askingAboutReports = false;
        }
    }

    private static void SendCrashReportsInBackground()
    {
        var services = AppServices.Current;
        if (services.CrashTransport() is not { } transport)
            return;
        _ = Task.Run(async () =>
        {
            try
            {
                int sent = await services.CrashReports.SendDueAsync(transport, CancellationToken.None).ConfigureAwait(false);
                if (sent > 0)
                    Diagnostics.Log($"crash reports sent: {sent}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                services.Log.Log("sending crash reports", ex);
            }
        });
    }
}
