using DynamicIsland.Services;
using Xunit;

namespace DynamicIsland.Tests;

/// <summary>The calendar, reminders and alarms: the cases the 2.3.0 beta testers sent (C01–C21, A01–A04).</summary>
public class CalendarTests
{
    private static string Ics(params string[] events) =>
        "BEGIN:VCALENDAR\r\nVERSION:2.0\r\n" + string.Join("", events.Select(e => "BEGIN:VEVENT\r\n" + e.Trim().Replace("\n", "\r\n") + "\r\nEND:VEVENT\r\n")) + "END:VCALENDAR\r\n";

    private static List<CalendarService.Event> Read(string ics, DateTime from, DateTime to) =>
        CalendarService.Parse(ics, from, to).OrderBy(e => e.Start).ToList();

    private const string Weekly = """
        UID:series-1
        SUMMARY:Планёрка
        DTSTART:20261201T090000
        DTEND:20261201T093000
        RRULE:FREQ=WEEKLY;COUNT=3
        """;

    [Fact]
    public void A_moved_occurrence_replaces_the_one_of_the_series()   // C02
    {
        var moved = """
            UID:series-1
            RECURRENCE-ID:20261208T090000
            SUMMARY:Планёрка
            DTSTART:20261208T120000
            DTEND:20261208T123000
            """;
        var got = Read(Ics(Weekly, moved), new DateTime(2026, 11, 30), new DateTime(2026, 12, 20));
        Assert.Equal([new DateTime(2026, 12, 1, 9, 0, 0), new DateTime(2026, 12, 8, 12, 0, 0), new DateTime(2026, 12, 15, 9, 0, 0)], got.Select(e => e.Start));
        Assert.Equal(new DateTime(2026, 12, 8, 12, 30, 0), got[1].End);
    }

    [Fact]
    public void A_cancelled_occurrence_is_gone_and_the_series_stays()   // C03
    {
        var cancelled = """
            UID:series-1
            RECURRENCE-ID:20261208T090000
            STATUS:CANCELLED
            DTSTART:20261208T090000
            """;
        var got = Read(Ics(Weekly, cancelled), new DateTime(2026, 11, 30), new DateTime(2026, 12, 20));
        Assert.Equal([new DateTime(2026, 12, 1, 9, 0, 0), new DateTime(2026, 12, 15, 9, 0, 0)], got.Select(e => e.Start));
    }

    [Fact]
    public void Exdate_leaves_a_date_out()
    {
        var got = Read(Ics(Weekly + "\nEXDATE:20261208T090000"), new DateTime(2026, 11, 30), new DateTime(2026, 12, 20));
        Assert.Equal(2, got.Count);
        Assert.DoesNotContain(got, e => e.Start.Date == new DateTime(2026, 12, 8));
    }

    [Fact]
    public void Monthly_on_the_31st_skips_short_months()   // C04
    {
        var got = Read(Ics("UID:m31\nSUMMARY:x\nDTSTART:20260131T100000\nRRULE:FREQ=MONTHLY;COUNT=4"), new DateTime(2026, 1, 1), new DateTime(2026, 12, 31));
        Assert.Equal([new DateTime(2026, 1, 31, 10, 0, 0), new DateTime(2026, 3, 31, 10, 0, 0), new DateTime(2026, 5, 31, 10, 0, 0), new DateTime(2026, 7, 31, 10, 0, 0)],
                     got.Select(e => e.Start));
    }

    [Fact]
    public void First_monday_of_the_month()   // C05
    {
        var got = Read(Ics("UID:1mo\nSUMMARY:x\nDTSTART:20260105T100000\nRRULE:FREQ=MONTHLY;BYDAY=1MO;COUNT=4"), new DateTime(2026, 1, 1), new DateTime(2026, 12, 31));
        Assert.Equal([new DateTime(2026, 1, 5), new DateTime(2026, 2, 2), new DateTime(2026, 3, 2), new DateTime(2026, 4, 6)], got.Select(e => e.Start.Date));
    }

    [Fact]
    public void Last_friday_and_monthly_by_set_position()
    {
        var got = Read(Ics("UID:lf\nSUMMARY:x\nDTSTART:20260130T100000\nRRULE:FREQ=MONTHLY;BYDAY=-1FR;COUNT=3"), new DateTime(2026, 1, 1), new DateTime(2026, 12, 31));
        Assert.Equal([new DateTime(2026, 1, 30), new DateTime(2026, 2, 27), new DateTime(2026, 3, 27)], got.Select(e => e.Start.Date));
        // the last working day of the month
        got = Read(Ics("UID:lw\nSUMMARY:x\nDTSTART:20260130T100000\nRRULE:FREQ=MONTHLY;BYDAY=MO,TU,WE,TH,FR;BYSETPOS=-1;COUNT=3"), new DateTime(2026, 1, 1), new DateTime(2026, 12, 31));
        Assert.Equal([new DateTime(2026, 1, 30), new DateTime(2026, 2, 27), new DateTime(2026, 3, 31)], got.Select(e => e.Start.Date));
    }

