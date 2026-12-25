using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal enum ChinaDayKind { Unlisted, Workday, Weekend, Holiday, Makeup }

internal sealed class ChinaCalendarDay
{
    internal readonly DateTime Date;
    internal readonly ChinaDayKind Kind;
    internal readonly string Lunar, Holiday, Detail;

    internal ChinaCalendarDay(DateTime date, string lunar, ChinaDayKind kind, string detail, string holiday = null)
    {
        Date = date;
        Lunar = lunar;
        Kind = kind;
        Holiday = holiday;
        Detail = detail;
    }

    internal string Caption { get { return Holiday ?? Drawing.WeekdayText(Date); } }
    internal string Marker
    { get { return Kind == ChinaDayKind.Makeup ? "班" : Kind == ChinaDayKind.Holiday || Kind == ChinaDayKind.Weekend ? "休" : ""; } }
    internal string FullDate
    {
        get
        {
            return Drawing.DateText(Date) + " " + Drawing.WeekdayText(Date) +
                (String.IsNullOrEmpty(Lunar) ? "" : "，农历" + Lunar);
        }
    }
    internal string Hint { get { return FullDate + Environment.NewLine + Detail; } }
}

internal static class ChinaCalendar
{
    private sealed class Notice
    {
        public int Year { get; set; }
        public HolidayRange[] Holidays { get; set; }
    }

    private sealed class HolidayRange
    {
        public string Name { get; set; }
        public string From { get; set; }
        public string Through { get; set; }
        public string[] Makeup { get; set; }
    }

    private sealed class Schedule
    {
        internal readonly Dictionary<DateTime, DayOverride> Days = new Dictionary<DateTime, DayOverride>();
        internal readonly HashSet<int> Years = new HashSet<int>();
    }

    private sealed class DayOverride
    {
        internal string Holiday, Detail;
        internal ChinaDayKind Kind;
    }

    private static readonly Schedule Arrangements = LoadSchedule();
    private static readonly string[] Months = "正月 二月 三月 四月 五月 六月 七月 八月 九月 十月 十一月 腊月".Split(' ');
    private static readonly string[] Days = ("初一 初二 初三 初四 初五 初六 初七 初八 初九 初十 " +
        "十一 十二 十三 十四 十五 十六 十七 十八 十九 二十 廿一 廿二 廿三 廿四 廿五 廿六 廿七 廿八 廿九 三十").Split(' ');

    internal static string ShortDate(DateTime date) { return date.ToString("M月d日", CultureInfo.InvariantCulture); }

    internal static bool IsWeekend(DayOfWeek day)
    { return day == DayOfWeek.Saturday || day == DayOfWeek.Sunday; }

    private static string LunarDate(DateTime date)
    {
        var calendar = new ChineseLunisolarCalendar();
        if (date < calendar.MinSupportedDateTime || date > calendar.MaxSupportedDateTime) return "";
        int month = calendar.GetMonth(date);
        int leapMonth = calendar.GetLeapMonth(calendar.GetYear(date));
        bool leap = month == leapMonth;
        if (leapMonth > 0 && month >= leapMonth) month--;
        return (leap ? "闰" : "") + Months[month-1] + Days[calendar.GetDayOfMonth(date)-1];
    }

    internal static ChinaCalendarDay For(DateTime date)
    {
        date = date.Date;
        string lunar = LunarDate(date);
        DayOverride day;
        if (Arrangements.Days.TryGetValue(date, out day))
            return new ChinaCalendarDay(date, lunar, day.Kind, day.Detail, day.Holiday);
        if (!Arrangements.Years.Contains(date.Year))
            return new ChinaCalendarDay(date, lunar, ChinaDayKind.Unlisted, "当年放假调休表待更新");
        return IsWeekend(date.DayOfWeek)
            ? new ChinaCalendarDay(date, lunar, ChinaDayKind.Weekend, "普通周末休息")
            : new ChinaCalendarDay(date, lunar, ChinaDayKind.Workday, "普通工作日");
    }

