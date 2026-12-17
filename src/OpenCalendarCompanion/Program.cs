using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Companion;
using Microsoft.Win32;

namespace OpenCalendarCompanion;

static class Program
{
    [STAThread]
    static void Main()
    {
        var app = new AppInfo("OpenCalendarCompanion", "Open Calendar Companion", "Open calendar",
            "https://outlook.office.com/calendar/view/day", Keys.C, Assembly.GetExecutingAssembly(), SeasonalThemes: true) { CanDockTop = true };
        CompanionApp.Run(app, (popup, tokens) =>
        {
            var log = DiagnosticLog.For(app);
            var source = new OutlookRestSource(tokens, diagnostics: log);
            var cache = new CalendarCache(app.DataFolder, log);
            int? latestView = null, latestSearch = null;
            popup.AccountChanging = () =>
            {
                latestView = latestSearch = null;
                cache.Clear();
                popup.Post(new { type = "accountReset" });
            };
            popup.SettingsRequested = () => popup.Post(new { type = "settings" });
            popup.AppMessage = async (type, m) =>
            {
                switch (type)
                {
                    case "load":
                        var id = m.GetProperty("id").GetInt32();
                        var purpose = PopupForm.Str(m, "purpose");
                        if (purpose == "search") latestSearch = id;
                        else
                        {
                            latestView = id;
                            latestSearch = null;
                        }
                        try
                        {
                            var extra = m.TryGetProperty("calendars", out var ids) && ids.ValueKind == JsonValueKind.Array
                                ? ids.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.String).Select(i => i.GetString()!).ToHashSet()
                                : [];
                            var start = DateTime.Parse(PopupForm.Str(m, "start"));
                            var end = DateTime.Parse(PopupForm.Str(m, "end"));
                            var data = await source.GetViewAsync(start, end, extra, calendars =>
                            {
                                if (purpose == "startup" && latestView == id && cache.Read(calendars, extra) is { } saved)
                                    popup.Post(new { type = "snapshot", id, saved.Start, saved.End, saved.Events, saved.Categories, saved.SavedAt, calendars });
                            });
                            popup.Post(new { type = "data", id, data.Events, data.Categories, data.Calendars, data.FailedCalendars, data.IsPartial });
                            if (latestView == id && purpose is "startup" or "view") cache.Save(start, end, extra, data);
                        }
                        catch (Exception ex)
                        {
                            // The page prints this string verbatim, and "load" answers here rather than through
                            // PopupForm.ReplyAsync, so this sink has to do the same job: the person gets the
                            // sentence written for them, the full exception goes where a developer looks.
                            System.Diagnostics.Debug.WriteLine(ex);
                            var accessDenied = ex is HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden };
                            if (accessDenied && (latestView == id || latestSearch == id))
                            {
                                latestView = latestSearch = null;
                                cache.Clear();
                            }
                            popup.Post(new { type = "error", id, message = FriendlyError.Message(ex), userFacing = ex is UserFacingException, accessDenied });
                        }
                        break;
                    case "openEvent": OpenEvent(app, m); break;
                    case "newEvent": NewEvent(PopupForm.Str(m, "opener")); break;
                    case "getTeamsAvailable": popup.Post(new { type = "teamsAvailable", available = TeamsAvailable() }); break;
                }
            };
        });
    }

    const string NewEventUrl = "https://outlook.office.com/calendar/deeplink/compose";

    static void OpenEvent(AppInfo app, JsonElement m)
    {
        var webLink = PopupForm.Str(m, "webLink");
        switch (PopupForm.Str(m, "opener"))
        {
            case "classic":
                try
                {
                    OutlookClassic.Open(PopupForm.Str(m, "subject"), PopupForm.Str(m, "start"),
                        PopupForm.Str(m, "end"), m.GetProperty("isAllDay").GetBoolean());
                    return;
                }
                catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException or FormatException)
                {
                    if (string.IsNullOrEmpty(webLink)) { MessageBox.Show(ex.Message, app.Name, MessageBoxButtons.OK, MessageBoxIcon.Error); return; }
                }
                break;
            case "teams" when OutlookRestSource.TeamsLink(PopupForm.Str(m, "id")) is { } teams && TeamsAvailable():
                PopupForm.OpenUrl(teams);
                return;
        }
        if (!string.IsNullOrEmpty(webLink)) PopupForm.OpenUrl(webLink);
    }

    static void NewEvent(string opener)
    {
        if (opener == "classic")
        {
            try { OutlookClassic.NewEvent(); return; }
            catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
        }
        else if (opener == "teams" && TeamsAvailable())
        {
            PopupForm.OpenUrl("msteams://teams.microsoft.com/l/meeting/new");
            return;
        }
        PopupForm.OpenUrl(NewEventUrl);
    }

    static bool TeamsAvailable()
    {
        using var key = Registry.ClassesRoot.OpenSubKey("msteams");
        return key != null;
    }
}