    [Fact]
    public void A_daily_series_begun_long_ago_is_still_there()   // C06
    {
        var got = Read(Ics("UID:old\nSUMMARY:x\nDTSTART:20200101T080000\nRRULE:FREQ=DAILY"), new DateTime(2026, 12, 1), new DateTime(2026, 12, 3, 23, 0, 0));
        Assert.Equal([new DateTime(2026, 12, 1, 8, 0, 0), new DateTime(2026, 12, 2, 8, 0, 0), new DateTime(2026, 12, 3, 8, 0, 0)], got.Select(e => e.Start));
    }

    [Fact]
    public void Every_other_week_counts_from_the_first_week()
    {
        var got = Read(Ics("UID:2w\nSUMMARY:x\nDTSTART:20200106T080000\nRRULE:FREQ=WEEKLY;INTERVAL=2;BYDAY=MO"), new DateTime(2026, 11, 30), new DateTime(2026, 12, 31));
        // 2020-01-06 is a Monday; weeks since: (2026-11-30 − 2020-01-06) / 7 = 360, even
        Assert.Equal([new DateTime(2026, 11, 30), new DateTime(2026, 12, 14), new DateTime(2026, 12, 28)], got.Select(e => e.Start.Date));
    }

    [Fact]
    public void The_29th_of_february_comes_back_in_leap_years()   // C07
    {
        var got = Read(Ics("UID:leap\nSUMMARY:x\nDTSTART;VALUE=DATE:20240229\nRRULE:FREQ=YEARLY;COUNT=3"), new DateTime(2024, 1, 1), new DateTime(2032, 12, 31));
        Assert.Equal([new DateTime(2024, 2, 29), new DateTime(2028, 2, 29), new DateTime(2032, 2, 29)], got.Select(e => e.Start));
        Assert.All(got, e => Assert.True(e.AllDay));
    }

    [Fact]
    public void A_repeat_keeps_its_own_zones_time_across_a_change_of_the_clocks()   // C08
    {
        var ics = Ics("UID:berlin\nSUMMARY:x\nDTSTART;TZID=Europe/Berlin:20260322T090000\nRRULE:FREQ=WEEKLY;COUNT=2");
        var got = Read(ics, new DateTime(2026, 3, 20), new DateTime(2026, 4, 2));
        Assert.Equal([new DateTime(2026, 3, 22, 8, 0, 0), new DateTime(2026, 3, 29, 7, 0, 0)], got.Select(e => e.Start.ToUniversalTime()));
        // the same with Windows' name of the zone, and a quoted one with a leading slash
        Assert.Equal(2, Read(ics.Replace("TZID=Europe/Berlin", "TZID=\"W. Europe Standard Time\""), new DateTime(2026, 3, 20), new DateTime(2026, 4, 2)).Count);
        Assert.Equal(new DateTime(2026, 3, 29, 7, 0, 0),
                     Read(ics.Replace("TZID=Europe/Berlin", "TZID=\"/Europe/Berlin\""), new DateTime(2026, 3, 20), new DateTime(2026, 4, 2))[1].Start.ToUniversalTime());
    }

    [Fact]
    public void Utc_times_and_until_in_utc()
    {
        var got = Read(Ics("UID:utc\nSUMMARY:x\nDTSTART:20261201T070000Z\nRRULE:FREQ=DAILY;UNTIL=20261203T070000Z"), new DateTime(2026, 11, 30), new DateTime(2026, 12, 10));
        Assert.Equal([new DateTime(2026, 12, 1, 7, 0, 0), new DateTime(2026, 12, 2, 7, 0, 0), new DateTime(2026, 12, 3, 7, 0, 0)], got.Select(e => e.Start.ToUniversalTime()));
    }