    private static DateTime CivilDate(string value)
    { return DateTime.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None); }

    private static Schedule LoadSchedule()
    {
        var schedule = new Schedule();
        try
        {
            using(var resource = typeof(ChinaCalendar).Assembly.GetManifestResourceStream("RemainingMonitor.ChinaHolidays.json"))
            {
                if (resource == null) return schedule;
                using(var reader = new StreamReader(resource))
                {
                    var notices = new JavaScriptSerializer().Deserialize<Notice[]>(reader.ReadToEnd());
                    if (notices == null) return schedule;
                    foreach (var notice in notices)
                    {
                        if (notice == null || notice.Holidays == null || notice.Holidays.Length == 0) return new Schedule();
                        schedule.Years.Add(notice.Year);
                        foreach (var holiday in notice.Holidays)
                        {
                            var from = CivilDate(holiday.From);
                            var through = CivilDate(holiday.Through);
                            if (through < from || String.IsNullOrEmpty(holiday.Name)) return new Schedule();
                            var leave = new DayOverride { Kind = ChinaDayKind.Holiday, Holiday = holiday.Name,
                                Detail = holiday.Name + "放假（" + ShortDate(from) +
                                    (from == through ? "" : "–" + ShortDate(through)) + "）" };
                            for (var date = from; date <= through; date = date.AddDays(1)) schedule.Days.Add(date, leave);
                            var work = new DayOverride { Kind = ChinaDayKind.Makeup, Holiday = holiday.Name,
                                Detail = holiday.Name + "调休上班" };
                            foreach (var date in holiday.Makeup ?? new string[0]) schedule.Days.Add(CivilDate(date), work);
                        }
                    }
                }
            }
        }
        catch (IOException) { return new Schedule(); }
        catch (FormatException) { return new Schedule(); }
        catch (ArgumentException) { return new Schedule(); }
        catch (InvalidOperationException) { return new Schedule(); }
        return schedule;
    }
}

internal sealed class ChinaMonthPopup : Form
{
    private sealed class DayButton : Button
    {
        private const TextFormatFlags TextFlags = TextFormatFlags.HorizontalCenter |
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
        private readonly Font markerFont;
        private string number = "", marker = "";

        internal DayButton(Font markerFont) { this.markerFont = markerFont; }

        internal void SetDateText(string number, string marker)
        {
            this.number = number;
            this.marker = marker;
            Text = marker.Length == 0 ? number : number + " " + marker;
        }

