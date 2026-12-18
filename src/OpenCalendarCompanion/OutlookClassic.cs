using System.Collections;
using System.Globalization;
using System.Runtime.InteropServices;

namespace OpenCalendarCompanion;

internal sealed record AppointmentCandidate(string EntryId, string Subject, DateTime Start, DateTime End, bool IsAllDay);

internal static class OutlookClassic
{
    const int CalendarFolder = 9;
    const int AppointmentClass = 26;
    const int AppointmentItem = 1;

    public static void OpenCalendar() => DisplayCalendar(null);

    public static void Open(string subject, string start, string end, bool isAllDay)
    {
        var wanted = new AppointmentCandidate("", subject, ParseDate(start), ParseDate(end), isAllDay);
        if (string.IsNullOrWhiteSpace(subject) || wanted.End <= wanted.Start)
            throw new ArgumentException("The selected appointment has invalid details.");
        DisplayCalendar(wanted);
    }

    static void DisplayCalendar(AppointmentCandidate? wanted)
    {
        object? application = null, session = null, folder = null, items = null, filtered = null, selected = null;
        try
        {
            application = CreateApplication();
            dynamic outlook = application;
            session = outlook.GetNamespace("MAPI");
            dynamic mapi = session;
            folder = mapi.GetDefaultFolder(CalendarFolder);
            dynamic calendar = folder;
            if (wanted == null)
            {
                calendar.Display();
                return;
            }
            items = calendar.Items;
            dynamic appointments = items;
            appointments.Sort("[Start]");
            appointments.IncludeRecurrences = true;
            var from = wanted.Start.AddMinutes(-1).ToString("g", CultureInfo.CurrentCulture);
            var until = wanted.Start.AddMinutes(1).ToString("g", CultureInfo.CurrentCulture);
            filtered = appointments.Restrict($"[Start] >= '{from}' AND [Start] < '{until}'");
            var candidates = new List<AppointmentCandidate>();
            foreach (object item in (IEnumerable)filtered)
            {
                try
                {
                    dynamic appointment = item;
                    if ((int)appointment.Class != AppointmentClass) continue;
                    var candidate = new AppointmentCandidate(
                        (string)appointment.EntryID, (string)appointment.Subject,
                        (DateTime)appointment.Start, (DateTime)appointment.End,
                        (bool)appointment.AllDayEvent);
                    candidates.Add(candidate);
                    if (selected == null && Matches(candidate, wanted)) selected = item;
                }
                finally { if (!ReferenceEquals(selected, item)) Release(item); }
            }

            if (FindMatch(candidates, wanted) == null)
                throw new InvalidOperationException("This appointment was not found in Outlook Classic's default calendar. Check that Outlook Classic is signed in to the same account.");
            if (selected == null) throw new InvalidOperationException("The selected Outlook Classic appointment is unavailable.");
            dynamic result = selected;
            result.Display();
        }
        finally
        {
            Release(selected);
            Release(filtered);
            Release(items);
            Release(folder);
            Release(session);
            Release(application);
        }
    }

    public static void NewEvent()
    {
        object? application = null, appointment = null;
        try
        {
            application = CreateApplication();
            dynamic outlook = application;
            appointment = outlook.CreateItem(AppointmentItem);
            dynamic item = appointment;
            item.Display();
        }
        finally
        {
            Release(appointment);
            Release(application);
        }
    }

    internal static string? FindMatch(IEnumerable<AppointmentCandidate> candidates, AppointmentCandidate wanted)
    {
        string? match = null;
        foreach (var candidate in candidates)
        {
            if (!Matches(candidate, wanted)) continue;
            if (match != null)
                throw new InvalidOperationException("More than one Outlook Classic appointment matches this event. Nothing was opened.");
            match = candidate.EntryId;
        }
        return match;
    }

    static bool Matches(AppointmentCandidate candidate, AppointmentCandidate wanted) =>
        string.Equals(candidate.Subject, wanted.Subject, StringComparison.OrdinalIgnoreCase) &&
        candidate.IsAllDay == wanted.IsAllDay &&
        Math.Abs((candidate.Start - wanted.Start).TotalSeconds) < 60 &&
        Math.Abs((candidate.End - wanted.End).TotalSeconds) < 60;

    static DateTime ParseDate(string value) =>
        DateTime.ParseExact(value, "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None);

    static object CreateApplication()
    {
        var type = Type.GetTypeFromProgID("Outlook.Application")
            ?? throw new InvalidOperationException("Outlook Classic is not installed.");
        return Activator.CreateInstance(type)
            ?? throw new InvalidOperationException("Outlook Classic could not be started.");
    }

    static void Release(object? value)
    {
        if (value != null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
    }
}