    [Fact]
    public void An_alarm_inside_an_event_doesnt_become_the_event()   // C13
    {
        var ev = """
            UID:alarm-1
            SUMMARY:Планёрка
            DESCRIPTION:Ссылка: https://telemost.yandex.ru/j/12345
            DTSTART:20261202T100000
            BEGIN:VALARM
            ACTION:EMAIL
            SUMMARY:Alarm notification
            DESCRIPTION:This is an event reminder
            TRIGGER:-PT10M
            END:VALARM
            """;
        var got = Read(Ics(ev), new DateTime(2026, 12, 1), new DateTime(2026, 12, 3));
        var e = Assert.Single(got);
        Assert.Equal("Планёрка", e.Title);
        Assert.Equal("https://telemost.yandex.ru/j/12345", e.Link);
    }

    [Fact]
    public void Daily_on_weekdays_skips_the_weekend()   // C14
    {
        var got = Read(Ics("UID:wd\nSUMMARY:x\nDTSTART:20261205T090000\nRRULE:FREQ=DAILY;BYDAY=MO,TU,WE,TH,FR;COUNT=3"), new DateTime(2026, 12, 1), new DateTime(2026, 12, 31));
        Assert.Equal([new DateTime(2026, 12, 7), new DateTime(2026, 12, 8), new DateTime(2026, 12, 9)], got.Select(e => e.Start.Date));
    }

    [Fact]
    public void A_capital_N_is_a_new_line()   // C16
    {
        var e = Assert.Single(Read(Ics("UID:n\nSUMMARY:Первая\\NВторая\\, третья\nDTSTART:20261202T100000"), new DateTime(2026, 12, 1), new DateTime(2026, 12, 3)));
        Assert.Equal("Первая Вторая, третья", e.Title);
    }

    [Fact]
    public void A_meeting_lasts_until_its_end()   // C17
    {
        var e = Assert.Single(Read(Ics("UID:d\nSUMMARY:x\nDTSTART:20261202T100000\nDURATION:PT1H30M"), new DateTime(2026, 12, 1), new DateTime(2026, 12, 3)));
        Assert.Equal(new DateTime(2026, 12, 2, 11, 30, 0), e.End);
        // still read while it goes on: begun before "from", over after it
        Assert.Single(Read(Ics("UID:d\nSUMMARY:x\nDTSTART:20261202T100000\nDTEND:20261202T120000"), new DateTime(2026, 12, 2, 11, 0, 0), new DateTime(2026, 12, 3)));
    }

    [Fact]
    public void Rdate_adds_a_date()
    {
        var got = Read(Ics("UID:r\nSUMMARY:x\nDTSTART:20261202T100000\nRDATE:20261209T100000,20261216T100000"), new DateTime(2026, 12, 1), new DateTime(2026, 12, 31));
        Assert.Equal(3, got.Count);
    }

    [Fact]
    public void A_broken_rule_doesnt_throw()   // PAT08
    {
        var got = Read(Ics("UID:b\nSUMMARY:x\nDTSTART:20261202T100000\nRRULE:FREQ=WEEKLY;BYDAY=X,,1;INTERVAL=0"), new DateTime(2026, 12, 1), new DateTime(2026, 12, 20));
        Assert.NotEmpty(got);
    }

    // ------------------------------------------------------------------ "when" for reminders

    private static readonly DateTime Now = new(2026, 12, 1, 15, 0, 0);   // a Tuesday

    [Theory]
    [InlineData("через 20 мин", 2026, 12, 1, 15, 20)]
    [InlineData("через 2 часа", 2026, 12, 1, 17, 0)]
    [InlineData("через 3 дня", 2026, 12, 4, 15, 0)]          // C10: was today 03:00
    [InlineData("через 2 недели", 2026, 12, 15, 15, 0)]      // C10: was tomorrow 02:00
    [InlineData("через 2 месяца", 2027, 2, 1, 15, 0)]        // C09: was two minutes
    [InlineData("in 2 months", 2027, 2, 1, 15, 0)]
    [InlineData("in 45 min", 2026, 12, 1, 15, 45)]
    [InlineData("завтра 9.05", 2026, 12, 2, 9, 5)]           // C11: was 9 May
    [InlineData("завтра 14.30", 2026, 12, 2, 14, 30)]        // C11: was not read
    [InlineData("14.30", 2026, 12, 2, 14, 30)]
    [InlineData("15.12 14:00", 2026, 12, 15, 14, 0)]
    [InlineData("tomorrow 3pm", 2026, 12, 2, 15, 0)]         // C12
    [InlineData("tomorrow 9:30 am", 2026, 12, 2, 9, 30)]
    [InlineData("11 pm", 2026, 12, 1, 23, 0)]
    [InlineData("сегодня 14:00", 2026, 12, 1, 14, 0)]        // C01: today, passed: stays today (the form says so)
    [InlineData("14:00", 2026, 12, 2, 14, 0)]                // no day said: the next 14:00
    [InlineData("18:30", 2026, 12, 1, 18, 30)]
    [InlineData("послезавтра 8:00", 2026, 12, 3, 8, 0)]
    public void Reads_when(string text, int y, int mo, int d, int h, int mi) =>
        Assert.Equal(new DateTime(y, mo, d, h, mi, 0), CalendarService.ParseWhen(text, Now));