        private void PaintDate(Graphics graphics)
        {
            if (marker.Length == 0)
            {
                TextRenderer.DrawText(graphics, number, Font, ClientRectangle, ForeColor, TextFlags);
                return;
            }
            int numberWidth = TextRenderer.MeasureText(graphics, number, Font, Size.Empty, TextFlags).Width;
            int markerWidth = TextRenderer.MeasureText(graphics, marker, markerFont, Size.Empty, TextFlags).Width;
            int gap = Math.Max(1, (int)Math.Round(markerFont.Size / 5));
            int left = (Width - numberWidth - gap - markerWidth) / 2;
            TextRenderer.DrawText(graphics, number, Font,
                new Rectangle(left, 0, numberWidth, Height), ForeColor, TextFlags);
            TextRenderer.DrawText(graphics, marker, markerFont,
                new Rectangle(left + numberWidth + gap, 0, markerWidth, Height), ForeColor, TextFlags);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            bool hovered = ClientRectangle.Contains(PointToClient(Cursor.Position));
            e.Graphics.Clear(hovered ? FlatAppearance.MouseOverBackColor : BackColor);
            PaintDate(e.Graphics);
            if (FlatAppearance.BorderSize != 0)
                using (var pen = new Pen(FlatAppearance.BorderColor))
                    e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle,-2,-2), ForeColor, BackColor);
        }
    }

    private const int LogicalWidth = 314, MaxHeight = 302;
    private readonly float scale;
    private readonly Rectangle anchor, work;
    private DateTime today, selected;
    private readonly Label heading, fullDate, arrangement;
    private readonly Button previous, next;
    private readonly DayButton[] days = new DayButton[42];
    private readonly Font body, todayBody, title, small;
    private readonly Color edge, secondary, weekend, past, rest, makeup, highlight;

    internal ChinaMonthPopup(DateTime today, bool dark, float scale, Rectangle anchor, Rectangle work)
    {
        this.today = selected = today.Date;
        this.anchor = anchor;
        this.work = work;
        this.scale = Math.Min(scale, Math.Min(work.Width / (float)LogicalWidth, work.Height / (float)MaxHeight));
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        Text = AccessibleName = "月历";
        BackColor = dark ? Color.FromArgb(28, 36, 51) : Color.FromArgb(245, 249, 255);
        ForeColor = dark ? Color.FromArgb(235, 239, 246) : Color.FromArgb(28, 43, 63);
        edge = dark ? Color.FromArgb(73, 91, 119) : Color.FromArgb(174, 194, 221);
        secondary = VisualStyle.SecondaryText(dark);
        weekend = dark ? Color.FromArgb(151, 191, 236) : Color.FromArgb(43, 89, 143);
        past = dark ? Color.FromArgb(137, 143, 153) : Color.FromArgb(104, 111, 120);
        rest = dark ? Color.FromArgb(128, 226, 193) : Color.FromArgb(15, 104, 76);
        makeup = dark ? Color.FromArgb(251, 197, 125) : Color.FromArgb(122, 66, 13);
        highlight = dark ? Color.FromArgb(154, 195, 251) : Color.FromArgb(44, 100, 167);
        body = Typography.Text(12 * this.scale);
        todayBody = new Font(Typography.TextFamily, 15 * this.scale, FontStyle.Bold, GraphicsUnit.Pixel);
        title = Typography.Heading(14 * this.scale);
        small = Typography.Text(11 * this.scale);
        Font = body;
        previous = AddButton("‹", "上个月", Pixels(10, 8, 28, 28));
        next = AddButton("›", "下个月", Pixels(276, 8, 28, 28));
        previous.Font = next.Font = title;
        previous.Click += delegate { MoveMonth(-1); };
        next.Click += delegate { MoveMonth(1); };
        heading = AddLabel("", Pixels(40, 8, 234, 28), title, ContentAlignment.MiddleCenter);
        string[] weekdays = "日 一 二 三 四 五 六".Split(' ');
        for (int column = 0; column < weekdays.Length; column++)
        {
            var weekday = AddLabel(weekdays[column], Pixels(10 + column * 42, 38, 42, 22), small, ContentAlignment.MiddleCenter);
            weekday.ForeColor = ChinaCalendar.IsWeekend((DayOfWeek)column) ? weekend : secondary;
        }
        for (int index = 0; index < days.Length; index++)
        {
            var button = days[index] = new DayButton(small);
            AddButton("", "", Pixels(12 + (index % 7) * 42, 62 + (index / 7) * 30, 38, 28), button);
            button.Click += delegate { selected = (DateTime)button.Tag; ShowMonth(); };
        }
        fullDate = AddLabel("", Pixels(12, 249, 290, 22), body, ContentAlignment.MiddleLeft);
        arrangement = AddLabel("", Pixels(12, 270, 290, 22), small, ContentAlignment.MiddleLeft);
        ShowMonth();
    }

    internal static Point PositionNear(Rectangle anchor, Rectangle work, Size size, int gap)
    {
        int y = anchor.Bottom + gap;
        if (y + size.Height > work.Bottom && anchor.Top - gap - size.Height >= work.Top)
            y = anchor.Top - gap - size.Height;
        return new Point(Math.Max(work.Left, Math.Min(anchor.Right - size.Width, work.Right - size.Width)),
            Math.Max(work.Top, Math.Min(y, work.Bottom - size.Height)));
    }

    private Rectangle Pixels(int x, int y, int width, int height)
    {
        return Rectangle.FromLTRB((int)Math.Round(x * scale), (int)Math.Round(y * scale),
            (int)Math.Round((x + width) * scale), (int)Math.Round((y + height) * scale));
    }

    private Button AddButton(string text, string name, Rectangle bounds, Button button = null)
    {
        button = button ?? new Button();
        button.Text = text;
        button.AccessibleName = name;
        button.Bounds = bounds;
        button.FlatStyle = FlatStyle.Flat;
        button.UseVisualStyleBackColor = false;
        button.Cursor = Cursors.Hand;
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = Blend(BackColor, highlight, .17f);
        Controls.Add(button);
        return button;
    }

    private Label AddLabel(string text, Rectangle bounds, Font font, ContentAlignment alignment)
    {
        var label = new Label { Text = text, Bounds = bounds, Font = font, TextAlign = alignment, AutoEllipsis = true };
        Controls.Add(label);
        return label;
    }

    private void MoveMonth(int delta)
    {
        selected = selected.AddMonths(delta);
        ShowMonth();
    }

    internal void UpdateToday(DateTime date)
    {
        date = date.Date;
        if (date == today) return;
        if (selected == today) selected = date;
        today = date;
        ShowMonth();
    }

    private void ShowMonth()
    {
        var start = new DateTime(selected.Year, selected.Month, 1);
        int offset = (int)start.DayOfWeek;
        int count = DateTime.DaysInMonth(start.Year, start.Month);
        heading.Text = start.ToString("yyyy年M月", CultureInfo.InvariantCulture);
        previous.Enabled = !(start.Year == 1 && start.Month == 1);
        next.Enabled = !(start.Year == 9999 && start.Month == 12);
        for (int index = 0; index < days.Length; index++)
        {
            var button = days[index];
            int number = index - offset + 1;
            button.Visible = number >= 1 && number <= count;
            if (number < 1 || number > count) continue;
            var date = start.AddDays(number - 1);
            var day = ChinaCalendar.For(date);
            bool isToday = date == today;
            bool isSelected = date == selected;
            bool weekendDay = ChinaCalendar.IsWeekend(date.DayOfWeek);
            bool officialArrangement = day.Kind == ChinaDayKind.Holiday || day.Kind == ChinaDayKind.Makeup;
            var ink = date < today ? past : DayTone(day);
            var dayFill = weekendDay || officialArrangement ? Blend(BackColor, ink, officialArrangement ? .13f : .09f) : BackColor;
            button.Tag = date;
            button.SetDateText(number.ToString(CultureInfo.InvariantCulture), day.Marker);
            button.AccessibleName = day.FullDate + "，" + day.Detail;
            button.AccessibleDescription = isToday ? "今天" : "";
            button.Font = isToday ? todayBody : body;
            button.ForeColor = ink;
            button.BackColor = isSelected ? Blend(BackColor, highlight, .22f) : dayFill;
            button.FlatAppearance.BorderColor = highlight;
            button.FlatAppearance.BorderSize = isSelected || isToday ? 1 : 0;
        }
        var detail = ChinaCalendar.For(selected);
        int footerTop = 69 + ((offset + count + 6) / 7) * 30;
        fullDate.Bounds = Pixels(12, footerTop, 290, 22);
        arrangement.Bounds = Pixels(12, footerTop + 21, 290, 22);
        fullDate.Text = detail.FullDate;
        arrangement.Text = detail.Detail;
        arrangement.ForeColor = DayTone(detail);
        ClientSize = Pixels(0, 0, LogicalWidth, footerTop + 53).Size;
        Location = PositionNear(anchor, work, Size, Math.Max(2, (int)Math.Round(5 * scale)));
        Invalidate();
    }

    private Color DayTone(ChinaCalendarDay day)
    {
        return day.Kind == ChinaDayKind.Holiday ? rest : day.Kind == ChinaDayKind.Makeup ? makeup :
            ChinaCalendar.IsWeekend(day.Date.DayOfWeek) ? weekend : ForeColor;
    }

    private static Color Blend(Color background, Color tone, float mix)
    {
        return Color.FromArgb((int)(background.R + (tone.R - background.R) * mix),
            (int)(background.G + (tone.G - background.G) * mix), (int)(background.B + (tone.B - background.B) * mix));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using (var pen = new Pen(edge))
        {
            e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
            int line = fullDate.Top - (int)Math.Round(3 * scale);
            e.Graphics.DrawLine(pen, fullDate.Left, line, fullDate.Right, line);
        }
    }

    protected override bool ProcessDialogKey(Keys keyData)
    {
        if (keyData != Keys.Escape) return base.ProcessDialogKey(keyData);
        Close();
        return true;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) { body.Dispose(); todayBody.Dispose(); title.Dispose(); small.Dispose(); }
    }
}

internal sealed partial class BatteryWidget
{
    private ChinaMonthPopup calendarPopup;
    private bool CalendarOpen { get { return calendarPopup != null; } }

    private void ToggleCalendar(RectangleF bounds)
    {
        if (CalendarOpen) { CloseCalendar(); return; }
        if (settingsOpen || dataStatusOpen || IsDisposed || Disposing) return;
        var anchor = RectangleToScreen(ScaleSlot(bounds));
        var work = Screen.FromRectangle(anchor).WorkingArea;
        var popup = new ChinaMonthPopup(DateTime.Today, dark, scale, anchor, work) { TopMost = TopMost };
        calendarPopup = popup;
        clickCollapseAt = DateTime.MaxValue;
        popup.Deactivate += delegate
        {
            if (popup.IsDisposed || !popup.IsHandleCreated) return;
            popup.BeginInvoke((MethodInvoker)delegate
            {
                if (!popup.IsDisposed && !popup.ContainsFocus && !ContainsFocus && ActiveForm != this) popup.Close();
            });
        };
        popup.FormClosed += delegate
        {
            calendarPopup = null;
            if (!IsDisposed && !Disposing) { UpdateHoverPolling(); HandleDeactivation(); }
        };
        UpdateHoverPolling();
        popup.Show(this);
    }