    [Theory]
    [InlineData("через 5 лет")]   // a unit it doesn't know: not an hour of the day
    [InlineData("когда-нибудь")]
    [InlineData("31.02")]
    public void Doesnt_guess(string text) => Assert.Null(CalendarService.ParseWhen(text, Now));

    [Theory]
    [InlineData("позвонить маме завтра в 9:00", "позвонить маме")]
    [InlineData("купить хлеб через 20 мин", "купить хлеб")]
    [InlineData("call mum tomorrow 3pm", "call mum")]
    [InlineData("18:30", "")]
    public void The_words_without_the_time(string text, string words) => Assert.Equal(words, CalendarService.WithoutWhen(text));

    // ------------------------------------------------------------------ alarms

    [Fact]
    public void An_alarm_just_before_midnight_rings_just_after_it()   // A01
    {
        var a = new Alarm { Time = new TimeSpan(23, 59, 0), Days = AlarmService.Everyday };
        Assert.True(AlarmService.IsDue(a, new DateTime(2026, 12, 2, 0, 1, 0)));
        AlarmService.Rang(a, new DateTime(2026, 12, 2, 0, 1, 0));
        Assert.False(AlarmService.IsDue(a, new DateTime(2026, 12, 2, 0, 2, 0)));
        // the next night it rings again
        Assert.True(AlarmService.IsDue(a, new DateTime(2026, 12, 2, 23, 59, 10)));
    }

    [Fact]
    public void An_alarm_set_for_a_time_already_past_waits_for_tomorrow()   // A02
    {
        var made = new DateTime(2026, 12, 1, 7, 5, 0);
        var a = new Alarm { Time = new TimeSpan(7, 0, 0), Days = 0, Armed = made };
        Assert.False(AlarmService.IsDue(a, made));
        Assert.Equal(new DateTime(2026, 12, 2, 7, 0, 0), AlarmService.Next(a, made));
        Assert.True(AlarmService.IsDue(a, new DateTime(2026, 12, 2, 7, 0, 5)));
        AlarmService.Rang(a, new DateTime(2026, 12, 2, 7, 0, 5));
        Assert.False(a.Enabled);   // once: done
    }

    [Fact]
    public void A_snoozed_alarm_rings_again_once_in_five_minutes()   // A03
    {
        var a = new Alarm { Time = new TimeSpan(7, 0, 0), Days = 0 };
        var rang = new DateTime(2026, 12, 1, 7, 0, 2);
        AlarmService.Rang(a, rang);
        AlarmService.Snooze(a, rang);
        Assert.False(AlarmService.IsDue(a, rang.AddMinutes(4)));
        Assert.Equal(rang.AddMinutes(5), AlarmService.Next(a, rang.AddMinutes(1)));
        Assert.True(AlarmService.IsDue(a, rang.AddMinutes(5)));
        AlarmService.Rang(a, rang.AddMinutes(5));
        Assert.False(AlarmService.IsDue(a, rang.AddMinutes(6)));
        Assert.Null(AlarmService.Next(a, rang.AddMinutes(6)));
    }

    [Fact]
    public void A_weekday_alarm_after_midnight_counts_the_day_it_was_set_for()
    {
        // Friday 23:58 on weekdays only: Saturday 00:03 still rings Friday's
        var a = new Alarm { Time = new TimeSpan(23, 58, 0), Days = AlarmService.Weekdays };
        Assert.True(AlarmService.IsDue(a, new DateTime(2026, 12, 5, 0, 3, 0)));
        // but Saturday's own 23:58 doesn't ring
        Assert.False(AlarmService.IsDue(a, new DateTime(2026, 12, 5, 23, 58, 30)));
    }

    // ------------------------------------------------------------------ timers

    [Fact]
    public void A_short_timer_says_seconds()   // T03
    {
        Assert.Contains("30", TimerService.Spent(TimeSpan.FromSeconds(30)));
        Assert.Contains("1", TimerService.Spent(TimeSpan.FromSeconds(90)));
        Assert.Contains("30", TimerService.Spent(TimeSpan.FromSeconds(90)));
        Assert.False(TimerService.Spent(TimeSpan.FromSeconds(30)).StartsWith("0"));   // was "0 мин прошло"
    }
}