    private void CloseCalendar()
    {
        if (calendarPopup != null && !calendarPopup.IsDisposed) calendarPopup.Close();
    }
}

internal static class ChinaDateDrawing
{
    internal static void PaintCard(Graphics g, RectangleF frame, DateTime date, bool dark)
    {
        var day = ChinaCalendar.For(date);
        bool shortFrame = frame.Height < 55;
        var body = RectangleF.Inflate(frame, -6.5f, shortFrame ? -3 : -5);
        float headerHeight = shortFrame ? 10 : 12;
        float lunarHeight = shortFrame ? 11 : 13;
        var middle = RectangleF.FromLTRB(body.Left, body.Top + headerHeight, body.Right, body.Bottom - lunarHeight);
        var footer = new RectangleF(body.Left, middle.Bottom, body.Width, lunarHeight);
        const float occasionWidth = 24;
        using(var shape = Drawing.Rounded(RectangleF.Inflate(frame,-.6f,-.6f),8))
        using(var surface = new SolidBrush(VisualStyle.Face(dark)))
            g.FillPath(surface, shape);
        using(var dayFont = Typography.Number(shortFrame ? 23 : 32))
        using(var monthFont = Typography.Heading(shortFrame ? 8.5f : 10))
        using(var small = Typography.Text(shortFrame ? 8.5f : 9.5f))
        using(var lunarFont = Typography.Text(shortFrame ? 9f : 10.6f))
        using(var primary = new SolidBrush(dark ? Color.FromArgb(235,239,246) : Color.FromArgb(37,47,63)))
        using(var quiet = new SolidBrush(VisualStyle.SecondaryText(dark)))
        {
            var header = new RectangleF(body.Left, body.Top, body.Width, headerHeight);
            using(var headerInk=new SolidBrush(VisualStyle.Highlight(dark)))
                Drawing.PaintFitValue(g,date.ToString("M月 · ddd",CultureInfo.GetCultureInfo("zh-CN")),monthFont,headerInk,
                    header,StringAlignment.Center,StringAlignment.Center,typographic:true);
            var number = new RectangleF(middle.Left, middle.Top, middle.Width-(day.Marker.Length>0?occasionWidth+3:0), middle.Height);
            Drawing.PaintFitValue(g, date.Day.ToString(CultureInfo.InvariantCulture), dayFont, primary,
                number, StringAlignment.Center, StringAlignment.Center, typographic:true);
            Drawing.PaintFitValue(g, day.Lunar, lunarFont, quiet, footer,
                StringAlignment.Center, StringAlignment.Center, typographic:true);
            if (day.Marker.Length > 0)
                PaintOccasion(g, day, new RectangleF(middle.Right - occasionWidth, middle.Top, occasionWidth, middle.Height), dark, shortFrame);
        }
    }

    private static void PaintOccasion(Graphics g, ChinaCalendarDay day, RectangleF bounds, bool dark, bool shortFrame)
    {
        float markerSize = shortFrame ? 11 : 14;
        float markerTop = bounds.Top + (bounds.Height - markerSize) / 2;
        var color = MarkerColor(day, dark);
        if (day.Holiday != null)
        {
            float nameHeight = shortFrame ? 8 : 10;
            const float gap = 2;
            markerTop += (nameHeight + gap) / 2;
            var name = new RectangleF(bounds.Left, markerTop - gap - nameHeight, bounds.Width, nameHeight);
            using(var font = Typography.Text(shortFrame ? 7.8f : 8.6f))
            using(var ink = new SolidBrush(color))
                Drawing.PaintFitValue(g, day.Holiday, font, ink, name,
                    StringAlignment.Far, StringAlignment.Center, typographic:true);
        }
        var marker = new RectangleF(bounds.Right - markerSize, markerTop, markerSize, markerSize);
        PaintMarker(g, day, marker, dark, shortFrame ? 8.2f : 9.5f);
    }

    internal static void PaintInline(Graphics g, RectangleF frame, DateTime date, bool dark)
    {
        var day = ChinaCalendar.For(date);
        string text = Drawing.DateText(date) + (day.Lunar.Length == 0 ? "" : "  ·  " + day.Lunar) + "  ·  " + day.Caption;
        var body = RectangleF.Inflate(frame, -6, 0);
        bool showMarker = day.Marker.Length > 0;
        using(var font = Typography.Text(10))
        using(var ink = new SolidBrush(dark ? Color.FromArgb(235,239,246) : Color.FromArgb(37,47,63)))
        {
            const float badgeWidth = 17, gap = 4;
            var words = new RectangleF(body.Left, body.Top, body.Width-(showMarker ? badgeWidth+gap : 0), body.Height);
            Draw(g, text, font, ink, words, StringAlignment.Near);
            if (showMarker)
            {
                float measure = g.MeasureString(text, font).Width;
                float badgeLeft = Math.Min(words.Right, words.Left+measure)+gap;
                PaintMarker(g, day, new RectangleF(badgeLeft, body.Top+6, badgeWidth, 16), dark);
            }
        }
    }

    private static Color MarkerColor(ChinaCalendarDay day, bool dark)
    {
        return day.Kind == ChinaDayKind.Makeup ? (dark ? Color.FromArgb(251,197,125) : Color.FromArgb(122,66,13)) :
            day.Kind == ChinaDayKind.Holiday ? (dark ? Color.FromArgb(117,227,192) : Color.FromArgb(15,104,76)) :
            VisualStyle.SecondaryText(dark);
    }

    private static void PaintMarker(Graphics g, ChinaCalendarDay day, RectangleF bounds, bool dark, float textSize = 9.5f)
    {
        var color = MarkerColor(day, dark);
        using(var shape = Drawing.Rounded(bounds, 4))
        using(var fill = new SolidBrush(Color.FromArgb(dark ? 40 : 26, color)))
        using(var ink = new SolidBrush(color))
        using(var font = Typography.Heading(textSize))
        {
            g.FillPath(fill, shape);
            Draw(g, day.Marker, font, ink, bounds, StringAlignment.Center);
        }
    }

    private static void Draw(Graphics g, string text, Font font, Brush ink, RectangleF bounds, StringAlignment alignment)
    {
        using(var format = new StringFormat { Alignment = alignment, LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
            g.DrawString(text, font, ink, bounds, format);
    }
}
